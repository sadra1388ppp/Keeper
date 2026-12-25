using System.Windows;
using System.Windows.Threading;
using Keeper.Desktop.Services;
using Keeper.Desktop.Views;

namespace Keeper.Desktop;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += HandleDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += HandleDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += HandleUnobservedTaskException;

        base.OnStartup(e);

        try
        {
            KeeperStoragePaths.MigrateDesktopData();
            KeeperStoragePaths.RenameLegacyDesktopFolder();
            new FileProtectionStore().UpdateLegacyAliasPaths(
                KeeperStoragePaths.LegacyDesktopAliasesRoot,
                KeeperStoragePaths.RenamedDesktopAliasesRoot);
        }
        catch (Exception exception)
        {
            var logPath = KeeperDiagnostics.LogException(exception, "MigrateLegacyStorage");
            var logDetails = string.IsNullOrWhiteSpace(logPath)
                ? string.Empty
                : Environment.NewLine + Environment.NewLine + "Diagnostic log: " + logPath;

            MessageBox.Show(
                "KEEPER could not safely move its existing data back to LocalAppData. The application has stopped so that no stored passwords or settings are lost.\n\n" +
                exception.Message + logDetails,
                "KEEPER storage migration failed",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        var openFileIndex = Array.FindIndex(
            e.Args,
            argument => string.Equals(argument, "--open-file", StringComparison.OrdinalIgnoreCase));

        if (openFileIndex >= 0 && openFileIndex + 1 < e.Args.Length)
        {
            // Explorer file-open requests get only the small access prompt.
            // The main KEEPER dashboard is not created for this launch path.
            var prompt = new AccessPromptWindow(e.Args[openFileIndex + 1]);
            MainWindow = prompt;
            prompt.Show();
            return;
        }

        var window = new MainWindow();
        MainWindow = window;
        window.Show();
    }

    private void HandleDispatcherUnhandledException(
        object sender,
        DispatcherUnhandledExceptionEventArgs e)
    {
        var logPath = KeeperDiagnostics.LogException(e.Exception, "WPF Dispatcher");
        e.Handled = true;

        var details = string.IsNullOrWhiteSpace(logPath)
            ? string.Empty
            : Environment.NewLine + Environment.NewLine + "Log file: " + logPath;

        MessageBox.Show(
            "KEEPER encountered an unexpected error and kept the window open where possible." +
            Environment.NewLine + e.Exception.Message + details,
            "KEEPER error",
            MessageBoxButton.OK,
            MessageBoxImage.Error);
    }

    private static void HandleDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception exception)
            KeeperDiagnostics.LogException(exception, "AppDomain unhandled exception");
    }

    private static void HandleUnobservedTaskException(
        object? sender,
        UnobservedTaskExceptionEventArgs e)
    {
        KeeperDiagnostics.LogException(e.Exception, "Unobserved task exception");
        e.SetObserved();
    }
}