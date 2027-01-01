using System.Diagnostics;
using System.Numerics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AutoRetargetter.App.Viewport;
using AutoRetargetter.Core;

namespace AutoRetargetter.App.ViewModels;

/// <summary>A coloured span on the timeline (sequence entry, with its blend-in window).</summary>
public sealed class TimelineSegment
{
    public float Start;
    public float End;
    public float BlendEnd;
    public string Label;
    public int Index;
    /// <summary>Target character animation (not retargeted).</summary>
    public bool FromTarget;
    /// <summary>Source character of the item (when not <see cref="FromTarget"/>).</summary>
    public int SourceIndex;
    /// <summary>Short label of the character: "T", "S" or "S2"… when there are several sources.</summary>
    public string Tag = "S";
    /// <summary>Clip frames played (ClipStart at Start, ClipEnd at End), clip length, output frames per clip frame.</summary>
    public float ClipStart, ClipEnd;
    public int ClipFrames;
    public float Scale = 1;
    /// <summary>The item loops (may play past its clip end).</summary>
    public bool IsLoop;
    /// <summary>Output frame of a clip frame (also outside the played part: the trimmed "ghost").</summary>
    public float OutputFrame(float clipFrame) => Start + (clipFrame - ClipStart) * Scale;
    public float ClipFrame(float outputFrame) => ClipStart + (outputFrame - Start) / Math.Max(1e-6f, Scale);

    /// <summary>
    /// Limits a blend window (output frames) of <paramref name="seg"/> after <paramref name="prev"/>: it starts at
    /// least one frame of the previous item after that item's start (and not past its clip end unless it loops),
    /// and lasts at most the item's played length.
    /// </summary>
    public static (float From, float To) ClampBlend(TimelineSegment prev, TimelineSegment seg, float from, float to)
    {
        float lo = prev.Start + prev.Scale;
        float hi = prev.IsLoop ? float.MaxValue : Math.Max(lo, prev.OutputFrame(Math.Max(0, prev.ClipFrames - 1)));
        from = MathF.Round(Math.Clamp(from, lo, hi));
        float played = Math.Max(0, seg.End - seg.Start);
        to = MathF.Round(Math.Clamp(to, from, from + played));
        return (from, to);
    }
}

public sealed partial class MainViewModel
{
    private sealed class PreviewResult
    {
        public Dictionary<int, AnimationClip> SourceClips = new();
        public AnimationClip RetargetedRaw, Retargeted, Final;
        public string AdjustmentsKey;
        public string Error, FinalError;
        public List<TimelineSegment> Segments = new();
        public List<SequenceItem> Items = new();
        /// <summary>Which animations were built (names + source/target), without their frame ranges.</summary>
        public string AnimKey;
        public long Ms;
    }

    private bool mRebuilding, mRebuildPending;
    /// <summary>Animation (sequence) the export range was last set for.</summary>
    private string mRangeClipKey;
    private string mLastPreviewError;
    private AnimationClip mRetargeted, mFinal;
    /// <summary>The sequence as each used source character plays it (aligned with the output timeline).</summary>
    private Dictionary<int, AnimationClip> mSourceClips = new();
    /// <summary>Source character drawn in the viewport (the one whose animation plays at the current frame).</summary>
    private int mDisplayedSource;

    /// <summary>Preview clip of the source character shown at the current frame.</summary>
    public AnimationClip SourceClip => mSourceClips.GetValueOrDefault(DisplayedSourceAt(CurrentFrame));
    public int DisplayedSource => mDisplayedSource;

    /// <summary>Source character whose animation plays at <paramref name="frame"/> (during a target item: the nearest source item's).</summary>
    public int DisplayedSourceAt(float frame)
    {
        var segs = Segments;
        if (segs == null || segs.Count == 0) return Project.ActiveSource;
        int at = segs.Count - 1;
        for (int i = 0; i < segs.Count; i++)
            if (frame < segs[i].End || i == segs.Count - 1) { at = i; break; }
        for (int d = 0; d < segs.Count; d++)
        {
            if (at - d >= 0 && !segs[at - d].FromTarget) return segs[at - d].SourceIndex;
            if (at + d < segs.Count && !segs[at + d].FromTarget) return segs[at + d].SourceIndex;
        }
        return Project.ActiveSource;
    }
    public AnimationClip RetargetedClip => mRetargeted;
    public AnimationClip FinalClip => mFinal;

