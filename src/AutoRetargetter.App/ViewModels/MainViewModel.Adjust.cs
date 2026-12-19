using System.Numerics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AutoRetargetter.App.Viewport;
using AutoRetargetter.Core;

namespace AutoRetargetter.App.ViewModels;

public enum AdjustMode
{
    /// <summary>The tweak applies to every frame.</summary>
    Absolute,
    /// <summary>The tweak applies to the current frame only.</summary>
    CurrentFrame,
}

/// <summary>Bone picking from the viewport + manual rotation tweaks (pose adjustments).</summary>
public sealed partial class MainViewModel
{
    public static AdjustMode[] AdjustModes { get; } = Enum.GetValues<AdjustMode>();
    public static AdjustSpace[] AdjustSpaces { get; } = Enum.GetValues<AdjustSpace>();

    [ObservableProperty] private AdjustMode adjustMode = AdjustMode.Absolute;
    [ObservableProperty] private bool showAdjustPanel = true;
    /// <summary>Last viewport pick (bone name, overlapping count) shown in the viewport.</summary>
    [ObservableProperty] private string pickInfo = "";
    private AdjustSpace mNewSpace = AdjustSpace.Local;

    /// <summary>Retargeted clip before pose adjustments (adjustments are re-applied on top without re-retargeting).</summary>
    private AnimationClip mRetargetedRaw;

    /// <summary>Target bone being adjusted (the bone selected in the mapping grid).</summary>
    public string AdjustBone => Mapping.SelectedRow?.TargetBone;
    public bool CanAdjust => AdjustBone != null;
    private int? AdjustFrame => AdjustMode == AdjustMode.Absolute ? null : (int)MathF.Round(CurrentFrame);

    private PoseAdjustment FindAdjustment() => FindAdjustment(AdjustBone, AdjustFrame);
    private PoseAdjustment FindAdjustment(string bone, int? frame) =>
        bone == null ? null : Project.Adjustments.FirstOrDefault(a => a.Bone == bone && a.Frame == frame);

    public float AdjustX { get => FindAdjustment()?.EulerDegrees.X ?? 0; set => ChangeAdjustment(e => e with { X = value }); }
    public float AdjustY { get => FindAdjustment()?.EulerDegrees.Y ?? 0; set => ChangeAdjustment(e => e with { Y = value }); }
    public float AdjustZ { get => FindAdjustment()?.EulerDegrees.Z ?? 0; set => ChangeAdjustment(e => e with { Z = value }); }

    public AdjustSpace AdjustSpace
    {
        get => FindAdjustment()?.Space ?? mNewSpace;
        set
        {
            mNewSpace = value;
            var a = FindAdjustment();
            if (a != null && a.Space != value) { RecordUndo($"Space {a.Bone}"); a.Space = value; AdjustmentsEdited(); }
            OnPropertyChanged();
        }
    }

    /// <summary>One-line summary under the sliders.</summary>
    public string AdjustInfo
    {
        get
        {
            if (AdjustBone == null) return "Click a bone in the viewport or pick a row in Bone Mapping.";
            var mine = Project.Adjustments.Where(a => a.Bone == AdjustBone).ToList();
            int keys = mine.Count(a => a.Frame != null);
            bool abs = mine.Any(a => a.Frame == null);
            string where = AdjustMode == AdjustMode.Absolute ? "all frames" : $"frame {AdjustFrame}";
            return $"Editing {where} · this bone: {(abs ? "absolute + " : "")}{keys} frame key(s) · project: {Project.Adjustments.Count} adjustment(s)";
        }
    }

    /// <summary>Frames that have a per-frame tweak for the selected bone (timeline markers).</summary>
    public List<int> AdjustKeyFrames =>
        AdjustBone == null ? new List<int>() :
        Project.Adjustments.Where(a => a.Bone == AdjustBone && a.Frame != null).Select(a => a.Frame.Value).OrderBy(f => f).ToList();

    private void ChangeAdjustment(Func<Vector3, Vector3> change)
    {
        var bone = AdjustBone;
        if (bone == null) return;
        var frame = AdjustFrame;
        var a = FindAdjustment(bone, frame);
        var value = change(a?.EulerDegrees ?? Vector3.Zero);
        if (a != null && a.EulerDegrees == value) return;
        if (a == null && value.LengthSquared() < 1e-10f) return;
        RecordUndo($"Rotate {bone}" + (frame is int fr ? $" @{fr}" : ""), $"adj:{bone}:{frame}");
        if (a == null)
        {
            a = new PoseAdjustment { Bone = bone, Frame = frame, Space = mNewSpace };
            Project.Adjustments.Add(a);
        }
        a.EulerDegrees = value;
        if (a.IsZero) Project.Adjustments.Remove(a);
        AdjustmentsEdited();
    }

