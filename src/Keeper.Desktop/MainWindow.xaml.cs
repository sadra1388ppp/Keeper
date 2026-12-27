using System.Collections.ObjectModel;
using System.Windows.Media;
using System.Security.Cryptography;
using System.Windows.Input;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Keeper.Desktop.Models;
using Keeper.Desktop.Services;
using Keeper.Desktop.Views;
using Microsoft.Win32;

namespace Keeper.Desktop;

public partial class MainWindow : Window
{
    private readonly LocalDataStore _dataStore = new();
    private readonly AppLockService _appLockService;
    private readonly System.Windows.Threading.DispatcherTimer _idleLockTimer =
        new() { Interval = TimeSpan.FromSeconds(1) };
    private DateTime _lastUserActivityUtc = DateTime.UtcNow;
    private bool _isLockDialogOpen;
    private readonly FileProtectionStore _protectionStore = new();
    private readonly SystemStatusService _systemStatusService = new();
    private readonly System.Windows.Threading.DispatcherTimer _dashboardRefreshTimer =
        new() { Interval = TimeSpan.FromMilliseconds(100) };
    private long _lastSystemMetricsRefreshSecond = -1;
    private const int DashboardSparklineSampleLimit = 48;
    private readonly List<double> _dashboardCpuHistory = [];
    private readonly List<double> _dashboardMemoryHistory = [];
    private readonly List<double> _dashboardDiskHistory = [];
    private readonly ObservableCollection<ActivityEntry> _history = [];
    private readonly ObservableCollection<ProtectedFileRecord> _protectedFiles = [];
    private KeeperSettings _settings;
    private bool _protectionRequestInProgress;
    private bool _syncingProtectPasswordFields;
    private readonly FileEncryptionService _fileEncryptionService = new();
    private CancellationTokenSource? _fileEncryptionCancellation;
    private bool _fileEncryptionInProgress;
    private bool _closeAfterFileEncryption;
    private bool _fileEncryptionIsEncrypt = true;
    private string _fileEncryptionSourcePath = string.Empty;
    private string _fileEncryptionOutputDirectory = string.Empty;

    public MainWindow(AppLockService? appLockService = null)
    {
        _appLockService = appLockService ?? new AppLockService();
        InitializeComponent();
        _dashboardRefreshTimer.Tick += DashboardRefreshTimer_Tick;
        _idleLockTimer.Tick += IdleLockTimer_Tick;
        UpdateFileEncryptionMode();
        UpdateTransformControls();
        UpdateTransformStats();

        _settings = _dataStore.LoadSettings();

        try
        {
            foreach (var item in _dataStore.LoadHistory()
                         .Where(IsFileAccessEvent)
                         .OrderByDescending(entry => entry.Timestamp))
            {
                _history.Add(item);
            }
        }
        catch (Exception exception)
        {
            // History is optional. Preserve an unreadable history file and still
            // allow the user to access KEEPER's primary file features.
            KeeperDiagnostics.LogException(exception, "LoadActivityHistory");
        }

        foreach (var record in _protectionStore.GetAll())
            _protectedFiles.Add(record);

        ActivityGrid.ItemsSource = _history;
        DashboardActivityGrid.ItemsSource = _history.Take(3).ToList();
        ProtectedFilesList.ItemsSource = _protectedFiles;

        ApplyTheme();
        RefreshDashboard();
        UpdateNavigationState(0);
    }

    private const int WmGetMinMaxInfo = 0x0024;
    private const uint MonitorDefaultToNearest = 0x00000002;

    private void Window_SourceInitialized(object? sender, EventArgs e)
    {
        var handle = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(handle)?.AddHook(WindowProc);
    }