    [ObservableProperty] private int frameCount;
    [ObservableProperty] private float fps = 30;
    [ObservableProperty] private float currentFrame;
    [ObservableProperty] private bool isPlaying;
    [ObservableProperty] private bool loop = true;
    [ObservableProperty] private double speed = 1;
    [ObservableProperty] private string previewInfo = "No preview";
    [ObservableProperty] private List<TimelineSegment> segments = new();
    [ObservableProperty] private bool previewExportOptions = true;
    [ObservableProperty] private bool showMesh = true;
    [ObservableProperty] private bool showSkeleton = true;
    [ObservableProperty] private bool showSource;
    [ObservableProperty] private bool applyRootMotion = true;
    [ObservableProperty] private bool mirrorX = true;
    [ObservableProperty] private bool showGrid = true;
    [ObservableProperty] private bool showTextures = true;
    [ObservableProperty] private bool followCamera = true;

    public static double[] Speeds { get; } = { 0.25, 0.5, 0.75, 1, 1.5, 2 };

    private void LoadViewSettings()
    {
        var s = Settings;
        ShowMesh = s.ShowMesh; ShowSkeleton = s.ShowSkeleton; ShowSource = s.ShowSource;
        ApplyRootMotion = s.ApplyRootMotion; MirrorX = s.MirrorX; ShowGrid = s.ShowGrid; ShowTextures = s.ShowTextures;
        PreviewExportOptions = s.PreviewExportOptions; Loop = s.Loop; FollowCamera = s.FollowCamera;
        Speed = Speeds.Contains(s.Speed) ? s.Speed : 1;
    }

    public void SaveViewSettings()
    {
        var s = Settings;
        s.ShowMesh = ShowMesh; s.ShowSkeleton = ShowSkeleton; s.ShowSource = ShowSource;
        s.ApplyRootMotion = ApplyRootMotion; s.MirrorX = MirrorX; s.ShowGrid = ShowGrid; s.ShowTextures = ShowTextures;
        s.PreviewExportOptions = PreviewExportOptions; s.Loop = Loop; s.Speed = Speed; s.FollowCamera = FollowCamera;
    }

    partial void OnCurrentFrameChanged(float value)
    {
        OnPropertyChanged(nameof(FrameLabel));
        OnPropertyChanged(nameof(TimeLabel));
        if (AdjustMode == AdjustMode.CurrentFrame) NotifyAdjust();
    }

    partial void OnFrameCountChanged(int value)
    {
        OnPropertyChanged(nameof(FrameLabel));
        OnPropertyChanged(nameof(TimeLabel));
        OnPropertyChanged(nameof(MaxFrame));
    }

    partial void OnPreviewExportOptionsChanged(bool value) => ClampToRange();
    partial void OnShowSourceChanged(bool value) => RequestFrameCamera?.Invoke();

    public int MaxFrame => Math.Max(0, FrameCount - 1);
    public string FrameLabel => FrameCount == 0 ? "frame – / –" : $"frame {MathF.Round(CurrentFrame):0} / {FrameCount - 1}";
    public string TimeLabel => FrameCount == 0 ? "" : $"{CurrentFrame / Math.Max(1, Fps):0.00} s / {(FrameCount - 1) / Math.Max(1, Fps):0.00} s @ {Fps:0.##} fps";

    // ------------------------------------------------------------------ build

    /// <summary>False disables the debounced automatic rebuild (the self-test rebuilds explicitly).</summary>
    public bool AutoRebuild { get; set; } = true;

    public void RequestRebuild()
    {
        if (AutoRebuild) mRebuildDebounce.Trigger();
    }

    private bool CanBuild(out string reason)
    {
        var p = Project;
        reason = p.Sequence.Count == 0 ? "Pick a source animation." :
                 p.Source == null && p.HasSourceItems ? "Load a source character." :
                 p.Target == null ? "Load a target character." : null;
        return reason == null;
    }

