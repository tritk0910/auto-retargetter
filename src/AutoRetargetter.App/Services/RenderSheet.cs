using System.IO;
using System.Numerics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AutoRetargetter.App.ViewModels;
using AutoRetargetter.App.Viewport;

namespace AutoRetargetter.App.Services;

/// <summary>
/// Debug aid: <c>--render &lt;source&gt; &lt;target&gt; &lt;anim&gt; &lt;baseAnim&gt; &lt;out.png&gt; [--frames N] [--yaw deg] [--tile WxH] [--project p.arproj]</c>
/// retargets one animation with the app's view-model (or opens a project) and writes a contact sheet of
/// N frames (source and target side by side, in place).
/// </summary>
public static class RenderSheet
{
    public static int Run(string[] args)
    {
        int frames = 8, W = 480, H = 400;
        float yaw = 180;
        string project = null;
        var pos = new List<string>();
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--frames" && i + 1 < args.Length) frames = int.Parse(args[++i]);
            else if (args[i] == "--yaw" && i + 1 < args.Length) yaw = float.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture);
            else if (args[i] == "--project" && i + 1 < args.Length) project = args[++i];
            else if (args[i] == "--tile" && i + 1 < args.Length) { var t = args[++i].Split('x'); W = int.Parse(t[0]); H = int.Parse(t[1]); }
            else pos.Add(args[i]);
        }
        if (project == null && pos.Count < 5 || project != null && pos.Count < 1)
        {
            Console.WriteLine("usage: --render <source> <target> <anim> <baseAnim> <out.png> [--frames N] [--yaw deg]  |  --render <out.png> --project p.arproj");
            return 2;
        }
        string png = project != null ? pos[0] : pos[4];

        var settings = new AppSettings();
        settings.ApplyOodle();
        var vm = new MainViewModel(settings) { AutoRebuild = false };
        vm.LogAdded += e => { if (e.Level.ToString() != "Info") Console.WriteLine($"  log {e.Level,-7} {e.Message}"); };
        Task.Run(async () =>
        {
            if (project != null) await vm.OpenProjectAsync(project);
            else
            {
                await vm.LoadCharacterAsync(true, pos[0]);
                await vm.LoadCharacterAsync(false, pos[1]);
                vm.SelectedSourceAnimation = pos[2];
                vm.BaseAnimation = pos[3];
            }
            await Task.WhenAll(vm.Sources.Select(s => s.ModelTask ?? Task.CompletedTask).Append(vm.Target.ModelTask ?? Task.CompletedTask));
            await vm.RebuildPreviewAsync();
        }).GetAwaiter().GetResult();
        if (vm.RetargetedClip == null) { Console.WriteLine("[render] no preview: " + vm.PreviewInfo); return 1; }
        Console.WriteLine($"[render] {vm.PreviewInfo}");

        vm.ShowSource = true;
        vm.ApplyRootMotion = false;
        string dir = Path.GetDirectoryName(Path.GetFullPath(png));
        Directory.CreateDirectory(dir);
        var tiles = new List<(string Path, int Frame)>();
        for (int i = 0; i < frames; i++)
        {
            int f = frames == 1 ? 0 : (int)MathF.Round(i * (vm.FrameCount - 1) / (float)(frames - 1));
            vm.CurrentFrame = f;
            var scene = new ViewportScene();
            vm.FillScene(scene);
            var (min, max) = vm.SceneBounds(scene);
            scene.Camera.Yaw = yaw * MathF.PI / 180;
            scene.Camera.Pitch = 0.12f;
            scene.Camera.Frame(min, max);
            var tile = Path.Combine(dir, $"{Path.GetFileNameWithoutExtension(png)}_f{f:000}.png");
            OffscreenRenderer.RenderToPng(scene, W, H, tile);
            tiles.Add((tile, f));
        }

        // Contact sheet: 4 per row with the frame number.
        int cols = Math.Min(4, tiles.Count), rows = (tiles.Count + cols - 1) / cols;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var face = new Typeface("Consolas");
            for (int i = 0; i < tiles.Count; i++)
            {
                var img = new BitmapImage();
                img.BeginInit();
                img.CacheOption = BitmapCacheOption.OnLoad;
                img.UriSource = new Uri(tiles[i].Path);
                img.EndInit();
                var r = new Rect(i % cols * W, i / cols * H, W, H);
                dc.DrawImage(img, r);
                dc.DrawText(new FormattedText($"frame {tiles[i].Frame}", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, 16, Brushes.White, 1.0),
                    new Point(r.X + 8, r.Y + 6));
            }
        }
        var bmp = new RenderTargetBitmap(cols * W, rows * H, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(visual);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using (var fs = File.Create(png)) enc.Save(fs);
        foreach (var t in tiles) File.Delete(t.Path);
        Console.WriteLine($"[render] {Path.GetFullPath(png)}");
        return 0;
    }
}