    private static IntPtr WindowProc(
        IntPtr hwnd,
        int message,
        IntPtr wParam,
        IntPtr lParam,
        ref bool handled)
    {
        if (message != WmGetMinMaxInfo || lParam == IntPtr.Zero)
            return IntPtr.Zero;

        var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        if (monitor == IntPtr.Zero)
            return IntPtr.Zero;

        var monitorInfo = new MonitorInfo
        {
            Size = Marshal.SizeOf<MonitorInfo>()
        };

        if (!GetMonitorInfo(monitor, ref monitorInfo))
            return IntPtr.Zero;

        var minMaxInfo = Marshal.PtrToStructure<MinMaxInfo>(lParam);
        minMaxInfo.MaxPosition.X = monitorInfo.Work.Left - monitorInfo.Monitor.Left;
        minMaxInfo.MaxPosition.Y = monitorInfo.Work.Top - monitorInfo.Monitor.Top;
        minMaxInfo.MaxSize.X = monitorInfo.Work.Right - monitorInfo.Work.Left;
        minMaxInfo.MaxSize.Y = monitorInfo.Work.Bottom - monitorInfo.Work.Top;

        Marshal.StructureToPtr(minMaxInfo, lParam, false);
        handled = true;
        return IntPtr.Zero;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo monitorInfo);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public NativePoint Reserved;
        public NativePoint MaxSize;
        public NativePoint MaxPosition;
        public NativePoint MinTrackSize;
        public NativePoint MaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public uint Flags;
    }

    private void MinimizeWindow_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
    }

    private void MaximizeRestoreWindow_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;
        UpdateWindowChromeButtons();
    }

    private void CloseWindow_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void Window_StateChanged(object? sender, EventArgs e)
    {
        UpdateWindowChromeButtons();
    }

    private void UpdateWindowChromeButtons()
    {
        if (MaximizeRestoreButton is null)
            return;

        var isMaximized = WindowState == WindowState.Maximized;
        MaximizeRestoreButton.Content = isMaximized ? char.ConvertFromUtf32(0xE923) : char.ConvertFromUtf32(0xE922);
        MaximizeRestoreButton.ToolTip = isMaximized ? "Restore" : "Maximize";
    }

    private void TitleBar_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (e.ChangedButton != System.Windows.Input.MouseButton.Left)
            return;

        if (e.ClickCount == 2)
        {
            WindowState = WindowState == WindowState.Maximized
                ? WindowState.Normal
                : WindowState.Maximized;
            UpdateWindowChromeButtons();
            return;
        }

        if (WindowState == WindowState.Normal)
            DragMove();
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
        RefreshDashboardSystemStatus();
        _dashboardRefreshTimer.Start();
        _lastUserActivityUtc = DateTime.UtcNow;
        InputManager.Current.PreProcessInput += Application_PreProcessInput;
        RefreshAppLockSettingsUi();
        ShowAppLockReminderIfNeeded();

        if (_appLockService.HasPassword)
            _idleLockTimer.Start();

        if (_protectedFiles.Any(record =>
                string.Equals(record.Extension, WindowsFileAssociation.ProtectedFileExtension, StringComparison.OrdinalIgnoreCase)) &&
            !WindowsFileAssociation.IsKeeperFileAssociationRegistered())
        {
            var legacyAssociationNotice = WindowsFileAssociation.IsLegacyKeeperAssociationRegistered()
                ? "An older KEEPER version currently owns the .KEEPER association. If you approve, only the .KEEPER mapping will be updated to this installation. The old KEEPER registration data will be retained. "
                : string.Empty;
            var approval = MessageBox.Show(
                this,
                legacyAssociationNotice +
                "The .KEEPER double-click handler is missing or points to an older KEEPER installation. KEEPER can install or repair only its own per-user .KEEPER handler so double-click opens the password prompt. " +
                "Existing Word, PDF, and other file associations will not be changed. No system-wide setting will be modified. Allow this repair?",
                "Repair .KEEPER double-click",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (approval == MessageBoxResult.Yes)
            {
                try
                {
                    WindowsFileAssociation.RegisterKeeperFileAssociation();
                }
                catch (Exception exception)
                {
                    KeeperDiagnostics.LogException(exception, "RegisterKeeperFileAssociationForExistingFiles");
                    ShowMessage(
                        "The .KEEPER association was not changed. " + exception.Message,
                        "Association was not installed");
                }
            }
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

        NavigateTo(int.Parse(element.Tag.ToString()!));
    }

    private void DashboardProtect_Click(object sender, RoutedEventArgs e) => NavigateTo(1);

    private void DashboardFiles_Click(object sender, RoutedEventArgs e) => NavigateTo(4);

    private void DashboardActivity_Click(object sender, RoutedEventArgs e) => NavigateTo(5);

    private void NavigateTo(int index)
    {
        MainTabs.SelectedIndex = index;

        var page = index switch
        {
            0 => ("Dashboard", "Manage your files and recent activity."),
            1 => ("Protect File", "Set a password for a file."),
            2 => ("Encrypt & Decrypt", "Use text tools and AES-256-GCM text encryption."),
            3 => ("File Encryption", "Encrypt and decrypt the actual contents of files."),
            4 => ("Protected Files", "Manage your protected files."),
            5 => ("Activity", "Review file-access events."),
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
        EncryptDecryptNav.Style = (Style)FindResource(selectedIndex == 2 ? "NavigationButtonActive" : "NavigationButton");
        FileEncryptionNav.Style = (Style)FindResource(selectedIndex == 3 ? "NavigationButtonActive" : "NavigationButton");
        ProtectedFilesNav.Style = (Style)FindResource(selectedIndex == 4 ? "NavigationButtonActive" : "NavigationButton");
        ActivityNav.Style = (Style)FindResource(selectedIndex == 5 ? "NavigationButtonActive" : "NavigationButton");
        SettingsNav.Style = (Style)FindResource(selectedIndex == 6 ? "NavigationButtonActive" : "NavigationButton");
    }

    private string SelectedTransformMethod =>
        (TransformMethodComboBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Base64";

    private void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (MainTabs is null || MainTabs.SelectedIndex != 2)
            return;

        ModifierKeys modifiers = Keyboard.Modifiers;
        bool controlPressed = (modifiers & ModifierKeys.Control) != 0;
        bool shiftPressed = (modifiers & ModifierKeys.Shift) != 0;

        if (!controlPressed)
            return;

        if (e.Key == Key.Enter)
        {
            if (shiftPressed)
                TransformDecode_Click(this, new RoutedEventArgs());
            else
                TransformEncode_Click(this, new RoutedEventArgs());

            e.Handled = true;
            return;
        }

        if (modifiers == ModifierKeys.Control && e.Key == Key.L)
        {
            TransformClear_Click(this, new RoutedEventArgs());
            e.Handled = true;
            return;
        }

        if (modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.C)
        {
            TransformCopy_Click(this, new RoutedEventArgs());
            e.Handled = true;
        }
    }

    private void TransformMethodComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (TransformMethodComboBox.SelectedItem is null)
            return;

        UpdateTransformControls();
        SetTransformStatus($"{SelectedTransformMethod} selected.");
    }

    private void UpdateTransformControls()
    {
        if (TransformMethodComboBox is null || TransformHintText is null)
            return;

        string format = SelectedTransformMethod;
        TransformHintText.Text = TextTransformService.GetHint(format);

        bool isAes = format == "AES-256-GCM";
        TransformEncodeButton.Content = isAes ? "Encrypt →" : "Encode →";
        TransformDecodeButton.Content = isAes ? "← Decrypt" : "← Decode";
        TransformInputTextBox.ToolTip = isAes
            ? "Enter the text you want to encrypt or decrypt."
            : "Type or paste text here.";
    }

    private void TransformInputTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        UpdateTransformStats();
    }

    private void UpdateTransformStats()
    {
        if (TransformInputTextBox is null || TransformOutputTextBox is null)
            return;

        TransformInputStatsText.Text = $"{TransformInputTextBox.Text.Length:N0} characters";
        TransformOutputStatsText.Text = $"{TransformOutputTextBox.Text.Length:N0} characters";
    }

    private void TransformEncode_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(TransformInputTextBox.Text))
        {
            SetTransformStatus("Nothing to encode or encrypt.");
            TransformInputTextBox.Focus();
            return;
        }

        string password = string.Empty;
        if (!TryPromptForAesPassword(isEncryption: true, out password))
            return;

        try
        {
            TransformOutputTextBox.Text = TextTransformService.Encode(
                TransformInputTextBox.Text,
                SelectedTransformMethod,
                password);

            string status = SelectedTransformMethod == "AES-256-GCM"
                ? "Text encrypted with AES-256-GCM. Keep the password safe; KEEPER cannot recover it."
                : $"Encoded with {SelectedTransformMethod}.";

            SetTransformStatus(status);
            UpdateTransformStats();
        }
        catch (ArgumentException)
        {
            TransformOutputTextBox.Clear();
            SetTransformStatus("A valid encryption password is required.");
            UpdateTransformStats();
        }
        catch (Exception exception)
        {
            TransformOutputTextBox.Clear();
            SetTransformStatus($"Encoding failed: {exception.Message}");
            UpdateTransformStats();
        }
    }

    private bool TryPromptForAesPassword(bool isEncryption, out string password)
    {
        password = string.Empty;
        if (SelectedTransformMethod != "AES-256-GCM")
            return true;

        var dialog = new AesPasswordDialog(isEncryption) { Owner = this };
        if (dialog.ShowDialog() != true)
        {
            SetTransformStatus(isEncryption ? "Encryption canceled." : "Decryption canceled.");
            return false;
        }

        password = dialog.Password;
        return true;
    }

    private void TransformDecode_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(TransformInputTextBox.Text))
        {
            SetTransformStatus("Nothing to decode or decrypt.");
            TransformInputTextBox.Focus();
            return;
        }

        if (SelectedTransformMethod == "AES-256-GCM")
        {
            var dialog = new AesPasswordDialog(
                isEncryption: false,
                encryptedText: TransformInputTextBox.Text)
            {
                Owner = this
            };

            if (dialog.ShowDialog() != true)
            {
                SetTransformStatus("Decryption canceled.");
                return;
            }

            TransformOutputTextBox.Text = dialog.DecryptedText;
            SetTransformStatus("Text decrypted and authentication verified.");
            UpdateTransformStats();
            return;
        }

        try
        {
            TextTransformResult result = TextTransformService.Decode(
                TransformInputTextBox.Text,
                SelectedTransformMethod);

            TransformOutputTextBox.Text = result.Output;
            SetTransformStatus($"Decoded with {SelectedTransformMethod}.");
            UpdateTransformStats();
        }
        catch (FormatException)
        {
            TransformOutputTextBox.Clear();
            SetTransformStatus($"Invalid {SelectedTransformMethod} input.");
            UpdateTransformStats();
        }
        catch (Exception exception)
        {
            TransformOutputTextBox.Clear();
            SetTransformStatus($"Decoding failed: {exception.Message}");
            UpdateTransformStats();
        }
    }

    private void TransformCopy_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(TransformOutputTextBox.Text))
        {
            SetTransformStatus("There is no output to copy.");
            return;
        }

        try
        {
            Clipboard.SetText(TransformOutputTextBox.Text);
            SetTransformStatus("Output copied to clipboard.");
        }
        catch (Exception exception)
        {
            SetTransformStatus($"Could not copy output: {exception.Message}");
        }
    }

    private void TransformSwap_Click(object sender, RoutedEventArgs e)
    {
        (TransformInputTextBox.Text, TransformOutputTextBox.Text) =
            (TransformOutputTextBox.Text, TransformInputTextBox.Text);

        UpdateTransformStats();
        SetTransformStatus("Input and output swapped.");
    }

    private void TransformClear_Click(object sender, RoutedEventArgs e)
    {
        TransformInputTextBox.Clear();
        TransformOutputTextBox.Clear();
        UpdateTransformStats();
        SetTransformStatus("Text workspace cleared.");
        TransformInputTextBox.Focus();
    }

    private void SetTransformStatus(string message)
    {
        SetStatus(message);
    }

    private void FileEncryptionMode_Click(object sender, RoutedEventArgs e)
    {
        if (_fileEncryptionInProgress || sender is not FrameworkElement element)
            return;

        _fileEncryptionIsEncrypt = string.Equals(
            element.Tag?.ToString(), "Encrypt", StringComparison.Ordinal);
        UpdateFileEncryptionMode();
    }

    private void UpdateFileEncryptionMode()
    {
        if (FileEncryptionEncryptModeButton is null)
            return;

        Brush selectedBackground = (Brush)FindResource("AccentSoftBrush");
        Brush selectedBorder = (Brush)FindResource("AccentStrongBrush");
        Brush normalBackground = (Brush)FindResource("CardBackground");
        Brush normalBorder = (Brush)FindResource("LineBrush");

        FileEncryptionEncryptModeButton.Background =
            _fileEncryptionIsEncrypt ? selectedBackground : normalBackground;
        FileEncryptionEncryptModeButton.BorderBrush =
            _fileEncryptionIsEncrypt ? selectedBorder : normalBorder;
        FileEncryptionDecryptModeButton.Background =
            _fileEncryptionIsEncrypt ? normalBackground : selectedBackground;
        FileEncryptionDecryptModeButton.BorderBrush =
            _fileEncryptionIsEncrypt ? normalBorder : selectedBorder;

        FileEncryptionConfirmPasswordPanel.Visibility =
            _fileEncryptionIsEncrypt ? Visibility.Visible : Visibility.Collapsed;
        FileEncryptionGeneratePasswordButton.Visibility =
            _fileEncryptionIsEncrypt ? Visibility.Visible : Visibility.Collapsed;
        FileEncryptionPasswordLabel.Text =
            _fileEncryptionIsEncrypt ? "ENCRYPTION PASSWORD" : "DECRYPTION PASSWORD";
        FileEncryptionStartButton.Content =
            _fileEncryptionIsEncrypt ? "Encrypt file" : "Decrypt file";
        FileEncryptionProgressBar.Value = 0;
        FileEncryptionProgressText.Text = "Ready";
        FileEncryptionStatusText.Text = _fileEncryptionIsEncrypt
            ? "The original file will remain unchanged. KEEPER creates a separate .keeperenc file."
            : "The encrypted source file will remain unchanged. The original filename is restored in the selected folder.";
        _fileEncryptionSourcePath = string.Empty;
        FileEncryptionSourcePathText.Text = "No file selected";
        FileEncryptionSourcePathText.Foreground = (Brush)FindResource("TextMuted");
        FileEncryptionPasswordBox.Clear();
        FileEncryptionConfirmPasswordBox.Clear();
        FileEncryptionPasswordStrengthText.Text = "Password strength: not set";
    }

    private string? RequestGeneratedPassword()
    {
        var generator = new PasswordGeneratorWindow
        {
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };

        return generator.ShowDialog() == true
            ? generator.GeneratedPassword
            : null;
    }

    private void FileEncryptionGeneratePassword_Click(object sender, RoutedEventArgs e)
    {
        if (_fileEncryptionInProgress || !_fileEncryptionIsEncrypt)
            return;

        string? password = RequestGeneratedPassword();
        if (password is null)
            return;

        FileEncryptionPasswordBox.Password = password;
        FileEncryptionConfirmPasswordBox.Password = password;
        FileEncryptionPasswordStrengthText.Text = PasswordTools.Describe(password);
        SetTransformStatus("A secure file-encryption password was generated and entered in both fields.");
    }

    private void FileEncryptionPassword_Changed(object sender, RoutedEventArgs e)
    {
        if (FileEncryptionPasswordStrengthText is not null)
        {
            FileEncryptionPasswordStrengthText.Text =
                PasswordTools.Describe(FileEncryptionPasswordBox.Password);
        }
    }

    private void BrowseFileEncryptionSource_Click(object sender, RoutedEventArgs e)
    {
        if (_fileEncryptionInProgress)
            return;

        var dialog = new OpenFileDialog
        {
            Title = _fileEncryptionIsEncrypt
                ? "Choose a file to encrypt"
                : "Choose a KEEPER encrypted file",
            Multiselect = false,
            CheckFileExists = true,
            Filter = _fileEncryptionIsEncrypt
                ? "All files (*.*)|*.*"
                : "KEEPER encrypted files (*.keeperenc)|*.keeperenc|All files (*.*)|*.*"
        };

        if (dialog.ShowDialog(this) != true)
            return;

        _fileEncryptionSourcePath = Path.GetFullPath(dialog.FileName);
        FileEncryptionSourcePathText.Text = _fileEncryptionSourcePath;
        FileEncryptionSourcePathText.Foreground = (Brush)FindResource("TextPrimary");

        if (string.IsNullOrWhiteSpace(_fileEncryptionOutputDirectory))
        {
            _fileEncryptionOutputDirectory = Path.GetDirectoryName(_fileEncryptionSourcePath) ?? string.Empty;
            FileEncryptionOutputFolderText.Text = _fileEncryptionOutputDirectory;
            FileEncryptionOutputFolderText.Foreground = (Brush)FindResource("TextPrimary");
        }
    }

    private void BrowseFileEncryptionOutput_Click(object sender, RoutedEventArgs e)
    {
        if (_fileEncryptionInProgress)
            return;

        var dialog = new OpenFolderDialog
        {
            Title = "Choose the output folder",
            Multiselect = false,
            FolderName = Directory.Exists(_fileEncryptionOutputDirectory)
                ? _fileEncryptionOutputDirectory
                : Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)
        };

        if (dialog.ShowDialog(this) != true)
            return;

        _fileEncryptionOutputDirectory = Path.GetFullPath(dialog.FolderName);
        FileEncryptionOutputFolderText.Text = _fileEncryptionOutputDirectory;
        FileEncryptionOutputFolderText.Foreground = (Brush)FindResource("TextPrimary");
    }

    private async void FileEncryptionStart_Click(object sender, RoutedEventArgs e)
    {
        if (_fileEncryptionInProgress)
            return;

        if (string.IsNullOrWhiteSpace(_fileEncryptionSourcePath) ||
            !File.Exists(_fileEncryptionSourcePath))
        {
            ShowMessage("Choose an existing source file first.", "File required");
            return;
        }

        if (string.IsNullOrWhiteSpace(_fileEncryptionOutputDirectory) ||
            !Directory.Exists(_fileEncryptionOutputDirectory))
        {
            ShowMessage("Choose an existing output folder first.", "Output folder required");
            return;
        }

        string password = FileEncryptionPasswordBox.Password;
        if (string.IsNullOrWhiteSpace(password))
        {
            ShowMessage("Enter a password to continue.", "Password required");
            FileEncryptionPasswordBox.Focus();
            return;
        }

        int maximumPasswordLength = _fileEncryptionIsEncrypt
            ? PasswordTools.MaximumPasswordLength
            : PasswordTools.MaximumExistingPasswordLength;
        if (password.Length > maximumPasswordLength)
        {
            ShowMessage($"Passwords cannot exceed {maximumPasswordLength} characters.", "Password too long");
            FileEncryptionPasswordBox.Focus();
            return;
        }

        if (_fileEncryptionIsEncrypt &&
            password.Length < PasswordTools.MinimumNewPasswordLength)
        {
            ShowMessage($"Use at least {PasswordTools.MinimumNewPasswordLength} characters for a new encryption password.", "Password too short");
            FileEncryptionPasswordBox.Focus();
            return;
        }

        if (_fileEncryptionIsEncrypt &&
            !string.Equals(password, FileEncryptionConfirmPasswordBox.Password, StringComparison.Ordinal))
        {
            ShowMessage("The password and confirmation do not match.", "Password confirmation");
            FileEncryptionConfirmPasswordBox.Clear();
            FileEncryptionConfirmPasswordBox.Focus();
            return;
        }

        string? encryptedOutputPath = null;
        if (_fileEncryptionIsEncrypt)
        {
            encryptedOutputPath = Path.Combine(
                _fileEncryptionOutputDirectory,
                Path.GetFileName(_fileEncryptionSourcePath) + ".keeperenc");

            if (File.Exists(encryptedOutputPath))
            {
                ShowMessage(
                    "A file with the encrypted output name already exists in that folder. Choose another output folder; KEEPER will not overwrite it.",
                    "Output already exists");
                return;
            }
        }

        _fileEncryptionCancellation = new CancellationTokenSource();
        CancellationToken cancellationToken = _fileEncryptionCancellation.Token;
        _fileEncryptionInProgress = true;
        SetFileEncryptionBusy(true);
        FileEncryptionProgressBar.Value = 0;
        FileEncryptionProgressText.Text = "Preparing secure file operation...";
        FileEncryptionStatusText.Text = _fileEncryptionIsEncrypt
            ? "Encrypting a copy. The source file is not being modified."
            : "Authenticating and restoring a copy. The encrypted source is not being modified.";

        var progress = new Progress<FileEncryptionProgress>(value =>
        {
            FileEncryptionProgressBar.Value = value.Percentage;
            FileEncryptionProgressText.Text =
                $"{value.Percentage:0.0}%  ·  {FormatFileSize(value.BytesProcessed)} / {FormatFileSize(value.TotalBytes)}";
        });

        try
        {
            FileEncryptionResult result;
            if (_fileEncryptionIsEncrypt)
            {
                result = await Task.Run(
                    () => _fileEncryptionService.EncryptAsync(
                        _fileEncryptionSourcePath,
                        encryptedOutputPath!,
                        password,
                        progress,
                        cancellationToken),
                    cancellationToken);
                FileEncryptionStatusText.Text = "Encryption completed and the output was finalized.";
                SetStatus("File encrypted successfully.");
                ShowMessage(
                    "The file was encrypted successfully. Your original file is unchanged.\n\nSaved to:\n" + result.OutputPath,
                    "Encryption complete");
            }
            else
            {
                result = await Task.Run(
                    () => _fileEncryptionService.DecryptAsync(
                        _fileEncryptionSourcePath,
                        _fileEncryptionOutputDirectory,
                        password,
                        progress,
                        cancellationToken),
                    cancellationToken);
                FileEncryptionStatusText.Text = "Decryption completed and file authentication passed.";
                SetStatus("File decrypted successfully.");
                ShowMessage(
                    "The file was decrypted successfully and its integrity was verified.\n\nRestored to:\n" + result.OutputPath,
                    "Decryption complete");
            }

            FileEncryptionProgressBar.Value = 100;
            FileEncryptionProgressText.Text = $"100.0%  ·  {FormatFileSize(result.BytesProcessed)}";
        }
        catch (OperationCanceledException)
        {
            FileEncryptionStatusText.Text =
                "Operation canceled. KEEPER removed the incomplete temporary output; the source file was not changed.";
            FileEncryptionProgressText.Text = "Canceled";
            SetStatus("File encryption operation canceled.");
        }
        catch (CryptographicException)
        {
            FileEncryptionStatusText.Text =
                "Authentication failed. The password may be incorrect or the encrypted file may have been modified.";
            FileEncryptionProgressText.Text = "Authentication failed";
            SetStatus("File decryption authentication failed.");
            ShowMessage(
                "KEEPER could not authenticate the file. The password may be incorrect, or the encrypted file may have been changed.",
                "File authentication failed");
        }
        catch (InvalidDataException exception)
        {
            FileEncryptionStatusText.Text = "The encrypted file is incomplete, damaged, or unsupported.";
            FileEncryptionProgressText.Text = "Invalid encrypted file";
            SetStatus("The encrypted file could not be validated.");
            ShowMessage(exception.Message, "Invalid encrypted file");
        }
        catch (Exception exception)
        {
            FileEncryptionStatusText.Text = "The operation could not be completed.";
            FileEncryptionProgressText.Text = "Operation failed";
            SetStatus("File operation failed.");
            ShowMessage(exception.Message, "File encryption error");
        }
        finally
        {
            _fileEncryptionInProgress = false;
            _fileEncryptionCancellation?.Dispose();
            _fileEncryptionCancellation = null;
            SetFileEncryptionBusy(false);
            FileEncryptionPasswordBox.Clear();
            FileEncryptionConfirmPasswordBox.Clear();
            FileEncryptionPasswordStrengthText.Text = "Password strength: not set";

            if (_closeAfterFileEncryption)
            {
                _closeAfterFileEncryption = false;
                Close();
            }
        }
    }

    private void FileEncryptionCancel_Click(object sender, RoutedEventArgs e)
    {
        if (!_fileEncryptionInProgress || _fileEncryptionCancellation is null)
            return;

        FileEncryptionCancelButton.IsEnabled = false;
        FileEncryptionStatusText.Text = "Canceling safely and cleaning up the temporary output...";
        _fileEncryptionCancellation.Cancel();
    }

    private void SetFileEncryptionBusy(bool isBusy)
    {
        FileEncryptionEncryptModeButton.IsEnabled = !isBusy;
        FileEncryptionDecryptModeButton.IsEnabled = !isBusy;
        FileEncryptionStartButton.IsEnabled = !isBusy;
        FileEncryptionBrowseSourceButton.IsEnabled = !isBusy;
        FileEncryptionBrowseOutputButton.IsEnabled = !isBusy;
        FileEncryptionPasswordBox.IsEnabled = !isBusy;
        FileEncryptionConfirmPasswordBox.IsEnabled = !isBusy;
        FileEncryptionGeneratePasswordButton.IsEnabled = !isBusy;
        FileEncryptionCancelButton.Visibility = isBusy ? Visibility.Visible : Visibility.Collapsed;
        FileEncryptionCancelButton.IsEnabled = isBusy;
    }

    private static string FormatFileSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double size = Math.Max(0, bytes);
        int unit = 0;
        while (size >= 1024 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }

        return unit == 0 ? $"{size:0} {units[unit]}" : $"{size:0.0} {units[unit]}";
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
        if (_syncingProtectPasswordFields)
            return;

        if (ProtectPasswordVisibleTextBox.Visibility == Visibility.Visible)
        {
            try
            {
                _syncingProtectPasswordFields = true;
                ProtectPasswordVisibleTextBox.Text = ProtectPassword.Password;
            }
            finally
            {
                _syncingProtectPasswordFields = false;
            }
        }

        PasswordStrengthText.Text = PasswordTools.Describe(ProtectPassword.Password);
    }

    private void ConfirmProtectPassword_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncingProtectPasswordFields ||
            ConfirmProtectPasswordVisibleTextBox.Visibility != Visibility.Visible)
        {
            return;
        }

        try
        {
            _syncingProtectPasswordFields = true;
            ConfirmProtectPasswordVisibleTextBox.Text = ConfirmProtectPassword.Password;
        }
        finally
        {
            _syncingProtectPasswordFields = false;
        }
    }

    private void ProtectPasswordVisibleTextBox_TextChanged(
        object sender,
        TextChangedEventArgs e)
    {
        if (_syncingProtectPasswordFields ||
            ProtectPasswordVisibleTextBox.Visibility != Visibility.Visible)
        {
            return;
        }

        try
        {
            _syncingProtectPasswordFields = true;
            ProtectPassword.Password = ProtectPasswordVisibleTextBox.Text;
        }
        finally
        {
            _syncingProtectPasswordFields = false;
        }

        PasswordStrengthText.Text = PasswordTools.Describe(ProtectPassword.Password);
    }

    private void ConfirmProtectPasswordVisibleTextBox_TextChanged(
        object sender,
        TextChangedEventArgs e)
    {
        if (_syncingProtectPasswordFields ||
            ConfirmProtectPasswordVisibleTextBox.Visibility != Visibility.Visible)
        {
            return;
        }

        try
        {
            _syncingProtectPasswordFields = true;
            ConfirmProtectPassword.Password = ConfirmProtectPasswordVisibleTextBox.Text;
        }
        finally
        {
            _syncingProtectPasswordFields = false;
        }
    }

    private void ToggleProtectPasswordVisibility_Click(object sender, RoutedEventArgs e)
    {
        ToggleProtectionPasswordVisibility(
            ProtectPassword,
            ProtectPasswordVisibleTextBox,
            ProtectPasswordVisibilityGlyph,
            ProtectPasswordVisibilityButton);
    }

    private void ToggleConfirmProtectPasswordVisibility_Click(object sender, RoutedEventArgs e)
    {
        ToggleProtectionPasswordVisibility(
            ConfirmProtectPassword,
            ConfirmProtectPasswordVisibleTextBox,
            ConfirmProtectPasswordVisibilityGlyph,
            ConfirmProtectPasswordVisibilityButton);
    }

    private void ToggleProtectionPasswordVisibility(
        PasswordBox passwordBox,
        TextBox visiblePasswordTextBox,
        TextBlock visibilityGlyph,
        Button visibilityButton)
    {
        bool isPasswordVisible = visiblePasswordTextBox.Visibility == Visibility.Visible;

        if (isPasswordVisible)
        {
            try
            {
                _syncingProtectPasswordFields = true;
                passwordBox.Password = visiblePasswordTextBox.Text;
                visiblePasswordTextBox.Clear();
            }
            finally
            {
                _syncingProtectPasswordFields = false;
            }

            visiblePasswordTextBox.Visibility = Visibility.Collapsed;
            passwordBox.Visibility = Visibility.Visible;
            visibilityGlyph.Text = "\\uE890";
            visibilityButton.ToolTip = "Show password";
            passwordBox.Focus();
            Keyboard.Focus(passwordBox);
            return;
        }

        visiblePasswordTextBox.Text = passwordBox.Password;
        passwordBox.Visibility = Visibility.Collapsed;
        visiblePasswordTextBox.Visibility = Visibility.Visible;
        visibilityGlyph.Text = "\\uE8A7";
        visibilityButton.ToolTip = "Hide password";
        visiblePasswordTextBox.Focus();
        Keyboard.Focus(visiblePasswordTextBox);
        visiblePasswordTextBox.CaretIndex = visiblePasswordTextBox.Text.Length;
    }

    private void ProtectFileGeneratePassword_Click(object sender, RoutedEventArgs e)
    {
        if (_protectionRequestInProgress)
            return;

        string? password = RequestGeneratedPassword();
        if (password is null)
            return;

        ProtectPassword.Password = password;
        ConfirmProtectPassword.Password = password;
        ProtectPassword_Changed(this, new RoutedEventArgs());
        ProtectResultText.Text = "A secure password was generated and entered in both fields.";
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

            if (password.Length > PasswordTools.MaximumPasswordLength)
            {
                ShowMessage($"Passwords cannot exceed {PasswordTools.MaximumPasswordLength} characters.");
                ProtectPassword.Focus();
                return;
            }

            if (password.Length < PasswordTools.MinimumNewPasswordLength)
            {
                ShowMessage($"Use at least {PasswordTools.MinimumNewPasswordLength} characters for a new file password.");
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

            // Executables are launched directly through the Windows shell. For file
            // types handled by packaged apps (for example Photos), the shell can also
            // resolve the user's default even when no desktop executable path exists.
            var defaultApplication = string.Equals(
                originalExtension,
                ".exe",
                StringComparison.OrdinalIgnoreCase)
                ? DefaultApplicationLauncher.ShellDefaultApplication
                : _protectionStore.GetDefaultApplicationForExtension(originalExtension);

            // This Windows shell lookup must stay inside the exception boundary:
            // a native association failure must not terminate the WPF process.
            if (string.IsNullOrWhiteSpace(defaultApplication))
                defaultApplication = WindowsFileAssociation.GetDefaultApplication(originalExtension);

            if (string.IsNullOrWhiteSpace(defaultApplication) ||
                (!DefaultApplicationLauncher.IsShellDefaultApplication(defaultApplication) &&
                 !File.Exists(defaultApplication)))
            {
                defaultApplication = DefaultApplicationLauncher.ShellDefaultApplication;
            }

            if (!DefaultApplicationLauncher.IsShellDefaultApplication(defaultApplication) &&
                WindowsFileAssociation.IsCurrentExecutable(defaultApplication))
            {
                ShowMessage(
                    "Windows currently routes this extension to KEEPER, but no original application was saved for it. Temporarily set Word, Excel, your PDF reader, or the correct app as the Windows default for this extension, then try again.",
                    "Original application is not known");
                return;
            }

            if (!WindowsFileAssociation.IsKeeperFileAssociationRegistered())
            {
                var legacyAssociationNotice = WindowsFileAssociation.IsLegacyKeeperAssociationRegistered()
                    ? "An older KEEPER version currently owns .KEEPER. If you approve, only the .KEEPER mapping will be updated to this installation; the old KEEPER registration data will remain. "
                    : string.Empty;
                var approval = MessageBox.Show(
                    this,
                    legacyAssociationNotice +
                    "To make double-click open this protected file in KEEPER, KEEPER needs to install or repair its own per-user .KEEPER handler. " +
                    "This affects only files ending in .KEEPER; it does not change .docx, .pdf, Word, Excel, or their icons. " +
                    "The KEEPER icon will be used for .KEEPER files. No system-wide setting or other file type will be changed.\n\n" +
                    "Allow KEEPER to install or repair this handler for your Windows account?",
                    "Allow .KEEPER file association",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);

                if (approval != MessageBoxResult.Yes)
                {
                    SetStatus("Protection canceled. No Windows association was changed.");
                    return;
                }

                // This is the only registry write in the file-open workflow, and it follows explicit approval.
                WindowsFileAssociation.RegisterKeeperFileAssociation();
            }

            var record = _protectionStore.Protect(
                filePath,
                password,
                defaultApplication);

            AddHistory("Lock file", record.FileName, "Registered");
            ReloadProtectedFiles();

            ProtectedFilesList.SelectedItem = _protectedFiles.FirstOrDefault(item =>
                string.Equals(item.FilePath, record.FilePath, StringComparison.OrdinalIgnoreCase));
            SelectedFilePath.Text = record.FilePath;
            ProtectPassword.Clear();
            ConfirmProtectPassword.Clear();
            PasswordStrengthText.Text = "Password strength: not set";

            ProtectResultText.Text = "Password saved. The filename now ends in .KEEPER. The original name and extension will be restored when you remove the password. File contents were not converted or encrypted.";

            SetStatus("File password registered.");

            var openInstruction = "Double-click the .KEEPER file to open the KEEPER password prompt. After the correct password, the original application opens the file.";

            var associationNote = "Only KEEPER's .KEEPER handler was installed or repaired after your approval. The default applications for .docx, .pdf, and other original file types were not changed.";

            ShowMessage(
                "The password record was saved for " + record.FileName + ".\n\n" +
                openInstruction + "\n\n" +
                associationNote,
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
            : "Remove the KEEPER password and restore the original file name and extension: " + Path.GetFileName(selected.OriginalFilePath) + "? The file contents will not be changed.";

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
                // Keep the restored source path in the protection form. Previously this
                // field still pointed at the now-renamed .KEEPER path, so Protect tried
                // to register a file that no longer existed after an unprotect operation.
                var restoredFilePath = selected.KeepOriginalExtension
                    ? selected.FilePath
                    : selected.OriginalFilePath;

                AddHistory("Unlock file", selected.FileName, "Removed");

                ReloadProtectedFiles();
                ProtectedFilesList.SelectedItem = null;
                SelectedFilePath.Text = File.Exists(restoredFilePath)
                    ? restoredFilePath
                    : string.Empty;
                ProtectPassword.Clear();
                ConfirmProtectPassword.Clear();
                PasswordStrengthText.Text = "Password strength: not set";

                SetStatus("File password record removed. The original file is ready to protect again.");
                ProtectResultText.Text = "Password removed. The original filename and extension have been restored. You can set a new password for this file now.";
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

    private void ReloadProtectedFiles()
    {
        _protectedFiles.Clear();
        foreach (var record in _protectionStore.GetAll())
            _protectedFiles.Add(record);

        RefreshDashboard();
    }

    private void Application_PreProcessInput(object sender, PreProcessInputEventArgs e)
    {
        // Track keyboard and mouse input across all KEEPER windows, including dialogs.
        if (e.StagingItem.Input is MouseEventArgs or KeyboardEventArgs)
            _lastUserActivityUtc = DateTime.UtcNow;
    }

    private void IdleLockTimer_Tick(object? sender, EventArgs e)
    {
        if (!_appLockService.HasPassword || _isLockDialogOpen)
            return;

        if (DateTime.UtcNow - _lastUserActivityUtc < TimeSpan.FromSeconds(30))
            return;

        LockForInactivity();
    }

    private void LockForInactivity()
    {
        if (_isLockDialogOpen || !_appLockService.HasPassword)
            return;

        _isLockDialogOpen = true;
        _idleLockTimer.Stop();
        _dashboardRefreshTimer.Stop();

        try
        {
            var prompt = new AppLockWindow(
                _appLockService,
                AppLockWindowMode.Unlock)
            {
                Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner
            };

            if (prompt.ShowDialog() != true)
            {
                Close();
                return;
            }

            _lastUserActivityUtc = DateTime.UtcNow;
            SetStatus("Workspace unlocked.");
            RefreshDashboardSystemStatus();
        }
        catch (Exception exception)
        {
            KeeperDiagnostics.LogException(exception, "UnlockAfterInactivity");
            ShowMessage(
                "KEEPER could not unlock safely. The application will close. " + exception.Message,
                "Workspace remains locked");
            Close();
            return;
        }
        finally
        {
            _isLockDialogOpen = false;
            if (IsLoaded && IsVisible)
            {
                _dashboardRefreshTimer.Start();
                if (_appLockService.HasPassword)
                    _idleLockTimer.Start();
            }
        }
    }

    private void ShowAppLockReminderIfNeeded()
    {
        if (_appLockService.HasPassword || _appLockService.HasDismissedReminder)
            return;

        // Showing the reminder does not dismiss it. Persist only an explicit
        // user dismissal or successful master-password creation.
        AppLockReminderBanner.Visibility = Visibility.Visible;
    }

    private void RefreshAppLockSettingsUi()
    {
        bool enabled = _appLockService.HasPassword;
        AppLockStatusText.Text = enabled
            ? "Master password is active. KEEPER locks at startup and after 30 seconds of inactivity."
            : "No master password is set. Add one to require authentication when KEEPER opens.";

        AppLockSettingsButton.Visibility = enabled
            ? Visibility.Collapsed
            : Visibility.Visible;
        ChangeAppLockSettingsButton.Visibility = enabled
            ? Visibility.Visible
            : Visibility.Collapsed;
        RemoveAppLockSettingsButton.Visibility = enabled
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void AppLockSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        OpenAppLockSetup();
    }

    private void ChangeAppLockSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_appLockService.HasPassword)
        {
            OpenAppLockSetup();
            return;
        }

        _idleLockTimer.Stop();
        try
        {
            var verify = new AppLockWindow(
                _appLockService,
                AppLockWindowMode.VerifyCurrent)
            {
                Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner
            };

            if (verify.ShowDialog() != true || string.IsNullOrEmpty(verify.VerifiedPassword))
                return;

            var change = new AppLockWindow(
                _appLockService,
                AppLockWindowMode.Change,
                verify.VerifiedPassword)
            {
                Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner
            };

            if (change.ShowDialog() != true)
                return;

            RefreshAppLockSettingsUi();
            SetStatus("Master password changed successfully.");
        }
        catch (Exception exception)
        {
            KeeperDiagnostics.LogException(exception, "ChangeAppLockPassword");
            ShowMessage(
                "KEEPER could not change the master password. The existing password remains active.",
                "Password was not changed");
        }
        finally
        {
            if (_appLockService.HasPassword && IsLoaded && IsVisible)
            {
                _lastUserActivityUtc = DateTime.UtcNow;
                _idleLockTimer.Start();
            }
        }
    }

    private void RemoveAppLockSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_appLockService.HasPassword)
            return;

        _idleLockTimer.Stop();
        try
        {
            var remove = new AppLockWindow(
                _appLockService,
                AppLockWindowMode.Remove)
            {
                Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner
            };

            if (remove.ShowDialog() != true)
                return;

            RefreshAppLockSettingsUi();
            ShowAppLockReminderIfNeeded();
            SetStatus("Master password removed. Application locking is disabled.");
        }
        catch (Exception exception)
        {
            KeeperDiagnostics.LogException(exception, "RemoveAppLockPassword");
            ShowMessage(
                "KEEPER could not remove the master password. The existing protection remains active.",
                "Password was not removed");
        }
        finally
        {
            if (_appLockService.HasPassword && IsLoaded && IsVisible)
            {
                _lastUserActivityUtc = DateTime.UtcNow;
                _idleLockTimer.Start();
            }
        }
    }

    private void AppLockReminderSetPassword_Click(object sender, RoutedEventArgs e)
    {
        OpenAppLockSetup();
    }

    private void DismissAppLockReminder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _appLockService.MarkReminderDismissed();
            AppLockReminderBanner.Visibility = Visibility.Collapsed;
            SetStatus("Master password reminder dismissed.");
        }
        catch (Exception exception)
        {
            KeeperDiagnostics.LogException(exception, "DismissAppLockReminder");
            ShowMessage(
                "KEEPER could not save your choice. The reminder will stay visible and appear again next time. " +
                exception.Message,
                "Reminder was not dismissed");
        }
    }

    private void OpenAppLockSetup()
    {
        if (_appLockService.HasPassword)
        {
            RefreshAppLockSettingsUi();
            return;
        }

        try
        {
            var setup = new AppLockWindow(
                _appLockService,
                AppLockWindowMode.Create)
            {
                Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner
            };

            if (setup.ShowDialog() != true)
                return;

            AppLockReminderBanner.Visibility = Visibility.Collapsed;
            RefreshAppLockSettingsUi();
            _lastUserActivityUtc = DateTime.UtcNow;
            _idleLockTimer.Start();
            SetStatus("Master password enabled. KEEPER will lock after 30 seconds of inactivity.");
        }
        catch (Exception exception)
        {
            KeeperDiagnostics.LogException(exception, "SetAppLockPassword");
            ShowMessage(
                "KEEPER could not save the master password. No password was enabled. " + exception.Message,
                "Password was not saved");
        }
    }

    private void SelectLightTheme_Click(object sender, RoutedEventArgs e)
    {
        SetTheme(false);
    }

    private void SelectDarkTheme_Click(object sender, RoutedEventArgs e)
    {
        SetTheme(true);
    }

    private void SetTheme(bool isDarkTheme)
    {
        if (_settings.IsDarkTheme == isDarkTheme)
        {
            UpdateThemeSelection();
            return;
        }

        _settings.IsDarkTheme = isDarkTheme;
        ApplyTheme();
        _dataStore.SaveSettings(_settings);
        SetStatus(isDarkTheme ? "Dark theme enabled." : "Light theme enabled.");
    }

    private void UpdateThemeSelection()
    {
        LightThemeOption.Style = (Style)FindResource(
            _settings.IsDarkTheme ? "ThemeOptionButton" : "ThemeOptionSelected");
        DarkThemeOption.Style = (Style)FindResource(
            _settings.IsDarkTheme ? "ThemeOptionSelected" : "ThemeOptionButton");

        LightThemeSelectedBadge.Visibility = _settings.IsDarkTheme
            ? Visibility.Collapsed
            : Visibility.Visible;
        DarkThemeSelectedBadge.Visibility = _settings.IsDarkTheme
            ? Visibility.Visible
            : Visibility.Collapsed;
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

        try
        {
            _dataStore.ClearHistory();
            _history.Clear();
            RefreshDashboard();
            SetStatus("Activity history cleared.");
        }
        catch (Exception exception)
        {
            KeeperDiagnostics.LogException(exception, "ClearHistory");
            ShowMessage(
                "KEEPER could not clear the activity history. The existing history has been preserved. " + exception.Message,
                "History could not be cleared");
        }
    }

    private void AddHistory(string operation, string fileName, string status)
    {
        try
        {
            var history = _dataStore.AppendHistory(new ActivityEntry
            {
                Timestamp = DateTime.Now,
                Operation = operation,
                FileName = fileName,
                Status = status
            });

            ReplaceVisibleHistory(history);
        }
        catch (Exception exception)
        {
            // Activity history is diagnostic only. A logging failure must never
            // turn a completed protect/unprotect operation into a reported failure.
            KeeperDiagnostics.LogException(exception, "AddHistory");
        }
    }

    private void ReplaceVisibleHistory(IEnumerable<ActivityEntry> history)
    {
        _history.Clear();
        foreach (var item in history.Where(IsFileAccessEvent)
                     .OrderByDescending(entry => entry.Timestamp)
                     .Take(250))
        {
            _history.Add(item);
        }

        RefreshDashboard();
    }

    private void Window_Activated(object? sender, EventArgs e)
    {
        try
        {
            ReplaceVisibleHistory(_dataStore.LoadHistory());
        }
        catch (Exception exception)
        {
            KeeperDiagnostics.LogException(exception, "RefreshActivityHistory");
        }
    }

    private void DashboardRefreshTimer_Tick(object? sender, EventArgs e)
    {
        RefreshDashboardSystemStatus();
    }

    private void RefreshDashboardSystemStatus()
    {
        var now = DateTime.Now;
        DashboardDigitalClockText.Text = now.ToString("HH:mm:ss");
        DashboardClockDateText.Text = now.ToString("ddd, dd MMM yyyy").ToUpperInvariant();

        double seconds = now.Second + now.Millisecond / 1000d;
        if (ClockSecondHand.RenderTransform is RotateTransform secondRotation)
            secondRotation.Angle = seconds * 6d;
        if (ClockMinuteHand.RenderTransform is RotateTransform minuteRotation)
            minuteRotation.Angle = now.Minute * 6d + seconds / 10d;
        if (ClockHourHand.RenderTransform is RotateTransform hourRotation)
            hourRotation.Angle = (now.Hour % 12) * 30d + now.Minute * 0.5d + seconds / 120d;

        long currentSecond = now.Ticks / TimeSpan.TicksPerSecond;
        if (currentSecond == _lastSystemMetricsRefreshSecond)
            return;

        _lastSystemMetricsRefreshSecond = currentSecond;
        var snapshot = _systemStatusService.Capture();

        DashboardSystemHealthStatusText.Text = snapshot.IsMonitoringAvailable
            ? "SYSTEM ONLINE"
            : "LIMITED DATA";
        DashboardSystemStatusIndicator.Fill = snapshot.IsMonitoringAvailable
            ? (Brush)FindResource("SuccessBrush")
            : (Brush)FindResource("WarningBrush");

        if (snapshot.CpuUsagePercent is double cpuUsage)
        {
            UpdateDashboardMetric(
                DashboardCpuValueText,
                DashboardCpuDetailText,
                DashboardCpuSparklineFill,
                DashboardCpuSparklineGlow,
                DashboardCpuSparkline,
                _dashboardCpuHistory,
                cpuUsage,
                $"{snapshot.LogicalProcessorCount} logical processors · {snapshot.Architecture}");
        }
        else
        {
            DashboardCpuValueText.Text = "—";
            DashboardCpuDetailText.Text = "Sampling processor activity…";
        }

        if (snapshot.TotalPhysicalMemoryBytes is ulong totalMemory && totalMemory > 0 &&
            snapshot.AvailablePhysicalMemoryBytes is ulong availableMemory &&
            availableMemory <= totalMemory)
        {
            ulong usedMemory = totalMemory - availableMemory;
            double memoryUsage = usedMemory * 100d / totalMemory;
            UpdateDashboardMetric(
                DashboardMemoryValueText,
                DashboardMemoryDetailText,
                DashboardMemorySparklineFill,
                DashboardMemorySparklineGlow,
                DashboardMemorySparkline,
                _dashboardMemoryHistory,
                memoryUsage,
                $"{FormatSystemBytes(usedMemory)} / {FormatSystemBytes(totalMemory)} used");
        }
        else
        {
            DashboardMemoryValueText.Text = "N/A";
            DashboardMemoryDetailText.Text = "Physical memory unavailable";
        }

        if (snapshot.TotalSystemDriveBytes is ulong totalDrive && totalDrive > 0 &&
            snapshot.AvailableSystemDriveBytes is ulong availableDrive &&
            availableDrive <= totalDrive)
        {
            ulong usedDrive = totalDrive - availableDrive;
            double diskUsage = usedDrive * 100d / totalDrive;
            UpdateDashboardMetric(
                DashboardDiskValueText,
                DashboardDiskDetailText,
                DashboardDiskSparklineFill,
                DashboardDiskSparklineGlow,
                DashboardDiskSparkline,
                _dashboardDiskHistory,
                diskUsage,
                $"{snapshot.SystemDrive} · {FormatSystemBytes(availableDrive)} free");
        }
        else
        {
            DashboardDiskValueText.Text = "N/A";
            DashboardDiskDetailText.Text = "System drive unavailable";
        }

        SystemUptimeValueText.Text = FormatSystemUptime(snapshot.Uptime);
        SystemUptimeDetailText.Text = $"Since boot · {snapshot.Uptime:hh\\:mm\\:ss}";
    }

    private void UpdateDashboardMetric(
        TextBlock valueText,
        TextBlock detailText,
        System.Windows.Shapes.Path fillPath,
        System.Windows.Shapes.Path glowPath,
        System.Windows.Shapes.Path linePath,
        List<double> history,
        double percentage,
        string detail)
    {
        double safePercentage = Math.Clamp(percentage, 0d, 100d);
        valueText.Text = $"{safePercentage:0}%";
        detailText.Text = detail;

        var metricBrush = (Brush)FindResource(safePercentage >= 90d
            ? "WarningBrush"
            : "AccentBrush");
        valueText.Foreground = metricBrush;

        fillPath.Fill = (Brush)FindResource("AccentSoftBrush");
        glowPath.Stroke = metricBrush;
        linePath.Stroke = metricBrush;

        AddDashboardSparklineSample(history, safePercentage);
        RefreshDashboardSparkline(history, fillPath, glowPath, linePath);
    }

    private static void AddDashboardSparklineSample(List<double> history, double sample)
    {
        if (double.IsNaN(sample) || double.IsInfinity(sample))
            return;

        history.Add(Math.Clamp(sample, 0d, 100d));
        if (history.Count > DashboardSparklineSampleLimit)
            history.RemoveAt(0);
    }

    private static void RefreshDashboardSparkline(
        IReadOnlyList<double> history,
        System.Windows.Shapes.Path fillPath,
        System.Windows.Shapes.Path glowPath,
        System.Windows.Shapes.Path linePath)
    {
        var line = BuildDashboardSparklineGeometry(history, closeToBaseline: false);
        var fill = BuildDashboardSparklineGeometry(history, closeToBaseline: true);
        linePath.Data = line;
        glowPath.Data = line;
        fillPath.Data = fill;
    }

    private static Geometry? BuildDashboardSparklineGeometry(
        IReadOnlyList<double> history,
        bool closeToBaseline)
    {
        if (history.Count < 2)
            return null;

        const double width = 100d;
        const double height = 34d;
        const double topPadding = 4d;
        const double bottomPadding = 3d;
        double plotHeight = height - topPadding - bottomPadding;
        var points = new Point[history.Count];

        for (int i = 0; i < history.Count; i++)
        {
            double x = width * i / (history.Count - 1d);
            double y = height - bottomPadding -
                       (Math.Clamp(history[i], 0d, 100d) / 100d * plotHeight);
            points[i] = new Point(x, y);
        }

        var figure = new PathFigure
        {
            StartPoint = points[0],
            IsClosed = closeToBaseline,
            IsFilled = closeToBaseline
        };

        for (int i = 0; i < points.Length - 1; i++)
        {
            Point previous = points[Math.Max(0, i - 1)];
            Point current = points[i];
            Point next = points[i + 1];
            Point following = points[Math.Min(points.Length - 1, i + 2)];

            var controlOne = new Point(
                current.X + (next.X - previous.X) / 6d,
                current.Y + (next.Y - previous.Y) / 6d);
            var controlTwo = new Point(
                next.X - (following.X - current.X) / 6d,
                next.Y - (following.Y - current.Y) / 6d);

            figure.Segments.Add(new BezierSegment(controlOne, controlTwo, next, true));
        }

        if (closeToBaseline)
        {
            figure.Segments.Add(new LineSegment(new Point(width, height), true));
            figure.Segments.Add(new LineSegment(new Point(0d, height), true));
        }

        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        return geometry;
    }

    private static string FormatSystemBytes(ulong bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        int unitIndex = 0;

        while (value >= 1024 && unitIndex < units.Length - 1)
        {
            value /= 1024;
            unitIndex++;
        }

        return $"{value:0.#} {units[unitIndex]}";
    }

    private static string FormatSystemUptime(TimeSpan uptime)
    {
        if (uptime.TotalDays >= 1)
            return $"{(int)uptime.TotalDays}d {uptime.Hours:00}h {uptime.Minutes:00}m";

        return $"{uptime.Hours:00}h {uptime.Minutes:00}m {uptime.Seconds:00}s";
    }

    private void RefreshDashboard()
    {
        var protectedCount = _protectedFiles.Count;
        ProtectedFilesCountText.Text = protectedCount.ToString();
        AccessEventsCountText.Text = _history.Count.ToString();
        ActivityEmptyState.Visibility = _history.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        DashboardActivityGrid.ItemsSource = _history.Take(3).ToList();
        DashboardActivityEmptyState.Visibility = _history.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ProtectedFilesEmptyState.Visibility = protectedCount == 0 ? Visibility.Visible : Visibility.Collapsed;

        var latest = _history.OrderByDescending(entry => entry.Timestamp).FirstOrDefault();
        DashboardLatestEventStatusText.Text = latest is null
            ? "No activity"
            : latest.Status;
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
            SetBrush("ChromeBackground", "#0A1411");
            SetBrush("ChromeBorder", "#234333");
            SetBrush("ChromeButtonForeground", "#8EA99A");
            SetBrush("ChromeButtonHoverForeground", "#E8F5EC");
            SetBrush("ChromeButtonHoverBackground", "#14271E");
            SetBrush("ChromeCloseHoverBackground", "#B42332");
            SetBrush("ChromeCloseHoverForeground", "#FFFFFF");
            SetBrush("ChromeBadgeForeground", "#061B13");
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
            SetBrush("ChromeBackground", "#EAF0F6");
            SetBrush("ChromeBorder", "#D8E1EB");
            SetBrush("ChromeButtonForeground", "#65768B");
            SetBrush("ChromeButtonHoverForeground", "#17263A");
            SetBrush("ChromeButtonHoverBackground", "#FFFFFF");
            SetBrush("ChromeCloseHoverBackground", "#FCE8E8");
            SetBrush("ChromeCloseHoverForeground", "#B42332");
            SetBrush("ChromeBadgeForeground", "#06251F");
        }

        UpdateThemeSelection();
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
        if (_fileEncryptionInProgress)
        {
            MessageBoxResult choice = MessageBox.Show(
                this,
                "A file encryption operation is still running. Cancel it safely and close KEEPER?",
                "File operation in progress",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (choice == MessageBoxResult.Yes)
            {
                _closeAfterFileEncryption = true;
                _fileEncryptionCancellation?.Cancel();
            }

            e.Cancel = true;
            return;
        }

        _idleLockTimer.Stop();
        InputManager.Current.PreProcessInput -= Application_PreProcessInput;
        _dashboardRefreshTimer.Stop();

        try
        {
            _dataStore.SaveSettings(_settings);
        }
        catch (Exception exception)
        {
            // Settings are preferences only; never block closing or interrupt file operations.
            KeeperDiagnostics.LogException(exception, "SaveSettingsOnClose");
        }
    }
}