    private void AdjustmentsEdited()
    {
        MarkDirty();
        NotifyAdjust();
        RefreshAdjustments();
    }

    internal void NotifyAdjust()
    {
        OnPropertyChanged(nameof(AdjustBone));
        OnPropertyChanged(nameof(CanAdjust));
        OnPropertyChanged(nameof(AdjustX));
        OnPropertyChanged(nameof(AdjustY));
        OnPropertyChanged(nameof(AdjustZ));
        OnPropertyChanged(nameof(AdjustSpace));
        OnPropertyChanged(nameof(AdjustInfo));
        OnPropertyChanged(nameof(AdjustKeyFrames));
    }

    partial void OnAdjustModeChanged(AdjustMode value) => NotifyAdjust();

    /// <summary>Resets the selected bone's tweak for the current mode (all frames, or this frame).</summary>
    [RelayCommand]
    private void ResetAdjustment()
    {
        var a = FindAdjustment();
        if (a == null) return;
        RecordUndo($"Reset {a.Bone}");
        Project.Adjustments.Remove(a);
        AdjustmentsEdited();
    }

    [RelayCommand]
    private void ClearBoneAdjustments()
    {
        if (AdjustBone == null || !Project.Adjustments.Any(a => a.Bone == AdjustBone)) return;
        RecordUndo($"Clear {AdjustBone}");
        Project.Adjustments.RemoveAll(a => a.Bone == AdjustBone);
        AdjustmentsEdited();
    }

    [RelayCommand]
    private void ClearAllAdjustments()
    {
        if (Project.Adjustments.Count == 0) return;
        RecordUndo("Clear all adjustments");
        Project.Adjustments.Clear();
        AdjustmentsEdited();
        LogInfo("All pose adjustments cleared.");
    }

    /// <summary>Merges the selected bone's tweak on the current frame into its absolute (all frames) tweak.</summary>
    [RelayCommand]
    private void BakeFrameToAbsolute()
    {
        var bone = AdjustBone;
        var key = FindAdjustment(bone, (int)MathF.Round(CurrentFrame));
        if (key == null) return;
        RecordUndo($"Frame → absolute {bone}");
        var abs = FindAdjustment(bone, null);
        if (abs == null) { abs = new PoseAdjustment { Bone = bone, Space = key.Space }; Project.Adjustments.Add(abs); }
        abs.EulerDegrees += key.EulerDegrees;
        Project.Adjustments.Remove(key);
        if (abs.IsZero) Project.Adjustments.Remove(abs);
        AdjustmentsEdited();
    }

    // ------------------------------------------------------------------ rotation gizmo

    [ObservableProperty] private bool showGizmo = true;

    /// <summary>The gizmo drawn around the selected target bone (updated by <see cref="FillScene"/>).</summary>
    public RotateGizmo Gizmo { get; } = new();

    private sealed class GizmoOp
    {
        public string Bone;
        public int? Frame;
        public AdjustSpace Space;
        public Quaternion Start;
        public Quaternion? Key;
        public Vector3 Axis;
        public int AxisIndex;
        public bool Existed;
        public Vector3 StartEuler;
    }
    private GizmoOp mGizmoOp;
    public bool GizmoDragging => mGizmoOp != null;

    /// <summary>Starts a gizmo drag around axis 0/1/2 (X/Y/Z of the adjust space). One undo step per drag.</summary>
    public void BeginGizmo(int axis)
    {
        var bone = AdjustBone;
        if (bone == null || mGizmoOp != null) return;
        var frame = AdjustFrame;
        var a = FindAdjustment(bone, frame);
        var space = a?.Space ?? mNewSpace;
        Quaternion? key = null;
        if (frame == null)
        {
            // Absolute edit on a frame that also has a frame key: rotate around the axes as displayed (after the key).
            var k = FindAdjustment(bone, (int)MathF.Round(CurrentFrame));
            if (k != null && k.Space == space) key = k.Rotation;
        }
        BeginUndoGesture($"Rotate {bone}" + (frame is int fr ? $" @{fr}" : ""));
        mGizmoOp = new GizmoOp
        {
            Bone = bone, Frame = frame, Space = space, Key = key,
            Start = a?.Rotation ?? Quaternion.Identity,
            Axis = axis switch { 0 => Vector3.UnitX, 1 => Vector3.UnitY, _ => Vector3.UnitZ },
            AxisIndex = axis, Existed = a != null, StartEuler = a?.EulerDegrees ?? Vector3.Zero,
        };
        Gizmo.Active = axis;
    }

