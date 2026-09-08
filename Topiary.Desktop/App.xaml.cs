using System.Windows;
using System.Windows.Threading;

namespace Topiary.Desktop;

/// <summary>
/// Entry point. The same executable serves two roles: the normal unprivileged UI,
/// and — when started with <see cref="ElevatedScan.CommandLineSwitch"/> — a headless
/// elevated scan helper that shows no window at all.
/// </summary>
public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (e.Args.Contains(ElevatedScan.CommandLineSwitch))
        {
            // Elevated helper: no window, no WebView, no network. Scan and exit.
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var exitCode = await ElevatedScan.RunChildAsync(e.Args);
            Shutdown(exitCode);
            return;
        }

        DispatcherUnhandledException += OnUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            Diagnostics.Log.Error("Unhandled exception", args.ExceptionObject as Exception);

        Diagnostics.Log.Info($"Topiary {Diagnostics.AppVersion} starting (elevated: {ElevatedScan.IsCurrentProcessElevated()})");
        new MainWindow().Show();
    }

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Diagnostics.Log.Error("Unhandled UI exception", e.Exception);
        MessageBox.Show(
            $"Topiary hit an unexpected error:\n\n{e.Exception.Message}\n\nDetails were written to the log " +
            $"({Diagnostics.LogDirectory}).",
            "Topiary",
            MessageBoxButton.OK,
            MessageBoxImage.Error);
        e.Handled = true;
    }
}
