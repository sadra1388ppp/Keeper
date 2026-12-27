using System.Windows;
using System.Windows.Threading;
using Keeper.Desktop.Services;
using Keeper.Desktop.Views;

namespace Keeper.Desktop;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += HandleDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += HandleDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += HandleUnobservedTaskException;

        base.OnStartup(e);

        // Acquire authoritative UTC from Internet time sources before any file
        // access prompt can record an activity event. This never changes Windows time.
        await TehranTime.SynchronizeFromNetworkAsync();
        TehranTime.StartBackgroundSynchronization();

        // Keep the process alive while the modal master-password prompt is the
        // only visible window. The actual main window becomes the shutdown owner later.
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        try
        {
            KeeperStoragePaths.MigrateDesktopData();

            // A Desktop\Keeper folder may be the user's local Git clone.
            // Update protected-file paths only when KEEPER's actual hard-link
            // alias directory was safely moved to Keeper Data.
            if (KeeperStoragePaths.RenameLegacyDesktopFolder())
            {
                new FileProtectionStore().UpdateLegacyAliasPaths(
                    KeeperStoragePaths.LegacyDesktopAliasesRoot,
                    KeeperStoragePaths.RenamedDesktopAliasesRoot);
            }
        }
        catch (Exception exception)
        {
            var logPath = KeeperDiagnostics.LogException(exception, "MigrateKeeperStorage");
            var logDetails = string.IsNullOrWhiteSpace(logPath)
                ? string.Empty
                : Environment.NewLine + Environment.NewLine + "Diagnostic log: " + logPath;

            MessageBox.Show(
                "KEEPER could not safely finish its storage migration. The application has stopped to protect existing settings and protected-file links.\n\n" +
                exception.Message + logDetails,
                "KEEPER storage migration failed",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        AppLockService appLockService;
        try
        {
            appLockService = new AppLockService();

            // Application authentication runs before every KEEPER entry point,
            // including opening a protected .KEEPER file through Explorer.
            if (appLockService.HasPassword)
            {
                var passwordPrompt = new AppLockWindow(
                    appLockService,
                    AppLockWindowMode.Unlock);

                if (passwordPrompt.ShowDialog() != true)
                {
                    Shutdown();
                    return;
                }
            }
        }
        catch (Exception exception)
        {
            ShowStartupFailure(exception, "VerifyApplicationPassword");
            return;
        }

        var openFileIndex = Array.FindIndex(
            e.Args,
            argument => string.Equals(argument, "--open-file", StringComparison.OrdinalIgnoreCase));

        if (openFileIndex >= 0 && openFileIndex + 1 < e.Args.Length)
        {
            try
            {
                var prompt = new AccessPromptWindow(e.Args[openFileIndex + 1]);
                MainWindow = prompt;
                prompt.Show();
                ShutdownMode = ShutdownMode.OnMainWindowClose;
            }
            catch (Exception exception)
            {
                ShowStartupFailure(exception, "OpenProtectedFilePrompt");
            }

            return;
        }

        try
        {
            var window = new MainWindow(appLockService);
            MainWindow = window;
            window.Show();
            ShutdownMode = ShutdownMode.OnMainWindowClose;
        }
        catch (Exception exception)
        {
            ShowStartupFailure(exception, "CreateMainWindow");
        }
    }

    private void ShowStartupFailure(Exception exception, string context)
    {
        var logPath = KeeperDiagnostics.LogException(exception, context);
        var details = string.IsNullOrWhiteSpace(logPath)
            ? string.Empty
            : Environment.NewLine + Environment.NewLine + "Diagnostic log: " + logPath;

        MessageBox.Show(
            "KEEPER could not start this window. No protected-file record was replaced. Check the local data files and diagnostic log before trying again." +
            Environment.NewLine + Environment.NewLine + exception.Message + details,
            "KEEPER startup failed",
            MessageBoxButton.OK,
            MessageBoxImage.Error);

        Shutdown(2);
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