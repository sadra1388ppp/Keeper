using System.Collections.ObjectModel;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using Keeper.Core.Models;
using Keeper.Core.Services;
using Keeper.Desktop.Models;
using Keeper.Desktop.Services;
using Microsoft.Win32;

namespace Keeper.Desktop;

public partial class MainWindow : Window
{
    private readonly FileEncryptor _encryptor = new();
    private readonly FileDecryptor _decryptor = new();
    private readonly FolderEncryptor _folderEncryptor = new();
    private readonly FolderDecryptor _folderDecryptor = new();
    private readonly LocalDataStore _dataStore = new();
    private readonly ObservableCollection<string> _encryptFiles = [];
    private readonly ObservableCollection<string> _encryptFolders = [];
    private readonly ObservableCollection<string> _decryptFiles = [];
    private readonly ObservableCollection<EditSession> _sessions = [];
    private readonly ObservableCollection<ActivityEntry> _history = [];
    private readonly string _temporaryRoot;
    private readonly TemporaryWorkspace _temporaryWorkspace;
    private CancellationTokenSource? _activeOperation;
    private KeeperSettings _settings;
    private bool _isSyncingPasswordFields;
    private readonly string? _startupPackagePath;

    public MainWindow(string? startupPackagePath = null)
    {
        _startupPackagePath = startupPackagePath;
        InitializeComponent();

        _settings = _dataStore.LoadSettings();
        _temporaryWorkspace = new TemporaryWorkspace(_dataStore.TemporaryRoot);
        _temporaryRoot = _temporaryWorkspace.RootPath;

        EncryptFilesList.ItemsSource = _encryptFiles;
        EncryptFoldersList.ItemsSource = _encryptFolders;
        DecryptFilesList.ItemsSource = _decryptFiles;
        SessionsList.ItemsSource = _sessions;
        ActivityGrid.ItemsSource = _history;

        foreach (var item in _dataStore.LoadHistory().OrderByDescending(x => x.Timestamp))
            _history.Add(item);

        Directory.CreateDirectory(_settings.OutputFolder);
        EncryptOutputFolder.Text = _settings.OutputFolder;
        DecryptOutputFolder.Text = _settings.OutputFolder;
        SettingsOutputFolder.Text = _settings.OutputFolder;
        ApplyTheme();
        RefreshDashboard();
        UpdateNavigationState(0);
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        var workArea = SystemParameters.WorkArea;
        if (!workArea.IsEmpty && workArea.Width > 0 && workArea.Height > 0)
        {
            MinWidth = Math.Min(1040, workArea.Width * 0.82);
            MinHeight = Math.Min(640, workArea.Height * 0.82);
            Width = Math.Min(1360, workArea.Width * 0.90);
            Height = Math.Min(860, workArea.Height * 0.90);
            Left = workArea.Left + (workArea.Width - Width) / 2;
            Top = workArea.Top + (workArea.Height - Height) / 2;
        }

        WindowState = WindowState.Normal;
        MainTabs.SelectedIndex = 0;
        PageTitle.Text = "Dashboard";
        PageSubtitle.Text = "A calm, secure place for your important files.";
        UpdateNavigationState(0);
        ApplyResponsiveLayout();

        if (!string.IsNullOrWhiteSpace(_startupPackagePath))
        {
            NavigateTo(2);
            await OpenPackageFromShellAsync(_startupPackagePath);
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

        if (ActualWidth < 1180)
        {
            SidebarColumn.Width = new GridLength(218);
            WorkspaceGrid.Margin = new Thickness(22, 18, 22, 22);
        }
        else
        {
            SidebarColumn.Width = new GridLength(246);
            WorkspaceGrid.Margin = new Thickness(34, 25, 34, 28);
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
            0 => ("Dashboard", "A simple place to protect and access your files."),
            1 => ("Protect files", "Create password-protected .keeper files."),
            2 => ("Decrypt files", "Restore files or open them with another application."),
            3 => ("Advanced protection", "Transparent in-place file locking is not included in this release."),
            4 => ("Activity", "A private, local record of recent operations."),
            _ => ("Settings", "Adjust Keeper for this computer.")
        };
        PageTitle.Text = page.Item1;
        PageSubtitle.Text = page.Item2;
        UpdateNavigationState(index);
    }

    private void GoEncrypt_Click(object sender, RoutedEventArgs e) => NavigateTo(1);
    private void GoDecrypt_Click(object sender, RoutedEventArgs e) => NavigateTo(2);

    private void NavigateTo(int index)
    {
        Navigate_Click(new Button { Tag = index }, new RoutedEventArgs());
    }

    private void AddEncryptFiles_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Choose files to encrypt", Multiselect = true, CheckFileExists = true };
        if (dialog.ShowDialog(this) != true) return;

        foreach (var file in dialog.FileNames)
            if (!_encryptFiles.Contains(file, StringComparer.OrdinalIgnoreCase))
                _encryptFiles.Add(file);
    }

