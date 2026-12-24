using System.Diagnostics;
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
            ErrorText.Text = "FILE NOT FOUND // The selected file is no longer available.";
            FilePasswordBox.IsEnabled = false;
            return;
        }

        _record = _store.Find(_filePath);
        if (_record is null)
        {
            // KEEPER may be the default opener for an extension. Unprotected files
            // are sent straight to the original application saved with that type.
            var defaultApplication = _store.GetDefaultApplicationForExtension(Path.GetExtension(_filePath));
            if (!TryOpenOriginal(defaultApplication))
                ErrorText.Text = "NO POLICY FOUND // No saved default application exists for this file type.";
            return;
        }

        var fileExtension = Path.GetExtension(_filePath);
        if (!WindowsFileAssociation.IsKeeperDefault(fileExtension))
        {
            AssociationNotice.Text =
                "NOTICE // Windows has not made KEEPER the default opener for " + fileExtension +
                ". This one-time Open with launch may not prompt on the next double-click. Set KEEPER as default below.";
            AssociationNotice.Visibility = Visibility.Visible;
            AssociationSettingsButton.Visibility = Visibility.Visible;
        }

        FilePasswordBox.Focus();
    }

    private void OpenDefaultAppsSettings_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            WindowsFileAssociation.OpenDefaultAppsSettings();
        }
        catch (Exception exception)
        {
            ErrorText.Text = "SETTINGS FAILED // " + exception.Message;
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
            ErrorText.Text = "PASSWORD REQUIRED // Enter the file password.";
            return;
        }

        if (!_store.Verify(_record, password))
        {
            ErrorText.Text = "ACCESS DENIED // The password is incorrect.";
            SaveAccessEvent("Access denied", "Denied");
            FilePasswordBox.Clear();
            if (VisiblePasswordBox.Visibility == Visibility.Visible)
                VisiblePasswordBox.Clear();
            FilePasswordBox.Focus();
            return;
        }

        try
        {
            var applicationFilePath = string.IsNullOrWhiteSpace(_record.OpenFilePath)
                ? _filePath
                : _record.OpenFilePath;

            if (!File.Exists(applicationFilePath))
                throw new FileNotFoundException("The original-extension file link is missing.", applicationFilePath);

            DefaultApplicationLauncher.Open(_record.DefaultApplicationPath, applicationFilePath);
            SaveAccessEvent("Access granted", "Completed");
            Close();
        }
        catch (Exception exception)
        {
            ErrorText.Text = "LAUNCH FAILED // " + exception.Message;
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
        catch (Exception exception)
        {
            ErrorText.Text = "APP NOT AVAILABLE // " + exception.Message;
            return false;
        }
    }

    private void SaveAccessEvent(string operation, string status)
    {
        var localStore = new LocalDataStore();
        var history = localStore.LoadHistory();
        history.Insert(0, new ActivityEntry
        {
            Timestamp = DateTime.Now,
            Operation = operation,
            FileName = Path.GetFileName(_filePath),
            Status = status
        });
        localStore.SaveHistory(history);
    }

    private void TogglePassword_Click(object sender, RoutedEventArgs e)
    {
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
            return;
        }

        VisiblePasswordBox.Text = FilePasswordBox.Password;
        FilePasswordBox.Visibility = Visibility.Collapsed;
        VisiblePasswordBox.Visibility = Visibility.Visible;
        TogglePasswordButton.Content = "HIDE";
        VisiblePasswordBox.Focus();
        VisiblePasswordBox.CaretIndex = VisiblePasswordBox.Text.Length;
    }

    private void VisiblePasswordBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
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

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}