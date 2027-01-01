using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AutoRetargetter.App.Services;
using AutoRetargetter.Core;

namespace AutoRetargetter.App.ViewModels;

/// <summary>
/// Root view-model. All Core work on <see cref="Project"/> is serialized through <see cref="mGate"/>
/// and runs on the thread pool; results are applied on the UI thread (the synchronization context
/// captured at construction, or inline when there is none, e.g. in the self-test).
/// </summary>
public sealed partial class MainViewModel : ObservableObject
{
    private readonly SynchronizationContext mUi;
    private readonly SemaphoreSlim mGate = new(1, 1);
    private readonly Debouncer mRebuildDebounce;
    private bool mSuppressSelection;

    public MainViewModel(AppSettings settings)
    {
        Settings = settings;
        mUi = SynchronizationContext.Current;
        Mapping = new BoneMappingViewModel(this);
        mRebuildDebounce = new Debouncer(250, () => _ = RebuildPreviewAsync());
        project = new RetargetProject();
        LoadViewSettings();
    }

    public AppSettings Settings { get; }
    /// <summary>One panel model per source character (same order as <see cref="RetargetProject.Sources"/>).</summary>
    public ObservableCollection<CharacterViewModel> Sources { get; } = new() { new("Source") };

    /// <summary>The source character being edited (panel, bone mapping, height scale).</summary>
    public CharacterViewModel Source => Sources[Math.Clamp(Project?.ActiveSource ?? 0, 0, Sources.Count - 1)];
    public CharacterViewModel Target { get; } = new("Target");
    public BoneMappingViewModel Mapping { get; }
    public ObservableCollection<SequenceItemViewModel> Sequence { get; } = new();
    public ObservableCollection<LogEntry> Log { get; } = new();

    [ObservableProperty] private RetargetProject project;
    [ObservableProperty] private string projectPath;
    [ObservableProperty] private bool isDirty;
    [ObservableProperty] private string statusText = "Ready";
    [ObservableProperty] private string busyText = "";
    [ObservableProperty] private string oodleStatus = AppSettings.OodleStatus;
    [ObservableProperty] private string selectedSourceAnimation;
    [ObservableProperty] private SequenceItemViewModel selectedSequenceItem;

    /// <summary>Raised for every log line (the self-test prints them).</summary>
    public event Action<LogEntry> LogAdded;

    public string Title => $"{(ProjectPath == null ? "Untitled" : Path.GetFileNameWithoutExtension(ProjectPath))}{(IsDirty ? " *" : "")} — AutoRetargetter";

    partial void OnProjectPathChanged(string value) => OnPropertyChanged(nameof(Title));
    partial void OnIsDirtyChanged(bool value) => OnPropertyChanged(nameof(Title));

    // ------------------------------------------------------------------ threading / log / busy

    internal void OnUi(Action a)
    {
        if (mUi == null || SynchronizationContext.Current == mUi) a();
        else mUi.Post(_ => a(), null);
    }

    private int mBusyCount;
    public bool IsBusy => mBusyCount > 0;

    private sealed class Releaser(Action a) : IDisposable { public void Dispose() => a(); }

    public IDisposable Busy(string text)
    {
        OnUi(() => { mBusyCount++; BusyText = text; OnPropertyChanged(nameof(IsBusy)); });
        bool done = false;
        return new Releaser(() =>
        {
            if (done) return;
            done = true;
            OnUi(() => { mBusyCount = Math.Max(0, mBusyCount - 1); if (mBusyCount == 0) BusyText = ""; OnPropertyChanged(nameof(IsBusy)); });
        });
    }

    private void AddLog(LogLevel level, string msg)
    {
        var e = new LogEntry { Level = level, Message = msg };
        OnUi(() =>
        {
            Log.Add(e);
            if (Log.Count > 2000) Log.RemoveAt(0);
            StatusText = msg;
        });
        LogAdded?.Invoke(e);
        if (SessionLogPath != null)
        {
            try { lock (mLogLock) File.AppendAllText(SessionLogPath, e + Environment.NewLine); }
            catch { }
        }
    }

    private readonly object mLogLock = new();