    /// <summary>Sets the drag's total rotation (radians, from the start of the drag).</summary>
    public void UpdateGizmo(float angle)
    {
        var op = mGizmoOp;
        if (op == null) return;
        var r = Quaternion.CreateFromAxisAngle(op.Axis, angle);
        Quaternion q;
        if (op.Space == AdjustSpace.Local)
            q = op.Key is Quaternion k ? op.Start * (k * r * Quaternion.Inverse(k)) : op.Start * r;
        else
            q = op.Key is Quaternion k ? Quaternion.Inverse(k) * r * k * op.Start : r * op.Start;
        var a = FindAdjustment(op.Bone, op.Frame);
        if (a == null)
        {
            a = new PoseAdjustment { Bone = op.Bone, Frame = op.Frame, Space = op.Space };
            Project.Adjustments.Add(a);
        }
        a.EulerDegrees = PoseAdjustment.ToEulerDegrees(Quaternion.Normalize(q));
        AdjustmentsEdited();
        PickInfo = $"Rotate {op.Bone} around {"XYZ"[op.AxisIndex]} ({op.Space}): {angle * 180 / MathF.PI:+0.0;-0.0}°";
    }

    public void EndGizmo()
    {
        var op = mGizmoOp;
        if (op == null) return;
        var a = FindAdjustment(op.Bone, op.Frame);
        if (a != null && a.IsZero) Project.Adjustments.Remove(a);
        mGizmoOp = null;
        Gizmo.Active = -1;
        EndUndoGesture();
        NotifyAdjust();
    }

    /// <summary>Esc during a drag: back to the state before it.</summary>
    public void CancelGizmo()
    {
        var op = mGizmoOp;
        if (op == null) return;
        var a = FindAdjustment(op.Bone, op.Frame);
        if (!op.Existed) { if (a != null) Project.Adjustments.Remove(a); }
        else if (a != null) a.EulerDegrees = op.StartEuler;
        AdjustmentsEdited();
        mGizmoOp = null;
        Gizmo.Active = -1;
        EndUndoGesture();
        // The step recorded at the start is a no-op now: drop it.
        if (mUndo.Count > 0) { mUndo.RemoveAt(mUndo.Count - 1); NotifyUndo(); }
        PickInfo = "Rotation cancelled";
    }

