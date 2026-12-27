using System.Windows;
using System.Windows.Input;
using Keeper.Desktop.Models;
using Keeper.Desktop.Services;

namespace Keeper.Desktop.Views;

public partial class AccessPromptWindow : Window
{
    private readonly string _filePath;
    private readonly FileProtectionStore _store = new();
    private ProtectedFileRecord? _record;
    private bool _syncingPassword;

    public AccessPromptWindow(string filePath)
    {
        InitializeComponent();
        _filePath = Path.GetFullPath(filePath);
        FileNameText.Text = Path.GetFileName(_filePath);
        Title = "KEEPER — " + Path.GetFileName(_filePath);
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        if (!File.Exists(_filePath))
        {
            ShowError("The selected file is no longer available.");
            SetPasswordControlsEnabled(false);
            return;
        }

        try
        {
            _record = _store.Find(_filePath);
            if (_record is null)
            {
                // The context-menu command can also be chosen for an unprotected file
                // of a type KEEPER has seen before. Forward it to the saved normal app.
                var defaultApplication = _store.GetDefaultApplicationForExtension(Path.GetExtension(_filePath));
                if (!TryOpenOriginal(defaultApplication))
                {
                    ShowError("No saved KEEPER password policy or original application was found for this file.");
                    SetPasswordControlsEnabled(false);
                }

                return;
            }

            FilePasswordBox.Focus();
            Keyboard.Focus(FilePasswordBox);
        }
        catch (Exception exception)
        {
            KeeperDiagnostics.LogException(exception, "LoadProtectedFileRecord");
            ShowError(
                "KEEPER could not read its protected-file database. No file was opened, and the original database was preserved.");
            SetPasswordControlsEnabled(false);
        }
    }

    private void Unlock_Click(object sender, RoutedEventArgs e)
    {
        if (_record is null)
            return;

        var password = VisiblePasswordBox.Visibility == Visibility.Visible
            ? VisiblePasswordBox.Text
            : FilePasswordBox.Password;

        if (string.IsNullOrEmpty(password))
        {
            ShowError("Enter the password to unlock this file.");
            FocusActivePasswordField();
            return;
        }

        ClearError();

        if (!_store.Verify(_record, password))
        {
            SaveAccessEvent("Access denied", "Denied");
            ClearPasswordInputs();
            ShowError("That password is incorrect. Please try again.");
            FocusActivePasswordField();
            return;
        }

        try
        {
            var applicationFilePath = string.IsNullOrWhiteSpace(_record.OpenFilePath)
                ? _filePath
                : _record.OpenFilePath;

            if (!File.Exists(applicationFilePath))
                throw new FileNotFoundException("The original file link could not be found.", applicationFilePath);

            var originalExtension = string.IsNullOrWhiteSpace(_record.OriginalExtension)
                ? Path.GetExtension(_record.OriginalFilePath)
                : _record.OriginalExtension;
            var applicationPath = DefaultApplicationLauncher.ShouldUseWindowsDefault(originalExtension)
                ? DefaultApplicationLauncher.ShellDefaultApplication
                : _record.DefaultApplicationPath;

            // Existing records may contain an old, explicitly saved PDF viewer.
            // ShellExecute resolves the current .pdf association instead.
            DefaultApplicationLauncher.Open(applicationPath, applicationFilePath);
            SaveAccessEvent("Access granted", "Completed");
            Close();
        }
        catch (Exception)
        {
            ShowError("The password is correct, but the original application could not open the file. Check that the application is installed and try again.");
        }
    }

    private bool TryOpenOriginal(string? applicationPath)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(applicationPath))
                return false;

            DefaultApplicationLauncher.Open(applicationPath, _filePath);
            Close();
            return true;
        }
        catch (Exception)
        {
            ShowError("The original application could not be started. Check that it is still installed.");
            return false;
        }
    }

    private void SaveAccessEvent(string operation, string status)
    {
        try
        {
            var localStore = new LocalDataStore();
            localStore.AppendHistory(new ActivityEntry
            {
                Timestamp = TehranTime.UtcNow,
                Operation = operation,
                FileName = Path.GetFileName(_filePath),
                Status = status
            });
        }
        catch (Exception exception)
        {
            // Access decisions must not be changed by an optional history write.
            KeeperDiagnostics.LogException(exception, "SaveAccessEvent");
        }
    }

    private void TogglePassword_Click(object sender, RoutedEventArgs e)
    {
        ClearError();

        if (VisiblePasswordBox.Visibility == Visibility.Visible)
        {
            try
            {
                _syncingPassword = true;
                FilePasswordBox.Password = VisiblePasswordBox.Text;
                VisiblePasswordBox.Clear();
            }
            finally
            {
                _syncingPassword = false;
            }

            VisiblePasswordBox.Visibility = Visibility.Collapsed;
            FilePasswordBox.Visibility = Visibility.Visible;
            TogglePasswordButton.Content = "SHOW";
            FilePasswordBox.Focus();
            Keyboard.Focus(FilePasswordBox);
            return;
        }

        VisiblePasswordBox.Text = FilePasswordBox.Password;
        FilePasswordBox.Visibility = Visibility.Collapsed;
        VisiblePasswordBox.Visibility = Visibility.Visible;
        TogglePasswordButton.Content = "HIDE";
        VisiblePasswordBox.Focus();
        Keyboard.Focus(VisiblePasswordBox);
        VisiblePasswordBox.CaretIndex = VisiblePasswordBox.Text.Length;
    }

    private void FilePasswordBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (!_syncingPassword)
            ClearError();
    }

    private void VisiblePasswordBox_TextChanged(
        object sender,
        System.Windows.Controls.TextChangedEventArgs e)
    {
        if (_syncingPassword || VisiblePasswordBox.Visibility != Visibility.Visible)
            return;

        try
        {
            _syncingPassword = true;
            FilePasswordBox.Password = VisiblePasswordBox.Text;
        }
        finally
        {
            _syncingPassword = false;
        }

        ClearError();
    }

    private void ClearPasswordInputs()
    {
        try
        {
            _syncingPassword = true;
            FilePasswordBox.Clear();
            VisiblePasswordBox.Clear();
        }
        finally
        {
            _syncingPassword = false;
        }
    }

    private void FocusActivePasswordField()
    {
        if (VisiblePasswordBox.Visibility == Visibility.Visible)
        {
            VisiblePasswordBox.Focus();
            Keyboard.Focus(VisiblePasswordBox);
            VisiblePasswordBox.CaretIndex = VisiblePasswordBox.Text.Length;
        }
        else
        {
            FilePasswordBox.Focus();
            Keyboard.Focus(FilePasswordBox);
        }
    }

    private void SetPasswordControlsEnabled(bool isEnabled)
    {
        FilePasswordBox.IsEnabled = isEnabled;
        VisiblePasswordBox.IsEnabled = isEnabled;
        TogglePasswordButton.IsEnabled = isEnabled;
        UnlockButton.IsEnabled = isEnabled;
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorPanel.Visibility = Visibility.Visible;
    }

    private void ClearError()
    {
        ErrorText.Text = string.Empty;
        ErrorPanel.Visibility = Visibility.Collapsed;
    }

    private void PasswordBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            Unlock_Click(sender, e);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
    }

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && e.ButtonState == MouseButtonState.Pressed)
            DragMove();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}