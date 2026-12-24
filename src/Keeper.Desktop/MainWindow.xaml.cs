using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using Keeper.Desktop.Models;
using Keeper.Desktop.Services;
using Keeper.Desktop.Views;
using Microsoft.Win32;

namespace Keeper.Desktop;

public partial class MainWindow : Window
{
    private readonly LocalDataStore _dataStore = new();
    private readonly FileProtectionStore _protectionStore = new();
    private readonly ObservableCollection<ActivityEntry> _history = [];
    private readonly ObservableCollection<ProtectedFileRecord> _protectedFiles = [];
    private KeeperSettings _settings;
    private bool _protectionRequestInProgress;
    private IReadOnlyList<string> _legacyDefaultExtensions = Array.Empty<string>();

    public MainWindow()
    {
        InitializeComponent();

        try
        {
            _legacyDefaultExtensions = WindowsFileAssociation.CleanupLegacyOpenWithRegistration();
        }
        catch (Exception exception)
        {
            KeeperDiagnostics.LogException(exception, "CleanupLegacyOpenWithRegistration");
        }

        _settings = _dataStore.LoadSettings();

        foreach (var item in _dataStore.LoadHistory()
                     .Where(IsFileAccessEvent)
                     .OrderByDescending(entry => entry.Timestamp))
        {
            _history.Add(item);
        }

        foreach (var record in _protectionStore.GetAll())
            _protectedFiles.Add(record);

        RegisterExistingContextMenuVerbs();

        ActivityGrid.ItemsSource = _history;
        ProtectedFilesList.ItemsSource = _protectedFiles;

        ApplyTheme();
        RefreshDashboard();
        UpdateNavigationState(0);
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        var workArea = SystemParameters.WorkArea;
        if (!workArea.IsEmpty && workArea.Width > 0 && workArea.Height > 0)
        {
            MinWidth = Math.Min(980, workArea.Width * 0.82);
            MinHeight = Math.Min(620, workArea.Height * 0.82);
            Width = Math.Min(1280, workArea.Width * 0.90);
            Height = Math.Min(820, workArea.Height * 0.90);
            Left = workArea.Left + (workArea.Width - Width) / 2;
            Top = workArea.Top + (workArea.Height - Height) / 2;
        }

        WindowState = WindowState.Normal;
        MainTabs.SelectedIndex = 0;
        PageTitle.Text = "Dashboard";
        PageSubtitle.Text = "Manage access to your original files.";
        StatusText.Text = "Explicit file access ready";
        UpdateNavigationState(0);
        ApplyResponsiveLayout();

        if (_legacyDefaultExtensions.Count > 0)
        {
            var extensions = string.Join(", ", _legacyDefaultExtensions);
            ShowMessage(
                "KEEPER has removed its old default-app registration, but Windows still has KEEPER selected for: " + extensions + ".\n\n" +
                "To restore the Word icons and normal double-click behavior, open Settings > Apps > Default apps, search each extension (for example .docx), and choose Microsoft Word. This is a Windows-protected setting, so KEEPER will not change it behind your back.",
                "Restore normal Windows file associations");
        }
    }

