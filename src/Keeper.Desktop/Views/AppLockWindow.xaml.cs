using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using WpfPath = System.Windows.Shapes.Path;
using Keeper.Desktop.Services;

namespace Keeper.Desktop.Views;

public enum AppLockWindowMode
{
    Unlock,
    Create,
    VerifyCurrent,
    Change,
    Remove
}

public partial class AppLockWindow : Window
{
    private readonly AppLockService _appLockService;
    private readonly AppLockWindowMode _mode;
    private string _currentPassword;

    public string VerifiedPassword { get; private set; } = string.Empty;

    public AppLockWindow(
        AppLockService appLockService,
        AppLockWindowMode mode,
        string currentPassword = "")
    {
        _appLockService = appLockService;
        _mode = mode;
        _currentPassword = currentPassword;
        InitializeComponent();

        switch (_mode)
        {
            case AppLockWindowMode.Create:
                HeadingText.Text = "Protect your workspace";
                DescriptionText.Text = "Create a master password. KEEPER locks whenever it starts and after 30 seconds without keyboard or mouse activity.";
                PasswordLabel.Text = "MASTER PASSWORD";
                ConfirmPasswordLabel.Text = "CONFIRM MASTER PASSWORD";
                ConfirmPanel.Visibility = Visibility.Visible;
                GeneratePasswordButton.Visibility = Visibility.Visible;
                PrimaryButton.Content = "CREATE MASTER PASSWORD";
                break;

            case AppLockWindowMode.VerifyCurrent:
                HeadingText.Text = "Verify your current password";
                DescriptionText.Text = "Enter your current master password before choosing a replacement.";
                PasswordLabel.Text = "CURRENT MASTER PASSWORD";
                PrimaryButton.Content = "CONTINUE";
                break;

            case AppLockWindowMode.Change:
                HeadingText.Text = "Change master password";
                DescriptionText.Text = "Choose a new master password. Your existing password will stop working after the change.";
                PasswordLabel.Text = "NEW MASTER PASSWORD";
                ConfirmPasswordLabel.Text = "CONFIRM NEW MASTER PASSWORD";
                ConfirmPanel.Visibility = Visibility.Visible;
                GeneratePasswordButton.Visibility = Visibility.Visible;
                PrimaryButton.Content = "UPDATE MASTER PASSWORD";
                break;

            case AppLockWindowMode.Remove:
                HeadingText.Text = "Remove master password";
                DescriptionText.Text = "This disables password protection at startup and the 30-second automatic lock. Enter your current password to confirm.";
                PasswordLabel.Text = "CURRENT MASTER PASSWORD";
                PrimaryButton.Content = "REMOVE MASTER PASSWORD";
                break;

            default:
                HeadingText.Text = "Welcome back";
                DescriptionText.Text = "Enter your master password to unlock your KEEPER workspace.";
                PasswordLabel.Text = "MASTER PASSWORD";
                PrimaryButton.Content = "UNLOCK KEEPER";
                break;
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

    private static void SetPasswordValue(
        PasswordBox hiddenInput,
        TextBox visibleInput,
        string value)
    {
        if (visibleInput.Visibility == Visibility.Visible)
            visibleInput.Text = value;
        else
            hiddenInput.Password = value;
    }

    private void GeneratePasswordButton_Click(object sender, RoutedEventArgs e)
    {
        var generator = new PasswordGeneratorWindow
        {
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };

        if (generator.ShowDialog() != true)
            return;

        SetPasswordValue(PasswordInput, PasswordVisibleInput, generator.GeneratedPassword);
        SetPasswordValue(ConfirmPasswordInput, ConfirmPasswordVisibleInput, generator.GeneratedPassword);

        if (PasswordVisibleInput.Visibility != Visibility.Visible)
        {
            TogglePasswordVisibility(
                PasswordInput, PasswordVisibleInput,
                PasswordVisibilitySlash, PasswordVisibilityButton);
        }

        if (ConfirmPasswordVisibleInput.Visibility != Visibility.Visible)
        {
            TogglePasswordVisibility(
                ConfirmPasswordInput, ConfirmPasswordVisibleInput,
                ConfirmPasswordVisibilitySlash, ConfirmPasswordVisibilityButton);
        }

        ValidationText.Text = "A secure password was generated and entered in both fields.";
        FocusPasswordInput();
    }

    private void SubmitButton_Click(object sender, RoutedEventArgs e)
    {
        ValidationText.Text = string.Empty;
        string password = CurrentPassword;

        if (_mode is AppLockWindowMode.Create or AppLockWindowMode.Change)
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
                bool saved;
                if (_mode == AppLockWindowMode.Create)
                {
                    _appLockService.SetPassword(password);
                    saved = true;
                }
                else
                {
                    saved = _appLockService.ChangePassword(_currentPassword, password);
                }

                if (!saved)
                {
                    ValidationText.Text = "Your current master password is no longer valid. Close this window and start again.";
                    ClearPasswordInputs();
                    FocusPasswordInput();
                    return;
                }

                _currentPassword = string.Empty;
                ClearPasswordInputs();
                DialogResult = true;
            }
            catch (Exception exception)
            {
                KeeperDiagnostics.LogException(
                    exception,
                    _mode == AppLockWindowMode.Create ? "CreateAppLockPassword" : "ChangeAppLockPassword");
                ValidationText.Text = "The master password could not be saved. Check KEEPER's local data folder and try again.";
                FocusPasswordInput();
            }

            return;
        }

        if (_mode == AppLockWindowMode.Remove)
        {
            try
            {
                if (!_appLockService.RemovePassword(password))
                {
                    ValidationText.Text = "Incorrect password. Please try again.";
                    ClearPasswordInputs();
                    FocusPasswordInput();
                    return;
                }

                ClearPasswordInputs();
                DialogResult = true;
            }
            catch (Exception exception)
            {
                KeeperDiagnostics.LogException(exception, "RemoveAppLockPassword");
                ValidationText.Text = "The master password could not be removed safely. No changes were made.";
                FocusPasswordInput();
            }

            return;
        }

        try
        {
            if (_appLockService.VerifyPassword(password))
            {
                if (_mode == AppLockWindowMode.VerifyCurrent)
                    VerifiedPassword = password;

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
        _currentPassword = string.Empty;
        ClearPasswordInputs();
        DialogResult = false;
    }
}
