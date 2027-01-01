using System.Runtime.InteropServices;
using AutoRetargetter.App.Services;

namespace AutoRetargetter.App;

public static class Program
{
    [DllImport("kernel32.dll")] private static extern bool AttachConsole(int pid);

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length > 0 && args[0].Equals("--selftest", StringComparison.OrdinalIgnoreCase))
        {
            // WinExe: write to the parent console when not redirected.
            if (!Console.IsOutputRedirected) AttachConsole(-1);
            return SelfTest.Run(args.Skip(1).ToArray());
        }

        if (args.Length > 0 && args[0].Equals("--render", StringComparison.OrdinalIgnoreCase))
        {
            if (!Console.IsOutputRedirected) AttachConsole(-1);
            return RenderSheet.Run(args.Skip(1).ToArray());
        }

        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }
}
