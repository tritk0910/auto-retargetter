using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.Desktop;

namespace AutoRetargetter.App.Viewport;

/// <summary>Renders a scene into an offscreen framebuffer (hidden GLFW context) and saves a PNG. Main thread only.</summary>
public static class OffscreenRenderer
{
    public static string RenderToPng(ViewportScene scene, int width, int height, string pngPath)
    {
        var settings = new NativeWindowSettings
        {
            StartVisible = false,
            APIVersion = new Version(3, 3),
            Profile = ContextProfile.Core,
            Flags = ContextFlags.ForwardCompatible,
            ClientSize = new Vector2i(64, 64),
            Title = "AutoRetargetter offscreen",
        };
        using var window = new NativeWindow(settings);
        window.MakeCurrent();

        int fbo = GL.GenFramebuffer();
        int color = GL.GenRenderbuffer();
        int depth = GL.GenRenderbuffer();
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, fbo);
        GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer, color);
        GL.RenderbufferStorage(RenderbufferTarget.Renderbuffer, RenderbufferStorage.Rgba8, width, height);
        GL.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, RenderbufferTarget.Renderbuffer, color);
        GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer, depth);
        GL.RenderbufferStorage(RenderbufferTarget.Renderbuffer, RenderbufferStorage.Depth24Stencil8, width, height);
        GL.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.DepthStencilAttachment, RenderbufferTarget.Renderbuffer, depth);
        var status = GL.CheckFramebufferStatus(FramebufferTarget.Framebuffer);
        if (status != FramebufferErrorCode.FramebufferComplete) throw new InvalidOperationException("Framebuffer incomplete: " + status);

        string info;
        using (var renderer = new ViewportRenderer())
        {
            renderer.Initialize();
            info = renderer.GlInfo;
            renderer.Render(width, height, scene);
            GL.Finish();

            var pixels = new byte[width * height * 4];
            GL.ReadBuffer(ReadBufferMode.ColorAttachment0);
            GL.ReadPixels(0, 0, width, height, OpenTK.Graphics.OpenGL4.PixelFormat.Bgra, PixelType.UnsignedByte, pixels);
            // GL origin is bottom-left: flip rows.
            var flipped = new byte[pixels.Length];
            int stride = width * 4;
            for (int y = 0; y < height; y++) System.Buffer.BlockCopy(pixels, y * stride, flipped, (height - 1 - y) * stride, stride);
            for (int i = 3; i < flipped.Length; i += 4) flipped[i] = 255;

            var bmp = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, flipped, stride);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(pngPath)));
            using var fs = File.Create(pngPath);
            enc.Save(fs);
        }

        GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        GL.DeleteFramebuffer(fbo);
        GL.DeleteRenderbuffer(color);
        GL.DeleteRenderbuffer(depth);
        return info;
    }
}
