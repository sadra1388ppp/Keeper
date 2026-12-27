using System.Windows;
using System.Windows.Input;
using Keeper.Desktop.Services;

namespace Keeper.Desktop.Views;

public partial class AppLockWindow : Window
{
    private readonly AppLockService _appLockService;
    private readonly bool _isSetup;

    public AppLockWindow(AppLockService appLockService, bool isSetup, bool isDarkTheme)
    {
        _appLockService = appLockService;
        _isSetup = isSetup;
        InitializeComponent();

        if (_isSetup)
        {
            HeadingText.Text = "Protect your workspace";
            DescriptionText.Text = "Create a master password. KEEPER will request it every time the application starts and after 30 seconds of inactivity.";
            ConfirmPanel.Visibility = Visibility.Visible;
            PrimaryButton.Content = "CREATE MASTER PASSWORD";
        }

        if (!isDarkTheme)
        {
            DialogSurface.Background = System.Windows.Media.Brushes.White;
            DialogSurface.BorderBrush = new System.Windows.Media.SolidColorBrush(
                System.Windows.Media.Color.FromRgb(216, 225, 235));
            BrandText.Foreground = new System.Windows.Media.SolidColorBrush(
                System.Windows.Media.Color.FromRgb(23, 38, 58));
            HeadingText.Foreground = new System.Windows.Media.SolidColorBrush(
                System.Windows.Media.Color.FromRgb(23, 38, 58));
            DescriptionText.Foreground = new System.Windows.Media.SolidColorBrush(
                System.Windows.Media.Color.FromRgb(101, 118, 139));
            LogoBadge.Background = new System.Windows.Media.SolidColorBrush(
                System.Windows.Media.Color.FromRgb(22, 143, 125));
        }
    }

    private string CurrentPassword =>
        PasswordVisibleInput.Visibility == Visibility.Visible
            ? PasswordVisibleInput.Text
            : PasswordInput.Password;

    private void AppLockWindow_Loaded(object sender, RoutedEventArgs e)
    {
        PasswordInput.Focus();
    }

    private void AppLockWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            SubmitButton_Click(this, new RoutedEventArgs());
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            ExitButton_Click(this, new RoutedEventArgs());
            e.Handled = true;
        }
    }

    private void PasswordVisibleInput_TextChanged(
        object sender,
        System.Windows.Controls.TextChangedEventArgs e)
    {
        if (PasswordVisibleInput.Visibility == Visibility.Visible)
            PasswordInput.Password = PasswordVisibleInput.Text;
    }

    private void TogglePasswordVisibility_Click(object sender, RoutedEventArgs e)
    {
        if (PasswordVisibleInput.Visibility == Visibility.Visible)
        {
            PasswordInput.Password = PasswordVisibleInput.Text;
            PasswordVisibleInput.Visibility = Visibility.Collapsed;
            PasswordInput.Visibility = Visibility.Visible;
            PasswordInput.Focus();
            PasswordInput.SelectAll();
        }
        else
        {
            PasswordVisibleInput.Text = PasswordInput.Password;
            PasswordInput.Visibility = Visibility.Collapsed;
            PasswordVisibleInput.Visibility = Visibility.Visible;
            PasswordVisibleInput.Focus();
            PasswordVisibleInput.CaretIndex = PasswordVisibleInput.Text.Length;
        }
    }

    private void SubmitButton_Click(object sender, RoutedEventArgs e)
    {
        ValidationText.Text = string.Empty;
        string password = CurrentPassword;

        if (_isSetup)
        {
            try
            {
                PasswordTools.ValidateNewPassword(password);
            }
            catch (ArgumentException exception)
            {
                ValidationText.Text = exception.Message;
                return;
            }

            if (!string.Equals(password, ConfirmPasswordInput.Password, StringComparison.Ordinal))
            {
                ValidationText.Text = "The passwords do not match.";
                ConfirmPasswordInput.Clear();
                ConfirmPasswordInput.Focus();
                return;
            }

            try
            {
                _appLockService.SetPassword(password);
                DialogResult = true;
            }
            catch (Exception exception)
            {
                KeeperDiagnostics.LogException(exception, "CreateAppLockPassword");
                ValidationText.Text = "The master password could not be saved. Check KEEPER's local data folder and try again.";
            }

            return;
        }

        try
        {
            if (_appLockService.VerifyPassword(password))
            {
                DialogResult = true;
                return;
            }

            ValidationText.Text = "Incorrect password. Please try again.";
            PasswordInput.Clear();
            PasswordVisibleInput.Clear();
            PasswordInput.Focus();
        }
        catch (Exception exception)
        {
            KeeperDiagnostics.LogException(exception, "VerifyAppLockPassword");
            ValidationText.Text = "The password record could not be verified. KEEPER cannot unlock safely.";
            PrimaryButton.IsEnabled = false;
        }
    }

    private void ExitButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }
}
