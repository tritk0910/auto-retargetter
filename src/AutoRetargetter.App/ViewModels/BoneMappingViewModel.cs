using System.Collections;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AutoRetargetter.Core;

namespace AutoRetargetter.App.ViewModels;

/// <summary>One target bone in the mapping grid.</summary>
public sealed class BoneRowViewModel : ObservableObject
{
    public const string None = "(none)";
    private readonly BoneMappingViewModel mOwner;

    public BoneRowViewModel(BoneMappingViewModel owner, BoneMapEntry entry, int index, int depth)
    {
        mOwner = owner;
        Entry = entry;
        Index = index;
        Depth = depth;
    }

    public BoneMapEntry Entry { get; }
    public int Index { get; }
    public int Depth { get; }
    public string TargetBone => Entry.TargetBone;
    public Thickness Indent => new(Depth * 10, 0, 0, 0);

    public string SourceBone
    {
        get => Entry.IsMapped ? Entry.SourceBone : None;
        set
        {
            var v = string.IsNullOrWhiteSpace(value) || value == None ? null : value.Trim();
            if (v != null)
            {
                // Accept case-insensitive input; reject unknown bones (the combo reverts).
                var match = mOwner.SourceBones.FirstOrDefault(b => b.Equals(v, StringComparison.OrdinalIgnoreCase));
                if (match == null) { OnPropertyChanged(); return; }
                v = match;
            }
            if (v == Entry.SourceBone) return;
            mOwner.BeforeEdit($"Map {Entry.TargetBone}");
            Entry.SourceBone = v;
            mOwner.OnSourceEdited(this);
        }
    }

    public RotationMode Rotation
    {
        get => Entry.Rotation;
        set
        {
            if (Entry.Rotation == value) return;
            mOwner.BeforeEdit($"Rotation mode {Entry.TargetBone}");
            Entry.Rotation = value;
            Entry.Match = MatchKind.Manual;
            Notify();
            mOwner.OnRowChanged(this);
        }
    }

    public TranslationMode Translation
    {
        get => Entry.Translation;
        set
        {
            if (Entry.Translation == value) return;
            mOwner.BeforeEdit($"Translation mode {Entry.TargetBone}");
            Entry.Translation = value;
            Entry.Match = MatchKind.Manual;
            Notify();
            mOwner.OnRowChanged(this);
        }
    }

    /// <summary>Size multiplier of the bone (1 = unchanged); applied while it is visible.</summary>
    public float Scale
    {
        get => Entry.Scale ?? 1;
        set
        {
            if (!(value > 0) || float.IsInfinity(value)) { OnPropertyChanged(); return; }
            float? v = MathF.Abs(value - 1) < 1e-6f ? null : value;
            if (Entry.Scale == v) return;
            mOwner.BeforeEdit($"Scale {Entry.TargetBone}");
            Entry.Scale = v;
            Notify();
            mOwner.OnRowChanged(this);
        }
    }

    /// <summary>Gives the bone its own base animation / mode (null = the project's) and makes it follow it (rotation Base).</summary>
    /// <param name="from">First output frame following the base (null with <paramref name="to"/> null = everywhere).</param>
    /// <param name="blend">Frames blending in / out around the range.</param>
    public void SetBase(string animation, BasePoseMode? mode, float? frame, bool followBase, int? from = null, int? to = null, int? blend = null)
    {
        var anim = string.IsNullOrWhiteSpace(animation) ? null : animation.Trim();
        if (!(frame > 0)) frame = null;
        if (from < 0) from = 0;
        if (from != null && to != null && to < from) (from, to) = (to, from);
        bool ranged = from != null || to != null;
        if (!ranged || !(blend > 0)) blend = null;
        // Everywhere: the bone stops being retargeted (Base). In a range: it keeps its retarget mode outside it
        // (a Base bone gets back the mode auto-map would give it).
        var rot = !followBase ? Entry.Rotation
            : !ranged ? RotationMode.Base
            : Entry.Rotation == RotationMode.Base && Entry.IsMapped ? mOwner.DefaultRotation(Entry) : Entry.Rotation;
        if (Entry.BaseAnimation == anim && Entry.BaseMode == mode && Entry.BaseFrame == frame && Entry.Rotation == rot &&
            Entry.BaseFrom == from && Entry.BaseTo == to && Entry.BaseBlend == blend) return;
        mOwner.BeforeEdit($"Base pose {Entry.TargetBone}");
        Entry.BaseAnimation = anim;
        Entry.BaseMode = mode;
        Entry.BaseFrame = frame;
        Entry.BaseFrom = from;
        Entry.BaseTo = to;
        Entry.BaseBlend = blend;
        if (Entry.Rotation != rot) { Entry.Rotation = rot; Entry.Match = MatchKind.Manual; }
        Notify();
        mOwner.OnRowChanged(this);
    }

