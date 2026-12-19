using System.IO;
using System.Numerics;
using System.Runtime.CompilerServices;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AutoRetargetter.Core;

namespace AutoRetargetter.App.ViewModels;

public enum FpsMode { Keep, Fps30, Fps60, Custom }

public sealed partial class MainViewModel
{
    // ------------------------------------------------------------------ retarget settings

    [ObservableProperty] private float autoHeightScale = 1;

    private void UpdateAutoHeightScale()
    {
        try
        {
            AutoHeightScale = Project.Source != null && Project.Target != null
                ? Retargeter.AutoHeightScale(Project.Source.Skeleton, Project.Target.Skeleton) : 1f;
        }
        catch { AutoHeightScale = 1; }
        OnPropertyChanged(nameof(HeightScale));
        RefreshWeaponInfo();
    }

    // Height scale of the active source character.
    public bool HeightScaleAuto
    {
        get => Project.GetHeightScale(Project.ActiveSource) == null;
        set
        {
            if (value == HeightScaleAuto) return;
            RecordUndo("Retarget: HeightScale", "ret:HeightScale");
            Project.SetHeightScale(Project.ActiveSource, value ? null : AutoHeightScale);
            OnPropertyChanged();
            OnPropertyChanged(nameof(HeightScale));
            OnModelEdited();
        }
    }

    public float HeightScale
    {
        get => Project.GetHeightScale(Project.ActiveSource) ?? AutoHeightScale;
        set
        {
            if (HeightScaleAuto || !(value > 0) || Project.GetHeightScale(Project.ActiveSource) == value) return;
            RecordUndo("Retarget: HeightScale", "ret:HeightScale");
            Project.SetHeightScale(Project.ActiveSource, value);
            OnPropertyChanged();
            OnModelEdited();
        }
    }

    public bool CopyScale
    {
        get => Project.Retarget.CopyScale;
        set { if (Project.Retarget.CopyScale != value) { RecordUndo("Retarget: CopyScale", "ret:CopyScale"); Project.Retarget.CopyScale = value; OnPropertyChanged(); OnModelEdited(); } }
    }

    public bool PassThroughSameSkeleton
    {
        get => Project.Retarget.PassThroughSameSkeleton;
        set { if (Project.Retarget.PassThroughSameSkeleton != value) { RecordUndo("Retarget: PassThroughSameSkeleton", "ret:PassThroughSameSkeleton"); Project.Retarget.PassThroughSameSkeleton = value; OnPropertyChanged(); OnModelEdited(); } }
    }

    public static BlendCurve[] BlendCurves { get; } = Enum.GetValues<BlendCurve>();

    public BlendCurve BlendCurve
    {
        get => Project.Retarget.BlendCurve;
        set { if (Project.Retarget.BlendCurve != value) { RecordUndo("Retarget: BlendCurve", "ret:BlendCurve"); Project.Retarget.BlendCurve = value; OnPropertyChanged(); OnModelEdited(); } }
    }

    // ------------------------------------------------------------------ weapon (grip IK + size)

    public bool LeftHandGrip
    {
        get => Project.Retarget.LeftHandGrip;
        set { if (Project.Retarget.LeftHandGrip != value) { RecordUndo("Retarget: LeftHandGrip", "ret:LeftHandGrip"); Project.Retarget.LeftHandGrip = value; OnPropertyChanged(); OnModelEdited(); } }
    }

    public bool WeaponVisibilityFromSource
    {
        get => Project.Retarget.WeaponVisibilityFromSource;
        set { if (Project.Retarget.WeaponVisibilityFromSource != value) { RecordUndo("Retarget: WeaponVisibilityFromSource", "ret:WeaponVisibilityFromSource"); Project.Retarget.WeaponVisibilityFromSource = value; OnPropertyChanged(); OnModelEdited(); } }
    }

    public static WeaponSizeMode[] WeaponSizeModes { get; } = Enum.GetValues<WeaponSizeMode>();