    /// <summary>Places the gizmo on the selected target bone of the drawn target character.</summary>
    private void UpdateGizmo(CharacterDraw target, float retargetedFrame)
    {
        Gizmo.Visible = false;
        if (!ShowGizmo || target?.ModelSpace == null || mRetargeted == null) return;
        int b = HighlightTargetBone;
        if (b < 0 || b >= target.ModelSpace.Length) return;
        var m = target.ModelSpace[b];
        var x = new Vector3(m.M11, m.M12, m.M13);
        var y = new Vector3(m.M21, m.M22, m.M23);
        var z = new Vector3(m.M31, m.M32, m.M33);
        if (x.LengthSquared() < 1e-10f || y.LengthSquared() < 1e-10f || z.LengthSquared() < 1e-10f) return;
        x = Vector3.Normalize(x); y = Vector3.Normalize(y); z = Vector3.Normalize(z);
        if (AdjustSpace == AdjustSpace.Local)
        {
            Gizmo.Axes[0] = x; Gizmo.Axes[1] = y; Gizmo.Axes[2] = z;
        }
        else
        {
            // Model axes of the retargeted clip, carried into the displayed clip (export options may yaw the root).
            var disp = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(new Matrix4x4(
                x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1)));
            var (ret, _) = mRetargeted.Skeleton.ToModelSpaceRT(mRetargeted.SamplePose(Math.Clamp(retargetedFrame, 0, Math.Max(0, mRetargeted.FrameCount - 1))));
            var delta = disp * Quaternion.Inverse(ret[b]);
            Gizmo.Axes[0] = Vector3.Transform(Vector3.UnitX, delta);
            Gizmo.Axes[1] = Vector3.Transform(Vector3.UnitY, delta);
            Gizmo.Axes[2] = Vector3.Transform(Vector3.UnitZ, delta);
        }
        Gizmo.Center = m.Translation;
        Gizmo.World = target.World;
        Gizmo.Visible = true;
    }

    // ------------------------------------------------------------------ fast refresh

    private bool mAdjustBusy, mAdjustPending;

    /// <summary>Recomputes the export-processed clip after an automatic export range change.</summary>
    private void RefreshFinalOnly() => RefreshAdjustments();

    /// <summary>Re-applies the pose adjustments and export processing on the cached retargeted clip (no re-retarget).</summary>
    /// <summary>True while pose adjustments are being re-applied in the background (self-test waits on it).</summary>
    internal bool IsRefreshingAdjustments => mAdjustBusy || mAdjustPending;

    private async void RefreshAdjustments()
    {
        mAdjustPending = true;
        if (mAdjustBusy) return;
        mAdjustBusy = true;
        try
        {
            while (mAdjustPending)
            {
                mAdjustPending = false;
                var raw = mRetargetedRaw;
                if (raw == null) break;
                var list = Project.Adjustments.Select(a => a.Clone()).ToList();
                var export = Project.Export.Clone();
                var (adjusted, final, err) = await Task.Run(() =>
                {
                    var a = PoseAdjuster.Apply(raw, list);
                    try { return (a, ClipProcessor.Process(a, export), (string)null); }
                    catch (Exception ex) { return (a, (AnimationClip)null, ex.Message); }
                });
                if (raw != mRetargetedRaw) continue;   // a full rebuild replaced it meanwhile
                mRetargeted = adjusted;
                mFinal = final;
                InvalidatePose();
            }
        }
        catch (Exception ex) { LogError("Pose adjustment failed: " + ex.Message); }
        finally { mAdjustBusy = false; }
    }

    // ------------------------------------------------------------------ picking

    /// <summary>Raised when a bone is picked in the viewport (the view scrolls the grid to the row).</summary>
    public event Action<BoneRowViewModel> BonePicked;

    /// <summary>Is the bone part of the retarget (target: has a source bone; source: some target bone maps to it)?</summary>
    public bool IsMappedBone(bool isSource, int bone)
    {
        // Source side: the character drawn in the viewport, with its own bone map.
        var map = isSource && mDisplayedSource < Project.Sources.Count ? Project.Sources[mDisplayedSource].BoneMap : Project.BoneMap;
        if (map == null) return true;
        if (!isSource)
        {
            var skel = Project.Target?.Skeleton;
            return skel == null || bone < 0 || bone >= skel.BoneCount || map[skel.BoneNames[bone]]?.IsMapped == true;
        }
        var src = Project.GetSource(mDisplayedSource)?.Skeleton;
        if (src == null || bone < 0 || bone >= src.BoneCount) return false;
        var name = src.BoneNames[bone];
        return map.Entries.Any(e => e.SourceBone == name);
    }

    /// <summary>Selects the parent (or first child) of the selected target bone.</summary>
    public void SelectRelativeBone(bool parent)
    {
        var skel = Project.Target?.Skeleton;
        var row = Mapping.SelectedRow;
        if (skel == null || row == null) return;
        int b = row.Index;
        int next = parent ? skel.ParentIndices[b] : Array.IndexOf(skel.ParentIndices, b);
        if (next < 0) return;
        PickBone(false, next);
        PickInfo = $"{skel.BoneNames[next]} (target) · [ parent  ] child";
    }

    /// <summary>Selects the mapping row of a bone clicked in the viewport.</summary>
    public void PickBone(bool isSource, int bone)
    {
        BoneRowViewModel row;
        if (isSource)
        {
            // A bone of another source character than the one being edited: switch the mapping tab to it.
            if (mDisplayedSource != Project.ActiveSource && mDisplayedSource < Sources.Count) ActiveSourceIndex = mDisplayedSource;
            var skel = Project.Source?.Skeleton;
            if (skel == null || bone < 0 || bone >= skel.BoneCount) return;
            var name = skel.BoneNames[bone];
            row = Mapping.Rows.FirstOrDefault(r => r.Entry.SourceBone == name);
            if (row == null) { LogInfo($"Source bone {name} is not mapped to any target bone."); return; }
        }
        else
        {
            row = Mapping.Rows.FirstOrDefault(r => r.Index == bone);
            if (row == null) return;
        }
        Mapping.Reveal(row);
        Mapping.SelectedRow = row;
        BonePicked?.Invoke(row);
    }
}