    /// <summary>Rebuilds the preview now (single-flight: requests during a build trigger one more build).</summary>
    public async Task RebuildPreviewAsync()
    {
        mRebuildPending = true;
        if (mRebuilding) return;
        mRebuilding = true;
        try
        {
            while (mRebuildPending)
            {
                mRebuildPending = false;
                if (!CanBuild(out var reason)) { ClearPreview(reason); continue; }
                using var busy = Busy("Building preview…");
                PreviewResult r;
                var p = Project;
                var adjustments = p.Adjustments.Select(a => a.Clone()).ToList();
                await mGate.WaitAsync();
                try { r = await Task.Run(() => BuildPreviewCore(p, adjustments)); }
                finally { mGate.Release(); }
                if (p != Project) continue;
                ApplyPreview(r);
            }
        }
        catch (Exception ex)
        {
            LogError("Preview failed: " + ex.Message);
        }
        finally { mRebuilding = false; }
    }

    private static string AnimationsKey(IEnumerable<SequenceItem> seq) => string.Join("|", seq.Select(s => (s.FromTarget ? "t:" : $"s{s.SourceIndex}:") + s.Animation));

    /// <summary>Animations shown by the last applied build (null = none yet).</summary>
    private string mShownAnimKey;

    private static string AdjustmentsKey(IEnumerable<PoseAdjustment> list) => string.Join("|", list.Select(a => a.ToString()));

    private static PreviewResult BuildPreviewCore(RetargetProject p, List<PoseAdjustment> adjustments)
    {
        var r = new PreviewResult();
        var sw = Stopwatch.StartNew();
        try
        {
            var seq = p.Sequence;
            r.Items = seq.ToList();
            r.AnimKey = AnimationsKey(seq);
            // Each source character used by the sequence plays it on its own skeleton (target-only: none).
            foreach (int i in p.UsedSources)
                if (p.GetSource(i) != null) r.SourceClips[i] = p.BuildSourceClip(i);
            bool severalSources = p.Sources.Count > 1;
            r.RetargetedRaw = p.BuildRetargetedRaw();
            r.Retargeted = PoseAdjuster.Apply(r.RetargetedRaw, adjustments);
            r.AdjustmentsKey = AdjustmentsKey(adjustments);
            foreach (var s in p.SequenceLayout())
                r.Segments.Add(new TimelineSegment
                {
                    Index = s.Index, Label = seq[s.Index].Animation, FromTarget = seq[s.Index].FromTarget,
                    SourceIndex = seq[s.Index].SourceIndex,
                    Tag = seq[s.Index].FromTarget ? "T" : severalSources ? $"S{seq[s.Index].SourceIndex + 1}" : "S",
                    Start = s.Start, End = s.End, BlendEnd = s.BlendEnd,
                    ClipStart = s.ClipStart, ClipEnd = s.ClipEnd, ClipFrames = s.ClipFrames, Scale = s.Scale, IsLoop = seq[s.Index].IsLoop,
                });
        }
        catch (Exception ex)
        {
            r.Error = ex.Message;
            return r;
        }
        try { r.Final = ClipProcessor.Process(r.Retargeted, p.Export.Clone()); }
        catch (Exception ex) { r.FinalError = ex.Message; }
        r.Ms = sw.ElapsedMilliseconds;
        return r;
    }

    private void ApplyPreview(PreviewResult r)
    {
        if (r.Error != null)
        {
            if (r.Error != mLastPreviewError) LogError("Preview: " + r.Error);
            mLastPreviewError = r.Error;
            ClearPreview("Preview error: " + r.Error);
            return;
        }
        var err = r.FinalError;
        if (err != null && err != mLastPreviewError) LogWarning("Export options: " + err);
        mLastPreviewError = err;

        mSourceClips = r.SourceClips;
        mRetargetedRaw = r.RetargetedRaw;
        mRetargeted = r.Retargeted;
        mFinal = r.Final;
        Fps = r.Retargeted.FramesPerSecond;
        FrameCount = r.Retargeted.FrameCount;
        EnsureExportRange();
        Segments = r.Segments;
        for (int i = 0; i < Sequence.Count && i < r.Items.Count; i++)
            if (Sequence[i].Model == r.Items[i])
            {
                Sequence[i].ClipLast = Math.Max(0, r.Segments[i].ClipFrames - 1);
                Sequence[i].Segment = r.Segments[i];
            }
        ClampToRange();
        // Another animation picked (or the combo's animations changed): start from its first frame, also
        // while playing. Trims and other edits of the same animations keep the current frame.
        if (mShownAnimKey != null && r.AnimKey != mShownAnimKey && mTrim == null) CurrentFrame = PlayRange().Lo;
        mShownAnimKey = r.AnimKey;
        FollowTrim();
        InvalidatePose();
        PreviewInfo = $"{r.Retargeted.Name} · {FrameCount} frames @ {Fps:0.##} fps" +
                      (mFinal != null ? $" · export {mFinal.FrameCount} frames @ {mFinal.FramesPerSecond:0.##} fps" : " · export options invalid") +
                      $" · built in {r.Ms} ms";
        OnPropertyChanged(nameof(FrameLabel));
        OnPropertyChanged(nameof(TimeLabel));
        // Adjustments edited while this build ran: re-apply them on the new clip.
        if (r.AdjustmentsKey != AdjustmentsKey(Project.Adjustments)) RefreshAdjustments();
        NotifyAdjust();
    }