    /// <summary>The bone's own base pose ("" = the project's base animation and mode).</summary>
    public string BaseText => !Entry.HasOwnBase && !Entry.HasBaseRange ? "" :
        (string.IsNullOrEmpty(Entry.BaseAnimation) ? "project" : Entry.BaseAnimation) + (Entry.BaseFrame is { } fr ? $" @{fr:0.##}" : "") +
        (Entry.BaseMode is { } m ? " · " + m : "") + RangeText;

    private string RangeText => !Entry.HasBaseRange ? "" :
        $" [{Entry.BaseFrom?.ToString() ?? "start"}–{Entry.BaseTo?.ToString() ?? "end"}{(Entry.BaseBlend is { } b ? $" ±{b}" : "")}]";

    public string BaseToolTip => Entry.HasBaseRange ?
        $"Follows {(string.IsNullOrEmpty(Entry.BaseAnimation) ? "the project base animation" : Entry.BaseAnimation)}" +
        $" ({Entry.BaseMode?.ToString() ?? "project mode"}{(Entry.BaseFrame is { } f1 ? $", from its frame {f1:0.##}" : "")})" +
        $" on output frames {Entry.BaseFrom ?? 0}–{Entry.BaseTo?.ToString() ?? "end"}" +
        (Entry.BaseBlend is { } b1 ? $", blending over {b1} frames" : "") + $"; retargeted ({Entry.Rotation}) elsewhere" :
        !Entry.HasOwnBase ? "Project base animation" :
        $"Own base pose: {(string.IsNullOrEmpty(Entry.BaseAnimation) ? "project base animation" : Entry.BaseAnimation)}, {(Entry.BaseMode?.ToString() ?? "project mode")}" +
        (Entry.BaseFrame is { } f0 ? $", from frame {f0:0.##}" : "") +
        (Entry.Rotation == RotationMode.Base || !Entry.IsMapped ? "" : " (used only while rotation is Base or the source has no track)");

    public MatchKind Match => Entry.Match;

    /// <summary>Colour category: Exact, Close (ignore-case/normalized), Fuzzy, Manual, Unmapped.</summary>
    public string MatchCategory => !Entry.IsMapped ? "Unmapped" : Entry.Match switch
    {
        MatchKind.Exact => "Exact",
        MatchKind.IgnoreCase or MatchKind.Normalized => "Close",
        MatchKind.Fuzzy => "Fuzzy",
        MatchKind.Manual => "Manual",
        _ => "Manual",
    };

    public string MatchText => !Entry.IsMapped
        ? (Entry.Match == MatchKind.Manual ? "none (manual)" : "unmapped")
        : Entry.Match switch
        {
            MatchKind.Fuzzy => $"fuzzy {Entry.Confidence:0.00}",
            MatchKind.IgnoreCase => "ignore-case",
            MatchKind.Normalized => "normalized",
            MatchKind.Exact => "exact",
            _ => "manual",
        };

    public void Notify()
    {
        OnPropertyChanged(nameof(SourceBone));
        OnPropertyChanged(nameof(Rotation));
        OnPropertyChanged(nameof(Translation));
        OnPropertyChanged(nameof(Match));
        OnPropertyChanged(nameof(MatchCategory));
        OnPropertyChanged(nameof(MatchText));
        OnPropertyChanged(nameof(BaseText));
        OnPropertyChanged(nameof(Scale));
        OnPropertyChanged(nameof(BaseToolTip));
    }
}

/// <summary>A per-bone base mode choice; Mode null = the project's base mode.</summary>
public sealed record BaseModeOption(BasePoseMode? Mode, string Label)
{
    public override string ToString() => Label;
}

/// <summary>Bone mapping editor (right panel, first tab).</summary>
public sealed partial class BoneMappingViewModel : ObservableObject
{
    private readonly MainViewModel mMain;
    private ICollectionView mView;

    public BoneMappingViewModel(MainViewModel main) => mMain = main;

    public ObservableCollection<BoneRowViewModel> Rows { get; } = new();
    public List<string> SourceBones { get; private set; } = new();
    /// <summary>Choices for the source combo: "(none)" + source bones.</summary>
    public List<string> SourceChoices { get; private set; } = new() { BoneRowViewModel.None };

