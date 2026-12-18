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
}

/// <summary>
/// The whole retarget job: source character + animation (or combo sequence), target character +
/// base animation, bone map and export options. Saved as JSON (.arproj).
/// </summary>
public sealed class RetargetProject
{
    public int FormatVersion { get; set; } = 1;
    public string SourcePath { get; set; }
    public string SourceCompendium { get; set; }
    public string TargetPath { get; set; }
    public string TargetCompendium { get; set; }

    /// <summary>One item = single animation; several = combo sequence.</summary>
    public List<SequenceItem> Sequence { get; set; } = new();
    /// <summary>Target character animation used as template/base (name inside the target assets).</summary>
    public string BaseAnimation { get; set; }
    public BoneMap BoneMap { get; set; }
    public RetargetSettings Retarget { get; set; } = new();
    public ExportOptions Export { get; set; } = new();
    /// <summary>Manual rotation tweaks on the retargeted animation (absolute = all frames, or one frame).</summary>
    public List<PoseAdjustment> Adjustments { get; set; } = new();
    public string LastExportPath { get; set; }

    [JsonIgnore] public CharacterAssets Source { get; private set; }
    [JsonIgnore] public CharacterAssets Target { get; private set; }

    private readonly Dictionary<(CharacterAssets, string), AnimationClip> mClipCache = new();

    // ------------------------------------------------------------------ characters

    public void LoadSource(string path, string compendium = null)
    {
        Source = CharacterAssets.Load(path, compendium);
        SourcePath = path;
        SourceCompendium = compendium;
        RefreshMap();
    }

    public void LoadTarget(string path, string compendium = null)
    {
        Target = CharacterAssets.Load(path, compendium);
        TargetPath = path;
        TargetCompendium = compendium;
        if (BaseAnimation == null || Target.FindAnimation(BaseAnimation) == null)
            BaseAnimation = Target.Animations.FirstOrDefault()?.Name;
        RefreshMap();
    }

    /// <summary>(Re)builds the bone map when both skeletons are loaded, keeping manual edits where possible.</summary>
    public void RefreshMap()
    {
        if (Source == null || Target == null) return;
        BoneMap = BoneMap == null || BoneMap.TargetSkeleton != Target.Skeleton.Name || BoneMap.SourceSkeleton != Source.Skeleton.Name
            ? BoneMapper.AutoMap(Source.Skeleton, Target.Skeleton)
            : BoneMap.FromPreset(BoneMap, Source.Skeleton, Target.Skeleton);
    }

    public void AutoMap() => BoneMap = BoneMapper.AutoMap(Source.Skeleton, Target.Skeleton);

    public bool SameSkeleton =>
        Source != null && Target != null && Source.Skeleton.BoneNames.SequenceEqual(Target.Skeleton.BoneNames);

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

