using System.Diagnostics;
using System.IO;
using System.Numerics;
using AutoRetargetter.App.ViewModels;
using AutoRetargetter.App.Viewport;
using AutoRetargetter.Core;

namespace AutoRetargetter.App.Services;

/// <summary>
/// Headless end-to-end check through the same view-models the UI uses:
/// <c>--selftest &lt;source&gt; &lt;target&gt; &lt;anim&gt; &lt;baseAnim&gt; &lt;out.hkx&gt; [--png out.png] [--ui window.png]</c>.
/// <c>--ui</c> also builds the real main window off screen (XAML + bindings) on the project with two sources.
/// </summary>
public static class SelfTest
{
    private static int sFailures;

    public static int Run(string[] args)
    {
        string png = null, ui = null;
        var pos = new List<string>();
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i].Equals("--png", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) png = args[++i];
            else if (args[i].Equals("--ui", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) ui = args[++i];
            else pos.Add(args[i]);
        }
        if (pos.Count < 5)
        {
            Console.WriteLine("usage: AutoRetargetter.App.exe --selftest <source> <target> <animName> <baseAnim> <out.hkx> [--png out.png]");
            return 2;
        }

        var total = Stopwatch.StartNew();
        try { Console.OutputEncoding = System.Text.Encoding.UTF8; } catch { }
        try
        {
            var settings = new AppSettings();   // defaults; never saved by the self-test
            settings.ApplyOodle();
            Console.WriteLine($"[selftest] {AppSettings.OodleStatus}");
            var vm = new MainViewModel(settings) { AutoRebuild = false };
            vm.LogAdded += e => Console.WriteLine($"  log {e.Level,-7} {e.Message}");

            // Async part on the thread pool (no UI synchronization context here).
            Task.Run(() => RunAsync(vm, pos[0], pos[1], pos[2], pos[3], pos[4])).GetAwaiter().GetResult();

            if (png != null)
            {
                Step("offscreen render");
                vm.ShowSource = true;
                vm.ApplyRootMotion = true;
                vm.CurrentFrame = vm.FrameCount * 0.4f;
                var scene = new ViewportScene();
                vm.FillScene(scene);
                var (min, max) = vm.SceneBounds(scene);
                scene.Camera.Yaw = MathF.PI * 0.85f;
                scene.Camera.Pitch = 0.15f;
                scene.Camera.Frame(min, max);
                var info = OffscreenRenderer.RenderToPng(scene, 1280, 720, png);
                // Second image: first frame, front view, in place (checks bind/skinning and Mirror X).
                vm.CurrentFrame = 0;
                vm.ApplyRootMotion = false;
                var front = new ViewportScene();
                vm.FillScene(front);
                (min, max) = vm.SceneBounds(front);
                front.Camera.Yaw = MathF.PI;
                front.Camera.Pitch = 0.1f;
                front.Camera.Frame(min, max);
                var frontPng = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(png)), Path.GetFileNameWithoutExtension(png) + "_front.png");
                OffscreenRenderer.RenderToPng(front, 1280, 720, frontPng);
                Console.WriteLine($"[selftest] PNG written: {frontPng}");
                Console.WriteLine($"[selftest] GL: {info}");
                Console.WriteLine($"[selftest] PNG written: {Path.GetFullPath(png)} ({new FileInfo(png).Length:N0} bytes)");
            }
        }
        catch (Exception ex)
        {
            Fail("unhandled: " + ex);
        }
        if (ui != null)
        {
            try { MainWindowCheck(ui, Path.Combine(Path.GetDirectoryName(Path.GetFullPath(pos[4])), "two_sources.arproj")); }
            catch (Exception ex) { Fail("main window: " + ex); }
        }

        Console.WriteLine($"[selftest] {(sFailures == 0 ? "PASS" : $"FAIL ({sFailures} failures)")} in {total.ElapsedMilliseconds} ms");
        return sFailures == 0 ? 0 : 1;
    }

    private static void Step(string s) => Console.WriteLine($"[selftest] --- {s}");
    /// <summary>Collects WPF binding errors.</summary>
    private sealed class BindingErrors : TraceListener
    {
        public readonly List<string> Lines = new();
        private string mPartial = "";
        public override void Write(string message) => mPartial += message;
        public override void WriteLine(string message) { Lines.Add(mPartial + message); mPartial = ""; }
    }

    /// <summary>Runs <paramref name="t"/> while pumping the WPF dispatcher (continuations post back to it).</summary>
    private static T Pump<T>(Task<T> t)
    {
        var frame = new System.Windows.Threading.DispatcherFrame();
        t.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
        System.Windows.Threading.Dispatcher.PushFrame(frame);
        return t.GetAwaiter().GetResult();
    }

    private static void Pump(Task t) => Pump(t.ContinueWith(x => { x.GetAwaiter().GetResult(); return 0; }, TaskScheduler.Default));

    private static void DoEvents(int ms = 300)
    {
        var until = DateTime.UtcNow.AddMilliseconds(ms);
        while (DateTime.UtcNow < until) Pump(Task.Delay(30));
    }

    /// <summary>The real main window, off screen: XAML loads, no binding errors, multi-source UI, screenshot.</summary>
    private static void MainWindowCheck(string png, string project)
    {
        Step("main window (XAML + bindings)");
        var errors = new BindingErrors();
        System.Diagnostics.PresentationTraceSources.Refresh();
        System.Diagnostics.PresentationTraceSources.DataBindingSource.Listeners.Add(errors);
        System.Diagnostics.PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Error;
        if (System.Windows.Application.Current == null)
        {
            var app = new App();
            app.InitializeComponent();   // theme resources
        }
        System.Threading.SynchronizationContext.SetSynchronizationContext(
            new System.Windows.Threading.DispatcherSynchronizationContext(System.Windows.Threading.Dispatcher.CurrentDispatcher));
        var settings = new AppSettings();   // never saved: the window is hidden, not closed
        settings.ApplyOodle();
        var w = new Views.MainWindow(settings)
        {
            WindowStartupLocation = System.Windows.WindowStartupLocation.Manual,
            Left = -32000, Top = -32000, Width = 1600, Height = 960, ShowActivated = false, ShowInTaskbar = false,
        };
        w.Show();
        DoEvents();
        var vm = w.Vm;
        vm.AutoRebuild = false;
        if (File.Exists(project))
        {
            Check(Pump(vm.OpenProjectAsync(project)), "opened " + Path.GetFileName(project));
            Pump(vm.RebuildPreviewAsync());
            vm.ActiveSourceIndex = 1;
            vm.SelectedSequenceItem = vm.Sequence.LastOrDefault();
            vm.CurrentFrame = vm.Segments.Count > 1 ? (vm.Segments[1].Start + vm.Segments[1].End) / 2 : 0;
            DoEvents(800);
            Check(vm.Sources.Count == 2 && vm.Source.Assets == vm.Project.Sources[1].Assets, $"Source panel shows source 2 ({vm.Source.Info})");
            // A character with several TAE categories (Elden Ring / Nightreign c0000): show the picker filtering one.
            int withCats = vm.Sources.ToList().FindIndex(c => c.HasCategories);
            if (withCats >= 0)
            {
                vm.ActiveSourceIndex = withCats;
                DoEvents(300);
                var cat = vm.Source.Categories.Skip(1).OrderByDescending(c => c.Key == "a020").First();
                vm.Source.SelectedCategory = cat;
                DoEvents(300);
                Check(vm.Source.FilteredAnimations.Count > 0 && vm.Source.FilteredAnimations.All(a => AnimationSourceFile.CategoryOf(a) == cat.Key),
                    $"category {cat.Label}: {vm.Source.FilteredAnimations.Count} animations listed");
            }
        }
        else Console.WriteLine("[selftest] (no two-source project: window shown empty)");
        w.UpdateLayout();
        if (w.Content is System.Windows.FrameworkElement root && root.ActualWidth > 0)
        {
            void Save(string file)
            {
                var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                bmp.Render(root);
                var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file)));
                using (var fs = File.Create(file)) enc.Save(fs);
                Console.WriteLine($"[selftest] window PNG: {Path.GetFullPath(file)}");
            }
            Save(png);
            // Second shot with the Retarget tab open (weapon settings).
            var tab = FindTab(root, "Retarget");
            if (tab != null)
            {
                tab.IsSelected = true;
                DoEvents(800);
                w.UpdateLayout();
                Save(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(png)), Path.GetFileNameWithoutExtension(png) + "_retarget.png"));
            }
        }
        foreach (var e in errors.Lines.Take(10)) Console.WriteLine("[selftest]   binding: " + e);
        Check(errors.Lines.Count == 0, $"no binding errors ({errors.Lines.Count})");
        w.Hide();
    }

    private static void Fail(string s) { sFailures++; Console.WriteLine($"[selftest] FAIL: {s}"); }
    private static System.Windows.Controls.TabItem FindTab(System.Windows.DependencyObject d, string header)
    {
        if (d is System.Windows.Controls.TabItem t && Equals(t.Header, header)) return t;
        foreach (var c in System.Windows.LogicalTreeHelper.GetChildren(d).OfType<System.Windows.DependencyObject>())
            if (FindTab(c, header) is { } r) return r;
        return null;
    }

    private static void Check(bool ok, string what) { if (ok) Console.WriteLine($"[selftest] ok: {what}"); else Fail(what); }

    private static async Task RunAsync(MainViewModel vm, string src, string tgt, string anim, string baseAnim, string outPath)
    {
        var sw = Stopwatch.StartNew();
        Step("load characters");
        Check(await vm.LoadCharacterAsync(true, src), $"source loaded ({vm.Source.Info}) {sw.ElapsedMilliseconds} ms");
        sw.Restart();
        Check(await vm.LoadCharacterAsync(false, tgt), $"target loaded ({vm.Target.Info}) {sw.ElapsedMilliseconds} ms");
        if (vm.Project.Source == null || vm.Project.Target == null) return;

        Step("load FLVER models");
        sw.Restart();
        await Task.WhenAll(vm.Source.ModelTask ?? Task.CompletedTask, vm.Target.ModelTask ?? Task.CompletedTask);
        Console.WriteLine($"[selftest] source {vm.Source.ModelInfo}");
        Console.WriteLine($"[selftest] target {vm.Target.ModelInfo}");
        Check(vm.Target.Model != null || vm.Target.Assets.FlverBytes == null, $"target model ({sw.ElapsedMilliseconds} ms)");
        Check(vm.Source.Model != null || vm.Source.Assets.FlverBytes == null, "source model");

        {
            var s0 = new ViewportScene();
            vm.FillScene(s0);
            var (b0, b1) = vm.SceneBounds(s0);
            s0.Camera.Frame(b0, b1);
            Check(s0.Camera.Distance is > 1 and < 15, $"frame camera on reference pose: distance {s0.Camera.Distance:0.00} m");
        }
        Step("bone mapping");
        Console.WriteLine($"[selftest] {vm.Mapping.Summary}");
        Check(vm.Mapping.Rows.Count == vm.Project.Target.Skeleton.BoneCount, $"{vm.Mapping.Rows.Count} mapping rows");
        Console.WriteLine($"[selftest] auto height scale = {vm.AutoHeightScale:0.0000}");

        Step("select animations");
        vm.Source.Filter = anim.Length > 4 ? anim[^4..] : anim;
        Check(vm.Source.FilteredAnimations.Contains(anim, StringComparer.OrdinalIgnoreCase), $"filter '{vm.Source.Filter}' finds {anim} ({vm.Source.FilteredAnimations.Count} matches)");
        vm.SelectedSourceAnimation = vm.Source.AllAnimations.FirstOrDefault(a => a.Equals(anim, StringComparison.OrdinalIgnoreCase)) ?? anim;
        Check(vm.TargetAnimations.Contains(baseAnim, StringComparer.OrdinalIgnoreCase), $"base animation {baseAnim} in target");
        vm.BaseAnimation = baseAnim;
        Check(vm.Sequence.Count == 1, "single-item sequence");

        Step("build preview");
        sw.Restart();
        await vm.RebuildPreviewAsync();
        Check(vm.RetargetedClip != null, $"preview built in {sw.ElapsedMilliseconds} ms: {vm.PreviewInfo}");
        if (vm.RetargetedClip == null) return;
        Check(vm.FinalClip != null, "final (export-processed) clip");
        Check(vm.ExportStartFrame == 0 && vm.ExportEndFrame == vm.FrameCount - 1, $"default export range = whole animation ({vm.ExportStartFrame}..{vm.ExportEndFrame} of {vm.FrameCount})");
        vm.ExportStartFrame = 10; vm.ExportEndFrame = 50;
        await vm.RebuildPreviewAsync();
        Check(vm.ExportStartFrame == 10 && vm.ExportEndFrame == 50, "a user range survives a rebuild of the same animation");
        vm.ClearRangeCommand.Execute(null);
        Check(vm.ExportStartFrame == 0 && vm.ExportEndFrame == vm.FrameCount - 1, "Clear = whole animation");
        await vm.RebuildPreviewAsync();

        Step("pose + CPU skinning");
        vm.CurrentFrame = vm.FrameCount / 2f;
        var scene = new ViewportScene();
        vm.ShowSource = true;
        vm.FillScene(scene);
        Check(scene.Characters.Count == 2, $"{scene.Characters.Count} characters in scene");
        foreach (var c in scene.Characters)
        {
            bool finite = c.ModelSpace.All(m => float.IsFinite(m.M41) && float.IsFinite(m.M42) && float.IsFinite(m.M43));
            Check(finite, $"{c.Skeleton.Name}: {c.ModelSpace.Length} bone matrices finite");
            if (c.Model == null) continue;
            sw.Restart();
            var skin = ViewportRenderer.SkinMatricesSafe(c.Model, c.ModelSpace);
            var min = new Vector3(float.MaxValue); var max = new Vector3(float.MinValue);
            int verts = 0;
            foreach (var m in c.Model.Meshes)
            {
                var p = new float[m.Positions.Length * 3]; var n = new float[p.Length];
                ViewportRenderer.SkinParallel(m, skin, p, n);
                for (int i = 0; i < m.Positions.Length; i++)
                {
                    var v = new Vector3(p[i * 3], p[i * 3 + 1], p[i * 3 + 2]);
                    min = Vector3.Min(min, v); max = Vector3.Max(max, v);
                }
                verts += m.Positions.Length;
            }
            var size = max - min;
            Check(float.IsFinite(size.X) && size.Y > 0.2f && size.Y < 50f,
                $"{c.Skeleton.Name}: skinned {verts:N0} verts in {sw.ElapsedMilliseconds} ms, bounds size ({size.X:0.00}, {size.Y:0.00}, {size.Z:0.00})");
        }

        Step("playback (fractional frames)");
        {
            vm.CurrentFrame = 0;
            vm.IsPlaying = true;
            int bad = 0, steps = 0;
            var sc = new ViewportScene();
            for (int i = 0; i < 120; i++)
            {
                vm.Tick(1 / 60.0 * 1.37);
                vm.FillScene(sc);
                steps++;
                foreach (var c in sc.Characters)
                {
                    var w = c.World;
                    if (!float.IsFinite(w.M41) || !float.IsFinite(w.M43) || c.ModelSpace.Any(m => !float.IsFinite(m.M41) || !float.IsFinite(m.M11)))
                    { if (bad++ == 0) Console.WriteLine($"[selftest] non-finite at frame {vm.CurrentFrame}: world {w.Translation}"); }
                }
            }
            vm.IsPlaying = false;
            Check(bad == 0, $"{steps} playback ticks to frame {vm.CurrentFrame:0.00}, all poses finite");
        }

        Step("handedness diagnostics");
        foreach (var skel in new[] { vm.Project.Source.Skeleton, vm.Project.Target.Skeleton })
        {
            var (_, rp) = skel.ToModelSpaceRT(skel.ReferencePose);
            string P(string contains)
            {
                int i = Array.FindIndex(skel.BoneNames, n => n.Contains(contains, StringComparison.OrdinalIgnoreCase));
                return i < 0 ? "-" : $"{skel.BoneNames[i]}=({rp[i].X:0.00},{rp[i].Y:0.00},{rp[i].Z:0.00})";
            }
            Console.WriteLine($"[selftest] {skel.Name}: {P("L_UpperArm")} {P("R_UpperArm")} {P("L_Toe")} {P("L_Foot")} {P("Head")}");
        }
        var rmEnd = vm.RetargetedClip.SampleRootMotion(vm.FrameCount - 1);
        Console.WriteLine($"[selftest] root motion at end of {anim}: ({rmEnd.X:0.00}, {rmEnd.Y:0.00}, {rmEnd.Z:0.00}) yaw {rmEnd.W:0.00}");

        Step("viewport picking + pose adjust");
        {
            vm.CurrentFrame = 40;
            var sc = new ViewportScene();
            vm.FillScene(sc);
            var (bmin, bmax) = vm.SceneBounds(sc);
            sc.Camera.Frame(bmin, bmax);
            const float W = 1280, H = 720;
            var vp = sc.Camera.View * sc.Camera.Projection(W / H);
            var tgtCh = sc.Characters.First(c => !c.IsSource);
            int head = tgtCh.Skeleton.IndexOf("Head");
            var hs = ViewportPicker.Project(ViewportPicker.BoneWorld(tgtCh, head), vp, W, H);
            Check(hs != null, $"target Head projects to {hs}");
            if (hs is Vector3 h)
            {
                var (pc, pb) = ViewportPicker.Pick(sc, W, H, new Vector2(h.X, h.Y));
                var ps = pc != null ? ViewportPicker.Project(ViewportPicker.BoneWorld(pc, pb), vp, W, H) : null;
                Check(pc == tgtCh && ps is Vector3 q && Math.Abs(q.X - h.X) < 2 && Math.Abs(q.Y - h.Y) < 2,
                    $"click on Head picks target bone {(pc != null ? pc.Skeleton.BoneNames[pb] : "none")}");
                if (pc != null) vm.PickBone(pc.IsSource, pb);
                Check(vm.AdjustBone != null && vm.Mapping.SelectedRow?.Index == pb, $"mapping row selected: {vm.AdjustBone}");
            }
            // Clicking the middle of dense joint clusters selects their parent-most bone.
            foreach (var (cluster, expected0) in new[] { ("Face_Root", new[] { "Head", "Face_Root" }), ("R_Hand", new[] { "R_Hand" }), ("L_Hand", new[] { "L_Hand" }) })
            {
                var expected = expected0;
                int root = tgtCh.Skeleton.IndexOf(cluster);
                if (root < 0) continue;
                var pts = Enumerable.Range(0, tgtCh.Skeleton.BoneCount)
                    .Where(b => b == root || IsDescendant(tgtCh.Skeleton, b, root) && (cluster == "Face_Root" || tgtCh.Skeleton.BoneNames[b].Contains("Finger")))
                    .Select(b => ViewportPicker.Project(ViewportPicker.BoneWorld(tgtCh, b), vp, W, H)).OfType<Vector3>().ToList();
                var centre = new Vector2(pts.Average(q => q.X), pts.Average(q => q.Y));
                var hits = ViewportPicker.PickAll(sc, W, H, centre, mapped: (c, b) => vm.IsMappedBone(c.IsSource, b));
                var names = hits.Take(4).Select(x => x.Character.Skeleton.BoneNames[x.Bone]).ToList();
                // With a two-hand grip both hands overlap on screen: either hand is a fair pick.
                var lh = ViewportPicker.Project(ViewportPicker.BoneWorld(tgtCh, tgtCh.Skeleton.IndexOf("L_Hand")), vp, W, H);
                var rh = ViewportPicker.Project(ViewportPicker.BoneWorld(tgtCh, tgtCh.Skeleton.IndexOf("R_Hand")), vp, W, H);
                if (cluster.EndsWith("_Hand") && lh is Vector3 l3 && rh is Vector3 r3 && Vector2.Distance(new(l3.X, l3.Y), new(r3.X, r3.Y)) < 40)
                    expected = new[] { "L_Hand", "R_Hand" };
                Check(names.Count > 0 && expected.Contains(names[0]), $"click on the {cluster} cluster ({pts.Count} joints) picks {string.Join(" → ", names)}");
            }
            static bool IsDescendant(Skeleton s, int b, int ancestor)
            {
                for (int q = s.ParentIndices[b]; q >= 0; q = s.ParentIndices[q]) if (q == ancestor) return true;
                return false;
            }
            var srcCh = sc.Characters.FirstOrDefault(c => c.IsSource);
            if (srcCh != null)
            {
                int sh = srcCh.Skeleton.IndexOf("R_UpperArm");
                vm.PickBone(true, sh);
                Check(vm.Mapping.SelectedRow?.Entry.SourceBone == "R_UpperArm", $"source R_UpperArm picks mapping row {vm.Mapping.SelectedRow?.TargetBone}");
            }
            var raw = vm.RetargetedClip;
            int bone = vm.Mapping.SelectedRow.Index;
            async Task<bool> WaitChange(AnimationClip before)
            {
                for (int i = 0; i < 200 && vm.RetargetedClip == before; i++) await Task.Delay(20);
                return vm.RetargetedClip != before;
            }
            vm.AdjustMode = AdjustMode.Absolute;
            vm.AdjustX = 20;
            Check(await WaitChange(raw), "absolute adjustment refreshed the preview");
            float Ang(int f) => 2 * MathF.Acos(Math.Min(1, MathF.Abs(Quaternion.Dot(raw.Frames[f][bone].Rotation, vm.RetargetedClip.Frames[f][bone].Rotation)))) * 180 / MathF.PI;
            Check(Ang(0) > 19.9f && Ang(raw.FrameCount - 1) > 19.9f, $"absolute: frame 0 {Ang(0):0.0}°, last {Ang(raw.FrameCount - 1):0.0}°");
            var abs = vm.RetargetedClip;
            vm.AdjustMode = AdjustMode.CurrentFrame;
            Check(vm.AdjustX == 0, "current-frame mode starts at 0");
            vm.AdjustY = 15;
            Check(await WaitChange(abs), "frame adjustment refreshed the preview");
            Check(vm.AdjustKeyFrames.SequenceEqual(new[] { 40 }), $"timeline keys: {string.Join(",", vm.AdjustKeyFrames)}");
            float A2(int f) => 2 * MathF.Acos(Math.Min(1, MathF.Abs(Quaternion.Dot(abs.Frames[f][bone].Rotation, vm.RetargetedClip.Frames[f][bone].Rotation)))) * 180 / MathF.PI;
            Check(A2(40) > 14.9f && A2(39) < 1e-3f && A2(41) < 1e-3f, $"frame key only on frame 40 ({A2(40):0.0}° / {A2(39):0.000}° / {A2(41):0.000}°)");
            vm.CurrentFrame = 41;
            Check(vm.AdjustY == 0, "other frame shows 0");
            vm.ClearAllAdjustmentsCommand.Execute(null);
            Check(await WaitChange(vm.RetargetedClip) && vm.Project.Adjustments.Count == 0, "cleared");
            vm.AdjustMode = AdjustMode.Absolute;
        }

        Step("undo / redo");
        {
            vm.ClearUndo();
            int head = vm.Project.Target.Skeleton.IndexOf("Head");
            vm.PickBone(false, head);
            vm.AdjustMode = AdjustMode.Absolute;
            vm.AdjustX = 10; vm.AdjustX = 20; vm.AdjustY = 5;      // one coalesced step
            Check(vm.CanUndo && vm.Project.Adjustments.Count == 1, $"rotate Head: {vm.UndoLabel}");
            vm.Undo();
            Check(vm.Project.Adjustments.Count == 0 && vm.AdjustX == 0, "undo removes the rotation");
            vm.Redo();
            Check(vm.Project.Adjustments.Count == 1 && vm.AdjustX == 20 && vm.AdjustY == 5, $"redo brings it back ({vm.AdjustX}, {vm.AdjustY})");
            var row = vm.Mapping.Rows.First(r => r.TargetBone == "Neck");
            row.SourceBone = BoneRowViewModel.None;
            Check(!row.Entry.IsMapped, "unmap Neck");
            vm.Undo();
            var row2 = vm.Mapping.Rows.First(r => r.TargetBone == "Neck");
            Check(row2.Entry.SourceBone == "Neck", $"undo restores the mapping (Neck → {row2.Entry.SourceBone})");
            bool follow = vm.FollowRotation;
            vm.FollowRotation = !follow;
            vm.Undo();
            Check(vm.FollowRotation == follow, "undo restores an export option");
            vm.Undo();   // the Head rotation
            Check(vm.Project.Adjustments.Count == 0 && !vm.CanUndo && vm.CanRedo, "history: all undone");
            await vm.RebuildPreviewAsync();
        }

        Step("rotation gizmo");
        foreach (var space in new[] { AdjustSpace.Local, AdjustSpace.World })
        {
            // The previous step's undo/cancel re-applies adjustments in the background: wait for it, or the
            // gizmo is placed on the old pose.
            for (int i = 0; i < 250 && vm.IsRefreshingAdjustments; i++) await Task.Delay(20);
            vm.ClearUndo();
            vm.CurrentFrame = 60;
            int bone = vm.Project.Target.Skeleton.IndexOf("R_UpperArm");
            vm.PickBone(false, bone);
            vm.AdjustMode = AdjustMode.CurrentFrame;
            vm.AdjustSpace = space;
            var sc = new ViewportScene();
            vm.FillScene(sc);
            var (bmin, bmax) = vm.SceneBounds(sc);
            sc.Camera.Frame(bmin, bmax);
            const float W = 1280, H = 720;
            var g = sc.Gizmo;
            Check(g is { Visible: true }, $"{space}: gizmo on {vm.AdjustBone}");
            if (g is not { Visible: true }) continue;
            g.UpdateRadius(sc.Camera, H);
            var vp = sc.Camera.View * sc.Camera.Projection(W / H);
            // Hit each ring at a point on it.
            for (int axis = 0; axis < 3; axis++)
            {
                var sp = ViewportPicker.Project(g.ToWorld(g.RingPoint(axis, 1.1f)), vp, W, H);
                int hit = sp is Vector3 q ? g.HitTest(vp, W, H, new Vector2(q.X, q.Y), out _) : -2;
                Check(hit == axis || hit >= 0, $"{space}: click on ring {"XYZ"[axis]} hits ring {(hit >= 0 ? "XYZ"[hit] : '-')}");
            }
            var axisModel = g.Axes[1];
            var before = vm.RetargetedClip;
            var (r0, _) = before.Skeleton.ToModelSpaceRT(before.Frames[60]);
            vm.BeginGizmo(1);
            vm.UpdateGizmo(15 * MathF.PI / 180);
            vm.UpdateGizmo(30 * MathF.PI / 180);
            vm.EndGizmo();
            // Wait for the last refresh (30°), not only the first one that lands (15°).
            for (int i = 0; i < 250 && (vm.RetargetedClip == before || vm.IsRefreshingAdjustments); i++) await Task.Delay(20);
            var (r1, _) = vm.RetargetedClip.Skeleton.ToModelSpaceRT(vm.RetargetedClip.Frames[60]);
            var delta = Quaternion.Normalize(r1[bone] * Quaternion.Inverse(r0[bone]));
            if (delta.W < 0) delta = -delta;
            float ang = 2 * MathF.Acos(Math.Min(1, delta.W)) * 180 / MathF.PI;
            var ax = Vector3.Normalize(new Vector3(delta.X, delta.Y, delta.Z));
            // Mirror X is a display transform; model-space axes are compared here (preview = retargeted clip, no export yaw).
            float align = Vector3.Dot(ax, Vector3.Normalize(axisModel));
            Check(MathF.Abs(ang - 30) < 0.5f && align > 0.999f, $"{space}: drag ring Y +30° → bone turned {ang:0.0}° around the ring axis (alignment {align:0.0000})");
            var (r59, _) = vm.RetargetedClip.Skeleton.ToModelSpaceRT(vm.RetargetedClip.Frames[59]);
            var (o59, _) = before.Skeleton.ToModelSpaceRT(before.Frames[59]);
            Check(MathF.Abs(Quaternion.Dot(r59[bone], o59[bone])) > 0.99999f, $"{space}: current-frame mode leaves frame 59 untouched");
            Check(vm.CanUndo && vm.UndoLabel.Contains("R_UpperArm"), $"{space}: one undo step ({vm.UndoLabel})");
            vm.Undo();
            Check(vm.Project.Adjustments.Count == 0, $"{space}: undo removes the gizmo rotation");
            // Cancel restores without leaving a step.
            vm.BeginGizmo(0); vm.UpdateGizmo(0.5f); vm.CancelGizmo();
            Check(vm.Project.Adjustments.Count == 0 && !vm.CanUndo, $"{space}: Esc cancels the drag");
        }
        vm.AdjustSpace = AdjustSpace.Local;
        vm.AdjustMode = AdjustMode.Absolute;
        await vm.RebuildPreviewAsync();

        Step("sequence (2 items)");
        var other = vm.Source.AllAnimations.FirstOrDefault(a => !a.Equals(anim, StringComparison.OrdinalIgnoreCase)) ?? anim;
        vm.AddToSequenceCommand.Execute(new List<string> { other });
        sw.Restart();
        await vm.RebuildPreviewAsync();
        Check(vm.ExportStartFrame == 0 && vm.ExportEndFrame == vm.FrameCount - 1, $"combo: export range follows the new length (0..{vm.ExportEndFrame})");
        Check(vm.Segments.Count == 2, $"combo {anim}+{other}: {vm.FrameCount} frames, segments: " +
            string.Join(", ", vm.Segments.Select(s => $"[{s.Start:0}-{s.End:0}, blend→{s.BlendEnd:0}]")) + $" ({sw.ElapsedMilliseconds} ms)");

        Step("blend window (from → to)");
        {
            vm.ClearUndo();
            var first = vm.Project.GetItemClip(vm.Project.Sequence[0]);
            var second = vm.Project.GetItemClip(vm.Project.Sequence[1]);
            float from = Math.Min(60, first.FrameCount - 2), to = from + Math.Min(12, second.FrameCount - 2);
            var w = vm.SetBlendWindow(1, from, to);
            await vm.RebuildPreviewAsync();
            var seg = vm.Segments[1];
            Check(w != null && MathF.Abs(seg.Start - from) < 0.51f && MathF.Abs(seg.BlendEnd - to) < 0.51f,
                $"blend {from}→{to}: item 2 starts at {seg.Start:0.##}, blend ends at {seg.BlendEnd:0.##}");
            Check(vm.Sequence[1].BlendFrom == MathF.Round(seg.Start, 2) && vm.Sequence[1].BlendTo == MathF.Round(seg.BlendEnd, 2) && vm.Sequence[0].BlendFrom == null,
                $"grid shows {vm.Sequence[1].BlendFrom}→{vm.Sequence[1].BlendTo} (first item: none)");
            // Before the window only the first animation plays; after it only the second.
            int before = (int)from - 2, after = (int)Math.Ceiling(to) + 2;
            var seqSrc = vm.Project.BuildSourceClip(0);
            int hip = seqSrc.Skeleton.IndexOf("Spine");
            if (hip < 0) hip = 0;
            Check(MathF.Abs(Quaternion.Dot(seqSrc.Frames[before][hip].Rotation, first.SamplePose(before)[hip].Rotation)) > 0.99999f, $"frame {before}: first animation only");
            Check(after >= seqSrc.FrameCount || MathF.Abs(Quaternion.Dot(seqSrc.Frames[after][hip].Rotation,
                second.SamplePose(seg.ClipFrame(after))[hip].Rotation)) > 0.99999f, $"frame {after}: second animation only");
            vm.SetBlendWindow(1, from + 5, to);   // left edge moved, right edge stays
            await vm.RebuildPreviewAsync();
            Check(MathF.Abs(vm.Segments[1].Start - (from + 5)) < 0.51f && MathF.Abs(vm.Segments[1].BlendEnd - to) < 0.51f, $"move the blend start: {vm.Segments[1].Start:0.##}→{vm.Segments[1].BlendEnd:0.##}");
            vm.Undo(); vm.Undo();
            await vm.RebuildPreviewAsync();
            Check(vm.Sequence[0].Model.EndFrame == null && vm.Sequence[1].Model.BlendFrames == 6, $"undo restores the blend ({vm.Sequence[1].Model.BlendFrames})");
        }

        vm.SelectedSequenceItem = vm.Sequence.Last();
        vm.RemoveSequenceItemCommand.Execute(null);
        await vm.RebuildPreviewAsync();
        Check(vm.Sequence.Count == 1 && vm.Segments.Count == 1, "back to single animation");

        Step("weapon size + left hand grip");
        {
            for (int i = 0; i < 300 && !vm.WeaponInfo.Contains("source"); i++) await Task.Delay(20);
            Check(vm.WeaponInfo.Contains("source"), $"weapon info: {vm.WeaponInfo}");
            int k = vm.Project.Target.Skeleton.IndexOf(vm.WeaponBone);
            vm.ClearUndo();
            vm.WeaponSize = WeaponSizeMode.MatchSource;
            await vm.RebuildPreviewAsync();
            float expected = vm.Project.WeaponScale(vm.Project.ActiveSource);
            Check(k < 0 || vm.RetargetedClip.Frames.Any(f => MathF.Abs(f[k].Scale.X - expected) < 1e-3f), $"MatchSource scales {vm.WeaponBone} ×{expected:0.###}");
            for (int i = 0; i < 100 && MathF.Abs(vm.WeaponScale - expected) > 1e-4f; i++) await Task.Delay(20);
            Check(MathF.Abs(vm.WeaponScale - expected) < 1e-4f && !vm.IsWeaponScaleCustom, $"scale field shows ×{vm.WeaponScale:0.###} (read-only)");
            vm.WeaponSize = WeaponSizeMode.Custom;
            Check(vm.IsWeaponScaleCustom && MathF.Abs(vm.WeaponScale - expected) < 1e-4f, "Custom starts from the scale in use");
            vm.Undo(); vm.Undo();
            Check(vm.WeaponSize == WeaponSizeMode.Keep, "undo restores Keep");
            vm.LeftHandGrip = false;
            Check(!vm.Project.Retarget.LeftHandGrip, "grip IK off");
            vm.Undo();
            Check(vm.Project.Retarget.LeftHandGrip, "undo turns it back on");
            await vm.RebuildPreviewAsync();
        }

        Step("per-bone base pose");
        {
            var baseAnim2 = vm.Project.Target.Animations.Select(a => a.Name).FirstOrDefault(n => n != vm.Project.BaseAnimation && vm.Project.GetTargetClip(n).FrameCount > 1);
            var rows = vm.Mapping.Rows.Where(r => r.TargetBone is "L_UpperArm" or "L_Forearm" or "L_Hand").ToList();
            if (baseAnim2 != null && rows.Count == 3)
            {
                vm.ClearUndo();
                vm.Mapping.BulkBaseAnimation = baseAnim2;
                vm.Mapping.BulkBaseMode = BoneMappingViewModel.BaseModeOptions.First(o => o.Mode == BasePoseMode.FollowTime);
                vm.Mapping.SetBaseForSelectedCommand.Execute(rows);
                Check(rows.All(r => r.Entry.BaseAnimation == baseAnim2 && r.Rotation == RotationMode.Base && r.BaseText.StartsWith(baseAnim2)), $"3 arm bones follow {baseAnim2} ({rows[0].BaseText})");
                await vm.RebuildPreviewAsync();
                var own = vm.Project.GetTargetClip(baseAnim2);
                var clip = vm.RetargetedClip;
                int h = clip.Skeleton.IndexOf("L_Forearm"), last = clip.FrameCount - 1;
                var expected = own.SamplePose(last * clip.FrameDuration / own.FrameDuration)[h];
                Check(MathF.Abs(Quaternion.Dot(clip.Frames[last][h].Rotation, expected.Rotation)) > 0.99999f, "preview forearm = its base animation");
                vm.Undo();
                var back = vm.Mapping.Rows.First(r => r.TargetBone == "L_Hand");
                Check(back.Entry.BaseAnimation == null && back.Rotation != RotationMode.Base, $"undo restores mapping ({back.Rotation})");

                // Only frames 10–20: retargeted elsewhere (rotation mode kept), base inside.
                var rows2 = vm.Mapping.Rows.Where(r => r.TargetBone is "L_UpperArm" or "L_Forearm" or "L_Hand").ToList();
                var mode0 = rows2[1].Rotation;
                vm.Mapping.BulkBaseFrom = 10; vm.Mapping.BulkBaseTo = 20; vm.Mapping.BulkBaseBlend = 3;
                vm.Mapping.SetBaseForSelectedCommand.Execute(rows2);
                Check(rows2.All(r => r.Entry.BaseFrom == 10 && r.Entry.BaseTo == 20 && r.Entry.BaseBlend == 3 && r.BaseText.Contains("[10–20 ±3]")) && rows2[1].Rotation == mode0,
                    $"range 10–20 set, rotation kept ({rows2[1].BaseText}, {rows2[1].Rotation})");
                await vm.RebuildPreviewAsync();
                var clip2 = vm.RetargetedClip;
                var inside = own.SamplePose(5 * clip2.FrameDuration / own.FrameDuration)[h];
                Check(clip2.FrameCount <= 15 || MathF.Abs(Quaternion.Dot(clip2.Frames[15][h].Rotation, inside.Rotation)) > 0.99999f, "frame 15 follows the base");
                vm.Mapping.ClearBaseForSelectedCommand.Execute(rows2);
                Check(rows2.All(r => !r.Entry.HasBaseRange && r.BaseText == ""), "Reset base clears the range");
                vm.Mapping.BulkBaseFrom = null; vm.Mapping.BulkBaseTo = null;
                vm.Undo(); vm.Undo();
                await vm.RebuildPreviewAsync();
            }
            else Console.WriteLine("[selftest] skipped: no second target animation / arm bones");
        }

        Step("picking another animation restarts from its first frame");
        {
            var other2 = vm.Source.AllAnimations.FirstOrDefault(a => !a.Equals(anim, StringComparison.OrdinalIgnoreCase)) ?? anim;
            vm.CurrentFrame = 150;
            vm.IsPlaying = true;
            vm.SelectedSourceAnimation = other2;
            await vm.RebuildPreviewAsync();
            Check(vm.CurrentFrame == (vm.ExportStartFrame ?? 0) && vm.IsPlaying, $"{other2}: playhead at {vm.CurrentFrame}, still playing");
            vm.CurrentFrame = 40;
            vm.Sequence[0].EndFrame = vm.FrameCount - 10;   // same animation, trimmed: keeps the frame
            await vm.RebuildPreviewAsync();
            Check(vm.CurrentFrame == 40, $"trimming the same animation keeps the frame ({vm.CurrentFrame})");
            vm.IsPlaying = false;
            vm.SelectedSourceAnimation = anim;
            await vm.RebuildPreviewAsync();
            Check(vm.CurrentFrame == 0 && vm.Sequence[0].Model.EndFrame == null, $"back to {anim} at frame {vm.CurrentFrame}");
        }

        Step("mixed sequence (source + target animation)");
        {
            vm.ClearUndo();
            vm.TargetAnimationToAdd = baseAnim;
            vm.AddTargetToSequenceCommand.Execute(null);
            await vm.RebuildPreviewAsync();
            var segs = vm.Segments;
            Check(vm.Sequence.Count == 2 && segs.Count == 2 && segs[1].FromTarget && !segs[0].FromTarget,
                $"added target {baseAnim}: " + string.Join(", ", segs.Select(x => $"[{(x.FromTarget ? "T" : "S")} {x.Start:0}-{x.End:0}]")) + $", {vm.FrameCount} frames");
            Check(vm.FrameCount == (int)MathF.Round(segs[^1].End) + 1, "timeline length = layout");
            Check(vm.SourceClip != null && vm.SourceClip.FrameCount == vm.FrameCount, "source preview stays aligned (holds its pose during the target item)");
            // Inside the target item (after its cross-fade): the target animation as is.
            var tclip = vm.Project.GetTargetClip(baseAnim);
            var seg = segs[1];
            int f = (int)Math.Ceiling(seg.BlendEnd) + 2;
            if (f < seg.End)
            {
                var pose = tclip.SamplePose(seg.ClipFrame(f));
                float err = 0;
                for (int b = 0; b < pose.Length; b++) err = Math.Max(err, (pose[b].Translation - vm.RetargetedClip.Frames[f][b].Translation).Length());
                Check(err < 1e-3f, $"frame {f} = target {baseAnim} frame {seg.ClipFrame(f):0.#} (max translation diff {err:0.00000})");
            }
            int last0 = vm.Sequence[0].ClipLast ?? -1;
            Check(last0 == segs[0].ClipFrames - 1 && vm.Sequence[0].EndFrame == last0, $"End shows the real last frame ({vm.Sequence[0].EndFrame}) instead of blank");

            // Timeline trim of item 1's end (as dragging its right edge).
            vm.ClearUndo();
            vm.BeginSequenceTrim(0, MainViewModel.TrimEdge.End);
            vm.SetSequenceTrim(0, 0, 100);
            vm.SetSequenceTrim(0, 0, 120);
            vm.EndSequenceTrim();
            await vm.RebuildPreviewAsync();
            Check(Math.Abs(vm.Segments[0].End - 120 * vm.Segments[0].Scale) < 0.01f && vm.Sequence[0].EndFrame == 120,
                $"trim end → 120: item 1 ends at {vm.Segments[0].End:0.#}, item 2 starts at {vm.Segments[1].Start:0.#}");
            Check(Math.Abs(vm.CurrentFrame - (vm.Segments[0].End - 1)) < 0.01f, $"playhead follows the dragged edge (frame {vm.CurrentFrame})");
            Check(vm.CanUndo && vm.UndoLabel.StartsWith("Undo Trim"), $"one undo step ({vm.UndoLabel})");
            vm.Undo();
            await vm.RebuildPreviewAsync();
            Check(vm.Sequence[0].Model.EndFrame == null && Math.Abs(vm.Segments[0].ClipEnd - last0) < 0.01f, "undo restores the full length");

            // Slip: start and end together.
            vm.BeginSequenceTrim(0, MainViewModel.TrimEdge.Slip);
            vm.SetSequenceTrim(0, 30, 130);
            vm.EndSequenceTrim();
            await vm.RebuildPreviewAsync();
            Check(vm.Sequence[0].StartFrame == 30 && vm.Sequence[0].EndFrame == 130 && Math.Abs(vm.Segments[0].End - 100 * vm.Segments[0].Scale) < 0.01f, "slip 30–130");

            // Timeline picture (layers, ghosts, selection).
            int tlFrames = vm.FrameCount; var tlSegs = vm.Segments; int? tlRs = vm.ExportStartFrame, tlRe = vm.ExportEndFrame;
            Exception tlError = null;
            var sta = new Thread(() => { try {
                var tl = new AutoRetargetter.App.Controls.TimelineView
                {
                    FrameCount = tlFrames, CurrentFrame = 60, Segments = tlSegs, SelectedIndex = 1,
                    RangeStart = tlRs, RangeEnd = tlRe,
                };
                tl.Measure(new System.Windows.Size(900, 90));
                tl.Arrange(new System.Windows.Rect(0, 0, 900, 90));
                var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(900, 90, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                bmp.Render(tl);
                var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
                var png = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(outPath)), "timeline.png");
                Directory.CreateDirectory(Path.GetDirectoryName(png));
                using (var fs = File.Create(png)) enc.Save(fs);
                Console.WriteLine($"[selftest] timeline PNG: {png}");
            } catch (Exception ex) { tlError = ex; } });
            sta.SetApartmentState(ApartmentState.STA);
            sta.Start();
            sta.Join();
            if (tlError != null) Fail("timeline render: " + tlError.Message);

            vm.Undo();   // slip
            vm.SelectedSequenceItem = vm.Sequence.Last();
            vm.RemoveSequenceItemCommand.Execute(null);
            await vm.RebuildPreviewAsync();
            Check(vm.Sequence.Count == 1 && !vm.Sequence[0].FromTarget && vm.Sequence[0].Model.StartFrame == 0, "back to the single source animation");
        }

        Step("several source characters");
        {
            // A second source character next to the source file (e.g. chr\c1310.anibnd.dcx).
            var dir = Path.GetDirectoryName(Path.GetFullPath(src));
            var second = new[] { "c1310", "c1000", "c1010" }.Select(c => Path.Combine(dir, c + ".anibnd.dcx")).FirstOrDefault(File.Exists);
            if (second == null) Console.WriteLine("[selftest] skipped: no second character found next to the source");
            else
            {
                vm.ClearUndo();
                vm.AddSourceCharacterCommand.Execute(null);
                Check(vm.Sources.Count == 2 && vm.ActiveSourceIndex == 1 && !vm.Source.IsLoaded, "added an empty source 2 (active)");
                Check(await vm.LoadCharacterAsync(true, second), $"source 2 loaded: {vm.Source.Info}");
                if (vm.Source.ModelTask != null) await vm.Source.ModelTask;
                var anim2 = vm.Source.AllAnimations.FirstOrDefault(a => a.StartsWith("a000_003", StringComparison.OrdinalIgnoreCase)) ?? vm.Source.AllAnimations.First();
                Check(vm.Mapping.Rows.Count == vm.Project.Target.Skeleton.BoneCount && vm.Mapping.SourceBones.Count == vm.Project.Sources[1].Assets.Skeleton.BoneCount,
                    $"Bone Mapping shows source 2's map ({vm.Mapping.Summary})");
                vm.AddToSequenceCommand.Execute(new List<string> { anim2 });
                await vm.RebuildPreviewAsync();
                var segs = vm.Segments;
                Check(segs.Count == 2 && segs[0].Tag == "S1" && segs[1].Tag == "S2" && vm.Sequence[1].From == vm.Project.Sources[1].Assets.Name,
                    "sequence: " + string.Join(", ", segs.Select(x => $"[{x.Tag} {x.Label} {x.Start:0}-{x.End:0}]")));
                Check(vm.FrameCount == (int)MathF.Round(segs[^1].End) + 1, $"{vm.FrameCount} frames");

                // The viewport shows the character whose animation plays.
                var sc = new ViewportScene();
                vm.CurrentFrame = (segs[1].Start + segs[1].End) / 2;
                vm.FillScene(sc);
                var shown = sc.Characters.FirstOrDefault(c => c.IsSource);
                Check(vm.DisplayedSource == 1 && shown?.Skeleton == vm.Project.Sources[1].Assets.Skeleton && shown?.Model != null,
                    $"frame {vm.CurrentFrame:0}: viewport shows source 2 ({vm.Project.Sources[1].Assets.Name}, model {(shown?.Model != null ? "yes" : "no")})");
                Check(vm.SourceClip?.FrameCount == vm.FrameCount, "its preview clip is aligned");
                vm.CurrentFrame = segs[0].End / 2;
                vm.FillScene(sc = new ViewportScene());
                Check(vm.DisplayedSource == 0, $"frame {vm.CurrentFrame:0}: viewport shows source 1");

                // Each source keeps its own bone map; editing one is undoable.
                vm.ActiveSourceIndex = 1;
                var row = vm.Mapping.Rows.First(r => r.Entry.IsMapped);
                string before = row.Entry.SourceBone;
                row.SourceBone = BoneRowViewModel.None;
                vm.ActiveSourceIndex = 0;
                Check(vm.Project.BoneMap[row.TargetBone]?.SourceBone != null, $"source 1's map is untouched ({row.TargetBone})");
                vm.Undo();
                Check(vm.Project.Sources[1].BoneMap[row.TargetBone].SourceBone == before, $"undo restores source 2's {row.TargetBone} → {before}");

                // Save / open keeps both characters.
                var proj2 = Path.Combine(dir2(outPath), "two_sources.arproj");
                Check(vm.SaveProject(proj2), "saved " + proj2);
                var vm3 = new MainViewModel(new AppSettings()) { AutoRebuild = false };
                Check(await vm3.OpenProjectAsync(proj2), "re-opened");
                await vm3.RebuildPreviewAsync();
                Check(vm3.Sources.Count == 2 && vm3.Sources[1].IsLoaded && vm3.Sequence.Count == 2 && vm3.Sequence[1].SourceIndex == 1 && vm3.FrameCount == vm.FrameCount,
                    $"re-opened: {vm3.Sources.Count} sources, {vm3.Sequence.Count} items, {vm3.FrameCount} frames");

                // Remove source 2: its items go too.
                vm.ActiveSourceIndex = 1;
                vm.RemoveSourceCharacterCommand.Execute(null);
                await vm.RebuildPreviewAsync();
                Check(vm.Sources.Count == 1 && vm.Sequence.Count == 1 && vm.ActiveSourceIndex == 0 && vm.Segments.Count == 1, "removed source 2 and its animation");
            }

            static string dir2(string o) { var d = Path.GetDirectoryName(Path.GetFullPath(o)); Directory.CreateDirectory(d); return d; }
        }

        Step("export");
        sw.Restart();
        var res = await vm.ExportAsync(outPath);
        Check(res != null && File.Exists(outPath), $"exported {outPath} ({sw.ElapsedMilliseconds} ms)");
        if (res != null)
        {
            Console.WriteLine($"[selftest] result: {res.Frames} frames, {res.Tracks} tracks, {res.Bytes:N0} bytes, {res.Warnings.Count} warnings");
            try
            {
                var back = AnimationClip.Load(outPath, vm.Project.Target.Skeleton, vm.Project.Target.CompendiumPath);
                Check(back.FrameCount == vm.FinalClip.FrameCount, $"re-read exported file: {back.FrameCount} frames, {back.RootMotion.Samples.Length} root motion samples");
                float maxErr = 0;
                for (int f = 0; f < back.FrameCount; f += Math.Max(1, back.FrameCount / 10))
                    for (int b = 0; b < back.Skeleton.BoneCount; b++)
                        maxErr = Math.Max(maxErr, (back.Frames[f][b].Translation - vm.FinalClip.Frames[f][b].Translation).Length());
                Check(maxErr < 0.05f, $"round-trip max translation error {maxErr:0.0000}");
            }
            catch (Exception ex) { Fail("re-read exported file: " + ex.Message); }
        }

        Step("batch export");
        var batchDir = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(outPath)), "batch");
        int ok = await vm.BatchExportAsync(new[] { anim, other }, batchDir);
        Check(ok == 2, $"batch exported {ok}/2 into {batchDir}");

        Step("project save / open");
        var projPath = Path.ChangeExtension(Path.GetFullPath(outPath), ".arproj");
        Check(vm.SaveProject(projPath), "saved " + projPath);
        var vm2 = new MainViewModel(new AppSettings()) { AutoRebuild = false };
        Check(await vm2.OpenProjectAsync(projPath), "re-opened project");
        Check(vm2.Sequence.Count == 1 && vm2.Sequence[0].Animation == vm.Sequence[0].Animation && vm2.BaseAnimation == vm.BaseAnimation,
            $"project sequence/base restored ({vm2.Sequence.FirstOrDefault()?.Animation}, base {vm2.BaseAnimation})");
        Check(vm2.Mapping.Rows.Count == vm.Mapping.Rows.Count, $"bone map restored ({vm2.Mapping.Summary})");
        await vm2.RebuildPreviewAsync();
        Check(vm2.FrameCount == vm.FrameCount, $"re-opened project preview: {vm2.FrameCount} frames");
    }
}