    /// <summary>When set, every log line is also appended to this file (the app uses %AppData%\AutoRetargetter\session.log).</summary>
    public string SessionLogPath { get; set; }

    public void LogInfo(string m) => AddLog(LogLevel.Info, m);
    public void LogSuccess(string m) => AddLog(LogLevel.Success, m);
    public void LogWarning(string m) => AddLog(LogLevel.Warning, m);
    public void LogError(string m) => AddLog(LogLevel.Error, m);

    [RelayCommand] private void ClearLog() => Log.Clear();

    internal void MarkDirty() => IsDirty = true;

    /// <summary>Any edit that affects the result: mark dirty and schedule a preview rebuild.</summary>
    internal void OnModelEdited()
    {
        MarkDirty();
        RequestRebuild();
    }

    // ------------------------------------------------------------------ characters

    public async Task<bool> LoadCharacterAsync(bool isSource, string path, string compendium = null)
    {
        var cvm = isSource ? Source : Target;
        if (string.IsNullOrWhiteSpace(path)) { LogWarning($"Pick a {cvm.Role.ToLowerInvariant()} file or folder first."); return false; }
        path = path.Trim().Trim('"');
        compendium = string.IsNullOrWhiteSpace(compendium) ? null : compendium.Trim().Trim('"');
        using var busy = Busy($"Loading {cvm.Role.ToLowerInvariant()} {Path.GetFileName(path)}…");
        try
        {
            if (!File.Exists(path) && !Directory.Exists(path)) throw new FileNotFoundException("Not found: " + path);
            if (compendium != null && !File.Exists(compendium)) throw new FileNotFoundException("Compendium not found: " + compendium);
            var sw = Stopwatch.StartNew();
            var p = Project;
            await mGate.WaitAsync();
            try
            {
                await Task.Run(() =>
                {
                    if (isSource) p.LoadSource(path, compendium);
                    else p.LoadTarget(path, compendium);
                });
            }
            finally { mGate.Release(); }
            OodleStatus = AppSettings.OodleStatus;
            cvm.Path = path;
            cvm.CompendiumPath = compendium;
            cvm.Assets = isSource ? p.Source : p.Target;
            LogSuccess($"Loaded {cvm.Role.ToLowerInvariant()}: {cvm.Info} ({sw.ElapsedMilliseconds} ms)");
            if (isSource) Settings.LastSourceFolder = Directory.Exists(path) ? path : Path.GetDirectoryName(path);
            else Settings.LastTargetFolder = Directory.Exists(path) ? path : Path.GetDirectoryName(path);
            StartModelLoad(cvm);
            AfterCharactersChanged();
            MarkDirty();
            return true;
        }
        catch (Exception ex)
        {
            OodleStatus = AppSettings.OodleStatus;
            LogError($"Failed to load {cvm.Role.ToLowerInvariant()} '{path}': {ex.Message}");
            return false;
        }
    }

    private void StartModelLoad(CharacterViewModel cvm)
    {
        var assets = cvm.Assets;
        if (assets?.FlverBytes == null)
        {
            cvm.ModelTask = Task.CompletedTask;
            if (assets != null)
            {
                cvm.ModelInfo = "No model: skeleton only";
                LogWarning($"{assets.Name}: no model for the preview ({assets.ModelError ?? "not found"}); showing the skeleton only.");
            }
            return;
        }
        cvm.ModelTask = LoadModelAsync(cvm, assets);
    }