    /// <summary>The item's own clip: a source animation, or a target animation for <see cref="SequenceItem.FromTarget"/>.</summary>
    public AnimationClip GetItemClip(SequenceItem s)
    {
        var chr = s.FromTarget ? Target : Source;
        if (chr == null) throw new InvalidOperationException($"Load the {(s.FromTarget ? "target" : "source")} character first ({s.Animation}).");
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

    /// <summary>
    /// The source animation (sequence baked when it has several items), on the source skeleton. Target items
    /// of a mixed sequence have no source motion: the source character holds the pose of the nearest source
    /// item for as long as they play, so both timelines stay aligned.
    /// </summary>
    public AnimationClip BuildSourceClip()
    {
        if (Source == null) throw new InvalidOperationException("Load a source character first.");
        if (Sequence.Count == 0) throw new InvalidOperationException("Pick a source animation.");
        if (!HasSourceItems) throw new InvalidOperationException("The sequence has no source animation.");
        if (Sequence.Count == 1 && Sequence[0].StartFrame == 0 && Sequence[0].EndFrame == null && !Sequence[0].IsLoop)
            return GetSourceClip(Sequence[0].Animation);
        var entries = Sequence.Select((s, i) => Entry(s, s.FromTarget ? HoldClip(i) : GetSourceClip(s.Animation))).ToList();
        return Sequencer.Build(entries, null, Retarget.BlendCurve);
    }

    /// <summary>
    /// Source-skeleton stand-in for target item <paramref name="index"/>: same frame count and rate as the target
    /// clip, constant pose (end of the previous source item, else start of the next one), no root motion.
    /// </summary>
    private AnimationClip HoldClip(int index)
    {
        var target = GetTargetClip(Sequence[index].Animation);
        BoneTransform[] pose = null;
        AnimationClip like = null;
        for (int i = index - 1; i >= 0 && pose == null; i--)
            if (!Sequence[i].FromTarget)
            {
                like = GetSourceClip(Sequence[i].Animation);
                pose = like.SamplePose(Math.Clamp(Sequence[i].EndFrame ?? like.FrameCount - 1, 0, like.FrameCount - 1));
            }
        for (int i = index + 1; i < Sequence.Count && pose == null; i++)
            if (!Sequence[i].FromTarget)
            {
                like = GetSourceClip(Sequence[i].Animation);
                pose = like.SamplePose(Math.Clamp(Sequence[i].StartFrame, 0, like.FrameCount - 1));
            }
        pose ??= (BoneTransform[])Source.Skeleton.ReferencePose.Clone();
        int n = Math.Max(1, target.FrameCount);
        var frames = new BoneTransform[n][];
        for (int f = 0; f < n; f++) frames[f] = pose;
        return new AnimationClip
        {
            Name = target.Name,
            Skeleton = Source.Skeleton,
            FrameDuration = target.FrameDuration,
            Frames = frames,
            AnimatedBones = like?.AnimatedBones ?? Enumerable.Repeat(true, Source.Skeleton.BoneCount).ToArray(),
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
        if (HasTargetItems)
        {
            // Mixed sequence: every item onto the target skeleton first (source items retargeted whole,
            // target items as they are), then the combo is baked on the target skeleton.
            var entries = Sequence.Select(s => Entry(s, s.FromTarget ? GetTargetClip(s.Animation) : RetargetClip(GetSourceClip(s.Animation)))).ToList();
            return Sequencer.Build(entries, null, Retarget.BlendCurve);
        }
        return RetargetClip(BuildSourceClip());
    }

    /// <summary>One source-skeleton clip onto the target skeleton.</summary>
    private AnimationClip RetargetClip(AnimationClip src)
    {
        if (Source == null) throw new InvalidOperationException("Load a source character first.");
        if (Retarget.PassThroughSameSkeleton && SameSkeleton)
            return new AnimationClip
            {
                Name = src.Name, Skeleton = Target.Skeleton, FrameDuration = src.FrameDuration,
                Frames = src.Frames, AnimatedBones = src.AnimatedBones, RootMotion = src.RootMotion.Clone(),
            };
        BoneMap ??= BoneMapper.AutoMap(Source.Skeleton, Target.Skeleton);
        return Retargeter.Retarget(src, Target.Skeleton, BoneMap, new RetargetOptions
        {
            BaseAnimation = string.IsNullOrEmpty(BaseAnimation) ? null : GetTargetClip(BaseAnimation),
            BaseMode = Retarget.BaseMode,
            HeightScale = Retarget.HeightScale,
            CopyScale = Retarget.CopyScale,
        });
    }

    /// <summary>Retargeted clip with the export options applied (what will be written).</summary>
    public AnimationClip BuildFinal() => ClipProcessor.Process(BuildRetargeted(), Export);

    public HkxExporter.Result ExportTo(string outputPath, AnimationClip final = null)
    {
        if (Target == null) throw new InvalidOperationException("Load a target character first.");
        var baseFile = Target.FindAnimation(BaseAnimation ?? "") ?? Target.Animations.FirstOrDefault()
            ?? throw new InvalidOperationException("The target character has no animation to use as template.");
        final ??= BuildFinal();
        var template = Target.MaterializeAnimation(baseFile);
        var result = HkxExporter.Export(final, template, Target.CompendiumPath, outputPath);
        LastExportPath = outputPath;
        return result;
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
        var map = p.BoneMap;
        try { if (!string.IsNullOrEmpty(p.SourcePath)) p.Source = CharacterAssets.Load(p.SourcePath, p.SourceCompendium); }
        catch (Exception ex) { errors?.Add("source: " + ex.Message); }
        try { if (!string.IsNullOrEmpty(p.TargetPath)) p.Target = CharacterAssets.Load(p.TargetPath, p.TargetCompendium); }
        catch (Exception ex) { errors?.Add("target: " + ex.Message); }
        p.BoneMap = map;
        if (p.Source != null && p.Target != null && map != null)
            p.BoneMap = BoneMap.FromPreset(map, p.Source.Skeleton, p.Target.Skeleton);
        return p;
    }

    public static string SerializeExportOptions(ExportOptions o) => JsonSerializer.Serialize(o, JsonOptions);
}
