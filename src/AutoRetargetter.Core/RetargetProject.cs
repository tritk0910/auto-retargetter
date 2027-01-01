using AutoRetargetter.Core.Havok;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AutoRetargetter.Core;

/// <summary>A sequence entry stored by animation name (serializable form of <see cref="SequenceEntry"/>).</summary>
public sealed class SequenceItem
{
    public string Animation { get; set; }
    public float StartFrame { get; set; }
    public float? EndFrame { get; set; }
    public float BlendFrames { get; set; } = 6;
    public float Weight { get; set; } = 1;
    public bool IsLoop { get; set; }
    /// <summary>
    /// True = an animation of the TARGET character, played as is (no retarget) between retargeted source
    /// animations. False = a source animation (retargeted).
    /// </summary>
    public bool FromTarget { get; set; }
    /// <summary>Which source character the animation belongs to (index into <see cref="RetargetProject.Sources"/>; 0 = the first).</summary>
    public int SourceIndex { get; set; }
}

/// <summary>One source character: where it is loaded from, its bone map onto the target and its height scale.</summary>
public sealed class SourceSlot
{
    public string Path { get; set; }
    public string Compendium { get; set; }
    public BoneMap BoneMap { get; set; }
    /// <summary>Null = automatic (hip height ratio). The first source keeps it in <see cref="RetargetSettings.HeightScale"/>.</summary>
    public float? HeightScale { get; set; }
    [JsonIgnore] public CharacterAssets Assets { get; set; }
}

public sealed class RetargetSettings
{
    /// <summary>Null = automatic (hip height ratio).</summary>
    public float? HeightScale { get; set; }
    public BasePoseMode BaseMode { get; set; } = BasePoseMode.FirstFrame;
    /// <summary>Off = bone scale (weapon visibility) comes from the target's base animation.</summary>
    public bool CopyScale { get; set; }
    /// <summary>Skip retargeting when source and target use the same skeleton (pure sequence/trim tool).</summary>
    public bool PassThroughSameSkeleton { get; set; } = true;
    public BlendCurve BlendCurve { get; set; } = BlendCurve.SmoothStep;
    /// <summary>Two-hand grip: the left hand follows the weapon handle (IK) where the source holds it with both hands.</summary>
    public bool LeftHandGrip { get; set; } = true;
    /// <summary>Draw / sheathe (weapon visibility) follows the source instead of the base animation.</summary>
    public bool WeaponVisibilityFromSource { get; set; } = true;
    public WeaponSizeMode WeaponSize { get; set; } = WeaponSizeMode.Keep;
    /// <summary>Weapon scale for <see cref="WeaponSizeMode.Custom"/>.</summary>
    public float WeaponScale { get; set; } = 1;
    /// <summary>Weapon bone for the grip and the size (default R_Katana).</summary>
    public string WeaponBone { get; set; } = WeaponFit.DefaultWeaponBone;
}

public enum WeaponSizeMode
{
    /// <summary>The target's own weapon size.</summary>
    Keep,
    /// <summary>Scale the target's weapon to the length of the source character's weapon (measured on the models).</summary>
    MatchSource,
    /// <summary>A fixed scale (<see cref="RetargetSettings.WeaponScale"/>).</summary>
    Custom,
}

/// <summary>
/// The whole retarget job: source character + animation (or combo sequence), target character +
/// base animation, bone map and export options. Saved as JSON (.arproj).
/// </summary>
public sealed class RetargetProject
{
    public int FormatVersion { get; set; } = 1;

    /// <summary>
    /// Source characters (at least one). A sequence can mix animations of several of them; each has its own
    /// bone map. In the JSON the first one keeps the original fields (SourcePath, SourceCompendium, BoneMap)
    /// so older projects load unchanged; the others are in <see cref="ExtraSources"/>.
    /// </summary>
    [JsonIgnore] public List<SourceSlot> Sources { get; } = new() { new SourceSlot() };

    /// <summary>
    /// The source being edited (UI): <see cref="Source"/>, <see cref="BoneMap"/>, <see cref="LoadSource"/>,
    /// <see cref="AutoMap"/> and <see cref="SameSkeleton"/> refer to it. Building uses each item's own source.
    /// </summary>
    [JsonIgnore]
    public int ActiveSource
    {
        get => Math.Clamp(mActiveSource, 0, Sources.Count - 1);
        set => mActiveSource = Math.Clamp(value, 0, Sources.Count - 1);
    }
    private int mActiveSource;