    private async Task LoadModelAsync(CharacterViewModel cvm, CharacterAssets assets)
    {
        using var busy = Busy($"Loading {assets.Name} model…");
        try
        {
            var sw = Stopwatch.StartNew();
            var model = await Task.Run(() => FlverModel.Load(assets.FlverBytes, assets.Skeleton, assets.ModelPath, assets.Name, loadTextures: true));
            if (cvm.Assets != assets) return;
            cvm.Model = model;
            int verts = model.Meshes.Sum(m => m.Positions.Length);
            int tris = model.Meshes.Sum(m => m.Indices.Length / 3);
            cvm.ModelInfo = verts == 0
                // Player characters (c0000) keep the body in separate parts files: the chrbnd has bones only.
                ? "Model has no mesh (body is in separate parts): skeleton only"
                : $"Model: {model.Meshes.Count} meshes · {verts:N0} verts · {tris:N0} tris · {model.Textures.Count} textures";
            LogInfo($"{assets.Name} model loaded from {assets.ModelPath}: {verts:N0} vertices, {tris:N0} triangles ({sw.ElapsedMilliseconds} ms)");
            foreach (var w in model.Warnings) LogWarning($"{assets.Name} model: {w}");
            RequestFrameCamera?.Invoke();
        }
        catch (Exception ex)
        {
            if (cvm.Assets == assets) cvm.ModelInfo = "Model failed to load: skeleton only";
            LogWarning($"{assets.Name} model could not be loaded ({ex.Message}); showing skeleton only.");
        }
    }

    /// <summary>Asks the view to frame the camera on the characters.</summary>
    public event Action RequestFrameCamera;

    private void AfterCharactersChanged()
    {
        Mapping.Reload();
        UpdateAutoHeightScale();
        OnPropertyChanged(nameof(TargetAnimations));
        OnPropertyChanged(nameof(TargetBoneNames));
        OnPropertyChanged(nameof(BaseAnimation));
        OnPropertyChanged(nameof(SameSkeletonInfo));
        RefreshSourceLabels();
        foreach (var s in Sequence)
        {
            var chr = s.FromTarget ? Project.Target : Project.GetSource(s.SourceIndex);
            if (chr != null && chr.FindAnimation(s.Animation ?? "") == null)
                LogWarning($"Sequence animation '{s.Animation}' is not in the {(s.FromTarget ? "target" : "source")} character.");
        }
        RequestFrameCamera?.Invoke();
        RequestRebuild();
    }

    [RelayCommand] private Task ReloadSource() => LoadCharacterAsync(true, Source.Path, Source.CompendiumPath);
    [RelayCommand] private Task ReloadTarget() => LoadCharacterAsync(false, Target.Path, Target.CompendiumPath);

    public List<string> TargetAnimations => Target.AllAnimations;
    public List<string> TargetBoneNames => Project.Target?.Skeleton.BoneNames.ToList() ?? new List<string>();

    public string BaseAnimation
    {
        get => Project.BaseAnimation;
        set
        {
            // Ignore partial/unknown names while typing in the editable combo.
            if (Project.Target != null)
            {
                var match = Project.Target.FindAnimation(value?.Trim() ?? "");
                if (match == null) return;
                value = match.Name;
            }
            if (Project.BaseAnimation == value) return;
            Project.BaseAnimation = value;
            OnPropertyChanged();
            OnModelEdited();
        }
    }

    public static BasePoseMode[] BasePoseModes { get; } = Enum.GetValues<BasePoseMode>();

    public BasePoseMode BaseMode
    {
        get => Project.Retarget.BaseMode;
        set { if (Project.Retarget.BaseMode != value) { RecordUndo("Retarget: BaseMode", "ret:BaseMode"); Project.Retarget.BaseMode = value; OnPropertyChanged(); OnModelEdited(); } }
    }

    // ------------------------------------------------------------------ sequence

    partial void OnSelectedSourceAnimationChanged(string value)
    {
        if (mSuppressSelection || string.IsNullOrEmpty(value)) return;
        // Single-animation mode: picking an animation replaces the only sequence item.
        if (Sequence.Count <= 1)
        {
            if (Sequence.Count == 1 && Sequence[0].Animation == value && !Sequence[0].FromTarget && Sequence[0].SourceIndex == Project.ActiveSource) return;
            RecordUndo("Select animation", "seq:select");
            Sequence.Clear();
            AddSequenceItem(value);
        }
    }

    private SequenceItemViewModel NewSequenceItem(SequenceItem model) =>
        new(model, OnSequenceItemChanged, (item, prop) => RecordUndo($"Sequence {item.Index}: {prop}", $"seq:{item.Index}:{prop}"), () => FromChoices)
        {
            BlendWindowSetter = (item, from, to) =>
            {
                int i = Sequence.IndexOf(item);
                if (i <= 0) return;
                BeginUndoGesture($"Blend {item.Animation}");
                try { SetBlendWindow(i, from, to); }
                finally { EndUndoGesture(); }
            },
        };

