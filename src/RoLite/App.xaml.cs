using System.Windows;
using System.Windows.Threading;
using RoLite.Views;

namespace RoLite;

public partial class App : Application
{
    private static readonly Mutex SingleInstance = new(false, "RoLite.AccountManager.SingleInstance");

    protected override void OnStartup(StartupEventArgs e)
    {
        if (!SingleInstance.WaitOne(0, false))
        {
            MessageBox.Show("RoLite is already running.", "RoLite", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        DispatcherUnhandledException += OnUnhandled;
        base.OnStartup(e);
    }

    private static void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        Dialog.Show(Current.MainWindow, "Something went wrong", e.Exception.Message, danger: true);
    }
}