    [JsonIgnore] public SourceSlot ActiveSlot => Sources[ActiveSource];

    public string SourcePath { get => Sources[0].Path; set => Sources[0].Path = value; }
    public string SourceCompendium { get => Sources[0].Compendium; set => Sources[0].Compendium = value; }
    [JsonPropertyName("BoneMap")] public BoneMap FirstBoneMap { get => Sources[0].BoneMap; set => Sources[0].BoneMap = value; }
    public List<SourceSlot> ExtraSources
    {
        get => Sources.Skip(1).ToList();
        set
        {
            Sources.RemoveRange(1, Sources.Count - 1);
            if (value != null) Sources.AddRange(value.Where(s => s != null));
        }
    }

    public string TargetPath { get; set; }
    public string TargetCompendium { get; set; }

    /// <summary>One item = single animation; several = combo sequence.</summary>
    public List<SequenceItem> Sequence { get; set; } = new();
    /// <summary>Target character animation used as template/base (name inside the target assets).</summary>
    public string BaseAnimation { get; set; }
    /// <summary>Bone map of the active source.</summary>
    [JsonIgnore] public BoneMap BoneMap { get => ActiveSlot.BoneMap; set => ActiveSlot.BoneMap = value; }
    public RetargetSettings Retarget { get; set; } = new();
    public ExportOptions Export { get; set; } = new();
    /// <summary>Manual rotation tweaks on the retargeted animation (absolute = all frames, or one frame).</summary>
    public List<PoseAdjustment> Adjustments { get; set; } = new();
    public string LastExportPath { get; set; }

    /// <summary>The active source character.</summary>
    [JsonIgnore] public CharacterAssets Source => ActiveSlot.Assets;
    [JsonIgnore] public CharacterAssets Target { get; private set; }

    private readonly Dictionary<(CharacterAssets, string), AnimationClip> mClipCache = new();

    // ------------------------------------------------------------------ characters

    /// <summary>Loads the active source character.</summary>
    public void LoadSource(string path, string compendium = null)
    {
        var slot = ActiveSlot;
        slot.Assets = CharacterAssets.Load(path, compendium);
        slot.Path = path;
        slot.Compendium = compendium;
        RefreshMap(ActiveSource);
    }

    /// <summary>Adds an empty source slot and makes it active; returns its index.</summary>
    public int AddSource()
    {
        Sources.Add(new SourceSlot());
        ActiveSource = Sources.Count - 1;
        return ActiveSource;
    }

    /// <summary>Removes a source (not the last one). Sequence items of it are removed, later indices shift down.</summary>
    public void RemoveSource(int index)
    {
        if (Sources.Count <= 1 || index < 0 || index >= Sources.Count) return;
        Sources.RemoveAt(index);
        Sequence = Sequence.Where(s => s.FromTarget || s.SourceIndex != index).ToList();
        foreach (var s in Sequence)
            if (!s.FromTarget && s.SourceIndex > index) s.SourceIndex--;
        ActiveSource = Math.Min(ActiveSource, Sources.Count - 1);
    }

    public CharacterAssets GetSource(int index) => index >= 0 && index < Sources.Count ? Sources[index].Assets : null;

    /// <summary>Height scale used for a source: manual value, else automatic (hip height ratio).</summary>
    public float? GetHeightScale(int index) => index == 0 ? Retarget.HeightScale : index < Sources.Count ? Sources[index].HeightScale : null;

    public void SetHeightScale(int index, float? value)
    {
        if (index == 0) Retarget.HeightScale = value;
        else if (index < Sources.Count) Sources[index].HeightScale = value;
    }

    public void LoadTarget(string path, string compendium = null)
    {
        Target = CharacterAssets.Load(path, compendium);
        TargetPath = path;
        TargetCompendium = compendium;
        if (BaseAnimation == null || Target.FindAnimation(BaseAnimation) == null)
            BaseAnimation = Target.Animations.FirstOrDefault()?.Name;
        for (int i = 0; i < Sources.Count; i++) RefreshMap(i);
    }

