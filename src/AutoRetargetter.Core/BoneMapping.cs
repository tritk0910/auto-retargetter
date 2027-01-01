using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace AutoRetargetter.Core;

/// <summary>How a target bone's rotation is derived from its source bone.</summary>
public enum RotationMode
{
    /// <summary>Copy the parent-local rotation (FromSoftware skeletons share bone axes; this is what a manual retarget produces).</summary>
    Local,
    /// <summary>Match the source bone's model-space rotation (use when parents differ between skeletons).</summary>
    World,
    /// <summary>Apply the source bone's model-space change from its reference pose onto the target reference pose.</summary>
    WorldDelta,
    /// <summary>Don't animate: use the base animation (or the reference pose when there is none).</summary>
    Base,
}

/// <summary>How a target bone's translation is derived.</summary>
public enum TranslationMode
{
    /// <summary>Keep the target's own bone length (reference/base translation). Default for most bones.</summary>
    Target,
    /// <summary>Copy the source translation unchanged.</summary>
    Source,
    /// <summary>Copy the source translation multiplied by the height ratio.</summary>
    SourceScaled,
    /// <summary>Target reference translation plus the source's offset from its own reference.</summary>
    SourceDelta,
}

public enum MatchKind { None, Manual, Exact, IgnoreCase, Normalized, Fuzzy }

public sealed class BoneMapEntry
{
    public string TargetBone { get; set; }
    /// <summary>Source bone name, or null when unmapped.</summary>
    public string SourceBone { get; set; }
    public RotationMode Rotation { get; set; } = RotationMode.Local;
    public TranslationMode Translation { get; set; } = TranslationMode.Target;
    public MatchKind Match { get; set; }
    /// <summary>0..1 confidence of the automatic match (1 for exact).</summary>
    public float Confidence { get; set; }

    /// <summary>
    /// Target animation this bone takes its base pose from (when its rotation is <see cref="RotationMode.Base"/>,
    /// or it has no source bone / track) instead of the project's base animation. Null = the project's.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string BaseAnimation { get; set; }

    /// <summary>How this bone's base animation plays (first frame, follow time, loop). Null = the project's setting.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BasePoseMode? BaseMode { get; set; }

    /// <summary>
    /// Where on the base animation's timeline this bone starts (frame of that animation): FirstFrame holds this
    /// frame, FollowTime plays from it, Loop loops starting from it. Null = frame 0.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float? BaseFrame { get; set; }

    /// <summary>
    /// Size multiplier for the bone (and so its mesh and child bones), e.g. a smaller spear (L_Yari). Applied only
    /// while the bone is visible, so hidden props stay hidden. Null = 1.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float? Scale { get; set; }

    /// <summary>
    /// Output frames (the sequence timeline) where the bone follows its base pose; outside them it is retargeted
    /// as usual (its rotation mode). Null From = from the start, null To = to the end; both null = no range
    /// (Base bones follow the base everywhere). The base animation's time starts at From.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? BaseFrom { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? BaseTo { get; set; }

    /// <summary>Frames to blend in before <see cref="BaseFrom"/> and out after <see cref="BaseTo"/>. Null = 0 (cut).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? BaseBlend { get; set; }

    [JsonIgnore] public bool HasBaseRange => BaseFrom != null || BaseTo != null;

    [JsonIgnore] public bool HasScale => Scale is { } s && s > 0 && MathF.Abs(s - 1) > 1e-6f;

    [JsonIgnore] public bool HasOwnBase => !string.IsNullOrEmpty(BaseAnimation) || BaseMode != null || BaseFrame > 0;

    [JsonIgnore] public bool IsMapped => !string.IsNullOrEmpty(SourceBone);
}

/// <summary>Target-bone → source-bone mapping with per-bone retarget modes.</summary>
public sealed class BoneMap
{
    public string SourceSkeleton { get; set; }
    public string TargetSkeleton { get; set; }
    public List<BoneMapEntry> Entries { get; set; } = new();

    public BoneMapEntry this[string targetBone] => Entries.FirstOrDefault(e => e.TargetBone == targetBone);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public void Save(string path) => File.WriteAllText(path, JsonSerializer.Serialize(this, JsonOptions));

    public static BoneMap Load(string path) => JsonSerializer.Deserialize<BoneMap>(File.ReadAllText(path), JsonOptions);

    /// <summary>
    /// Applies a saved map (preset) onto skeletons: entries whose target and source bones exist are
    /// taken from the preset, everything else is auto-mapped.
    /// </summary>
    public static BoneMap FromPreset(BoneMap preset, Skeleton source, Skeleton target)
    {
        var map = BoneMapper.AutoMap(source, target);
        foreach (var p in preset.Entries)
        {
            var e = map[p.TargetBone];
            if (e == null) continue;
            if (p.IsMapped && source.IndexOf(p.SourceBone) < 0) continue;
            e.SourceBone = p.SourceBone;
            e.Rotation = p.Rotation;
            e.Translation = p.Translation;
            e.Match = p.Match;
            e.Confidence = p.Confidence;
            e.BaseAnimation = p.BaseAnimation;
            e.BaseMode = p.BaseMode;
            e.BaseFrame = p.BaseFrame;
            e.Scale = p.Scale;
            e.BaseFrom = p.BaseFrom;
            e.BaseTo = p.BaseTo;
            e.BaseBlend = p.BaseBlend;
        }
        BoneMapper.AssignDefaultModes(map, source, target, onlyAuto: true);
        return map;
    }