    public static RotationMode[] RotationModes { get; } = Enum.GetValues<RotationMode>();
    public static TranslationMode[] TranslationModes { get; } = Enum.GetValues<TranslationMode>();

    [ObservableProperty] private string search = "";
    [ObservableProperty] private bool showUnmappedOnly;
    [ObservableProperty] private BoneRowViewModel selectedRow;
    [ObservableProperty] private RotationMode bulkRotation = RotationMode.Base;
    [ObservableProperty] private TranslationMode bulkTranslation = TranslationMode.Target;
    [ObservableProperty] private string summary = "";

    public const string ProjectBase = "(project base)";
    /// <summary>Choices for "Base pose" of the selected rows: the project's base animation, then every target animation.</summary>
    public List<string> BaseAnimationChoices { get; private set; } = new() { ProjectBase };
    [ObservableProperty] private string bulkBaseAnimation = ProjectBase;
    public static BaseModeOption[] BaseModeOptions { get; } =
        new[] { new BaseModeOption(null, "Project mode") }
            .Concat(Enum.GetValues<BasePoseMode>().Select(m => new BaseModeOption(m, m.ToString()))).ToArray();
    [ObservableProperty] private BaseModeOption bulkBaseMode = BaseModeOptions[0];
    [ObservableProperty] private float bulkScale = 0.5f;
    /// <summary>Start frame on the base animation's timeline for "Follow base" (null = 0).</summary>
    [ObservableProperty] private float? bulkBaseFrame;
    /// <summary>Output frame range for "Follow base" (both empty = the whole animation) and blend frames around it.</summary>
    [ObservableProperty] private int? bulkBaseFrom;
    [ObservableProperty] private int? bulkBaseTo;
    [ObservableProperty] private int? bulkBaseBlend = 5;

    [RelayCommand] private void BaseFromCurrentFrame() => BulkBaseFrom = (int)MathF.Round(mMain.CurrentFrame);
    [RelayCommand] private void BaseToCurrentFrame() => BulkBaseTo = (int)MathF.Round(mMain.CurrentFrame);

    /// <summary>The rotation mode auto-map would give the entry (with the current map), for bones leaving Base.</summary>
    internal RotationMode DefaultRotation(BoneMapEntry entry)
    {
        var p = mMain.Project;
        if (p.Source == null || p.Target == null || p.BoneMap == null || !entry.IsMapped) return RotationMode.Local;
        var copy = new BoneMap
        {
            SourceSkeleton = p.BoneMap.SourceSkeleton, TargetSkeleton = p.BoneMap.TargetSkeleton,
            Entries = p.BoneMap.Entries.Select(e => new BoneMapEntry
            {
                TargetBone = e.TargetBone, SourceBone = e.SourceBone, Rotation = e.Rotation, Translation = e.Translation,
                Match = e == entry ? MatchKind.None : MatchKind.Manual, Confidence = e.Confidence,
            }).ToList(),
        };
        try { BoneMapper.AssignDefaultModes(copy, p.Source.Skeleton, p.Target.Skeleton, onlyAuto: true); }
        catch { return RotationMode.Local; }
        var r = copy[entry.TargetBone]?.Rotation ?? RotationMode.Local;
        return r == RotationMode.Base ? RotationMode.Local : r;
    }
    /// <summary>Frame range of the chosen base animation, for the frame field's hint.</summary>
    public string BulkBaseFrameHint
    {
        get
        {
            var p = mMain.Project;
            var name = BulkBaseAnimation == ProjectBase ? p.BaseAnimation : BulkBaseAnimation;
            var file = string.IsNullOrEmpty(name) ? null : p.Target?.FindAnimation(name);
            if (file == null) return "Frame of the base animation the bones start at (empty = 0)";
            try { return $"Frame of {name} the bones start at: 0…{p.GetTargetClip(name).FrameCount - 1} (empty = 0). FirstFrame holds it, FollowTime / Loop play from it."; }
            catch { return "Frame of the base animation the bones start at (empty = 0)"; }
        }
    }
    partial void OnBulkBaseAnimationChanged(string value) => OnPropertyChanged(nameof(BulkBaseFrameHint));