    /// <summary>(Re)builds the active source's bone map when both skeletons are loaded, keeping manual edits where possible.</summary>
    public void RefreshMap() => RefreshMap(ActiveSource);

    public void RefreshMap(int index)
    {
        var slot = Sources[index];
        var src = slot.Assets;
        if (src == null || Target == null) return;
        slot.BoneMap = slot.BoneMap == null || slot.BoneMap.TargetSkeleton != Target.Skeleton.Name || slot.BoneMap.SourceSkeleton != src.Skeleton.Name
            ? BoneMapper.AutoMap(src.Skeleton, Target.Skeleton)
            : BoneMap.FromPreset(slot.BoneMap, src.Skeleton, Target.Skeleton);
    }

    public void AutoMap() => BoneMap = BoneMapper.AutoMap(Source.Skeleton, Target.Skeleton);

    public bool SameSkeleton => IsSameSkeleton(ActiveSource);

    public bool IsSameSkeleton(int index) =>
        GetSource(index) is { } src && Target != null && src.Skeleton.BoneNames.SequenceEqual(Target.Skeleton.BoneNames);

    // ------------------------------------------------------------------ clips

    public AnimationClip GetClip(CharacterAssets chr, string name)
    {
        if (chr == null || string.IsNullOrEmpty(name)) return null;
        if (mClipCache.TryGetValue((chr, name), out var c)) return c;
        var file = chr.FindAnimation(name) ?? throw new FileNotFoundException($"Animation '{name}' not found in {chr.Name}.");
        c = chr.LoadAnimation(file);
        mClipCache[(chr, name)] = c;
        return c;
    }

    public AnimationClip GetSourceClip(string name) => GetClip(Source, name);
    public AnimationClip GetTargetClip(string name) => GetClip(Target, name);

    /// <summary>True when the sequence uses animations of the target character (mixed sequence).</summary>
    public bool HasTargetItems => Sequence.Any(s => s.FromTarget);
    public bool HasSourceItems => Sequence.Any(s => !s.FromTarget);

    /// <summary>Source characters used by the sequence, in order.</summary>
    public List<int> UsedSources => Sequence.Where(s => !s.FromTarget).Select(s => s.SourceIndex).Distinct().OrderBy(i => i).ToList();

    /// <summary>
    /// True when the items can't be baked on one source skeleton and retargeted once: target animations, or
    /// animations of another source than the first.
    /// </summary>
    public bool IsMixed => Sequence.Any(s => s.FromTarget || s.SourceIndex != 0);

    /// <summary>The item's own clip: a source animation, or a target animation for <see cref="SequenceItem.FromTarget"/>.</summary>
    public AnimationClip GetItemClip(SequenceItem s)
    {
        var chr = s.FromTarget ? Target : GetSource(s.SourceIndex);
        if (chr == null)
            throw new InvalidOperationException(s.FromTarget ? $"Load the target character first ({s.Animation})."
                : s.SourceIndex >= Sources.Count ? $"Source {s.SourceIndex + 1} of {s.Animation} does not exist."
                : $"Load source {s.SourceIndex + 1} first ({s.Animation}).");
        return GetClip(chr, s.Animation);
    }

    private static SequenceEntry Entry(SequenceItem s, AnimationClip clip) => new()
    {
        Clip = clip,
        StartFrame = s.StartFrame,
        EndFrame = s.EndFrame,
        BlendFrames = s.BlendFrames,
        Weight = s.Weight,
        IsLoop = s.IsLoop,
    };

    /// <summary>Where each sequence item plays on the output timeline (same timing as the built clips).</summary>
    public List<SequenceSegment> SequenceLayout() =>
        Sequencer.Layout(Sequence.Select(s => Entry(s, GetItemClip(s))).ToList());

    private bool IsOf(SequenceItem s, int source) => !s.FromTarget && s.SourceIndex == source;

    /// <summary>The first source used by the sequence (its animation on its own skeleton). See <see cref="BuildSourceClip(int)"/>.</summary>
    public AnimationClip BuildSourceClip() => BuildSourceClip(UsedSources.FirstOrDefault());