    private void RemoveEncryptFile_Click(object sender, RoutedEventArgs e)
    {
        if (EncryptFilesList.SelectedItem is string selected)
            _encryptFiles.Remove(selected);
    }

    private void FilesList_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void EncryptFiles_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
        foreach (var file in files.Where(File.Exists))
            if (!_encryptFiles.Contains(file, StringComparer.OrdinalIgnoreCase))
                _encryptFiles.Add(file);
        SetStatus("Dropped files added to the encryption list.");
    }

    private void DecryptFiles_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
        foreach (var file in files.Where(File.Exists).Where(x => string.Equals(Path.GetExtension(x), ".keeper", StringComparison.OrdinalIgnoreCase)))
            if (!_decryptFiles.Contains(file, StringComparer.OrdinalIgnoreCase))
                _decryptFiles.Add(file);
        SetStatus("Keeper packages added to the decryption list.");
    }

    private void ClearEncryptFiles_Click(object sender, RoutedEventArgs e) => _encryptFiles.Clear();

    private void AddEncryptFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Choose a folder to encrypt",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
        };
        if (dialog.ShowDialog(this) == true &&
            !_encryptFolders.Contains(dialog.FolderName, StringComparer.OrdinalIgnoreCase))
        {
            _encryptFolders.Add(dialog.FolderName);
        }
    }

    private void RemoveEncryptFolder_Click(object sender, RoutedEventArgs e)
    {
        if (EncryptFoldersList.SelectedItem is string selected)
            _encryptFolders.Remove(selected);
    }

    private void EncryptFolders_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;
        foreach (var path in paths.Where(Directory.Exists))
            if (!_encryptFolders.Contains(path, StringComparer.OrdinalIgnoreCase))
                _encryptFolders.Add(path);
        SetStatus("Dropped folders added to the encryption list.");
    }

    private void GeneratePassword_Click(object sender, RoutedEventArgs e)
    {
        var password = PasswordTools.Generate();
        EncryptPassword.Password = password;
        ConfirmPassword.Password = password;
        SetStatus("A new strong password was generated. Save it somewhere safe.");
    }

    private void EncryptPassword_Changed(object sender, RoutedEventArgs e)
    {
        CopyPasswordBoxToVisible(EncryptPassword, EncryptPasswordVisible);
        PasswordStrengthText.Text = PasswordTools.Describe(EncryptPassword.Password);
    }

    private void ConfirmPassword_Changed(object sender, RoutedEventArgs e)
    {
        CopyPasswordBoxToVisible(ConfirmPassword, ConfirmPasswordVisible);
    }

    private void DecryptPassword_Changed(object sender, RoutedEventArgs e)
    {
        CopyPasswordBoxToVisible(DecryptPassword, DecryptPasswordVisible);
    }

    private void EncryptPasswordVisible_TextChanged(object sender, TextChangedEventArgs e)
    {
        CopyVisibleToPasswordBox(EncryptPasswordVisible, EncryptPassword);
        PasswordStrengthText.Text = PasswordTools.Describe(EncryptPassword.Password);
    }

    private void ConfirmPasswordVisible_TextChanged(object sender, TextChangedEventArgs e)
    {
        CopyVisibleToPasswordBox(ConfirmPasswordVisible, ConfirmPassword);
    }

    private void DecryptPasswordVisible_TextChanged(object sender, TextChangedEventArgs e)
    {
        CopyVisibleToPasswordBox(DecryptPasswordVisible, DecryptPassword);
    }

    private void ToggleEncryptPasswordVisibility_Click(object sender, RoutedEventArgs e)
    {
        TogglePasswordVisibility(EncryptPassword, EncryptPasswordVisible, ToggleEncryptPasswordVisibilityButton);
    }

    private void ToggleConfirmPasswordVisibility_Click(object sender, RoutedEventArgs e)
    {
        TogglePasswordVisibility(ConfirmPassword, ConfirmPasswordVisible, ToggleConfirmPasswordVisibilityButton);
    }

    private void ToggleDecryptPasswordVisibility_Click(object sender, RoutedEventArgs e)
    {
        TogglePasswordVisibility(DecryptPassword, DecryptPasswordVisible, ToggleDecryptPasswordVisibilityButton);
    }

    private void CopyPasswordBoxToVisible(PasswordBox passwordBox, TextBox visibleTextBox)
    {
        if (_isSyncingPasswordFields || visibleTextBox.Visibility != Visibility.Visible)
            return;

        try
        {
            _isSyncingPasswordFields = true;
            visibleTextBox.Text = passwordBox.Password;
        }
        finally
        {
            _isSyncingPasswordFields = false;
        }
    }

    private void CopyVisibleToPasswordBox(TextBox visibleTextBox, PasswordBox passwordBox)
    {
        if (_isSyncingPasswordFields || visibleTextBox.Visibility != Visibility.Visible)
            return;

        try
        {
            _isSyncingPasswordFields = true;
            passwordBox.Password = visibleTextBox.Text;
        }
        finally
        {
            _isSyncingPasswordFields = false;
        }
    }

    private void TogglePasswordVisibility(PasswordBox passwordBox, TextBox visibleTextBox, Button toggleButton)
    {
        if (visibleTextBox.Visibility == Visibility.Visible)
        {
            try
            {
                _isSyncingPasswordFields = true;
                passwordBox.Password = visibleTextBox.Text;
                visibleTextBox.Clear();
            }
            finally
            {
                _isSyncingPasswordFields = false;
            }

            visibleTextBox.Visibility = Visibility.Collapsed;
            passwordBox.Visibility = Visibility.Visible;
            toggleButton.Content = "\uE890";
            toggleButton.ToolTip = "Show password";
            passwordBox.Focus();
            return;
        }

        visibleTextBox.Text = passwordBox.Password;
        passwordBox.Visibility = Visibility.Collapsed;
        visibleTextBox.Visibility = Visibility.Visible;
        toggleButton.Content = "\uE8A7";
        toggleButton.ToolTip = "Hide password";
        visibleTextBox.Focus();
        visibleTextBox.CaretIndex = visibleTextBox.Text.Length;
    }

    private void AddDecryptFiles_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Choose Keeper packages",
            Multiselect = true,
            CheckFileExists = true,
            Filter = "Keeper packages (*.keeper)|*.keeper|All files (*.*)|*.*"
        };
        if (dialog.ShowDialog(this) != true) return;

        foreach (var file in dialog.FileNames)
            if (!_decryptFiles.Contains(file, StringComparer.OrdinalIgnoreCase))
                _decryptFiles.Add(file);
    }

    private void RemoveDecryptFile_Click(object sender, RoutedEventArgs e)
    {
        if (DecryptFilesList.SelectedItem is string selected)
            _decryptFiles.Remove(selected);
    }

    private void BrowseOutput_Click(object sender, RoutedEventArgs e) => ChooseFolder(EncryptOutputFolder);
    private void BrowseDecryptOutput_Click(object sender, RoutedEventArgs e) => ChooseFolder(DecryptOutputFolder);
    private void BrowseSettingsOutput_Click(object sender, RoutedEventArgs e) => ChooseFolder(SettingsOutputFolder);

    private void ChooseFolder(System.Windows.Controls.TextBox target)
    {
        var initial = Directory.Exists(target.Text)
            ? target.Text
            : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var dialog = new OpenFolderDialog { Title = "Choose output folder", InitialDirectory = initial };
        if (dialog.ShowDialog(this) == true)
        {
            target.Text = dialog.FolderName;
            if (target == SettingsOutputFolder)
            {
                EncryptOutputFolder.Text = dialog.FolderName;
                DecryptOutputFolder.Text = dialog.FolderName;
            }
        }
    }

    private async void Encrypt_Click(object sender, RoutedEventArgs e)
    {
        if (_encryptFiles.Count == 0 && _encryptFolders.Count == 0)
        {
            ShowMessage("Choose at least one file or folder to encrypt.");
            return;
        }

        var password = EncryptPassword.Password;
        if (string.IsNullOrWhiteSpace(password) || password.Length < 8 || password != ConfirmPassword.Password)
        {
            ShowMessage("Use a password with at least 8 characters and confirm that both fields match.");
            return;
        }

        var outputFolder = string.IsNullOrWhiteSpace(EncryptOutputFolder.Text) ? _settings.OutputFolder : EncryptOutputFolder.Text;
        Directory.CreateDirectory(outputFolder);
        var operation = new CancellationTokenSource();
        _activeOperation = operation;
        SetBusy(true);
        var completed = 0;
        var failures = new List<string>();
        var cancelled = false;

        try
        {
            foreach (var source in _encryptFiles.ToList())
            {
                try
                {
                    operation.Token.ThrowIfCancellationRequested();
                    var name = Path.GetFileName(source) + ".keeper";
                    var destination = GetUniquePath(Path.Combine(outputFolder, name));
                    var progress = new Progress<TransferProgress>(p =>
                    {
                        EncryptProgress.Value = p.Percent;
                        StatusText.Text = p.Operation + " · " + p.Percent.ToString("0") + "%";
                    });
                    await _encryptor.EncryptAsync(source, destination, password, progress, operation.Token);

                    var originalMovedToRecycleBin = false;
                    if (MoveOriginalToRecycleBinCheckBox.IsChecked == true)
                    {
                        try
                        {
                            StatusText.Text = "Verifying encrypted package before moving the original...";
                            await VerifyEncryptedPackageMatchesSourceAsync(
                                source, destination, password, operation.Token);

                            Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(
                                source,
                                Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                                Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                            originalMovedToRecycleBin = true;
                        }
                        catch (Exception verificationOrRecycleError)
                        {
                            failures.Add(
                                Path.GetFileName(source) +
                                " was encrypted, but the original was kept: " +
                                verificationOrRecycleError.Message);
                        }
                    }

                    AddHistory(
                        "Encrypt",
                        Path.GetFileName(source),
                        new FileInfo(destination).Length,
                        originalMovedToRecycleBin ? "Completed; original in Recycle Bin" : "Completed");
                    if (originalMovedToRecycleBin)
                        _encryptFiles.Remove(source);
                    completed++;
                }
                catch (OperationCanceledException)
                {
                    cancelled = true;
                    break;
                }
                catch (Exception ex)
                {
                    failures.Add(Path.GetFileName(source) + ": " + ex.Message);
                    AddHistory("Encrypt", Path.GetFileName(source), File.Exists(source) ? new FileInfo(source).Length : 0, "Failed");
                }
            }

            if (!cancelled && !operation.IsCancellationRequested)
            {
                foreach (var sourceFolder in _encryptFolders.ToList())
                {
                    try
                    {
                        operation.Token.ThrowIfCancellationRequested();
                        StatusText.Text = "Preparing folder archive...";
                        var folderName = new DirectoryInfo(sourceFolder).Name;
                        var destination = GetUniquePath(Path.Combine(outputFolder, folderName + ".keeper"));
                        var progress = new Progress<TransferProgress>(p =>
                        {
                            EncryptProgress.Value = p.Percent;
                            StatusText.Text = p.Operation + " · " + p.Percent.ToString("0") + "%";
                        });
                        var result = await _folderEncryptor.EncryptFolderAsync(
                            sourceFolder, destination, password, progress, operation.Token);
                        AddHistory("Encrypt folder", result.FolderName, result.OriginalSizeBytes, "Completed");
                        completed++;
                    }
                    catch (OperationCanceledException)
                    {
                        cancelled = true;
                        break;
                    }
                    catch (Exception ex)
                    {
                        failures.Add(Path.GetFileName(sourceFolder) + ": " + ex.Message);
                        AddHistory("Encrypt folder", Path.GetFileName(sourceFolder), 0, "Failed");
                    }
                }
            }

            EncryptResultText.Text = completed + " item(s) encrypted." +
                (cancelled || operation.IsCancellationRequested ? " Operation cancelled." : string.Empty) +
                (failures.Count == 0 ? string.Empty : " Failed: " + string.Join(" | ", failures));
            EncryptPassword.Clear();
            ConfirmPassword.Clear();
            SetStatus(cancelled || operation.IsCancellationRequested ? "Encryption cancelled." : failures.Count == 0 ? "Encryption completed." : "Encryption completed with errors.");
        }
        finally
        {
            _activeOperation = null;
            operation.Dispose();
            SetBusy(false);
            EncryptProgress.Value = 0;
        }
    }

    private async void Decrypt_Click(object sender, RoutedEventArgs e)
    {
        if (_decryptFiles.Count == 0)
        {
            ShowMessage("Choose at least one .keeper package.");
            return;
        }

        var password = DecryptPassword.Password;
        if (string.IsNullOrWhiteSpace(password))
        {
            ShowMessage("Enter the package password.");
            return;
        }

        var outputFolder = string.IsNullOrWhiteSpace(DecryptOutputFolder.Text) ? _settings.OutputFolder : DecryptOutputFolder.Text;
        Directory.CreateDirectory(outputFolder);
        var operation = new CancellationTokenSource();
        _activeOperation = operation;
        SetBusy(true);
        var completed = 0;
        var failures = new List<string>();
        var cancelled = false;

        try
        {
            foreach (var package in _decryptFiles.ToList())
            {
                try
                {
                    operation.Token.ThrowIfCancellationRequested();
                    var progress = new Progress<TransferProgress>(p =>
                    {
                        DecryptProgress.Value = p.Percent;
                        StatusText.Text = p.Operation + " · " + p.Percent.ToString("0") + "%";
                    });
                    var result = await _decryptor.DecryptAsync(package, outputFolder, password, progress, operation.Token);
                    if (result.EntryType == "FolderArchive")
                    {
                        var folderResult = _folderDecryptor.ExtractArchive(result.OutputPath, outputFolder);
                        AddHistory("Decrypt folder", folderResult.FolderName, folderResult.ArchiveSizeBytes, "Completed");
                    }
                    else
                    {
                        AddHistory("Decrypt", result.OriginalFileName, result.Length, "Completed");
                    }
                    completed++;
                }
                catch (OperationCanceledException)
                {
                    cancelled = true;
                    break;
                }
                catch (Exception ex)
                {
                    failures.Add(Path.GetFileName(package) + ": " + ex.Message);
                    AddHistory("Decrypt", Path.GetFileName(package), 0, "Failed");
                }
            }

            DetectedFileTypeText.Text = completed + " package(s) decrypted." +
                (cancelled || operation.IsCancellationRequested ? " Operation cancelled." : string.Empty) +
                (failures.Count == 0 ? string.Empty : " Errors: " + string.Join(" | ", failures));
            DecryptPassword.Clear();
            SetStatus(cancelled || operation.IsCancellationRequested ? "Decryption cancelled." : failures.Count == 0 ? "Decryption completed." : "Decryption completed with errors.");
        }
        finally
        {
            _activeOperation = null;
            operation.Dispose();
            SetBusy(false);
            DecryptProgress.Value = 0;
        }
    }

    private async void OpenDefault_Click(object sender, RoutedEventArgs e) => await OpenSelectedPackageAsync(string.Empty);

    private async void OpenChooseApp_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Choose an application",
            Filter = "Applications (*.exe)|*.exe|All files (*.*)|*.*",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) == true)
            await OpenSelectedPackageAsync(dialog.FileName);
    }

    private async Task OpenSelectedPackageAsync(string applicationPath)
    {
        if (DecryptFilesList.SelectedItem is not string package)
        {
            ShowMessage("Select one .keeper package first.");
            return;
        }

        var password = DecryptPassword.Password;
        if (string.IsNullOrWhiteSpace(password))
        {
            ShowMessage("Enter the package password.");
            return;
        }

        try
        {
            await OpenPackageCoreAsync(package, password, applicationPath);
        }
        catch (Exception ex)
        {
            ShowMessage(ex.Message, "Unable to open package");
        }
    }

    private async Task OpenPackageFromShellAsync(string packagePath)
    {
        if (!File.Exists(packagePath) ||
            !string.Equals(Path.GetExtension(packagePath), ".keeper", StringComparison.OrdinalIgnoreCase))
        {
            ShowMessage("The selected KEEPER package could not be found.", "Unable to open file");
            return;
        }

        packagePath = Path.GetFullPath(packagePath);
        if (!_decryptFiles.Contains(packagePath, StringComparer.OrdinalIgnoreCase))
            _decryptFiles.Add(packagePath);
        DecryptFilesList.SelectedItem = packagePath;

        while (true)
        {
            var prompt = new Views.FileAccessPromptWindow(Path.GetFileName(packagePath))
            {
                Owner = this
            };

            if (prompt.ShowDialog() != true)
                return;

            var password = prompt.EnteredPassword;
            try
            {
                await OpenPackageCoreAsync(packagePath, password, string.Empty);
                return;
            }
            catch (CryptographicException)
            {
                var retry = MessageBox.Show(
                    this,
                    "The password is incorrect, or this package has been damaged. Would you like to try again?",
                    "Access denied",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);

                if (retry != MessageBoxResult.Yes)
                    return;
            }
            catch (Exception ex)
            {
                ShowMessage(ex.Message, "Unable to open package");
                return;
            }
        }
    }

    private async Task OpenPackageCoreAsync(
        string package,
        string password,
        string applicationPath)
    {
        var workingDirectory = Path.Combine(_temporaryRoot, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workingDirectory);
        SetBusy(true);

        try
        {
            var progress = new Progress<TransferProgress>(p =>
            {
                DecryptProgress.Value = p.Percent;
                StatusText.Text = p.Operation + " · " + p.Percent.ToString("0") + "%";
            });

            var result = await _decryptor.DecryptAsync(
                package,
                workingDirectory,
                password,
                progress);

            if (result.EntryType != "File")
            {
                throw new InvalidOperationException(
                    "This release opens files from Explorer. Folder packages must be restored from the Decrypt page.");
            }

            ApplicationLauncher.Open(result.OutputPath, applicationPath);

            var session = new EditSession
            {
                EncryptedPath = Path.GetFullPath(package),
                TemporaryFilePath = result.OutputPath,
                WorkingDirectory = workingDirectory,
                OriginalFileName = result.OriginalFileName
            };

            _sessions.Add(session);
            DetectedFileTypeText.Text =
                "Detected: " + FileTypeDetector.Describe(result.OriginalFileName) +
                ". After closing the external app, select this session and choose Update original package or Discard changes.";

            AddHistory("Open", result.OriginalFileName, result.Length, "Opened");
            DecryptPassword.Clear();
            RefreshDashboard();
            SetStatus("Temporary working copy opened with its default application.");
        }
        catch
        {
            TemporaryFileCleaner.TryDeleteDirectory(workingDirectory);
            throw;
        }
        finally
        {
            SetBusy(false);
            DecryptProgress.Value = 0;
        }
    }

    private async void FinishEditing_Click(object sender, RoutedEventArgs e)
    {
        if (SessionsList.SelectedItem is not EditSession session)
        {
            ShowMessage("Select an editing session first.");
            return;
        }

        if (!File.Exists(session.TemporaryFilePath) || !File.Exists(session.EncryptedPath))
        {
            ShowMessage("The temporary file or original package is missing. The session cannot be updated.");
            return;
        }

        var password = DecryptPassword.Password;
        if (string.IsNullOrWhiteSpace(password))
        {
            ShowMessage("Re-enter the original package password to encrypt the changes.");
            return;
        }

        if (MessageBox.Show(this,
                "This will replace the selected encrypted package with your edited file. The original password will be verified first. Continue?",
                "Update encrypted package",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        var operation = new CancellationTokenSource();
        _activeOperation = operation;
        var replacementPath = session.EncryptedPath + "." + Guid.NewGuid().ToString("N") + ".replacement";
        SetBusy(true);
        try
        {
            await VerifyOriginalPackagePasswordAsync(session, password, operation.Token);
            var progress = new Progress<TransferProgress>(p =>
            {
                DecryptProgress.Value = p.Percent;
                StatusText.Text = "Re-encrypting · " + p.Percent.ToString("0") + "%";
            });
            await _encryptor.EncryptAsync(session.TemporaryFilePath, replacementPath, password, progress, operation.Token);
            operation.Token.ThrowIfCancellationRequested();

            // The replacement is created beside the original package so the final
            // atomic replacement stays on the same volume.
            File.Replace(replacementPath, session.EncryptedPath, null);
            TemporaryFileCleaner.TryDeleteDirectory(session.WorkingDirectory);
            _sessions.Remove(session);
            AddHistory("Update", session.OriginalFileName, new FileInfo(session.EncryptedPath).Length, "Completed");
            DecryptPassword.Clear();
            DetectedFileTypeText.Text = "The edited document has been encrypted and the original package updated.";
            SetStatus("Changes encrypted.");
        }
        catch (OperationCanceledException)
        {
            TryDeleteFile(replacementPath);
            SetStatus("Update cancelled. The original package was not changed.");
        }
        catch (Exception ex)
        {
            TryDeleteFile(replacementPath);
            ShowMessage("The original encrypted package was not replaced. " + ex.Message, "Update failed");
            SetStatus("Update failed.");
        }
        finally
        {
            _activeOperation = null;
            operation.Dispose();
            SetBusy(false);
            DecryptProgress.Value = 0;
            RefreshDashboard();
        }
    }

    private async void SaveEditingAsNew_Click(object sender, RoutedEventArgs e)
    {
        if (SessionsList.SelectedItem is not EditSession session)
        {
            ShowMessage("Select an editing session first.");
            return;
        }

        if (!File.Exists(session.TemporaryFilePath) || !File.Exists(session.EncryptedPath))
        {
            ShowMessage("The temporary file or original package is missing.");
            return;
        }

        var password = DecryptPassword.Password;
        if (string.IsNullOrWhiteSpace(password))
        {
            ShowMessage("Re-enter the original package password.");
            return;
        }

        var directory = Path.GetDirectoryName(session.EncryptedPath)!;
        var packageName = Path.GetFileNameWithoutExtension(session.EncryptedPath) + " (edited).keeper";
        var destinationPath = GetUniquePath(Path.Combine(directory, packageName));
        var temporaryPackagePath = destinationPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var operation = new CancellationTokenSource();
        _activeOperation = operation;
        SetBusy(true);

        try
        {
            await VerifyOriginalPackagePasswordAsync(session, password, operation.Token);
            var progress = new Progress<TransferProgress>(p =>
            {
                DecryptProgress.Value = p.Percent;
                StatusText.Text = "Creating new package · " + p.Percent.ToString("0") + "%";
            });
            await _encryptor.EncryptAsync(session.TemporaryFilePath, temporaryPackagePath, password, progress, operation.Token);
            operation.Token.ThrowIfCancellationRequested();
            File.Move(temporaryPackagePath, destinationPath);

            TemporaryFileCleaner.TryDeleteDirectory(session.WorkingDirectory);
            _sessions.Remove(session);
            AddHistory("Save as new", Path.GetFileName(destinationPath), new FileInfo(destinationPath).Length, "Completed");
            DecryptPassword.Clear();
            DetectedFileTypeText.Text = "A new encrypted package was created. The original package was left unchanged.";
            SetStatus("New package created.");
        }
        catch (OperationCanceledException)
        {
            TryDeleteFile(temporaryPackagePath);
            SetStatus("Save as new cancelled. The original package was not changed.");
        }
        catch (Exception ex)
        {
            TryDeleteFile(temporaryPackagePath);
            ShowMessage("The original package was left unchanged. " + ex.Message, "Save as new failed");
            SetStatus("Save as new failed.");
        }
        finally
        {
            _activeOperation = null;
            operation.Dispose();
            SetBusy(false);
            DecryptProgress.Value = 0;
            RefreshDashboard();
        }
    }

    private void DiscardEditing_Click(object sender, RoutedEventArgs e)
    {
        if (SessionsList.SelectedItem is not EditSession session)
        {
            ShowMessage("Select an editing session first.");
            return;
        }

        if (MessageBox.Show(this,
                "Discard the temporary changes? The original encrypted package will remain unchanged.",
                "Discard editing session",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        var originalSize = File.Exists(session.TemporaryFilePath) ? new FileInfo(session.TemporaryFilePath).Length : 0;
        TemporaryFileCleaner.TryDeleteDirectory(session.WorkingDirectory);
        _sessions.Remove(session);
        AddHistory("Discard", session.OriginalFileName, originalSize, "Completed");
        DecryptPassword.Clear();
        DetectedFileTypeText.Text = "Temporary changes discarded. The original package was not changed.";
        SetStatus("Editing session discarded.");
        RefreshDashboard();
    }

    private async Task VerifyOriginalPackagePasswordAsync(
        EditSession session,
        string password,
        CancellationToken cancellationToken)
    {
        // Fully authenticate the existing package before replacing or deriving a
        // new version from it. A typo must never silently change the package password.
        var verificationDirectory = Path.Combine(session.WorkingDirectory, "password-verification");
        try
        {
            await _decryptor.DecryptAsync(
                session.EncryptedPath,
                verificationDirectory,
                password,
                cancellationToken: cancellationToken);
        }
        finally
        {
            TemporaryFileCleaner.TryDeleteDirectory(verificationDirectory);
        }
    }

    private async Task VerifyEncryptedPackageMatchesSourceAsync(
        string sourcePath,
        string packagePath,
        string password,
        CancellationToken cancellationToken)
    {
        var verificationDirectory = Path.Combine(
            _temporaryRoot,
            "verification-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(verificationDirectory);

        try
        {
            var restored = await _decryptor.DecryptAsync(
                packagePath,
                verificationDirectory,
                password,
                cancellationToken: cancellationToken);

            var sourceInfo = new FileInfo(sourcePath);
            if (restored.EntryType != "File" || restored.Length != sourceInfo.Length)
                throw new InvalidDataException("The encrypted copy did not pass the file-length check.");

            await using var source = new FileStream(
                sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read,
                1024 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
            await using var restoredStream = new FileStream(
                restored.OutputPath, FileMode.Open, FileAccess.Read, FileShare.Read,
                1024 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);

            var sourceHash = await SHA256.HashDataAsync(source, cancellationToken);
            var restoredHash = await SHA256.HashDataAsync(restoredStream, cancellationToken);
            if (!CryptographicOperations.FixedTimeEquals(sourceHash, restoredHash))
                throw new InvalidDataException("The encrypted copy does not match the original file.");
        }
        finally
        {
            TemporaryFileCleaner.TryDeleteDirectory(verificationDirectory);
        }
    }

    private void RegisterPackageAssociation_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            KeeperPackageAssociation.RegisterForCurrentUser();
            ShowMessage(
                "Windows is now configured to open .keeper packages with KEEPER. Double-click an encrypted .keeper file to enter its password.",
                "File association saved");
        }
        catch (Exception ex)
        {
            ShowMessage("Could not register the .keeper file type. " + ex.Message, "Windows integration");
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // Best-effort cleanup; the next startup cleans the application temp root.
        }
    }

    private void ToggleTheme_Click(object sender, RoutedEventArgs e)
    {
        _settings.IsDarkTheme = !_settings.IsDarkTheme;
        ApplyTheme();
        _dataStore.SaveSettings(_settings);
        SetStatus(_settings.IsDarkTheme ? "Dark theme enabled." : "Light theme enabled.");
    }

    private void SaveSettings_Click(object sender, RoutedEventArgs e)
    {
        var folder = SettingsOutputFolder.Text;
        if (string.IsNullOrWhiteSpace(folder))
        {
            ShowMessage("Choose a valid output folder.");
            return;
        }

        Directory.CreateDirectory(folder);
        _settings.OutputFolder = folder;
        EncryptOutputFolder.Text = folder;
        DecryptOutputFolder.Text = folder;
        _dataStore.SaveSettings(_settings);
        SetStatus("Settings saved.");
    }

    private void ClearHistory_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "Clear the local activity history?", "Keeper", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        _history.Clear();
        _dataStore.SaveHistory(_history);
        RefreshDashboard();
        SetStatus("History cleared.");
    }

    private void AddHistory(string operation, string fileName, long size, string status)
    {
        _history.Insert(0, new ActivityEntry
        {
            Timestamp = DateTime.Now,
            Operation = operation,
            FileName = fileName,
            SizeBytes = size,
            Status = status
        });
        while (_history.Count > 250)
            _history.RemoveAt(_history.Count - 1);
        _dataStore.SaveHistory(_history);
        RefreshDashboard();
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

    private void UpdateNavigationState(int selectedIndex)
    {
        DashboardNav.Style = (Style)FindResource(selectedIndex == 0 ? "NavigationButtonActive" : "NavigationButton");
        EncryptNav.Style = (Style)FindResource(selectedIndex == 1 ? "NavigationButtonActive" : "NavigationButton");
        DecryptNav.Style = (Style)FindResource(selectedIndex == 2 ? "NavigationButtonActive" : "NavigationButton");
        FileProtectionNav.Style = (Style)FindResource(selectedIndex == 3 ? "NavigationButtonActive" : "NavigationButton");
        ActivityNav.Style = (Style)FindResource(selectedIndex == 4 ? "NavigationButtonActive" : "NavigationButton");
        SettingsNav.Style = (Style)FindResource(selectedIndex == 5 ? "NavigationButtonActive" : "NavigationButton");
    }

    private void RefreshDashboard()
    {
        EncryptedCountText.Text = _history.Count(x => x.Operation == "Encrypt" && x.Status == "Completed").ToString();
        OperationsCountText.Text = _history.Count.ToString();
        SessionsCountText.Text = _sessions.Count.ToString();
        ActivityEmptyState.Visibility = _history.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        var latestActivity = _history.OrderByDescending(x => x.Timestamp).FirstOrDefault();
        LatestActivityText.Text = latestActivity is null
            ? "No operations yet"
            : $"{latestActivity.Operation} / {latestActivity.FileName}";
        LatestActivityDetailsText.Text = latestActivity is null
            ? "Completed operations will appear here."
            : $"{latestActivity.TimestampText}  /  {latestActivity.Status}";
    }

    private static string GetUniquePath(string path)
    {
        if (!File.Exists(path)) return path;
        var directory = Path.GetDirectoryName(path)!;
        var name = Path.GetFileNameWithoutExtension(path);
        var extension = Path.GetExtension(path);
        for (var i = 1; i < 10_000; i++)
        {
            var candidate = Path.Combine(directory, name + " (" + i + ")" + extension);
            if (!File.Exists(candidate)) return candidate;
        }
        throw new IOException("A unique output name could not be created.");
    }

    private void CancelOperation_Click(object sender, RoutedEventArgs e)
    {
        if (_activeOperation is null) return;
        CancelOperationButton.IsEnabled = false;
        SetStatus("Cancelling operation...");
        _activeOperation.Cancel();
    }

    private void SetBusy(bool busy)
    {
        MainTabs.IsEnabled = !busy;
        EncryptButton.IsEnabled = !busy;
        CancelOperationButton.Visibility = _activeOperation is null ? Visibility.Collapsed : Visibility.Visible;
        CancelOperationButton.IsEnabled = _activeOperation is not null && !_activeOperation.IsCancellationRequested;
        Mouse.OverrideCursor = busy ? Cursors.Wait : null;
    }

    private void SetStatus(string message) => StatusText.Text = message;

    private void ShowMessage(string message, string title = "Keeper")
    {
        MessageBox.Show(this, message, title, MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_sessions.Count > 0)
        {
            e.Cancel = true;
            NavigateTo(2);
            ShowMessage(
                "There are decrypted working files open. Close the external application, then select each session and choose Update original package or Discard changes before closing KEEPER.",
                "Finish open file sessions");
            return;
        }

        _dataStore.SaveSettings(_settings);
        _dataStore.SaveHistory(_history);
        _temporaryWorkspace.Dispose();
    }
}