    /// <summary>Adds an animation of the active source character (or of the target).</summary>
    private void AddSequenceItem(string anim, bool fromTarget = false)
    {
        var item = new SequenceItem { Animation = anim, FromTarget = fromTarget, SourceIndex = fromTarget ? 0 : Project.ActiveSource, BlendFrames = Sequence.Count == 0 ? 0 : 6 };
        Sequence.Add(NewSequenceItem(item));
        SyncSequence();
    }

    private void OnSequenceItemChanged(SequenceItemViewModel item) => SyncSequence();

    /// <summary>Replaces the sequence (undo/redo), keeping the selected row.</summary>
    private void RestoreSequence(List<SequenceItem> items)
    {
        int sel = SelectedSequenceItem == null ? -1 : Sequence.IndexOf(SelectedSequenceItem);
        mSuppressSelection = true;
        try
        {
            Sequence.Clear();
            foreach (var s in items) Sequence.Add(NewSequenceItem(s));
            SelectedSourceAnimation = Sequence.FirstOrDefault(s => !s.FromTarget && s.SourceIndex == Project.ActiveSource)?.Animation ?? SelectedSourceAnimation;
        }
        finally { mSuppressSelection = false; }
        SelectedSequenceItem = Sequence.Count == 0 ? null : Sequence[Math.Clamp(sel, 0, Sequence.Count - 1)];
        SyncSequence();
    }

    public int SelectedSequenceIndex => SelectedSequenceItem == null ? -1 : Sequence.IndexOf(SelectedSequenceItem);
    partial void OnSelectedSequenceItemChanged(SequenceItemViewModel value) => OnPropertyChanged(nameof(SelectedSequenceIndex));

    /// <summary>Target animation picked in the "add target animation" box.</summary>
    [ObservableProperty] private string targetAnimationToAdd;

    /// <summary>Appends a target character animation (played as is, not retargeted) to the sequence.</summary>
    [RelayCommand]
    private void AddTargetToSequence()
    {
        var name = TargetAnimationToAdd?.Trim();
        var file = string.IsNullOrEmpty(name) ? null : Project.Target?.FindAnimation(name);
        if (file == null) { LogWarning(Project.Target == null ? "Load a target character first." : "Pick a target animation to add."); return; }
        RecordUndo("Add target animation");
        AddSequenceItem(file.Name, fromTarget: true);
        SelectedSequenceItem = Sequence.LastOrDefault();
    }

    // ---------------------------------------------------- timeline trim (After Effects style layer edges)

    // ---------------------------------------------------- blend window (TAE style: from frame → to frame)

    /// <summary>
    /// Puts the cross-fade into item <paramref name="index"/> on output frames <paramref name="from"/>…<paramref name="to"/>:
    /// the previous item plays alone up to <paramref name="from"/> (its end frame), both play and blend until
    /// <paramref name="to"/>, then only this item. Returns the window actually set (clamped), or null.
    /// </summary>
    public (float From, float To)? SetBlendWindow(int index, float from, float to)
    {
        var segs = Segments;
        if (index <= 0 || index >= Sequence.Count || index >= segs.Count) return null;
        var prevSeg = segs[index - 1];
        var seg = segs[index];
        (from, to) = TimelineSegment.ClampBlend(prevSeg, seg, from, to);
        var prev = Sequence[index - 1];
        var item = Sequence[index];
        // Only the previous item's end and this item's blend length change: neither moves the previous item's
        // start or this item's scale, so the same segments stay valid while dragging.
        prev.EndFrame = prevSeg.ClipFrame(from);
        item.BlendFrames = MathF.Round((to - from) / Math.Max(1e-6f, seg.Scale), 2);
        return (from, to);
    }

    private int mBlendDrag = -1;