    /// <summary>
    /// The sequence as source character <paramref name="source"/> plays it, on its own skeleton (for the preview).
    /// Items of other characters have no motion for it: it holds the pose of its nearest item for as long as
    /// they play, so every character's timeline stays aligned with the output.
    /// </summary>
    public AnimationClip BuildSourceClip(int source)
    {
        var chr = GetSource(source) ?? throw new InvalidOperationException("Load a source character first.");
        if (Sequence.Count == 0) throw new InvalidOperationException("Pick a source animation.");
        if (!Sequence.Any(s => IsOf(s, source))) throw new InvalidOperationException("The sequence has no animation of this source.");
        if (Sequence.Count == 1 && Sequence[0].StartFrame == 0 && Sequence[0].EndFrame == null && !Sequence[0].IsLoop)
            return GetClip(chr, Sequence[0].Animation);
        var entries = Sequence.Select((s, i) => Entry(s, IsOf(s, source) ? GetClip(chr, s.Animation) : HoldClip(i, source))).ToList();
        return Sequencer.Build(entries, null, Retarget.BlendCurve);
    }

    /// <summary>
    /// Stand-in on source <paramref name="source"/>'s skeleton for item <paramref name="index"/> (another character's
    /// animation): same frame count and rate as that item's clip, constant pose (end of the previous item of this
    /// source, else start of the next one), no root motion.
    /// </summary>
    private AnimationClip HoldClip(int index, int source)
    {
        var chr = GetSource(source);
        var item = GetItemClip(Sequence[index]);
        BoneTransform[] pose = null;
        AnimationClip like = null;
        for (int i = index - 1; i >= 0 && pose == null; i--)
            if (IsOf(Sequence[i], source))
            {
                like = GetClip(chr, Sequence[i].Animation);
                pose = like.SamplePose(Math.Clamp(Sequence[i].EndFrame ?? like.FrameCount - 1, 0, like.FrameCount - 1));
            }
        for (int i = index + 1; i < Sequence.Count && pose == null; i++)
            if (IsOf(Sequence[i], source))
            {
                like = GetClip(chr, Sequence[i].Animation);
                pose = like.SamplePose(Math.Clamp(Sequence[i].StartFrame, 0, like.FrameCount - 1));
            }
        pose ??= (BoneTransform[])chr.Skeleton.ReferencePose.Clone();
        int n = Math.Max(1, item.FrameCount);
        var frames = new BoneTransform[n][];
        for (int f = 0; f < n; f++) frames[f] = pose;
        return new AnimationClip
        {
            Name = item.Name,
            Skeleton = chr.Skeleton,
            FrameDuration = item.FrameDuration,
            Frames = frames,
            AnimatedBones = like?.AnimatedBones ?? Enumerable.Repeat(true, chr.Skeleton.BoneCount).ToArray(),
            RootMotion = new RootMotion { Samples = new System.Numerics.Vector4[n] },
        };
    }

    /// <summary>Source clip retargeted onto the target skeleton, with the pose adjustments (before export processing).</summary>
    public AnimationClip BuildRetargeted() => PoseAdjuster.Apply(BuildRetargetedRaw(), Adjustments);

    /// <summary>Source clip retargeted onto the target skeleton, without pose adjustments.</summary>
    public AnimationClip BuildRetargetedRaw()
    {
        if (Target == null) throw new InvalidOperationException("Load a target character first.");
        if (Sequence.Count == 0) throw new InvalidOperationException("Pick a source animation.");
        // Partial source animations (bones without tracks) are retargeted one by one as well, so each keeps
        // its own "no track = base animation" bones instead of the reference pose of a baked combo.
        if (IsMixed || Sequence.Count > 1 && Sequence.Any(s => !s.FromTarget && GetItemClip(s).AnimatedBones?.Any(a => !a) == true))
        {
            // Mixed sequence: every item onto the target skeleton first (source items retargeted whole with their
            // own character's bone map, target items as they are), then the combo is baked on the target skeleton.
            var entries = Sequence.Select(s => Entry(s, s.FromTarget ? GetTargetClip(s.Animation) : RetargetClip(GetItemClip(s), s.SourceIndex))).ToList();
            return WithBaseRanges(Sequencer.Build(entries, null, Retarget.BlendCurve));
        }
        return WithBaseRanges(RetargetClip(BuildSourceClip(0), 0));
    }

