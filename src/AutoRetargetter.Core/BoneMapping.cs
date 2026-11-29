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
            // The root bone and the IK/foot targets hanging off it carry real motion in their translation.
            bool rootChain = tp < 0 || target.ParentIndices[tp] < 0;
            e.Translation = rootChain ? TranslationMode.SourceScaled : TranslationMode.Target;
        }
    }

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
