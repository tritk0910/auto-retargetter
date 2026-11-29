using System.Windows;
using System.Windows.Threading;
using AutoRetargetter.App.Services;
using AutoRetargetter.App.Views;

namespace AutoRetargetter.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandled;
        AppDomain.CurrentDomain.UnhandledException += (_, a) => TryLog(a.ExceptionObject?.ToString());
        TaskScheduler.UnobservedTaskException += (_, a) => { TryLog(a.Exception?.ToString()); a.SetObserved(); };

        var settings = AppSettings.Load();
        settings.ApplyOodle();
        var window = new MainWindow(settings);
        MainWindow = window;
        window.Show();

        // "AutoRetargetter.App.exe project.arproj" opens the project.
        var proj = e.Args.FirstOrDefault(a => a.EndsWith(".arproj", StringComparison.OrdinalIgnoreCase));
        if (proj != null) _ = window.Vm.OpenProjectAsync(proj);
    }

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        // Never crash on bad input: report and keep running.
        TryLog(e.Exception.ToString());
        if (MainWindow is MainWindow w) w.ReportUnhandled(e.Exception);
        e.Handled = true;
    }

    private static void TryLog(string text)
    {
        try
        {
            System.IO.Directory.CreateDirectory(AppSettings.Folder);
            System.IO.File.AppendAllText(System.IO.Path.Combine(AppSettings.Folder, "error.log"), $"[{DateTime.Now:s}] {text}\n");
        }
        catch { }
    }
}