    public WeaponSizeMode WeaponSize
    {
        get => Project.Retarget.WeaponSize;
        set
        {
            if (Project.Retarget.WeaponSize == value) return;
            RecordUndo("Retarget: WeaponSize", "ret:WeaponSize");
            // Switching to Custom starts from the scale in use, so nothing jumps.
            if (value == WeaponSizeMode.Custom) Project.Retarget.WeaponScale = Project.WeaponScale(Project.ActiveSource);
            Project.Retarget.WeaponSize = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(WeaponScale));
            OnPropertyChanged(nameof(IsWeaponScaleCustom));
            RefreshWeaponInfo();
            OnModelEdited();
        }
    }

    public bool IsWeaponScaleCustom => Project.Retarget.WeaponSize == WeaponSizeMode.Custom;

    /// <summary>Scale in use for the active source (editable when Custom).</summary>
    public float WeaponScale
    {
        get => IsWeaponScaleCustom ? Project.Retarget.WeaponScale : mWeaponScaleShown;
        set
        {
            if (!IsWeaponScaleCustom || !(value > 0) || Project.Retarget.WeaponScale == value) return;
            RecordUndo("Retarget: WeaponScale", "ret:WeaponScale");
            Project.Retarget.WeaponScale = value;
            OnPropertyChanged();
            RefreshWeaponInfo();
            OnModelEdited();
        }
    }
    private float mWeaponScaleShown = 1;

    public string WeaponBone
    {
        get => Project.Retarget.WeaponBone;
        set
        {
            value = value?.Trim();
            if (string.IsNullOrEmpty(value) || Project.Retarget.WeaponBone == value) return;
            RecordUndo("Retarget: WeaponBone", "ret:WeaponBone");
            Project.Retarget.WeaponBone = value;
            OnPropertyChanged();
            RefreshWeaponInfo();
            OnModelEdited();
        }
    }

    [ObservableProperty] private string weaponInfo = "";
    private int mWeaponInfoVersion;

    /// <summary>Measures the weapon on both models in the background (first time per character loads the mesh).</summary>
    private async void RefreshWeaponInfo()
    {
        var p = Project;
        int source = p.ActiveSource, version = ++mWeaponInfoVersion;
        if (p.Source == null || p.Target == null) { WeaponInfo = ""; mWeaponScaleShown = 1; OnPropertyChanged(nameof(WeaponScale)); return; }
        string bone = p.Retarget.WeaponBone;
        try
        {
            var (info, scale) = await Task.Run(() =>
            {
                var (s, t) = p.WeaponLengths(source);
                float scale = p.WeaponScale(source);
                string F(float? v) => v is > 0 ? $"{v:0.00} m" : "no mesh";
                string info = $"{bone}: source {F(s)} · target {F(t)} → ×{scale:0.###}";
                if (p.Retarget.WeaponSize == WeaponSizeMode.MatchSource && !(s > 0 && t > 0)) info += " (can't measure, kept ×1)";
                return (info, scale);
            });
            if (version != mWeaponInfoVersion) return;
            WeaponInfo = info;
            mWeaponScaleShown = scale;
            OnPropertyChanged(nameof(WeaponScale));
        }
        catch (Exception ex) { if (version == mWeaponInfoVersion) WeaponInfo = "Weapon: " + ex.Message; }
    }

    public string SameSkeletonInfo => Project.Source == null || Project.Target == null ? "" :
        Project.SameSkeleton ? "Source and target share the same skeleton." : "Different skeletons: bones are retargeted through the bone map.";

    // ------------------------------------------------------------------ export options

    private void SetExport<T>(Func<ExportOptions, T> get, Action<ExportOptions, T> set, T value, [CallerMemberName] string name = null)
    {
        var o = Project.Export;
        if (EqualityComparer<T>.Default.Equals(get(o), value)) return;
        RecordUndo("Export: " + name, "exp:" + name);
        set(o, value);
        OnPropertyChanged(name);
        OnModelEdited();
    }

    public int? ExportStartFrame
    {
        get => Project.Export.StartFrame;
        set { SetExport(o => o.StartFrame, (o, v) => o.StartFrame = v, value is < 0 ? 0 : value); ClampToRange(); }
    }

    public int? ExportEndFrame
    {
        get => Project.Export.EndFrame;
        set { SetExport(o => o.EndFrame, (o, v) => o.EndFrame = v, value is < 0 ? null : value); ClampToRange(); }
    }

    public static FpsMode[] FpsModes { get; } = Enum.GetValues<FpsMode>();

    public FpsMode FpsMode
    {
        get => Project.Export.Fps switch
        {
            null => FpsMode.Keep,
            float f when MathF.Abs(f - 30) < 1e-3f && !mCustomFpsSelected => FpsMode.Fps30,
            float f when MathF.Abs(f - 60) < 1e-3f && !mCustomFpsSelected => FpsMode.Fps60,
            _ => FpsMode.Custom,
        };
        set
        {
            mCustomFpsSelected = value == FpsMode.Custom;
            float? fps = value switch { FpsMode.Keep => null, FpsMode.Fps30 => 30, FpsMode.Fps60 => 60, _ => CustomFps };
            SetExport(o => o.Fps, (o, v) => o.Fps = v, fps, nameof(CustomFps));
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsCustomFps));
        }
    }

    private bool mCustomFpsSelected;
    private float mCustomFps = 30;
    public bool IsCustomFps => FpsMode == FpsMode.Custom;

    public float CustomFps
    {
        get => Project.Export.Fps ?? mCustomFps;
        set
        {
            if (!(value > 0) || value > 240) return;
            mCustomFps = value;
            if (FpsMode == FpsMode.Custom) SetExport(o => o.Fps, (o, v) => o.Fps = v, (float?)value);
            OnPropertyChanged();
        }
    }

    public bool MoveToOrigin { get => Project.Export.MoveToOrigin; set => SetExport(o => o.MoveToOrigin, (o, v) => o.MoveToOrigin = v, value); }
    public string OriginBone { get => Project.Export.OriginBone; set { if (ValidBone(ref value)) SetExport(o => o.OriginBone, (o, v) => o.OriginBone = v, value); } }
    public bool OriginX { get => Project.Export.OriginX; set => SetExport(o => o.OriginX, (o, v) => o.OriginX = v, value); }
    public bool OriginY { get => Project.Export.OriginY; set => SetExport(o => o.OriginY, (o, v) => o.OriginY = v, value); }
    public bool OriginZ { get => Project.Export.OriginZ; set => SetExport(o => o.OriginZ, (o, v) => o.OriginZ = v, value); }

    public float OffsetX { get => Project.Export.Offset.X; set => SetExport(o => o.Offset, (o, v) => o.Offset = v, Project.Export.Offset with { X = value }); }
    public float OffsetY { get => Project.Export.Offset.Y; set => SetExport(o => o.Offset, (o, v) => o.Offset = v, Project.Export.Offset with { Y = value }); }
    public float OffsetZ { get => Project.Export.Offset.Z; set => SetExport(o => o.Offset, (o, v) => o.Offset = v, Project.Export.Offset with { Z = value }); }
    public float YawOffsetDegrees { get => Project.Export.YawOffsetDegrees; set => SetExport(o => o.YawOffsetDegrees, (o, v) => o.YawOffsetDegrees = v, value); }

    public static RootMotionMode[] RootMotionModes { get; } = Enum.GetValues<RootMotionMode>();

    public RootMotionMode RootMotionMode { get => Project.Export.RootMotion; set => SetExport(o => o.RootMotion, (o, v) => o.RootMotion = v, value); }
    public string RootMotionBone { get => Project.Export.RootMotionBone; set { if (ValidBone(ref value)) SetExport(o => o.RootMotionBone, (o, v) => o.RootMotionBone = v, value); } }

    /// <summary>True when <paramref name="name"/> is a target bone (normalized to its exact spelling) or no target is loaded.</summary>
    private bool ValidBone(ref string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        var skel = Project.Target?.Skeleton;
        if (skel == null) return true;
        var n = name.Trim();
        var match = skel.BoneNames.FirstOrDefault(b => b.Equals(n, StringComparison.OrdinalIgnoreCase));
        if (match == null) return false;
        name = match;
        return true;
    }
    public bool RootMotionX { get => Project.Export.RootMotionX; set => SetExport(o => o.RootMotionX, (o, v) => o.RootMotionX = v, value); }
    public bool RootMotionY { get => Project.Export.RootMotionY; set => SetExport(o => o.RootMotionY, (o, v) => o.RootMotionY = v, value); }
    public bool RootMotionZ { get => Project.Export.RootMotionZ; set => SetExport(o => o.RootMotionZ, (o, v) => o.RootMotionZ = v, value); }
    public bool RootMotionYaw { get => Project.Export.RootMotionYaw; set => SetExport(o => o.RootMotionYaw, (o, v) => o.RootMotionYaw = v, value); }
    public float RootMotionScaleX { get => Project.Export.RootMotionScale.X; set => SetExport(o => o.RootMotionScale, (o, v) => o.RootMotionScale = v, Project.Export.RootMotionScale with { X = value }); }
    public float RootMotionScaleY { get => Project.Export.RootMotionScale.Y; set => SetExport(o => o.RootMotionScale, (o, v) => o.RootMotionScale = v, Project.Export.RootMotionScale with { Y = value }); }
    public float RootMotionScaleZ { get => Project.Export.RootMotionScale.Z; set => SetExport(o => o.RootMotionScale, (o, v) => o.RootMotionScale = v, Project.Export.RootMotionScale with { Z = value }); }
    public bool RebaseRootMotion { get => Project.Export.RebaseRootMotion; set => SetExport(o => o.RebaseRootMotion, (o, v) => o.RebaseRootMotion = v, value); }
    public bool FollowRotation { get => Project.Export.FollowRotation; set => SetExport(o => o.FollowRotation, (o, v) => o.FollowRotation = v, value); }
    public string FollowRotationBone { get => Project.Export.FollowRotationBone; set { if (ValidBone(ref value)) SetExport(o => o.FollowRotationBone, (o, v) => o.FollowRotationBone = v, value); } }

    [RelayCommand]
    private void SetStartToCurrent()
    {
        int f = (int)MathF.Round(CurrentFrame);
        if (ExportEndFrame is int e && e < f) ExportEndFrame = null;
        ExportStartFrame = f;
    }

    [RelayCommand]
    private void SetEndToCurrent()
    {
        int f = (int)MathF.Round(CurrentFrame);
        if (ExportStartFrame is int s && s > f) ExportStartFrame = null;
        ExportEndFrame = f;
    }

    /// <summary>"Clear" resets the range to the whole selected animation.</summary>
    [RelayCommand]
    private void ClearRange()
    {
        if (FrameCount <= 0) { ExportStartFrame = null; ExportEndFrame = null; return; }
        ExportStartFrame = 0;
        ExportEndFrame = FrameCount - 1;
    }

    /// <summary>
    /// Default export range = first to last frame of the selected animation: set when another animation
    /// (or sequence) is selected, when the range is empty, and clamped when the clip got shorter.
    /// Not an undo step (it follows the selection).
    /// </summary>
    private void EnsureExportRange()
    {
        if (FrameCount <= 0) return;
        var o = Project.Export;
        int last = FrameCount - 1;
        string key = string.Join("|", Project.Sequence.Select(s => $"{s.Animation}:{s.StartFrame}:{s.EndFrame}:{s.BlendFrames}:{s.IsLoop}")) + "#" + FrameCount;
        bool changed = key != mRangeClipKey;
        // Opening a project keeps its saved range (first build after load).
        bool keepSaved = mRangeClipKey == null && o.StartFrame != null && o.EndFrame != null && o.EndFrame <= last;
        mRangeClipKey = key;
        int? start = o.StartFrame, end = o.EndFrame;
        if ((changed && !keepSaved) || start == null || end == null) { start = 0; end = last; }
        start = Math.Clamp(start.Value, 0, last);
        end = Math.Clamp(end.Value, start.Value, last);
        if (start == o.StartFrame && end == o.EndFrame) return;
        o.StartFrame = start;
        o.EndFrame = end;
        OnPropertyChanged(nameof(ExportStartFrame));
        OnPropertyChanged(nameof(ExportEndFrame));
        ClampToRange();
        RefreshFinalOnly();
    }

    [RelayCommand]
    private void ResetExportOptions()
    {
        Project.Export = new ExportOptions();
        mCustomFpsSelected = false;
        foreach (var n in new[] { nameof(ExportStartFrame), nameof(ExportEndFrame), nameof(FpsMode), nameof(CustomFps), nameof(IsCustomFps),
                     nameof(MoveToOrigin), nameof(OriginBone), nameof(OriginX), nameof(OriginY), nameof(OriginZ), nameof(OffsetX), nameof(OffsetY),
                     nameof(OffsetZ), nameof(YawOffsetDegrees), nameof(RootMotionMode), nameof(RootMotionBone), nameof(RootMotionX),
                     nameof(RootMotionY), nameof(RootMotionZ), nameof(RootMotionYaw), nameof(RootMotionScaleX), nameof(RootMotionScaleY),
                     nameof(RootMotionScaleZ), nameof(RebaseRootMotion), nameof(FollowRotation), nameof(FollowRotationBone) })
            OnPropertyChanged(n);
        OnModelEdited();
    }

    // ------------------------------------------------------------------ export

    [ObservableProperty] private string outputPath;
    [ObservableProperty] private bool batchIgnoreRange = true;


    public string DefaultOutputName => (Sequence.FirstOrDefault()?.Animation ?? "animation") + ".hkx";

    public bool CanExport(out string reason)
    {
        if (!CanBuild(out reason)) return false;
        if (Project.Target.Animations.Count == 0) { reason = "The target character has no animation to use as export template."; return false; }
        return true;
    }

    /// <summary>Exports the current job to <paramref name="path"/>. Returns null on failure (logged).</summary>
    public async Task<HkxExporter.Result> ExportAsync(string path)
    {
        if (!CanExport(out var reason)) { LogError("Cannot export: " + reason); return null; }
        if (string.IsNullOrWhiteSpace(path)) { LogError("Choose an output path."); return null; }
        using var busy = Busy("Exporting " + Path.GetFileName(path) + "…");
        try
        {
            var p = Project;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            HkxExporter.Result res;
            await mGate.WaitAsync();
            try
            {
                res = await Task.Run(() =>
                {
                    var dir = Path.GetDirectoryName(Path.GetFullPath(path));
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    return p.ExportTo(path);
                });
            }
            finally { mGate.Release(); }
            OutputPath = path;
            Settings.LastExportFolder = Path.GetDirectoryName(Path.GetFullPath(path));
            MarkDirty();
            LogSuccess($"Exported {Path.GetFileName(path)}: {res.Frames} frames, {res.Tracks} tracks, {res.Bytes:N0} bytes ({sw.ElapsedMilliseconds} ms) → {path}");
            foreach (var w in res.Warnings) LogWarning("  " + w);
            return res;
        }
        catch (Exception ex)
        {
            LogError($"Export failed: {ex.Message}");
            return null;
        }
    }

    /// <summary>Exports each animation as a single-item job with the current settings into <paramref name="folder"/>.</summary>
    public async Task<int> BatchExportAsync(IReadOnlyList<string> animations, string folder)
    {
        if (animations == null || animations.Count == 0) { LogWarning("Select source animations to batch export."); return 0; }
        var p = Project;
        if (p.Source == null || p.Target == null) { LogError("Load both characters before batch export."); return 0; }
        // The active source character's animations (fixed for the whole batch).
        int slot = p.ActiveSource;
        var srcChr = p.Source;
        if (string.IsNullOrWhiteSpace(folder)) { LogError("Choose an output folder."); return 0; }
        using var busy = Busy($"Batch export 0/{animations.Count}…");
        int ok = 0;
        try
        {
            var export = p.Export.Clone();
            if (BatchIgnoreRange) { export.StartFrame = null; export.EndFrame = null; }
            await mGate.WaitAsync();
            try
            {
                await Task.Run(() =>
                {
                    Directory.CreateDirectory(folder);
                    var baseClip = string.IsNullOrEmpty(p.BaseAnimation) || p.Target.FindAnimation(p.BaseAnimation) == null ? null : p.GetTargetClip(p.BaseAnimation);
                    for (int i = 0; i < animations.Count; i++)
                    {
                        var name = animations[i];
                        int n = i + 1;
                        OnUi(() => BusyText = $"Batch export {n}/{animations.Count}: {name}…");
                        try
                        {
                            var file = srcChr.FindAnimation(name) ?? throw new FileNotFoundException($"'{name}' not found in source.");
                            // Loaded without the project's clip cache so a large batch doesn't keep every clip in memory.
                            var src = srcChr.LoadAnimation(file);
                            var final = ClipProcessor.Process(RetargetSingle(p, slot, src, baseClip), export);
                            var outPath = Path.Combine(folder, name + ".hkx");
                            var res = p.ExportTo(outPath, final);
                            ok++;
                            LogSuccess($"[{n}/{animations.Count}] {name}.hkx: {res.Frames} frames, {res.Tracks} tracks, {res.Bytes:N0} bytes");
                            foreach (var w in res.Warnings) LogWarning("  " + w);
                        }
                        catch (Exception ex) { LogError($"[{n}/{animations.Count}] {name}: {ex.Message}"); }
                    }
                });
            }
            finally { mGate.Release(); }
            Settings.LastBatchFolder = folder;
            LogInfo($"Batch export finished: {ok}/{animations.Count} succeeded → {folder}");
        }
        catch (Exception ex) { LogError("Batch export failed: " + ex.Message); }
        return ok;
    }

    /// <summary>Same as <see cref="RetargetProject.BuildRetargeted"/> for one already-loaded source clip.</summary>
    private static AnimationClip RetargetSingle(RetargetProject p, int slot, AnimationClip src, AnimationClip baseClip)
    {
        var s = p.Sources[slot];
        if (p.Retarget.PassThroughSameSkeleton && p.IsSameSkeleton(slot))
            return new AnimationClip
            {
                Name = src.Name, Skeleton = p.Target.Skeleton, FrameDuration = src.FrameDuration,
                Frames = src.Frames, AnimatedBones = src.AnimatedBones, RootMotion = src.RootMotion.Clone(),
            };
        s.BoneMap ??= BoneMapper.AutoMap(s.Assets.Skeleton, p.Target.Skeleton);
        return Retargeter.Retarget(src, p.Target.Skeleton, s.BoneMap, p.OptionsFor(slot, baseClip));
    }
}