    /// <summary>Starts a blend drag on the timeline (one undo step).</summary>
    public void BeginBlendDrag(int index)
    {
        if (index <= 0 || index >= Sequence.Count) return;
        BeginUndoGesture($"Blend {Sequence[index].Animation}");
        mBlendDrag = index;
        SelectedSequenceItem = Sequence[index];
        IsPlaying = false;
    }

    /// <summary>Blend window dragged to <paramref name="from"/>…<paramref name="to"/>; the playhead shows the dragged edge.</summary>
    public void SetBlendDrag(int index, float from, float to, bool showEnd)
    {
        var w = SetBlendWindow(index, from, to);
        if (w != null) CurrentFrame = Math.Clamp(showEnd ? w.Value.To : w.Value.From, 0, Math.Max(0, FrameCount - 1));
    }

    public void EndBlendDrag()
    {
        if (mBlendDrag < 0) return;
        mBlendDrag = -1;
        EndUndoGesture();
    }

    public enum TrimEdge { Start, End, Slip }
    private (int Index, TrimEdge Edge)? mTrim;

    /// <summary>Starts a trim drag on the timeline: one undo step, the playhead follows the dragged edge.</summary>
    public void BeginSequenceTrim(int index, TrimEdge edge)
    {
        if (index < 0 || index >= Sequence.Count) return;
        BeginUndoGesture($"Trim {Sequence[index].Animation}");
        mTrim = (index, edge);
        SelectedSequenceItem = Sequence[index];
        IsPlaying = false;
    }

    public void SetSequenceTrim(int index, float start, float end)
    {
        if (index < 0 || index >= Sequence.Count) return;
        Sequence[index].SetRange(start, end);
    }

    public void EndSequenceTrim()
    {
        if (mTrim == null) return;
        EndUndoGesture();
        // Keep following until the build of the final values has landed.
        var t = mTrim;
        mTrimRelease = t;
        mTrim = null;
    }
    private (int Index, TrimEdge Edge)? mTrimRelease;

    /// <summary>After a build: put the playhead on the dragged edge so the viewport shows that frame.</summary>
    private void FollowTrim()
    {
        var t = mTrim ?? mTrimRelease;
        if (t == null) return;
        if (mTrim == null) mTrimRelease = null;
        var segs = Segments;
        if (t.Value.Index >= segs.Count) return;
        var s = segs[t.Value.Index];
        CurrentFrame = Math.Clamp(t.Value.Edge == TrimEdge.End ? MathF.Max(s.Start, s.End - 1) : s.Start, 0, Math.Max(0, FrameCount - 1));
    }

    /// <summary>Copies the sequence into the project (copy-on-write: a running build keeps its list).</summary>
    private void SyncSequence()
    {
        Project.Sequence = Sequence.Select(s => s.Model).ToList();
        for (int i = 0; i < Sequence.Count; i++) Sequence[i].Index = i + 1;
        OnPropertyChanged(nameof(DefaultOutputName));
        OnPropertyChanged(nameof(SequenceInfo));
        OnModelEdited();
    }

    // ---------------------------------------------------- several source characters

    /// <summary>"1: c5400", "2: c1310"… (source characters, for the pickers).</summary>
    public List<string> SourceLabels => Sources.Select((s, i) => $"{i + 1}: {s.Assets?.Name ?? "(not loaded)"}").ToList();

    /// <summary>
    /// Choices of the sequence "From" column: the source characters (short: "c1310"; "c1310 #2" when the same
    /// character is loaded twice; "Source 2" when not loaded), then "Target".
    /// </summary>
    public List<string> FromChoices
    {
        get
        {
            var names = Sources.Select((s, i) => s.Assets?.Name ?? $"Source {i + 1}").ToList();
            var list = names.Select((n, i) => names.Count(x => x == n) > 1 ? $"{n} #{i + 1}" : n).ToList();
            list.Add("Target");
            return list;
        }
    }

    public bool HasSeveralSources => Sources.Count > 1;

    private void RefreshSourceLabels()
    {
        OnPropertyChanged(nameof(SourceLabels));
        OnPropertyChanged(nameof(FromChoices));
        OnPropertyChanged(nameof(HasSeveralSources));
        OnPropertyChanged(nameof(ActiveSourceIndex));
        foreach (var s in Sequence) s.RefreshFrom();
    }