    private void ClearPreview(string reason)
    {
        mRetargeted = mFinal = mRetargetedRaw = null;
        mSourceClips = new();
        mShownAnimKey = null;
        FrameCount = 0;
        CurrentFrame = 0;
        Segments = new List<TimelineSegment>();
        PreviewInfo = string.IsNullOrEmpty(reason) ? "No preview" : reason;
        InvalidatePose();
    }

    // ------------------------------------------------------------------ playback

    private (float Lo, float Hi) PlayRange()
    {
        float hi = Math.Max(0, FrameCount - 1);
        if (!PreviewExportOptions) return (0, hi);
        float lo = Math.Clamp(Project.Export.StartFrame ?? 0, 0, hi);
        float h = Math.Clamp(Project.Export.EndFrame ?? hi, lo, hi);
        return (lo, h);
    }

    private void ClampToRange()
    {
        var (lo, hi) = PlayRange();
        if (CurrentFrame < lo || CurrentFrame > hi) CurrentFrame = Math.Clamp(CurrentFrame, lo, hi);
    }

    /// <summary>Advances playback (called once per rendered frame).</summary>
    public void Tick(double seconds)
    {
        if (!IsPlaying || FrameCount < 2) return;
        seconds = Math.Min(seconds, 0.25);
        var (lo, hi) = PlayRange();
        float f = CurrentFrame + (float)(seconds * Fps * Speed);
        if (f > hi)
        {
            if (Loop && hi > lo) f = lo + (f - hi) % (hi - lo);
            else { f = hi; IsPlaying = false; }
        }
        if (f < lo) f = lo;
        CurrentFrame = f;
    }

    [RelayCommand]
    private void TogglePlay()
    {
        if (FrameCount < 2) return;
        var (lo, hi) = PlayRange();
        if (!IsPlaying && CurrentFrame >= hi - 1e-3f) CurrentFrame = lo;
        IsPlaying = !IsPlaying;
    }

    [RelayCommand] private void StepForward() => Step(1);
    [RelayCommand] private void StepBack() => Step(-1);

    private void Step(int d)
    {
        IsPlaying = false;
        if (FrameCount == 0) return;
        CurrentFrame = Math.Clamp(MathF.Round(CurrentFrame) + d, 0, FrameCount - 1);
    }

    [RelayCommand] private void GoToStart() { IsPlaying = false; CurrentFrame = PlayRange().Lo; }
    [RelayCommand] private void GoToEnd() { IsPlaying = false; CurrentFrame = PlayRange().Hi; }

    // ------------------------------------------------------------------ scene

    private readonly PoseCache mTargetPose = new(), mSourcePose = new();
    public void InvalidatePose() { mTargetPose.Clear(); mSourcePose.Clear(); }

    private sealed class PoseCache
    {
        private AnimationClip mClip;
        private float mFrame = float.NaN;
        private Skeleton mSkel;
        private Matrix4x4[] mResult;

        public void Clear() { mClip = null; mSkel = null; mResult = null; mFrame = float.NaN; }

