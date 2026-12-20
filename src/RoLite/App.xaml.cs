using System.Windows;
using System.Windows.Threading;
using RoLite.Views;

namespace RoLite;

public partial class App : Application
{
    private static readonly Mutex SingleInstance = new(false, "RoLite.AccountManager.SingleInstance");

    /// <summary>--smoke: open every window, dialog and menu once, then exit (0 = all good). Used by CI.</summary>
    public static bool SmokeTest { get; } = Environment.GetCommandLineArgs().Contains("--smoke");

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += OnUnhandled;
        AppDomain.CurrentDomain.UnhandledException += (_, a) => CrashLog.Write(a.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, a) => { CrashLog.Write(a.Exception); a.SetObserved(); };

        bool owned;
        try { owned = SingleInstance.WaitOne(0, false); }
        catch (AbandonedMutexException) { owned = true; } // previous instance crashed

        if (!owned)
        {
            MessageBox.Show("RoLite is already running. Check the taskbar or system tray.\n\n" +
                            "If you can't see it, end RoLite.exe in Task Manager and try again.",
                            "RoLite", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        try
        {
            var window = new MainWindow();
            MainWindow = window;
            window.Show();
        }
        catch (Exception ex)
        {
            Fatal(ex);
        }
    }

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        CrashLog.Write(e.Exception);
        if (SmokeTest) { Shutdown(1); return; }

        // No usable window: never leave an invisible process running.
        if (MainWindow is not { IsLoaded: true, IsVisible: true })
        {
            Fatal(e.Exception);
            return;
        }

        try { Dialog.Show(MainWindow, "Something went wrong", e.Exception.Message, danger: true); }
        catch { MessageBox.Show(e.Exception.Message, "RoLite", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    private void Fatal(Exception ex)
    {
        var path = CrashLog.Write(ex);
        if (SmokeTest) { Shutdown(1); return; }
        var inner = ex;
        while (inner.InnerException is not null) inner = inner.InnerException;

        MessageBox.Show(
            $"RoLite couldn't start.\n\n{inner.GetType().Name}: {inner.Message}\n\nDetails were saved to:\n{path}",
            "RoLite – startup error", MessageBoxButton.OK, MessageBoxImage.Error);
        Shutdown(1);
    }
}

internal static class CrashLog
{
    public static string Write(Exception? ex)
    {
        var body = ex?.ToString() ?? "SMOKE OK";
        var text = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] RoLite {typeof(CrashLog).Assembly.GetName().Version}\n{body}\n\n";
        foreach (var dir in Candidates())
        {
            try
            {
                Directory.CreateDirectory(dir);
                var path = Path.Combine(dir, "crash.log");
                File.AppendAllText(path, text);
                return path;
            }
            catch { /* try next location */ }
        }
        return "(could not write crash.log)";
    }

    private static IEnumerable<string> Candidates()
    {
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RoLite");
        yield return Path.GetTempPath();
    }
}