    /// <summary>The source character being edited: the Source panel, its animation list, the bone mapping tab.</summary>
    public int ActiveSourceIndex
    {
        get => Project.ActiveSource;
        set
        {
            if (value < 0 || value >= Sources.Count || value == Project.ActiveSource) return;
            Project.ActiveSource = value;
            OnActiveSourceChanged();
        }
    }

    private void OnActiveSourceChanged()
    {
        OnPropertyChanged(nameof(ActiveSourceIndex));
        OnPropertyChanged(nameof(Source));
        mSuppressSelection = true;
        try { SelectedSourceAnimation = Sequence.FirstOrDefault(s => !s.FromTarget && s.SourceIndex == Project.ActiveSource)?.Animation; }
        finally { mSuppressSelection = false; }
        Mapping.Reload();
        UpdateAutoHeightScale();
        OnPropertyChanged(nameof(HeightScaleAuto));
        OnPropertyChanged(nameof(SameSkeletonInfo));
        OnHighlightChanged();
    }

    /// <summary>Adds another source character (then load it in the Source panel); its animations can be mixed in the sequence.</summary>
    [RelayCommand]
    private void AddSourceCharacter()
    {
        Project.AddSource();
        Sources.Add(new CharacterViewModel("Source"));
        RefreshSourceLabels();
        OnActiveSourceChanged();
        MarkDirty();
        LogInfo($"Source {Sources.Count} added: load a character for it, then add its animations to the sequence.");
    }

    /// <summary>Removes the active source character and its sequence items (clears the undo history).</summary>
    [RelayCommand]
    private void RemoveSourceCharacter()
    {
        if (Sources.Count <= 1) { LogWarning("The project needs at least one source character."); return; }
        int i = Project.ActiveSource;
        string name = Sources[i].Assets?.Name ?? $"source {i + 1}";
        int items = Project.Sequence.Count(s => !s.FromTarget && s.SourceIndex == i);
        Project.RemoveSource(i);
        Sources.RemoveAt(i);
        RestoreSequence(Project.Sequence.ToList());
        ClearUndo();
        RefreshSourceLabels();
        OnActiveSourceChanged();
        MarkDirty();
        LogInfo($"Removed {name}" + (items > 0 ? $" and its {items} sequence item(s)." : "."));
    }

    public string SequenceInfo => Sequence.Count switch
    {
        0 => "Pick a source animation.",
        1 => Sequence[0].FromTarget ? "Single target animation (not retargeted)." : "Single animation.",
        _ => $"Combo of {Sequence.Count} animations" +
             (Sequence.Select(s => s.SourceIndex).Where((_, i) => !Sequence[i].FromTarget).Distinct().Count() > 1
                 ? $" from {Sequence.Where(s => !s.FromTarget).Select(s => s.SourceIndex).Distinct().Count()} source characters" : "") +
             (Sequence.Any(s => s.FromTarget) ? $" ({Sequence.Count(s => s.FromTarget)} from the target, played as is)." : "."),
    };

    [RelayCommand]
    private void AddToSequence(System.Collections.IList selected)
    {
        var names = selected?.OfType<string>().ToList();
        if (names == null || names.Count == 0) names = SelectedSourceAnimation != null ? new() { SelectedSourceAnimation } : new();
        if (names.Count == 0) { LogWarning("Select a source animation to add."); return; }
        RecordUndo("Add to sequence");
        foreach (var n in names) AddSequenceItem(n);
        SelectedSequenceItem = Sequence.LastOrDefault();
    }

    [RelayCommand]
    private void RemoveSequenceItem()
    {
        if (SelectedSequenceItem == null) return;
        RecordUndo("Remove from sequence");
        int i = Sequence.IndexOf(SelectedSequenceItem);
        Sequence.Remove(SelectedSequenceItem);
        if (Sequence.Count > 0 && Sequence[0].BlendFrames != 0 && i == 0) { /* first entry blend is ignored by the sequencer */ }
        SelectedSequenceItem = Sequence.Count == 0 ? null : Sequence[Math.Clamp(i, 0, Sequence.Count - 1)];
        SyncSequence();
    }

