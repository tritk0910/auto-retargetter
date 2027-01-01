using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using OpenTK.Wpf;
using AutoRetargetter.App.Services;
using AutoRetargetter.App.ViewModels;
using AutoRetargetter.App.Viewport;

namespace AutoRetargetter.App.Views;

public partial class MainWindow : Window
{
    private readonly AppSettings mSettings;
    private readonly ViewportRenderer mRenderer = new();
    private readonly ViewportScene mScene = new();
    private bool mFramePending = true, mRenderErrorShown;
    private Point mLastMouse;
    private System.Numerics.Vector3? mLastFollow;
    private float? mLastHeading;

    /// <summary>Heading (around +Y) of a character-to-world matrix; includes the display mirror.</summary>
    private static float Heading(System.Numerics.Matrix4x4 world)
    {
        var f = System.Numerics.Vector3.TransformNormal(System.Numerics.Vector3.UnitZ, world);
        return MathF.Atan2(f.X, f.Z);
    }
    private MouseButton? mDragButton;
    private bool mDragPan;

    public MainViewModel Vm { get; }

    public MainWindow(AppSettings settings)
    {
        mSettings = settings;
        InitializeComponent();
        Vm = new MainViewModel(settings);
        try
        {
            Directory.CreateDirectory(AppSettings.Folder);
            Vm.SessionLogPath = Path.Combine(AppSettings.Folder, "session.log");
            File.WriteAllText(Vm.SessionLogPath, $"AutoRetargetter session {DateTime.Now:s}{Environment.NewLine}");
        }
        catch { Vm.SessionLogPath = null; }
        DataContext = Vm;
        Vm.RequestFrameCamera += () => mFramePending = true;
        Vm.BonePicked += Vm_BonePicked;
        // Never scroll inside CollectionChanged: the ListBoxes may not have seen the change yet, and forcing a layout
        // pass then throws "ItemsControl is inconsistent with its items source" (which got logged → infinite loop).
        // Defer to after the bindings have processed the change, and coalesce bursts of log lines into one scroll.
        Vm.Log.CollectionChanged += (_, _) =>
        {
            if (mLogScrollPending) return;
            mLogScrollPending = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Background, ScrollLogToEnd);
        };
        Timeline.ScrubStarted += (_, _) => Vm.IsPlaying = false;
        Timeline.SegmentClicked += i => { if (i >= 0 && i < Vm.Sequence.Count) Vm.SelectedSequenceItem = Vm.Sequence[i]; };
        Timeline.TrimStarted += Vm.BeginSequenceTrim;
        Timeline.TrimChanged += Vm.SetSequenceTrim;
        Timeline.TrimEnded += Vm.EndSequenceTrim;
        Timeline.BlendStarted += Vm.BeginBlendDrag;
        Timeline.BlendChanged += Vm.SetBlendDrag;
        Timeline.BlendEnded += Vm.EndBlendDrag;
        RestoreLayout();
        StartGl();
        Vm.LogInfo($"AutoRetargetter ready. {AppSettings.OodleStatus}. Sekiro folder: {settings.SekiroFolder}");
    }

    // ------------------------------------------------------------------ layout persistence

    private void RestoreLayout()
    {
        var s = mSettings;
        Width = Math.Max(MinWidth, s.WindowWidth);
        Height = Math.Max(MinHeight, s.WindowHeight);
        if (!double.IsNaN(s.WindowLeft) && !double.IsNaN(s.WindowTop) &&
            s.WindowLeft > SystemParameters.VirtualScreenLeft - 50 && s.WindowLeft < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 100 &&
            s.WindowTop > SystemParameters.VirtualScreenTop - 50 && s.WindowTop < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 100)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = s.WindowLeft;
            Top = s.WindowTop;
        }
        else WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (s.WindowMaximized) WindowState = WindowState.Maximized;
        LeftColumn.Width = new GridLength(Math.Clamp(s.LeftColumnWidth, 220, 800));
        RightColumn.Width = new GridLength(Math.Clamp(s.RightColumnWidth, 300, 1000));
        TimelineRow.Height = new GridLength(Math.Clamp(s.TimelineHeight, 90, 400));
        RightTabs.SelectedIndex = Math.Clamp(s.RightTab, 0, 3);
    }

    private void SaveLayout()
    {
        var s = mSettings;
        var b = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        s.WindowLeft = b.Left; s.WindowTop = b.Top; s.WindowWidth = b.Width; s.WindowHeight = b.Height;
        s.WindowMaximized = WindowState == WindowState.Maximized;
        s.LeftColumnWidth = LeftColumn.ActualWidth;
        s.RightColumnWidth = RightColumn.ActualWidth;
        s.TimelineHeight = TimelineRow.ActualHeight;
        s.RightTab = RightTabs.SelectedIndex;
        Vm.SaveViewSettings();
        s.Save();
    }

    private void Window_Closing(object sender, CancelEventArgs e)
    {
        if (!ConfirmDiscard()) { e.Cancel = true; return; }
        SaveLayout();
    }

    /// <summary>Asks to save a dirty project. False = cancel.</summary>
    private bool ConfirmDiscard()
    {
        if (!Vm.IsDirty) return true;
        var r = MessageBox.Show(this, "The project has unsaved changes. Save them?", "AutoRetargetter", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (r == MessageBoxResult.Cancel) return false;
        if (r == MessageBoxResult.Yes) return SaveProject(false);
        return true;
    }

    private bool mLogScrollPending;

    private void ScrollLogToEnd()
    {
        mLogScrollPending = false;
        if (Vm.Log.Count == 0) return;
        var last = Vm.Log[^1];
        try { ExportLog.ScrollIntoView(last); } catch (InvalidOperationException) { }
        try { FullLog.ScrollIntoView(last); } catch (InvalidOperationException) { }
    }

    private string mLastUnhandled;
    private DateTime mLastUnhandledTime;
    private int mUnhandledRepeats;

    public void ReportUnhandled(Exception ex)
    {
        // Guard against feedback loops (an error raised while showing the log would otherwise log itself forever).
        var now = DateTime.UtcNow;
        if (ex.Message == mLastUnhandled && (now - mLastUnhandledTime).TotalSeconds < 2)
        {
            mLastUnhandledTime = now;
            if (++mUnhandledRepeats == 1) Vm.LogError("Unexpected error repeated; further identical errors are suppressed.");
            return;
        }
        mLastUnhandled = ex.Message;
        mLastUnhandledTime = now;
        mUnhandledRepeats = 0;
        Vm.LogError("Unexpected error: " + ex.Message);
    }

    // ------------------------------------------------------------------ viewport

    private void StartGl()
    {
        try
        {
            GlView.Start(new GLWpfControlSettings { MajorVersion = 3, MinorVersion = 3, RenderContinuously = true });
            GlView.Render += OnGlRender;
        }
        catch (Exception ex)
        {
            GlError.Text = "OpenGL 3.3 viewport unavailable: " + ex.Message;
            GlError.Visibility = Visibility.Visible;
            Vm.LogError("Viewport: " + ex.Message);
        }
    }

    private void OnGlRender(TimeSpan delta)
    {
        try
        {
            if (!mRenderer.Initialized)
            {
                mRenderer.Initialize();
                Vm.LogInfo("Viewport: " + mRenderer.GlInfo);
            }
            Vm.Tick(delta.TotalSeconds);
            Vm.FillScene(mScene);
            if (mScene.Gizmo is { Visible: true } gz)
                gz.UpdateRadius(mScene.Camera, (float)Math.Max(1, ViewportHost.ActualHeight));
            if (mFramePending)
            {
                mFramePending = false;
                FrameCamera();
            }
            // Follow: move the orbit target with the target character's root motion.
            var follow = Vm.FollowCamera && mScene.Characters.Count > 0 ? mScene.Characters[0].World.Translation : (System.Numerics.Vector3?)null;
            if (follow != null && mLastFollow != null) mScene.Camera.Target += follow.Value - mLastFollow.Value;
            mLastFollow = follow;
            // ...and turns with the root motion yaw, like the DS Anim Studio / Souls AI Studio camera.
            float? heading = Vm.FollowCamera && mScene.Characters.Count > 0 ? Heading(mScene.Characters[0].World) : null;
            if (heading != null && mLastHeading != null)
            {
                float d = heading.Value - mLastHeading.Value;
                if (d > MathF.PI) d -= 2 * MathF.PI;
                if (d < -MathF.PI) d += 2 * MathF.PI;
                mScene.Camera.Yaw += d;
            }
            mLastHeading = heading;
            int w = GlView.FrameBufferWidth, h = GlView.FrameBufferHeight;
            if (w <= 0 || h <= 0) { w = (int)Math.Max(1, GlView.ActualWidth); h = (int)Math.Max(1, GlView.ActualHeight); }
            mRenderer.Render(w, h, mScene);
        }
        catch (Exception ex)
        {
            if (!mRenderErrorShown) Vm.LogError("Viewport render: " + ex.Message);
            mRenderErrorShown = true;
        }
    }

    private void FrameCamera()
    {
        Vm.FillScene(mScene);
        var (min, max) = Vm.SceneBounds(mScene);
        mScene.Camera.Frame(min, max);
        mLastFollow = mScene.Characters.Count > 0 ? mScene.Characters[0].World.Translation : null;
        mLastHeading = mScene.Characters.Count > 0 ? Heading(mScene.Characters[0].World) : null;
    }

    private void Frame_Click(object sender, RoutedEventArgs e) => FrameCamera();

    private Point mDownMouse;
    private bool mMoved;
    private bool mGizmoDrag;
    private Point mGizmoStart;
    private System.Numerics.Vector2 mGizmoTangent;

    private System.Numerics.Matrix4x4 GizmoViewProj() =>
        mScene.Camera.View * mScene.Camera.Projection((float)(ViewportHost.ActualWidth / Math.Max(1, ViewportHost.ActualHeight)));

    private void Viewport_MouseDown(object sender, MouseButtonEventArgs e)
    {
        ViewportHost.Focus();
        if (mDragButton != null) return;
        // Grab a gizmo ring: rotate the selected bone instead of orbiting.
        if (e.ChangedButton == MouseButton.Left && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) && mScene.Gizmo is { Visible: true } gz)
        {
            var mp = e.GetPosition(ViewportHost);
            int axis = gz.HitTest(GizmoViewProj(), (float)ViewportHost.ActualWidth, (float)ViewportHost.ActualHeight,
                                  new System.Numerics.Vector2((float)mp.X, (float)mp.Y), out mGizmoTangent);
            if (axis >= 0)
            {
                mGizmoStart = mp;
                mDragButton = MouseButton.Left;
                mGizmoDrag = true;
                mMoved = true;
                Vm.BeginGizmo(axis);
                ViewportHost.CaptureMouse();
                e.Handled = true;
                return;
            }
        }
        if (e.ChangedButton is MouseButton.Left or MouseButton.Middle or MouseButton.Right)
        {
            mDragButton = e.ChangedButton;
            mDragPan = e.ChangedButton == MouseButton.Middle || (e.ChangedButton == MouseButton.Left && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
            mLastMouse = mDownMouse = e.GetPosition(ViewportHost);
            mMoved = false;
            ViewportHost.CaptureMouse();
            e.Handled = true;
        }
    }

    private void Viewport_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != mDragButton) return;
        mDragButton = null;
        ViewportHost.ReleaseMouseCapture();
        if (mGizmoDrag)
        {
            mGizmoDrag = false;
            Vm.EndGizmo();
            return;
        }
        // A left click without dragging selects the bone under the cursor.
        if (e.ChangedButton == MouseButton.Left && !mMoved && !mDragPan) PickBoneAt(e.GetPosition(ViewportHost));
    }

    private void Viewport_MouseMove(object sender, MouseEventArgs e)
    {
        if (mGizmoDrag)
        {
            var gp = e.GetPosition(ViewportHost);
            var gd = new System.Numerics.Vector2((float)(gp.X - mGizmoStart.X), (float)(gp.Y - mGizmoStart.Y));
            // Moving the mouse one ring radius along the ring ≈ 1 radian.
            float angle = System.Numerics.Vector2.Dot(gd, mGizmoTangent) / RotateGizmo.ScreenRadius;
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
            {
                const float step = 5 * MathF.PI / 180;
                angle = MathF.Round(angle / step) * step;
            }
            Vm.UpdateGizmo(angle);
            return;
        }
        if (mDragButton == null)
        {
            // Hover highlight of the gizmo rings.
            if (mScene.Gizmo is { Visible: true } gz)
            {
                var hp = e.GetPosition(ViewportHost);
                int h = gz.HitTest(GizmoViewProj(), (float)ViewportHost.ActualWidth, (float)ViewportHost.ActualHeight,
                                   new System.Numerics.Vector2((float)hp.X, (float)hp.Y), out _);
                gz.Hover = h;
                ViewportHost.Cursor = h >= 0 ? Cursors.Hand : null;
            }
            return;
        }
        var p = e.GetPosition(ViewportHost);
        if (!mMoved && (p - mDownMouse).Length < 4) return;   // small jitter = still a click
        mMoved = true;
        var d = p - mLastMouse;
        mLastMouse = p;
        if (mDragPan) mScene.Camera.Pan((float)d.X, (float)d.Y, (float)ViewportHost.ActualHeight);
        else if (mDragButton == MouseButton.Right) mScene.Camera.Zoom((float)-d.Y * 4);
        else mScene.Camera.Orbit((float)d.X, (float)d.Y);
    }

    /// <summary>Selects the bone joint closest to <paramref name="pos"/> (within 14 px) of any drawn character.</summary>
    private Point mLastPickPos = new(double.NaN, double.NaN);
    private int mPickCycle;

    private void PickBoneAt(Point pos)
    {
        var hits = ViewportPicker.PickAll(mScene, (float)ViewportHost.ActualWidth, (float)ViewportHost.ActualHeight, new System.Numerics.Vector2((float)pos.X, (float)pos.Y),
            mapped: (ch, b) => Vm.IsMappedBone(ch.IsSource, b));
        if (hits.Count == 0) { mLastPickPos = new(double.NaN, double.NaN); return; }
        // Clicking the same spot again selects the next overlapping joint (dense areas: face, hands).
        bool same = (pos - mLastPickPos).Length < 4;
        mPickCycle = same ? (mPickCycle + 1) % hits.Count : 0;
        mLastPickPos = pos;
        var (ch, bone) = hits[mPickCycle];
        Vm.PickBone(ch.IsSource, bone);
        Vm.PickInfo = $"{ch.Skeleton.BoneNames[bone]} ({(ch.IsSource ? "source" : "target")})" +
                      (hits.Count > 1 ? $" · {mPickCycle + 1}/{hits.Count} here, click again for the next" : "");
    }

    private void Vm_BonePicked(BoneRowViewModel row)
    {
        if (RightTabs.SelectedIndex != 0 && Vm.AdjustBone == null) RightTabs.SelectedIndex = 0;
        BoneGrid.ScrollIntoView(row);
    }

    private void HideAdjust_Click(object sender, RoutedEventArgs e) => Vm.ShowAdjustPanel = false;

    // Clicks/drags on the adjust panel must not orbit or pick in the viewport underneath.
    private void AdjustPanel_MouseDown(object sender, MouseButtonEventArgs e) => e.Handled = true;
    private void AdjustPanel_MouseMove(object sender, MouseEventArgs e) { if (mDragButton == null) e.Handled = true; }

    private void Viewport_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        mScene.Camera.Zoom(e.Delta);
        e.Handled = true;
    }

    // ------------------------------------------------------------------ keyboard

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var mods = Keyboard.Modifiers;
        if (e.Key == Key.Escape && mGizmoDrag)
        {
            mGizmoDrag = false;
            mDragButton = null;
            ViewportHost.ReleaseMouseCapture();
            Vm.CancelGizmo();
            e.Handled = true;
            return;
        }
        // Undo / redo (text boxes keep their own Ctrl+Z).
        if (Keyboard.FocusedElement is not TextBoxBase && !mGizmoDrag)
        {
            if (mods == ModifierKeys.Control && e.Key == Key.Z) { Vm.Undo(); e.Handled = true; return; }
            if ((mods == ModifierKeys.Control && e.Key == Key.Y) || (mods == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.Z))
            { Vm.Redo(); e.Handled = true; return; }
        }
        if (mods == ModifierKeys.Control)
        {
            switch (e.Key)
            {
                case Key.S: SaveProject(false); e.Handled = true; return;
                case Key.O: Open_Click(null, null); e.Handled = true; return;
                case Key.N: New_Click(null, null); e.Handled = true; return;
                case Key.E: Export_Click(null, null); e.Handled = true; return;
                case Key.F: SourceFilterBox.Focus(); SourceFilterBox.SelectAll(); e.Handled = true; return;
            }
        }
        if (mods == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.S) { SaveProject(true); e.Handled = true; return; }
        if (e.Key == Key.F1) { Shortcuts_Click(null, null); e.Handled = true; return; }
        if (mods != ModifierKeys.None) return;

        // Playback keys: not while typing or navigating lists/grids.
        var focus = Keyboard.FocusedElement as DependencyObject;
        bool typing = focus is TextBoxBase || focus is ComboBox || FindAncestor<ComboBox>(focus) != null || FindAncestor<DataGrid>(focus)?.IsKeyboardFocusWithin == true && focus is not DataGridCell;
        bool listNav = FindAncestor<ListBox>(focus) != null || FindAncestor<DataGrid>(focus) != null;
        if (typing) return;
        switch (e.Key)
        {
            case Key.Space:
                Vm.TogglePlayCommand.Execute(null); e.Handled = true; break;
            case Key.Left when !listNav:
                Vm.StepBackCommand.Execute(null); e.Handled = true; break;
            case Key.Right when !listNav:
                Vm.StepForwardCommand.Execute(null); e.Handled = true; break;
            case Key.Home when !listNav:
                Vm.GoToStartCommand.Execute(null); e.Handled = true; break;
            case Key.End when !listNav:
                Vm.GoToEndCommand.Execute(null); e.Handled = true; break;
            case Key.F when !listNav:
                FrameCamera(); e.Handled = true; break;
            case Key.OemOpenBrackets:
                Vm.SelectRelativeBone(parent: true); e.Handled = true; break;
            case Key.OemCloseBrackets:
                Vm.SelectRelativeBone(parent: false); e.Handled = true; break;
            case Key.I when !listNav:
                Vm.SetStartToCurrentCommand.Execute(null); e.Handled = true; break;
            case Key.O when !listNav:
                Vm.SetEndToCurrentCommand.Execute(null); e.Handled = true; break;
        }
    }

    private static T FindAncestor<T>(DependencyObject d) where T : DependencyObject
    {
        while (d != null)
        {
            if (d is T t) return t;
            d = d is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D
                ? System.Windows.Media.VisualTreeHelper.GetParent(d)
                : LogicalTreeHelper.GetParent(d);
        }
        return null;
    }

    private void BoneGrid_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        // Space toggles playback even with the grid focused (when not editing a cell).
        if (e.Key == Key.Space && Keyboard.FocusedElement is DataGridCell) { Vm.TogglePlayCommand.Execute(null); e.Handled = true; }
    }

    private void SourceCombo_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is ComboBox cb)
        {
            cb.Focus();
            if (cb.Template.FindName("PART_EditableTextBox", cb) is TextBox tb) { tb.Focus(); tb.SelectAll(); }
        }
    }

    private void Scrub_Started(object sender, MouseButtonEventArgs e) => Vm.IsPlaying = false;

    // ------------------------------------------------------------------ characters

    private string BrowseCharacterFile(string initialFolder)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Character: anibnd / chrbnd / skeleton.hkx",
            Filter = "Character files (*.anibnd.dcx;*.anibnd;*.chrbnd.dcx;*.chrbnd;*.hkx)|*.anibnd.dcx;*.anibnd;*.chrbnd.dcx;*.chrbnd;*.hkx|All files (*.*)|*.*",
            InitialDirectory = ExistingFolder(initialFolder, Path.Combine(mSettings.SekiroFolder ?? "", "chr")),
        };
        return dlg.ShowDialog(this) == true ? dlg.FileName : null;
    }

    private string BrowseFolder(string title, string initialFolder)
    {
        var dlg = new OpenFolderDialog { Title = title, InitialDirectory = ExistingFolder(initialFolder, null) };
        return dlg.ShowDialog(this) == true ? dlg.FolderName : null;
    }

    private string BrowseCompendium(string initialFolder)
    {
        var dlg = new OpenFileDialog { Title = "Compendium", Filter = "Compendium (*.compendium)|*.compendium|All files (*.*)|*.*", InitialDirectory = ExistingFolder(initialFolder, null) };
        return dlg.ShowDialog(this) == true ? dlg.FileName : null;
    }

    private static string ExistingFolder(string a, string b) =>
        !string.IsNullOrEmpty(a) && Directory.Exists(a) ? a : !string.IsNullOrEmpty(b) && Directory.Exists(b) ? b : "";

    private async void LoadCharacter(bool source, string path)
    {
        var cvm = source ? Vm.Source : Vm.Target;
        if (path != null) cvm.Path = path;
        await Vm.LoadCharacterAsync(source, cvm.Path, cvm.CompendiumPath);
    }

    private void BrowseSourceFile_Click(object sender, RoutedEventArgs e) { var p = BrowseCharacterFile(mSettings.LastSourceFolder); if (p != null) LoadCharacter(true, p); }
    private void BrowseTargetFile_Click(object sender, RoutedEventArgs e) { var p = BrowseCharacterFile(mSettings.LastTargetFolder); if (p != null) LoadCharacter(false, p); }
    private void BrowseSourceFolder_Click(object sender, RoutedEventArgs e) { var p = BrowseFolder("Folder of loose .hkx (with skeleton.hkx)", mSettings.LastSourceFolder); if (p != null) LoadCharacter(true, p); }
    private void BrowseTargetFolder_Click(object sender, RoutedEventArgs e) { var p = BrowseFolder("Folder of loose .hkx (with skeleton.hkx)", mSettings.LastTargetFolder); if (p != null) LoadCharacter(false, p); }
    private void BrowseSourceCompendium_Click(object sender, RoutedEventArgs e) { var p = BrowseCompendium(mSettings.LastSourceFolder); if (p != null) Vm.Source.CompendiumPath = p; }
    private void BrowseTargetCompendium_Click(object sender, RoutedEventArgs e) { var p = BrowseCompendium(mSettings.LastTargetFolder); if (p != null) Vm.Target.CompendiumPath = p; }
    private void LoadSource_Click(object sender, RoutedEventArgs e) => LoadCharacter(true, null);
    private void LoadTarget_Click(object sender, RoutedEventArgs e) => LoadCharacter(false, null);
    private void SourcePath_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) LoadCharacter(true, null); }
    private void TargetPath_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) LoadCharacter(false, null); }

    private void Source_Drop(object sender, DragEventArgs e) => DropCharacter(true, e);
    private void Target_Drop(object sender, DragEventArgs e) => DropCharacter(false, e);

    private void DropCharacter(bool source, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
        {
            if (files[0].EndsWith(".compendium", StringComparison.OrdinalIgnoreCase))
                (source ? Vm.Source : Vm.Target).CompendiumPath = files[0];
            else LoadCharacter(source, files[0]);
            e.Handled = true;
        }
    }

    private void SourceAnimList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (SourceAnimList.SelectedItem is string s && Vm.Sequence.Count >= 1 && !(Vm.Sequence.Count == 1 && Vm.Sequence[0].Animation == s))
            Vm.AddToSequenceCommand.Execute(new List<string> { s });
    }

    // ------------------------------------------------------------------ mapping presets

    private void LoadPreset_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Title = "Load bone map preset", Filter = "Bone map (*.json)|*.json|All files (*.*)|*.*", InitialDirectory = ExistingFolder(mSettings.LastPresetFolder, null) };
        if (dlg.ShowDialog(this) != true) return;
        mSettings.LastPresetFolder = Path.GetDirectoryName(dlg.FileName);
        Vm.Mapping.LoadPreset(dlg.FileName);
    }

    private void SavePreset_Click(object sender, RoutedEventArgs e)
    {
        var name = Vm.Project.Source != null && Vm.Project.Target != null ? $"{Vm.Project.Source.Name}_to_{Vm.Project.Target.Name}.json" : "bonemap.json";
        var dlg = new SaveFileDialog { Title = "Save bone map preset", Filter = "Bone map (*.json)|*.json", FileName = name, InitialDirectory = ExistingFolder(mSettings.LastPresetFolder, null) };
        if (dlg.ShowDialog(this) != true) return;
        mSettings.LastPresetFolder = Path.GetDirectoryName(dlg.FileName);
        Vm.Mapping.SavePreset(dlg.FileName);
    }

    // ------------------------------------------------------------------ export

    private string AskOutputPath()
    {
        var current = Vm.OutputPath;
        var folder = !string.IsNullOrEmpty(current) ? Path.GetDirectoryName(current) : mSettings.LastExportFolder;
        var dlg = new SaveFileDialog
        {
            Title = "Export animation",
            Filter = "Havok animation (*.hkx)|*.hkx",
            FileName = Vm.DefaultOutputName,
            InitialDirectory = ExistingFolder(folder, null),
        };
        return dlg.ShowDialog(this) == true ? dlg.FileName : null;
    }

    private void BrowseOutput_Click(object sender, RoutedEventArgs e)
    {
        var p = AskOutputPath();
        if (p != null) Vm.OutputPath = p;
    }

    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        if (!Vm.CanExport(out var reason)) { Vm.LogError("Cannot export: " + reason); return; }
        var path = Vm.OutputPath;
        // Default to <folder>/<source animation>.hkx when the stored path belongs to another animation.
        if (string.IsNullOrWhiteSpace(path)) path = AskOutputPath();
        if (path == null) return;
        if (!path.EndsWith(".hkx", StringComparison.OrdinalIgnoreCase)) path += ".hkx";
        await Vm.ExportAsync(path);
    }

    private async void Batch_Click(object sender, RoutedEventArgs e)
    {
        var anims = SourceAnimList.SelectedItems.OfType<string>().ToList();
        if (anims.Count == 0) { Vm.LogWarning("Select one or more source animations (Ctrl/Shift+click) in the Source list for batch export."); return; }
        var folder = BrowseFolder($"Batch export {anims.Count} animation(s) into…", mSettings.LastBatchFolder ?? mSettings.LastExportFolder);
        if (folder == null) return;
        await Vm.BatchExportAsync(anims, folder);
    }

    private void Rebuild_Click(object sender, RoutedEventArgs e) => _ = Vm.RebuildPreviewAsync();

    // ------------------------------------------------------------------ project

    private void New_Click(object sender, RoutedEventArgs e)
    {
        if (!ConfirmDiscard()) return;
        Vm.NewProject();
    }

    private async void Open_Click(object sender, RoutedEventArgs e)
    {
        if (!ConfirmDiscard()) return;
        var dlg = new OpenFileDialog { Title = "Open project", Filter = "AutoRetargetter project (*.arproj)|*.arproj|All files (*.*)|*.*", InitialDirectory = ExistingFolder(mSettings.LastProjectFolder, null) };
        if (dlg.ShowDialog(this) != true) return;
        await Vm.OpenProjectAsync(dlg.FileName);
    }

    private void Save_Click(object sender, RoutedEventArgs e) => SaveProject(false);
    private void SaveAs_Click(object sender, RoutedEventArgs e) => SaveProject(true);

    private bool SaveProject(bool saveAs)
    {
        var path = Vm.ProjectPath;
        if (saveAs || string.IsNullOrEmpty(path))
        {
            var name = Vm.Sequence.FirstOrDefault()?.Animation is string a && Vm.Project.Target != null ? $"{a}_to_{Vm.Project.Target.Name}.arproj" : "project.arproj";
            var dlg = new SaveFileDialog { Title = "Save project", Filter = "AutoRetargetter project (*.arproj)|*.arproj", FileName = path != null ? Path.GetFileName(path) : name, InitialDirectory = ExistingFolder(mSettings.LastProjectFolder, null) };
            if (dlg.ShowDialog(this) != true) return false;
            path = dlg.FileName;
        }
        return Vm.SaveProject(path);
    }

    private void RecentMenu_SubmenuOpened(object sender, RoutedEventArgs e)
    {
        RecentMenu.Items.Clear();
        if (mSettings.RecentProjects.Count == 0) { RecentMenu.Items.Add(new MenuItem { Header = "(empty)", IsEnabled = false }); return; }
        foreach (var p in mSettings.RecentProjects)
        {
            var mi = new MenuItem { Header = p.Replace("_", "__"), IsEnabled = File.Exists(p) };
            mi.Click += async (_, _) => { if (ConfirmDiscard()) await Vm.OpenProjectAsync(p); };
            RecentMenu.Items.Add(mi);
        }
    }

    private void Exit_Click(object sender, RoutedEventArgs e) => Close();

    // ------------------------------------------------------------------ settings / help

    private void SekiroFolder_Click(object sender, RoutedEventArgs e)
    {
        var f = BrowseFolder("Sekiro game folder (contains oo2core_6_win64.dll)", mSettings.SekiroFolder);
        if (f == null) return;
        mSettings.SekiroFolder = f;
        mSettings.ApplyOodle();
        mSettings.Save();
        Vm.OodleStatus = AppSettings.OodleStatus;
        Vm.LogInfo($"Sekiro folder: {f} · {AppSettings.OodleStatus}");
    }

    private void OpenSettingsFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(AppSettings.Folder);
            Process.Start(new ProcessStartInfo("explorer.exe", AppSettings.Folder) { UseShellExecute = true });
        }
        catch (Exception ex) { Vm.LogError(ex.Message); }
    }

    private void Shortcuts_Click(object sender, RoutedEventArgs e) => new ShortcutsWindow { Owner = this }.ShowDialog();

    private void About_Click(object sender, RoutedEventArgs e) =>
        MessageBox.Show(this, "AutoRetargetter\nRetargets Sekiro (Havok 2016) animations between characters.\n\nHavok tagfile IO: SoulsAssetPipeline (GPL-3.0).",
            "About AutoRetargetter", MessageBoxButton.OK, MessageBoxImage.Information);

    private void CopyLog_Click(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText(string.Join(Environment.NewLine, Vm.Log.Select(l => l.ToString()))); }
        catch (Exception ex) { Vm.LogError("Copy failed: " + ex.Message); }
    }
}