    /// <summary>Filtered view for the grid (created on first use, WPF only).</summary>
    public ICollectionView RowsView
    {
        get
        {
            if (mView == null)
            {
                mView = CollectionViewSource.GetDefaultView(Rows);
                mView.Filter = o => Accept((BoneRowViewModel)o);
            }
            return mView;
        }
    }

    private bool Accept(BoneRowViewModel r)
    {
        if (ShowUnmappedOnly && r.Entry.IsMapped) return false;
        var s = (Search ?? "").Trim();
        if (s.Length == 0) return true;
        return r.TargetBone.Contains(s, StringComparison.OrdinalIgnoreCase) ||
               (r.Entry.SourceBone?.Contains(s, StringComparison.OrdinalIgnoreCase) ?? false);
    }

    /// <summary>Makes sure the row passes the grid filter (clears search / unmapped-only if needed).</summary>
    public void Reveal(BoneRowViewModel row)
    {
        if (row == null || Accept(row)) return;
        Search = "";
        ShowUnmappedOnly = false;
    }

    partial void OnSearchChanged(string value) => mView?.Refresh();
    partial void OnShowUnmappedOnlyChanged(bool value) => mView?.Refresh();
    partial void OnSelectedRowChanged(BoneRowViewModel value) => mMain.OnHighlightChanged();

    /// <summary>Rebuilds rows from the project's bone map.</summary>
    public void Reload()
    {
        var p = mMain.Project;
        var selectedName = SelectedRow?.TargetBone;
        Rows.Clear();
        SourceBones = p.Source?.Skeleton.BoneNames.ToList() ?? new List<string>();
        SourceChoices = new List<string> { BoneRowViewModel.None };
        SourceChoices.AddRange(SourceBones);
        OnPropertyChanged(nameof(SourceChoices));
        var baseChoices = new List<string> { ProjectBase };
        if (p.Target != null) baseChoices.AddRange(p.Target.Animations.Select(a => a.Name));
        if (!baseChoices.SequenceEqual(BaseAnimationChoices))
        {
            var keep = BulkBaseAnimation;
            BaseAnimationChoices = baseChoices;
            OnPropertyChanged(nameof(BaseAnimationChoices));
            BulkBaseAnimation = baseChoices.Contains(keep) ? keep : ProjectBase;
        }
        if (p.Target != null && p.BoneMap != null)
        {
            var skel = p.Target.Skeleton;
            var depths = CharacterViewModel.ComputeDepths(skel);
            for (int i = 0; i < skel.BoneCount; i++)
            {
                var e = p.BoneMap[skel.BoneNames[i]];
                if (e == null)
                {
                    e = new BoneMapEntry { TargetBone = skel.BoneNames[i], Rotation = RotationMode.Base };
                    p.BoneMap.Entries.Add(e);
                }
                Rows.Add(new BoneRowViewModel(this, e, i, depths[i]));
            }
        }
        SelectedRow = selectedName == null ? null : Rows.FirstOrDefault(r => r.TargetBone == selectedName);
        UpdateSummary();
    }

    public void UpdateSummary()
    {
        int mapped = Rows.Count(r => r.Entry.IsMapped);
        int fuzzy = Rows.Count(r => r.Entry.IsMapped && r.Entry.Match == MatchKind.Fuzzy);
        int manual = Rows.Count(r => r.Entry.Match == MatchKind.Manual);
        Summary = Rows.Count == 0 ? "Load source and target characters." :
            $"{mapped}/{Rows.Count} mapped · {Rows.Count - mapped} unmapped · {fuzzy} fuzzy · {manual} manual";
    }

    internal void BeforeEdit(string label) => mMain.RecordUndo(label);

    internal void OnSourceEdited(BoneRowViewModel row)
    {
        var p = mMain.Project;
        var e = row.Entry;
        e.Confidence = 1;
        // Recompute default modes for this bone (and auto rows below it whose parent mapping changed),
        // then mark this row as a manual edit.
        e.Match = MatchKind.None;
        if (p.Source != null && p.Target != null && p.BoneMap != null)
        {
            try { BoneMapper.AssignDefaultModes(p.BoneMap, p.Source.Skeleton, p.Target.Skeleton, onlyAuto: true); }
            catch (Exception ex) { mMain.LogError("Assign modes: " + ex.Message); }
        }
        e.Match = MatchKind.Manual;
        foreach (var r in Rows) r.Notify();
        OnRowChanged(row);
    }

    internal void OnRowChanged(BoneRowViewModel row)
    {
        UpdateSummary();
        if (ShowUnmappedOnly) mView?.Refresh();
        if (row == SelectedRow) mMain.OnHighlightChanged();
        mMain.OnModelEdited();
    }