    private void Window_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        ApplyResponsiveLayout();
    }

    private void ApplyResponsiveLayout()
    {
        if (WorkspaceGrid is null || SidebarColumn is null || ActualWidth <= 0)
            return;

        if (ActualWidth < 1120)
        {
            SidebarColumn.Width = new GridLength(210);
            WorkspaceGrid.Margin = new Thickness(22, 18, 22, 22);
        }
        else
        {
            SidebarColumn.Width = new GridLength(230);
            WorkspaceGrid.Margin = new Thickness(30, 24, 30, 26);
        }
    }

    private void Navigate_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement element || element.Tag is null)
            return;

        var index = int.Parse(element.Tag.ToString()!);
        MainTabs.SelectedIndex = index;

        var page = index switch
        {
            0 => ("Dashboard", "Manage access to your original files."),
            1 => ("Protect File", "Add a password without changing the normal Windows app or file icon."),
            2 => ("Activity", "A local record of file-access events."),
            _ => ("Settings", "Adjust KEEPER for this computer.")
        };

        PageTitle.Text = page.Item1;
        PageSubtitle.Text = page.Item2;
        UpdateNavigationState(index);
    }

    private void UpdateNavigationState(int selectedIndex)
    {
        DashboardNav.Style = (Style)FindResource(selectedIndex == 0 ? "NavigationButtonActive" : "NavigationButton");
        ProtectFileNav.Style = (Style)FindResource(selectedIndex == 1 ? "NavigationButtonActive" : "NavigationButton");
        ActivityNav.Style = (Style)FindResource(selectedIndex == 2 ? "NavigationButtonActive" : "NavigationButton");
        SettingsNav.Style = (Style)FindResource(selectedIndex == 3 ? "NavigationButtonActive" : "NavigationButton");
    }

    private void BrowseProtectFile_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Choose an original file to protect",
            Multiselect = false,
            CheckFileExists = true
        };

        if (dialog.ShowDialog(this) == true)
        {
            SelectedFilePath.Text = Path.GetFullPath(dialog.FileName);
            ProtectResultText.Text = "Selected file: " + Path.GetFileName(dialog.FileName);
        }
    }

    private void ProtectPassword_Changed(object sender, RoutedEventArgs e)
    {
        PasswordStrengthText.Text = PasswordTools.Describe(ProtectPassword.Password);
    }

    private void ProtectSelectedFile_Click(object sender, RoutedEventArgs e)
    {
        if (_protectionRequestInProgress)
            return;

        _protectionRequestInProgress = true;
        var protectButton = sender as Button;
        if (protectButton is not null)
            protectButton.IsEnabled = false;

        try
        {
            var filePath = SelectedFilePath.Text.Trim();
            var password = ProtectPassword.Password;
            var confirmation = ConfirmProtectPassword.Password;

            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                ShowMessage("Choose an existing file first.");
                return;
            }

            if (string.IsNullOrWhiteSpace(password))
            {
                ShowMessage("Enter a password for this file.");
                ProtectPassword.Focus();
                return;
            }

            if (!string.Equals(password, confirmation, StringComparison.Ordinal))
            {
                ShowMessage("The password and confirmation do not match.");
                ConfirmProtectPassword.Focus();
                return;
            }

            var originalExtension = Path.GetExtension(filePath);
            var keepOriginalExtension = KeepOriginalExtensionCheckBox.IsChecked == true;

            var defaultApplication = _protectionStore.GetDefaultApplicationForExtension(originalExtension);

            // This Windows shell lookup must stay inside the exception boundary:
            // a native association failure must not terminate the WPF process.
            if (string.IsNullOrWhiteSpace(defaultApplication))
                defaultApplication = WindowsFileAssociation.GetDefaultApplication(originalExtension);

            if (string.IsNullOrWhiteSpace(defaultApplication) || !File.Exists(defaultApplication))
            {
                ShowMessage(
                    "KEEPER could not identify a desktop application currently associated with this file type. Set a default app for this extension in Windows, then try again.",
                    "Default application not found");
                return;
            }

            if (WindowsFileAssociation.IsCurrentExecutable(defaultApplication))
            {
                ShowMessage(
                    "Windows currently routes this extension to KEEPER, but no original application was saved for it. Temporarily set Word, Excel, your PDF reader, or the correct app as the Windows default for this extension, then try again.",
                    "Original application is not known");
                return;
            }

            var record = _protectionStore.Protect(
                filePath,
                password,
                defaultApplication,
                keepOriginalExtension);

            var contextMenuReady = true;
            try
            {
                WindowsFileAssociation.RegisterContextMenuVerb(record.Extension);
            }
            catch (Exception exception)
            {
                contextMenuReady = false;
                KeeperDiagnostics.LogException(exception, "RegisterContextMenuVerb");
            }

            AddHistory("Lock file", record.FileName, "Registered");
            ReloadProtectedFiles();

            ProtectedFilesList.SelectedItem = _protectedFiles.FirstOrDefault(item =>
                string.Equals(item.FilePath, record.FilePath, StringComparison.OrdinalIgnoreCase));
            SelectedFilePath.Text = record.FilePath;
            ProtectPassword.Clear();
            ConfirmProtectPassword.Clear();
            PasswordStrengthText.Text = "Password strength: not set";

            ProtectResultText.Text = keepOriginalExtension
                ? "Password registered. The original name, extension, and contents were preserved."
                : "Password registered. The file now uses the .keeper extension. Its contents were not converted or encrypted; KEEPER created a hidden original-extension hard link for the normal application.";

            SetStatus("File password registered.");

            var formatNote = keepOriginalExtension
                ? "The original extension was kept."
                : "The file now uses the .keeper extension; its contents were not converted or encrypted.";

            var openInstruction = contextMenuReady
                ? "To open it with password protection, right-click the file in File Explorer and choose 'Open with KEEPER'. You can also select it here and click 'Open selected file'."
                : "The password is saved. Explorer could not register the KEEPER right-click command, but you can select the file here and click 'Open selected file'.";

            ShowMessage(
                "The password record was saved for " + record.FileName + ". " + formatNote + "\n\n" +
                "KEEPER did not change Windows' default app or the file icon. Normal double-click continues to open Word or the app already associated with this file type.\n\n" +
                openInstruction,
                "Password saved");

        }
        catch (Exception exception)
        {
            var logPath = KeeperDiagnostics.LogException(exception, "ProtectSelectedFile_Click");
            var logDetails = string.IsNullOrWhiteSpace(logPath)
                ? string.Empty
                : Environment.NewLine + Environment.NewLine + "Diagnostic log: " + logPath;

            ShowMessage(
                "The file was not registered. " + exception.Message + logDetails,
                "Protection setup failed");
            SetStatus("Could not register file password. See the diagnostic log for details.");
        }
        finally
        {
            _protectionRequestInProgress = false;
            if (protectButton is not null)
                protectButton.IsEnabled = true;
        }
    }

    private void OpenProtectedFile_Click(object sender, RoutedEventArgs e)
    {
        if (ProtectedFilesList.SelectedItem is not ProtectedFileRecord selected)
        {
            ShowMessage("Select a protected file from the list first.");
            return;
        }

        if (!File.Exists(selected.FilePath))
        {
            ShowMessage("The protected file could not be found at its saved path.");
            return;
        }

        var prompt = new AccessPromptWindow(selected.FilePath)
        {
            Owner = this
        };
        prompt.ShowDialog();
    }

    private void RemoveProtection_Click(object sender, RoutedEventArgs e)
    {
        if (ProtectedFilesList.SelectedItem is not ProtectedFileRecord selected)
        {
            ShowMessage("Select a file from the protected files list first.");
            return;
        }

        var prompt = selected.KeepOriginalExtension
            ? "Remove the KEEPER password record for " + selected.FileName + "? The original file will not be changed."
            : "Remove the KEEPER password and restore the original file name " + Path.GetFileName(selected.OriginalFilePath) + "? The file contents will not be changed.";

        if (MessageBox.Show(
                this,
                prompt,
                "Remove file password",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            if (_protectionStore.Remove(selected.FilePath))
            {
                AddHistory("Unlock file", selected.FileName, "Removed");

                var extensionStillProtected = _protectionStore.GetAll().Any(record =>
                    string.Equals(record.Extension, selected.Extension, StringComparison.OrdinalIgnoreCase));
                if (!extensionStillProtected)
                {
                    try
                    {
                        WindowsFileAssociation.RemoveContextMenuVerb(selected.Extension);
                    }
                    catch (Exception exception)
                    {
                        KeeperDiagnostics.LogException(exception, "RemoveContextMenuVerb");
                    }
                }

                ReloadProtectedFiles();
                SetStatus("File password record removed.");
                ProtectResultText.Text = "The KEEPER password record was removed. The original contents were left unchanged.";
            }
        }
        catch (Exception exception)
        {
            var logPath = KeeperDiagnostics.LogException(exception, "RemoveProtection_Click");
            var logDetails = string.IsNullOrWhiteSpace(logPath)
                ? string.Empty
                : Environment.NewLine + Environment.NewLine + "Diagnostic log: " + logPath;
            ShowMessage("The password record could not be removed. " + exception.Message + logDetails);
        }
    }

    private void RegisterExistingContextMenuVerbs()
    {
        foreach (var extension in _protectedFiles
                     .Select(record => record.Extension)
                     .Where(extension => !string.IsNullOrWhiteSpace(extension))
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                WindowsFileAssociation.RegisterContextMenuVerb(extension);
            }
            catch (Exception exception)
            {
                KeeperDiagnostics.LogException(exception, "RegisterExistingContextMenuVerbs");
            }
        }
    }

    private void ReloadProtectedFiles()
    {
        _protectedFiles.Clear();
        foreach (var record in _protectionStore.GetAll())
            _protectedFiles.Add(record);

        RefreshDashboard();
    }

    private void ToggleTheme_Click(object sender, RoutedEventArgs e)
    {
        _settings.IsDarkTheme = !_settings.IsDarkTheme;
        ApplyTheme();
        _dataStore.SaveSettings(_settings);
        SetStatus(_settings.IsDarkTheme ? "Dark theme enabled." : "Light theme enabled.");
    }

    private void ClearHistory_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(
                this,
                "Clear the local file-access history?",
                "KEEPER",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            return;
        }

        _history.Clear();
        _dataStore.SaveHistory(_history);
        RefreshDashboard();
        SetStatus("Activity history cleared.");
    }

    private void AddHistory(string operation, string fileName, string status)
    {
        _history.Insert(0, new ActivityEntry
        {
            Timestamp = DateTime.Now,
            Operation = operation,
            FileName = fileName,
            Status = status
        });

        while (_history.Count > 250)
            _history.RemoveAt(_history.Count - 1);

        _dataStore.SaveHistory(_history);
        RefreshDashboard();
    }

    private void RefreshDashboard()
    {
        ProtectedFilesCountText.Text = _protectionStore.GetAll().Count.ToString();
        AccessEventsCountText.Text = _history.Count.ToString();
        ActivityEmptyState.Visibility = _history.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        var latest = _history.OrderByDescending(entry => entry.Timestamp).FirstOrDefault();
        LatestActivityText.Text = latest is null
            ? "No file-access events yet"
            : latest.Operation + " / " + latest.FileName;

        LatestActivityDetailsText.Text = latest is null
            ? "File-access events will appear here."
            : latest.TimestampText + "  /  " + latest.Status;
    }

    private static bool IsFileAccessEvent(ActivityEntry entry)
    {
        return entry.Operation is "Lock file" or "Unlock file" or "Access granted" or "Access denied";
    }

    private void ApplyTheme()
    {
        if (_settings.IsDarkTheme)
        {
            SetBrush("AppBackground", "#070D0C");
            SetBrush("PanelBackground", "#0A1411");
            SetBrush("CardBackground", "#0E1B16");
            SetBrush("CardRaised", "#14271E");
            SetBrush("InputBackground", "#08120E");
            SetBrush("TextPrimary", "#E8F5EC");
            SetBrush("TextMuted", "#8EA99A");
            SetBrush("AccentBrush", "#55F59A");
            SetBrush("AccentStrongBrush", "#22D878");
            SetBrush("AccentSoftBrush", "#153B29");
            SetBrush("LineBrush", "#234333");
            SetBrush("SuccessBrush", "#55F59A");
            SetBrush("WarningBrush", "#F3C66B");
            SetColor("HeroStartColor", "#0B1C13");
            SetColor("HeroEndColor", "#123523");
            ThemeButton.Content = "Switch to light theme";
        }
        else
        {
            SetBrush("AppBackground", "#F3F6FA");
            SetBrush("PanelBackground", "#EAF0F6");
            SetBrush("CardBackground", "#FFFFFF");
            SetBrush("CardRaised", "#F2F6FA");
            SetBrush("InputBackground", "#F7F9FC");
            SetBrush("TextPrimary", "#17263A");
            SetBrush("TextMuted", "#65768B");
            SetBrush("AccentBrush", "#168F7D");
            SetBrush("AccentStrongBrush", "#0C7969");
            SetBrush("AccentSoftBrush", "#DDF2EC");
            SetBrush("LineBrush", "#D8E1EB");
            SetBrush("SuccessBrush", "#168B65");
            SetBrush("WarningBrush", "#A96A1F");
            SetColor("HeroStartColor", "#E5EFF1");
            SetColor("HeroEndColor", "#D8E8F0");
            ThemeButton.Content = "Switch to dark theme";
        }
    }

    private static void SetBrush(string key, string color)
    {
        var parsedColor = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(color);
        var brush = new System.Windows.Media.SolidColorBrush(parsedColor);
        brush.Freeze();
        Application.Current.Resources[key] = brush;
    }

    private static void SetColor(string key, string color)
    {
        Application.Current.Resources[key] =
            (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(color);
    }

    private void SetStatus(string message)
    {
        StatusText.Text = message;
    }

    private void ShowMessage(string message, string title = "KEEPER")
    {
        MessageBox.Show(this, message, title, MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        _dataStore.SaveSettings(_settings);
        _dataStore.SaveHistory(_history);
    }
}