    /// <summary>Resolved indices: result[targetBone] = source bone index or -1.</summary>
    public int[] Resolve(Skeleton source, Skeleton target)
    {
        var result = new int[target.BoneCount];
        for (int i = 0; i < result.Length; i++)
        {
            var e = this[target.BoneNames[i]];
            result[i] = e?.IsMapped == true ? source.IndexOf(e.SourceBone) : -1;
        }
        return result;
    }
}

/// <summary>Automatic name-based bone mapping.</summary>
public static class BoneMapper
{
    public static BoneMap AutoMap(Skeleton source, Skeleton target, float fuzzyThreshold = 0.8f)
    {
        var map = new BoneMap { SourceSkeleton = source.Name, TargetSkeleton = target.Name };
        var used = new HashSet<string>();

        var exact = source.BoneNames.ToHashSet();
        var ignoreCase = source.BoneNames.GroupBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var normalized = source.BoneNames.GroupBy(Normalize).ToDictionary(g => g.Key, g => g.First());

        // Pass 1: exact / case-insensitive / normalized.
        foreach (var name in target.BoneNames)
        {
            var e = new BoneMapEntry { TargetBone = name };
            if (exact.Contains(name)) Set(e, name, MatchKind.Exact, 1f);
            else if (ignoreCase.TryGetValue(name, out var ci) && !used.Contains(ci)) Set(e, ci, MatchKind.IgnoreCase, 0.98f);
            else if (normalized.TryGetValue(Normalize(name), out var nn) && !used.Contains(nn)) Set(e, nn, MatchKind.Normalized, 0.9f);
            if (e.IsMapped) used.Add(e.SourceBone);
            map.Entries.Add(e);
        }

        // Pass 1b: the bone carrying the hip height between the root and the pelvis has a different name per game
        // (Sekiro "Root": Master → Root → Pelvis; Elden Ring / Nightreign "RootPos": Master → RootPos → Pelvis).
        // Without it the target's hips never go up or down (crouches float above the ground).
        int tHip = HipIndex(target), sHip = HipIndex(source);
        if (tHip >= 0 && sHip >= 0)
        {
            int tc = target.ParentIndices[tHip], sc = source.ParentIndices[sHip];
            if (tc >= 0 && sc >= 0 && target.ParentIndices[tc] >= 0 && target.ParentIndices[target.ParentIndices[tc]] < 0
                && source.ParentIndices[sc] >= 0 && source.ParentIndices[source.ParentIndices[sc]] < 0
                && map[target.BoneNames[tc]] is { IsMapped: false } carrier && !used.Contains(source.BoneNames[sc]))
            {
                // When the target's spine hangs off the carrier but the source's off a rotation helper below it
                // (Elden Ring RootRotY → RootRotXZ), take that helper: the spine base then turns like the source's,
                // and the hip height still comes through (SourceScaled works across the hierarchy).
                string pick = source.BoneNames[sc];
                int tSpine = target.IndexOf("Spine"), sSpine = source.IndexOf("Spine");
                if (tSpine >= 0 && sSpine >= 0 && target.ParentIndices[tSpine] == tc)
                {
                    int ss = source.ParentIndices[sSpine];
                    for (int a = ss; a >= 0; a = source.ParentIndices[a])
                        if (a == sc) { pick = source.BoneNames[ss]; break; }
                }
                Set(carrier, pick, MatchKind.Fuzzy, 0.85f);
                used.Add(carrier.SourceBone);
            }
        }

        // Pass 2: fuzzy for what's left; must be the same side (L/R) and have a mapped/compatible parent.
        foreach (var e in map.Entries.Where(e => !e.IsMapped))
        {
            string side = Side(e.TargetBone);
            string best = null;
            float bestScore = 0;
            foreach (var s in source.BoneNames)
            {
                if (used.Contains(s) || Side(s) != side) continue;
                float score = Similarity(Normalize(e.TargetBone), Normalize(s));
                if (score > bestScore) { bestScore = score; best = s; }
            }
            if (best != null && bestScore >= fuzzyThreshold && ParentsCompatible(map, source, target, e.TargetBone, best))
            {
                Set(e, best, MatchKind.Fuzzy, bestScore);
                used.Add(best);
            }
        }

        AssignDefaultModes(map, source, target, onlyAuto: false);
        return map;

        static void Set(BoneMapEntry e, string src, MatchKind kind, float conf)
        {
            e.SourceBone = src;
            e.Match = kind;
            e.Confidence = conf;
        }
    }