    [RelayCommand]
    private void AutoMap()
    {
        var p = mMain.Project;
        if (p.Source == null || p.Target == null) { mMain.LogWarning("Load both characters before auto-mapping."); return; }
        try
        {
            mMain.RecordUndo("Auto-map");
            p.AutoMap();
            Reload();
            mMain.LogInfo("Auto-mapped bones: " + Summary);
            mMain.OnModelEdited();
        }
        catch (Exception ex) { mMain.LogError("Auto-map failed: " + ex.Message); }
    }

    [RelayCommand]
    private void ClearAll()
    {
        mMain.RecordUndo("Clear mapping");
        foreach (var r in Rows)
        {
            r.Entry.SourceBone = null;
            r.Entry.Match = MatchKind.Manual;
            r.Entry.Confidence = 0;
            r.Entry.Rotation = RotationMode.Base;
            r.Entry.Translation = TranslationMode.Target;
            r.Notify();
        }
        UpdateSummary();
        mView?.Refresh();
        mMain.OnModelEdited();
        mMain.LogInfo("Cleared all bone mappings.");
    }

    [RelayCommand]
    private void SetRotationForSelected(IList selected) => ForSelected(selected, r => r.Rotation = BulkRotation);

    [RelayCommand]
    private void SetTranslationForSelected(IList selected) => ForSelected(selected, r => r.Translation = BulkTranslation);

    [RelayCommand]
    private void UnmapSelected(IList selected) => ForSelected(selected, r => r.SourceBone = null);

    /// <summary>Selected bones get the size multiplier (e.g. a smaller L_Yari).</summary>
    [RelayCommand]
    private void SetScaleForSelected(IList selected)
    {
        if (!(BulkScale > 0)) { mMain.LogWarning("Scale must be greater than 0."); return; }
        ForSelected(selected, r => r.Scale = BulkScale);
    }

    /// <summary>Selected bones follow the chosen target animation (and mode) instead of being retargeted.</summary>
    [RelayCommand]
    private void SetBaseForSelected(IList selected)
    {
        var anim = BulkBaseAnimation == ProjectBase ? null : BulkBaseAnimation;
        if (anim != null && mMain.Project.Target?.FindAnimation(anim) == null)
        {
            mMain.LogWarning($"Target has no animation '{anim}'.");
            return;
        }
        ForSelected(selected, r => r.SetBase(anim, BulkBaseMode?.Mode, BulkBaseFrame, followBase: true, BulkBaseFrom, BulkBaseTo, BulkBaseBlend));
    }

    /// <summary>Selected bones go back to the project's base animation and mode (their rotation mode is kept).</summary>
    [RelayCommand]
    private void ClearBaseForSelected(IList selected) => ForSelected(selected, r => r.SetBase(null, null, null, followBase: false));

    private void ForSelected(IList selected, Action<BoneRowViewModel> action)
    {
        var rows = selected?.OfType<BoneRowViewModel>().ToList() ?? new List<BoneRowViewModel>();
        if (rows.Count == 0 && SelectedRow != null) rows.Add(SelectedRow);
        mMain.BeginUndoGesture($"Edit {rows.Count} bone(s)");
        try { foreach (var r in rows) action(r); }
        finally { mMain.EndUndoGesture(); }
        mMain.LogInfo($"Updated {rows.Count} bone(s).");
    }

    public void SavePreset(string path)
    {
        try
        {
            if (mMain.Project.BoneMap == null) throw new InvalidOperationException("No bone map to save.");
            mMain.Project.BoneMap.Save(path);
            mMain.LogSuccess("Saved bone map preset: " + path);
        }
        catch (Exception ex) { mMain.LogError("Save preset failed: " + ex.Message); }
    }

    public void LoadPreset(string path)
    {
        var p = mMain.Project;
        try
        {
            if (p.Source == null || p.Target == null) throw new InvalidOperationException("Load both characters first.");
            var preset = BoneMap.Load(path);
            mMain.RecordUndo("Load preset");
            p.BoneMap = BoneMap.FromPreset(preset, p.Source.Skeleton, p.Target.Skeleton);
            Reload();
            mMain.OnModelEdited();
            mMain.LogSuccess("Loaded bone map preset: " + System.IO.Path.GetFileName(path) + " · " + Summary);
        }
        catch (Exception ex) { mMain.LogError("Load preset failed: " + ex.Message); }
    }
}
