using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using WpfPath = System.Windows.Shapes.Path;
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
            DescriptionText.Text = "Create a master password. KEEPER will be locked whenever it starts and after 30 seconds without keyboard or mouse activity.";
            ConfirmPanel.Visibility = Visibility.Visible;
            PrimaryButton.Content = "CREATE MASTER PASSWORD";
        }
    }

    private string CurrentPassword =>
        ReadPassword(PasswordInput, PasswordVisibleInput);

    private string ConfirmationPassword =>
        ReadPassword(ConfirmPasswordInput, ConfirmPasswordVisibleInput);

    private static string ReadPassword(PasswordBox hiddenInput, TextBox visibleInput) =>
        visibleInput.Visibility == Visibility.Visible
            ? visibleInput.Text
            : hiddenInput.Password;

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

    private void PasswordVisibleInput_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (PasswordVisibleInput.Visibility == Visibility.Visible)
            PasswordInput.Password = PasswordVisibleInput.Text;
    }

    private void ConfirmPasswordVisibleInput_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (ConfirmPasswordVisibleInput.Visibility == Visibility.Visible)
            ConfirmPasswordInput.Password = ConfirmPasswordVisibleInput.Text;
    }

    private static void TogglePasswordVisibility(
        PasswordBox hiddenInput,
        TextBox visibleInput,
        WpfPath visibilitySlash,
        Button visibilityButton)
    {
        if (visibleInput.Visibility == Visibility.Visible)
        {
            hiddenInput.Password = visibleInput.Text;
            visibleInput.Visibility = Visibility.Collapsed;
            visibleInput.Clear();
            hiddenInput.Visibility = Visibility.Visible;
            visibilitySlash.Visibility = Visibility.Collapsed;
            visibilityButton.ToolTip = "Show password";
            hiddenInput.Focus();
            return;
        }

        visibleInput.Text = hiddenInput.Password;
        hiddenInput.Visibility = Visibility.Collapsed;
        visibleInput.Visibility = Visibility.Visible;
        visibilitySlash.Visibility = Visibility.Visible;
        visibilityButton.ToolTip = "Hide password";
        visibleInput.Focus();
        visibleInput.CaretIndex = visibleInput.Text.Length;
    }

    private void TogglePasswordVisibility_Click(object sender, RoutedEventArgs e)
    {
        TogglePasswordVisibility(
            PasswordInput,
            PasswordVisibleInput,
            PasswordVisibilitySlash,
            PasswordVisibilityButton);
    }

    private void ToggleConfirmPasswordVisibility_Click(object sender, RoutedEventArgs e)
    {
        TogglePasswordVisibility(
            ConfirmPasswordInput,
            ConfirmPasswordVisibleInput,
            ConfirmPasswordVisibilitySlash,
            ConfirmPasswordVisibilityButton);
    }

    private void FocusPasswordInput()
    {
        if (PasswordVisibleInput.Visibility == Visibility.Visible)
            PasswordVisibleInput.Focus();
        else
            PasswordInput.Focus();
    }

    private void FocusConfirmationInput()
    {
        if (ConfirmPasswordVisibleInput.Visibility == Visibility.Visible)
            ConfirmPasswordVisibleInput.Focus();
        else
            ConfirmPasswordInput.Focus();
    }

    private void ClearPasswordInputs()
    {
        PasswordInput.Clear();
        PasswordVisibleInput.Clear();
        ConfirmPasswordInput.Clear();
        ConfirmPasswordVisibleInput.Clear();
        PasswordVisibilitySlash.Visibility = Visibility.Collapsed;
        ConfirmPasswordVisibilitySlash.Visibility = Visibility.Collapsed;
        PasswordInput.Visibility = Visibility.Visible;
        PasswordVisibleInput.Visibility = Visibility.Collapsed;
        ConfirmPasswordInput.Visibility = Visibility.Visible;
        ConfirmPasswordVisibleInput.Visibility = Visibility.Collapsed;
        PasswordVisibilityButton.ToolTip = "Show password";
        ConfirmPasswordVisibilityButton.ToolTip = "Show confirmation";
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
                FocusPasswordInput();
                return;
            }

            if (!string.Equals(password, ConfirmationPassword, StringComparison.Ordinal))
            {
                ValidationText.Text = "The passwords do not match.";
                ConfirmPasswordInput.Clear();
                ConfirmPasswordVisibleInput.Clear();
                FocusConfirmationInput();
                return;
            }

            try
            {
                _appLockService.SetPassword(password);
                ClearPasswordInputs();
                DialogResult = true;
            }
            catch (Exception exception)
            {
                KeeperDiagnostics.LogException(exception, "CreateAppLockPassword");
                ValidationText.Text = "The master password could not be saved. Check KEEPER's local data folder and try again.";
                FocusPasswordInput();
            }

            return;
        }

        try
        {
            if (_appLockService.VerifyPassword(password))
            {
                ClearPasswordInputs();
                DialogResult = true;
                return;
            }

            ValidationText.Text = "Incorrect password. Please try again.";
            ClearPasswordInputs();
            FocusPasswordInput();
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