    [RelayCommand]
    private void MoveSequenceItemUp() => MoveSequenceItem(-1);

    [RelayCommand]
    private void MoveSequenceItemDown() => MoveSequenceItem(1);

    private void MoveSequenceItem(int d)
    {
        var s = SelectedSequenceItem;
        if (s == null) return;
        int i = Sequence.IndexOf(s), j = i + d;
        if (j < 0 || j >= Sequence.Count) return;
        RecordUndo("Move in sequence");
        Sequence.Move(i, j);
        SelectedSequenceItem = s;
        SyncSequence();
    }

    [RelayCommand]
    private void ClearSequence()
    {
        if (Sequence.Count == 0) return;
        RecordUndo("Clear sequence");
        Sequence.Clear();
        SyncSequence();
    }

    // ------------------------------------------------------------------ project

    [RelayCommand]
    public void NewProject()
    {
        ApplyProject(new RetargetProject());
        ProjectPath = null;
        IsDirty = false;
        LogInfo("New project.");
    }

    public async Task<bool> OpenProjectAsync(string path)
    {
        using var busy = Busy("Opening project…");
        try
        {
            var errors = new List<string>();
            RetargetProject p;
            await mGate.WaitAsync();
            try { p = await Task.Run(() => RetargetProject.Load(path, errors)); }
            finally { mGate.Release(); }
            OodleStatus = AppSettings.OodleStatus;
            ApplyProject(p);
            ProjectPath = path;
            IsDirty = false;
            Settings.AddRecent(path);
            Settings.LastProjectFolder = Path.GetDirectoryName(path);
            OnPropertyChanged(nameof(RecentProjects));
            foreach (var e in errors) LogWarning("Project load: " + e);
            LogSuccess("Opened project " + path);
            return true;
        }
        catch (Exception ex)
        {
            LogError($"Failed to open project '{path}': {ex.Message}");
            return false;
        }
    }

    public bool SaveProject(string path)
    {
        try
        {
            Project.Save(path);
            ProjectPath = path;
            IsDirty = false;
            Settings.AddRecent(path);
            Settings.LastProjectFolder = Path.GetDirectoryName(path);
            OnPropertyChanged(nameof(RecentProjects));
            LogSuccess("Saved project " + path);
            return true;
        }
        catch (Exception ex)
        {
            LogError($"Failed to save project: {ex.Message}");
            return false;
        }
    }

    public List<string> RecentProjects => Settings.RecentProjects.ToList();

    private void ApplyProject(RetargetProject p)
    {
        mRebuildDebounce.Cancel();
        Project = p;
        ClearUndo();
        mRangeClipKey = null;
        p.Sequence ??= new List<SequenceItem>();
        p.Retarget ??= new RetargetSettings();
        p.Export ??= new ExportOptions();

        var panels = p.Sources.Select(slot => new CharacterViewModel("Source") { Path = slot.Path, CompendiumPath = slot.Compendium, Assets = slot.Assets }).ToList();
        Sources.Clear();
        foreach (var c in panels) Sources.Add(c);
        Target.Path = p.TargetPath;
        Target.CompendiumPath = p.TargetCompendium;
        Target.Assets = p.Target;

        mSuppressSelection = true;
        Sequence.Clear();
        foreach (var s in p.Sequence) Sequence.Add(NewSequenceItem(s));
        for (int i = 0; i < Sequence.Count; i++) Sequence[i].Index = i + 1;
        SelectedSourceAnimation = Sequence.FirstOrDefault(s => !s.FromTarget && s.SourceIndex == p.ActiveSource)?.Animation;
        mSuppressSelection = false;

        OutputPath = p.LastExportPath;
        Mapping.Reload();
        UpdateAutoHeightScale();
        ClearPreview("");
        OnPropertyChanged(string.Empty);   // refresh every binding (settings/export panels)
        foreach (var c in Sources) StartModelLoad(c);
        StartModelLoad(Target);
        RefreshSourceLabels();
        RequestFrameCamera?.Invoke();
        RequestRebuild();
    }
}