        public Matrix4x4[] Get(Skeleton skel, AnimationClip clip, float frame)
        {
            if (mResult != null && mClip == clip && mSkel == skel && mFrame == frame) return mResult;
            mClip = clip; mSkel = skel; mFrame = frame;
            var local = clip != null ? clip.SamplePose(frame) : skel.ReferencePose;
            mResult = skel.ToModelSpace(local);
            return mResult;
        }
    }

    /// <summary>Index of the target bone highlighted by the mapping grid selection.</summary>
    public int HighlightTargetBone => Mapping.SelectedRow?.Index ?? -1;
    /// <summary>Source bone of the selected mapping row (only when the drawn source is the one being edited).</summary>
    public int HighlightSourceBone =>
        mDisplayedSource == Project.ActiveSource && Mapping.SelectedRow?.Entry.SourceBone is string s && Project.Source != null ? Project.Source.Skeleton.IndexOf(s) : -1;

    internal void OnHighlightChanged()
    {
        OnPropertyChanged(nameof(HighlightTargetBone));
        NotifyAdjust();
    }

    private static Matrix4x4 RootMotionMatrix(Vector4 rm) =>
        Matrix4x4.CreateRotationY(rm.W) * Matrix4x4.CreateTranslation(rm.X, rm.Y, rm.Z);

    /// <summary>Fills the viewport scene for the current frame (UI thread).</summary>
    public void FillScene(ViewportScene scene)
    {
        scene.ShowMesh = ShowMesh;
        scene.ShowSkeleton = ShowSkeleton;
        scene.ShowGrid = ShowGrid;
        scene.ShowTextures = ShowTextures;
        scene.Characters.Clear();
        var mirror = MirrorX ? Matrix4x4.CreateScale(-1, 1, 1) : Matrix4x4.Identity;
        var p = Project;
        float f = CurrentFrame;

        if (p.Target != null)
        {
            var skel = p.Target.Skeleton;
            AnimationClip clip = mRetargeted;
            float frame = f;
            Vector4 rm = Vector4.Zero;
            if (clip != null && clip.Skeleton != skel) clip = null;
            if (clip != null && PreviewExportOptions && mFinal != null)
            {
                float start = p.Export.StartFrame ?? 0;
                float time = (f - start) * mRetargeted.FrameDuration;
                clip = mFinal;
                frame = Math.Clamp(time / mFinal.FrameDuration, 0, Math.Max(0, mFinal.FrameCount - 1));
            }
            if (clip != null) rm = clip.SampleRootMotion(frame);
            var targetDraw = new CharacterDraw
            {
                Skeleton = skel,
                Model = Target.Model,
                ModelSpace = mTargetPose.Get(skel, clip, frame),
                World = (ApplyRootMotion ? RootMotionMatrix(rm) : Matrix4x4.Identity) * mirror,
                HighlightBone = HighlightTargetBone,
            };
            scene.Characters.Add(targetDraw);
            UpdateGizmo(targetDraw, f);
        }
        else Gizmo.Visible = false;
        scene.Gizmo = Gizmo;

        mDisplayedSource = Math.Clamp(DisplayedSourceAt(f), 0, Math.Max(0, Sources.Count - 1));
        var shownChr = p.GetSource(mDisplayedSource);
        if (ShowSource && shownChr != null)
        {
            var skel = shownChr.Skeleton;
            var clip = mSourceClips.GetValueOrDefault(mDisplayedSource) is { } sc && sc.Skeleton == skel ? sc : null;
            Vector4 rm = Vector4.Zero;
            if (clip != null)
            {
                rm = clip.SampleRootMotion(f);
                if (PreviewExportOptions && p.Export.StartFrame is int s0 && s0 > 0)
                {
                    // Match the target's rebased root motion (starts at the export start frame).
                    var a = clip.SampleRootMotion(s0);
                    var d = Vector3.Transform(new Vector3(rm.X - a.X, rm.Y - a.Y, rm.Z - a.Z), Quaternion.CreateFromAxisAngle(Vector3.UnitY, -a.W));
                    rm = new Vector4(d, rm.W - a.W);
                }
            }
            scene.Characters.Add(new CharacterDraw
            {
                Skeleton = skel,
                Model = mDisplayedSource < Sources.Count ? Sources[mDisplayedSource].Model : null,
                ModelSpace = mSourcePose.Get(skel, clip, f),
                World = (ApplyRootMotion ? RootMotionMatrix(rm) : Matrix4x4.Identity) * mirror * Matrix4x4.CreateTranslation(SideBySideOffset(), 0, 0),
                HighlightBone = HighlightSourceBone,
                IsSource = true,
                Tint = new Vector3(0.55f, 0.62f, 0.78f),
                BoneColor = new Vector3(0.6f, 0.9f, 0.5f),
            });
        }
    }