    /// <summary>
    /// Bones with a base frame range follow their base pose on those frames of the whole sequence. Each target
    /// bone's range comes from the first used source whose map has one (normally they are all the same map).
    /// </summary>
    private AnimationClip WithBaseRanges(AnimationClip clip)
    {
        var used = UsedSources.Count > 0 ? UsedSources : new List<int> { 0 };
        var ranged = new BoneMap();
        foreach (int i in used)
            foreach (var e in Sources[i].BoneMap?.Entries ?? new List<BoneMapEntry>())
                if (e.HasBaseRange && ranged[e.TargetBone] == null) ranged.Entries.Add(e);
        if (ranged.Entries.Count == 0) return clip;
        return Retargeter.ApplyBaseRanges(clip, ranged,
            OptionsFor(used[0], string.IsNullOrEmpty(BaseAnimation) ? null : GetTargetClip(BaseAnimation)));
    }

    /// <summary>One clip of source <paramref name="source"/> onto the target skeleton.</summary>
    private AnimationClip RetargetClip(AnimationClip src, int source)
    {
        var slot = Sources[source];
        var chr = slot.Assets ?? throw new InvalidOperationException("Load a source character first.");
        slot.BoneMap ??= BoneMapper.AutoMap(chr.Skeleton, Target.Skeleton);
        var options = OptionsFor(source, string.IsNullOrEmpty(BaseAnimation) ? null : GetTargetClip(BaseAnimation));
        // Same skeleton: the animation unchanged, except bones the user set to follow a base pose.
        if (Retarget.PassThroughSameSkeleton && IsSameSkeleton(source))
            return Retargeter.PassThrough(src, Target.Skeleton, slot.BoneMap, options);
        return Retargeter.Retarget(src, Target.Skeleton, slot.BoneMap, options);
    }

    /// <summary>Retarget options for source <paramref name="source"/> with the project's settings.</summary>
    public RetargetOptions OptionsFor(int source, AnimationClip baseClip)
    {
        var (srcLen, dstLen) = WeaponLengths(source);
        return new RetargetOptions
        {
            BaseAnimation = baseClip,
            BaseMode = Retarget.BaseMode,
            ResolveBaseAnimation = name => Target?.FindAnimation(name) != null ? GetTargetClip(name) : null,
            HeightScale = GetHeightScale(source),
            CopyScale = Retarget.CopyScale,
            WeaponBone = Retarget.WeaponBone,
            WeaponScale = WeaponScale(source),
            LeftHandGrip = Retarget.LeftHandGrip,
            WeaponVisibilityFromSource = Retarget.WeaponVisibilityFromSource,
            SourceWeaponLength = srcLen,
            TargetWeaponLength = dstLen,
        };
    }

    /// <summary>Scale applied to the target's weapon bone for items of source <paramref name="source"/>.</summary>
    public float WeaponScale(int source)
    {
        switch (Retarget.WeaponSize)
        {
            case WeaponSizeMode.Custom:
                return Retarget.WeaponScale > 0 ? Retarget.WeaponScale : 1;
            case WeaponSizeMode.MatchSource:
                var (s, t) = WeaponLengths(source);
                return s > 0 && t > 0 ? s.Value / t.Value : 1;
            default:
                return 1;
        }
    }

    /// <summary>Weapon mesh lengths (m) of source <paramref name="source"/> and of the target; null when a model has no such mesh.</summary>
    public (float? Source, float? Target) WeaponLengths(int source) =>
        (WeaponLength(GetSource(source)), WeaponLength(Target));

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<CharacterAssets, Dictionary<string, float?>> sWeaponLengths = new();

    /// <summary>Measured once per character and bone (loads the model without textures).</summary>
    private float? WeaponLength(CharacterAssets chr)
    {
        if (chr == null || string.IsNullOrEmpty(Retarget.WeaponBone)) return null;
        var cache = sWeaponLengths.GetValue(chr, _ => new Dictionary<string, float?>());
        lock (cache)
        {
            if (!cache.TryGetValue(Retarget.WeaponBone, out var len))
                cache[Retarget.WeaponBone] = len = WeaponFit.MeshLength(chr, Retarget.WeaponBone);
            return len;
        }
    }