    /// <summary>
    /// Picks rotation/translation modes from the hierarchy: Local when the mapped parents
    /// correspond, World otherwise; source translation for bones that move in the source
    /// hierarchy root chain (Master and its direct children).
    /// </summary>
    public static void AssignDefaultModes(BoneMap map, Skeleton source, Skeleton target, bool onlyAuto)
    {
        var resolved = map.Resolve(source, target);
        var (srcRef, _) = source.ToModelSpaceRT(source.ReferencePose);
        var (dstRef, _) = target.ToModelSpaceRT(target.ReferencePose);
        for (int t = 0; t < target.BoneCount; t++)
        {
            var e = map[target.BoneNames[t]];
            if (e == null || (onlyAuto && e.Match == MatchKind.Manual)) continue;
            int s = resolved[t];
            if (s < 0)
            {
                e.Rotation = RotationMode.Base;
                e.Translation = TranslationMode.Target;
                continue;
            }
            int tp = target.ParentIndices[t];
            int sp = source.ParentIndices[s];
            bool parentsMatch = (tp < 0 && sp < 0) || (tp >= 0 && sp >= 0 && resolved[tp] == sp);
            e.Rotation = parentsMatch ? RotationMode.Local : RotationMode.World;
            // Bones whose axes differ at rest (Sekiro "Root" points up along X, Elden Ring "RootRotXZ" along Y):
            // copying the world rotation would turn the target bone by that difference; copy the change from rest.
            if (!parentsMatch && AngleDeg(srcRef[s], dstRef[t]) > WorldDeltaThreshold) e.Rotation = RotationMode.WorldDelta;
            // Under a WorldDelta parent the target parent is turned differently from the source one at rest, so a
            // copied local rotation would carry that difference down the chain: take the world rotation instead.
            else if (e.Rotation == RotationMode.Local && tp >= 0 && map[target.BoneNames[tp]] is { Rotation: RotationMode.WorldDelta, IsMapped: true }
                     && resolved[tp] >= 0 && AngleDeg(srcRef[resolved[tp]], dstRef[tp]) > WorldDeltaThreshold)
                e.Rotation = AngleDeg(srcRef[s], dstRef[t]) > WorldDeltaThreshold ? RotationMode.WorldDelta : RotationMode.World;
            // The root bone and the IK/foot targets hanging off it carry real motion in their translation.
            bool rootChain = tp < 0 || target.ParentIndices[tp] < 0;
            e.Translation = rootChain ? TranslationMode.SourceScaled : TranslationMode.Target;
        }
    }

    /// <summary>Rest-pose difference (degrees) above which a World-mapped bone uses WorldDelta.</summary>
    public const float WorldDeltaThreshold = 30;

    private static float AngleDeg(System.Numerics.Quaternion a, System.Numerics.Quaternion b) =>
        2 * MathF.Acos(Math.Min(1, MathF.Abs(System.Numerics.Quaternion.Dot(System.Numerics.Quaternion.Normalize(a), System.Numerics.Quaternion.Normalize(b))))) * 180 / MathF.PI;

    /// <summary>The pelvis bone ("Pelvis" / "Hips"), -1 when there is none.</summary>
    public static int HipIndex(Skeleton s) =>
        Array.FindIndex(s.BoneNames, n => n.Equals("Pelvis", StringComparison.OrdinalIgnoreCase) || n.Equals("Hips", StringComparison.OrdinalIgnoreCase));

    private static bool ParentsCompatible(BoneMap map, Skeleton source, Skeleton target, string targetBone, string sourceBone)
    {
        int t = target.IndexOf(targetBone), s = source.IndexOf(sourceBone);
        int tp = target.ParentIndices[t], sp = source.ParentIndices[s];
        if (tp < 0 || sp < 0) return tp < 0 && sp < 0;
        var parentEntry = map[target.BoneNames[tp]];
        // Unknown parent mapping: allow; known: the source parent must be the mapped one.
        return parentEntry?.IsMapped != true || parentEntry.SourceBone == source.BoneNames[sp];
    }

    /// <summary>"L", "R" or "" for a bone name.</summary>
    public static string Side(string name)
    {
        var n = name.ToLowerInvariant();
        if (Regex.IsMatch(n, @"(^l_|_l$|^left|left$|_l_)")) return "L";
        if (Regex.IsMatch(n, @"(^r_|_r$|^right|right$|_r_)")) return "R";
        return "";
    }

    /// <summary>Lower-case name without separators, with common spelling variants unified.</summary>
    public static string Normalize(string name)
    {
        var n = name.ToLowerInvariant().Replace("_", "").Replace(" ", "").Replace("-", "").Replace(".", "");
        n = n.Replace("wepon", "weapon");
        return n;
    }

    /// <summary>Normalized Levenshtein similarity in 0..1.</summary>
    public static float Similarity(string a, string b)
    {
        if (a == b) return 1;
        if (a.Length == 0 || b.Length == 0) return 0;
        var d = new int[a.Length + 1, b.Length + 1];
        for (int i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (int j = 0; j <= b.Length; j++) d[0, j] = j;
        for (int i = 1; i <= a.Length; i++)
            for (int j = 1; j <= b.Length; j++)
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
        return 1f - (float)d[a.Length, b.Length] / Math.Max(a.Length, b.Length);
    }
}
