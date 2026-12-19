using System.Text.Json;
using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.Input;
using AutoRetargetter.Core;

namespace AutoRetargetter.App.ViewModels;

/// <summary>
/// Undo / redo of edits: pose adjustments, bone map, export and retarget options. Each step stores a JSON
/// snapshot of that state taken before the edit. Repeated edits of the same thing in quick succession
/// (slider drags, typing) and gestures (a gizmo drag, a bulk mapping change) become one step.
/// </summary>
public sealed partial class MainViewModel
{
    private sealed record EditState(string Adjustments, string BoneMap, string Export, string Retarget, string Sequence);
    private sealed record UndoStep(EditState State, string Label);
    /// <summary>Per source character: bone map and height scale (the first one's height scale is in Retarget).</summary>
    private sealed record SlotState(BoneMap BoneMap, float? HeightScale);

    private const int MaxUndo = 200;
    private static readonly TimeSpan CoalesceWindow = TimeSpan.FromSeconds(1.2);
    private readonly List<UndoStep> mUndo = new();
    private readonly List<UndoStep> mRedo = new();
    private string mLastUndoKey;
    private DateTime mLastUndoTime;
    private int mGestureDepth;
    private bool mRestoring;

    private static readonly JsonSerializerOptions UndoJson = new()
    {
        IncludeFields = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public bool CanUndo => mUndo.Count > 0;
    public bool CanRedo => mRedo.Count > 0;
    public string UndoLabel => mUndo.Count > 0 ? "Undo " + mUndo[^1].Label : "Undo";
    public string RedoLabel => mRedo.Count > 0 ? "Redo " + mRedo[^1].Label : "Redo";

    private EditState Snapshot()
    {
        var p = Project;
        return new EditState(
            JsonSerializer.Serialize(p.Adjustments, UndoJson),
            JsonSerializer.Serialize(p.Sources.Select(s => new SlotState(s.BoneMap, s.HeightScale)).ToList(), UndoJson),
            JsonSerializer.Serialize(p.Export, UndoJson),
            JsonSerializer.Serialize(p.Retarget, UndoJson),
            JsonSerializer.Serialize(p.Sequence, UndoJson));
    }

    /// <summary>
    /// Call before changing undoable state. Edits with the same non-null <paramref name="coalesceKey"/> within
    /// ~1 s merge into the step recorded by the first one. Ignored inside a gesture (already recorded).
    /// </summary>
    internal void RecordUndo(string label, string coalesceKey = null)
    {
        if (mRestoring) return;
        if (mGestureDepth > 0) return;
        var now = DateTime.UtcNow;
        if (coalesceKey != null && coalesceKey == mLastUndoKey && now - mLastUndoTime < CoalesceWindow && mUndo.Count > 0)
        {
            mLastUndoTime = now;
            return;
        }
        mUndo.Add(new UndoStep(Snapshot(), label));
        if (mUndo.Count > MaxUndo) mUndo.RemoveAt(0);
        mRedo.Clear();
        mLastUndoKey = coalesceKey;
        mLastUndoTime = now;
        NotifyUndo();
    }

    /// <summary>Records one step and ignores further <see cref="RecordUndo"/> calls until <see cref="EndUndoGesture"/>.</summary>
    internal void BeginUndoGesture(string label)
    {
        if (mGestureDepth == 0) RecordUndo(label);
        mGestureDepth++;
    }

    internal void EndUndoGesture()
    {
        if (mGestureDepth > 0) mGestureDepth--;
        mLastUndoKey = null;
    }

    /// <summary>Forgets the history (new / opened project).</summary>
    public void ClearUndo()
    {
        mUndo.Clear();
        mRedo.Clear();
        mLastUndoKey = null;
        mGestureDepth = 0;
        NotifyUndo();
    }

    [RelayCommand]
    public void Undo()
    {
        if (mUndo.Count == 0 || mGestureDepth > 0) return;
        var step = mUndo[^1];
        mUndo.RemoveAt(mUndo.Count - 1);
        mRedo.Add(new UndoStep(Snapshot(), step.Label));
        Restore(step.State);
        PickInfo = "Undo: " + step.Label;
        LogInfo("Undo: " + step.Label);
    }

    [RelayCommand]
    public void Redo()
    {
        if (mRedo.Count == 0 || mGestureDepth > 0) return;
        var step = mRedo[^1];
        mRedo.RemoveAt(mRedo.Count - 1);
        mUndo.Add(new UndoStep(Snapshot(), step.Label));
        Restore(step.State);
        PickInfo = "Redo: " + step.Label;
        LogInfo("Redo: " + step.Label);
    }

    private void Restore(EditState s)
    {
        var p = Project;
        var current = Snapshot();
        mRestoring = true;
        try
        {
            bool onlyAdjustments = current.BoneMap == s.BoneMap && current.Export == s.Export && current.Retarget == s.Retarget && current.Sequence == s.Sequence;
            p.Adjustments = JsonSerializer.Deserialize<List<PoseAdjustment>>(s.Adjustments, UndoJson) ?? new();
            if (current.BoneMap != s.BoneMap)
            {
                var slots = JsonSerializer.Deserialize<List<SlotState>>(s.BoneMap, UndoJson) ?? new();
                for (int i = 0; i < slots.Count && i < p.Sources.Count; i++)
                {
                    p.Sources[i].BoneMap = slots[i].BoneMap;
                    p.Sources[i].HeightScale = slots[i].HeightScale;
                }
                Mapping.Reload();
            }
            if (current.Export != s.Export) p.Export = JsonSerializer.Deserialize<ExportOptions>(s.Export, UndoJson);
            if (current.Retarget != s.Retarget) { p.Retarget = JsonSerializer.Deserialize<RetargetSettings>(s.Retarget, UndoJson); RefreshWeaponInfo(); }
            if (current.Sequence != s.Sequence) RestoreSequence(JsonSerializer.Deserialize<List<SequenceItem>>(s.Sequence, UndoJson) ?? new());
            mLastUndoKey = null;
            MarkDirty();
            // Refresh every binding of the main view model (export/retarget fields, adjust panel...).
            OnPropertyChanged(string.Empty);
            NotifyAdjust();
            if (onlyAdjustments) RefreshAdjustments();
            else RequestRebuild();
        }
        finally
        {
            mRestoring = false;
            NotifyUndo();
        }
    }

    private void NotifyUndo()
    {
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
        OnPropertyChanged(nameof(UndoLabel));
        OnPropertyChanged(nameof(RedoLabel));
    }
}