    /// <summary>Retargeted clip with the export options applied (what will be written).</summary>
    public AnimationClip BuildFinal() => ClipProcessor.Process(BuildRetargeted(), Export);

    public HkxExporter.Result ExportTo(string outputPath, AnimationClip final = null)
    {
        if (Target == null) throw new InvalidOperationException("Load a target character first.");
        var baseFile = Target.FindAnimation(BaseAnimation ?? "") ?? Target.Animations.FirstOrDefault()
            ?? throw new InvalidOperationException("The target character has no animation to use as template.");
        if (Havok.Packfile.IsPackfile(baseFile.ReadBytes()))
            throw new NotSupportedException($"{Target.Name} uses Havok 2014 packfiles (Dark Souls III / Bloodborne): it can be a source, but exporting to it is not supported. Use a Sekiro or Elden Ring character as the target.");
        final ??= BuildFinal();
        // The template only gives the file structure. One without root motion (an idle such as c7400 a000_003000
        // has no hkaDefaultAnimatedReferenceFrame) has nowhere to write it: use another animation of the target.
        string swapped = null;
        if (!final.RootMotion.IsEmpty && !HasRootMotionFrame(Target, baseFile)
            && Target.Animations.FirstOrDefault(a => a != baseFile && HasRootMotionFrame(Target, a)) is { } withMotion)
        {
            swapped = $"template {baseFile.Name} has no root motion; used {withMotion.Name} as template instead";
            baseFile = withMotion;
        }
        var template = Target.MaterializeAnimation(baseFile);
        var result = HkxExporter.Export(final, template, Target.CompendiumPathFor(baseFile), outputPath);
        if (swapped != null) result.Warnings.Insert(0, swapped);
        LastExportPath = outputPath;
        return result;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<AnimationSourceFile, object> sHasRootMotionFrame = new();

    /// <summary>True when the animation file has an hkaDefaultAnimatedReferenceFrame (where root motion is stored).</summary>
    public static bool HasRootMotionFrame(CharacterAssets chr, AnimationSourceFile file)
    {
        if (file == null) return false;
        return (bool)sHasRootMotionFrame.GetValue(file, f =>
        {
            try
            {
                if (Packfile.IsPackfile(f.ReadBytes())) return false;
                var root = HkFile.Load(f.ReadBytes(), f.Compendium ?? chr.CompendiumBytes);
                var (anim, _) = HkFile.FindAnimations(root).First();
                return HkAccess.Deref(anim.Field("extractedMotion")) is Havoc.Objects.HkClass m
                    && HkAccess.IsOfType(m.Type, "hkaDefaultAnimatedReferenceFrame");
            }
            catch { return false; }
        });
    }

    // ------------------------------------------------------------------ persistence

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        IncludeFields = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public void Save(string path) => File.WriteAllText(path, JsonSerializer.Serialize(this, JsonOptions));

    /// <summary>Loads a project and its characters (characters that fail to load are left null).</summary>
    public static RetargetProject Load(string path, List<string> errors = null)
    {
        var p = JsonSerializer.Deserialize<RetargetProject>(File.ReadAllText(path), JsonOptions);
        for (int i = 0; i < p.Sources.Count; i++)
        {
            var slot = p.Sources[i];
            try { if (!string.IsNullOrEmpty(slot.Path)) slot.Assets = CharacterAssets.Load(slot.Path, slot.Compendium); }
            catch (Exception ex) { errors?.Add((p.Sources.Count > 1 ? $"source {i + 1}: " : "source: ") + ex.Message); }
        }
        try { if (!string.IsNullOrEmpty(p.TargetPath)) p.Target = CharacterAssets.Load(p.TargetPath, p.TargetCompendium); }
        catch (Exception ex) { errors?.Add("target: " + ex.Message); }
        foreach (var slot in p.Sources)
            if (slot.Assets != null && p.Target != null && slot.BoneMap != null)
                slot.BoneMap = BoneMap.FromPreset(slot.BoneMap, slot.Assets.Skeleton, p.Target.Skeleton);
        return p;
    }

    public static string SerializeExportOptions(ExportOptions o) => JsonSerializer.Serialize(o, JsonOptions);
}