    /// <summary>X offset of the source character when shown side by side (≈ 0.8 × the taller character).</summary>
    public float SideBySideOffset()
    {
        float h = 0;
        if (Project.Target != null) h = Math.Max(h, CharacterHeight(Project.Target.Skeleton));
        if (Project.GetSource(mDisplayedSource) is { } shown) h = Math.Max(h, CharacterHeight(shown.Skeleton));
        if (!(h > 0.3f)) h = 1.8f;
        return -(h * 0.8f + 0.3f);
    }

    /// <summary>Approximate standing height from the hip bone (robust against stray helper bones).</summary>
    private static float CharacterHeight(Skeleton s)
    {
        try
        {
            var (_, pos) = s.ToModelSpaceRT(s.ReferencePose);
            int hip = Array.FindIndex(s.BoneNames, n => n.Equals("Pelvis", StringComparison.OrdinalIgnoreCase) || n.Equals("Hips", StringComparison.OrdinalIgnoreCase));
            if (hip >= 0 && pos[hip].Y > 0.1f) return pos[hip].Y * 1.9f;
            var ys = pos.Select(p => p.Y).OrderBy(y => y).ToArray();
            return ys.Length == 0 ? 1.8f : ys[(int)(ys.Length * 0.95f)] - ys[(int)(ys.Length * 0.05f)];
        }
        catch { return 1.8f; }
    }

    /// <summary>
    /// World-space bounds of the drawn characters for "frame character": a box around the hip bone
    /// sized from the character's height (FromSoftware skeletons have helper/storage bones far away
    /// from the body, so raw bone bounds are useless). Falls back to bone quantiles without a hip.
    /// </summary>
    public (Vector3 Min, Vector3 Max) SceneBounds(ViewportScene scene)
    {
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        foreach (var c in scene.Characters)
        {
            if (c.ModelSpace == null || c.Skeleton == null) continue;
            var s = c.Skeleton;
            int hip = Array.FindIndex(s.BoneNames, n => n.Equals("Pelvis", StringComparison.OrdinalIgnoreCase) || n.Equals("Hips", StringComparison.OrdinalIgnoreCase));
            if (hip >= 0 && hip < c.ModelSpace.Length)
            {
                float h = CharacterHeight(s);
                var (_, refPos) = s.ToModelSpaceRT(s.ReferencePose);
                float hipH = Math.Clamp(refPos[hip].Y, 0.2f * h, 0.8f * h);
                var local = c.ModelSpace[hip].Translation;
                foreach (var corner in new[]
                         {
                             local + new Vector3(-0.35f * h, -hipH, -0.35f * h),
                             local + new Vector3(0.35f * h, h - hipH, 0.35f * h),
                         })
                {
                    var w = Vector3.Transform(corner, c.World);
                    min = Vector3.Min(min, w);
                    max = Vector3.Max(max, w);
                }
            }
            else
            {
                var pts = c.ModelSpace.Select(m => Vector3.Transform(m.Translation, c.World)).ToList();
                if (pts.Count == 0) continue;
                float Q(Func<Vector3, float> axis, float q)
                {
                    var v = pts.Select(axis).OrderBy(x => x).ToArray();
                    return v[Math.Clamp((int)(q * (v.Length - 1)), 0, v.Length - 1)];
                }
                min = Vector3.Min(min, new Vector3(Q(p => p.X, 0.1f), Q(p => p.Y, 0.1f), Q(p => p.Z, 0.1f)));
                max = Vector3.Max(max, new Vector3(Q(p => p.X, 0.9f), Q(p => p.Y, 0.9f), Q(p => p.Z, 0.9f)));
            }
        }
        if (min.X > max.X) return (new Vector3(-1, 0, -1), new Vector3(1, 2, 1));
        return (min, max);
    }
}
