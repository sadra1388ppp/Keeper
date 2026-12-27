using System.Security.Cryptography;
using System.Windows;
using System.Windows.Input;
using Keeper.Desktop.Services;

namespace Keeper.Desktop.Views;

public partial class AesPasswordDialog : Window
{
    private readonly bool _confirmPassword;
    private readonly string _encryptedText;

    public string Password => PasswordInput.Password;
    public string DecryptedText { get; private set; } = string.Empty;

    public AesPasswordDialog(bool isEncryption, string encryptedText = "")
    {
        InitializeComponent();

        _confirmPassword = isEncryption;
        _encryptedText = encryptedText;
        if (isEncryption)
        {
            DialogHeading.Text = "Set an encryption password";
            DialogDescription.Text = "Choose a password for this text. You will need the same password to decrypt it.";
            ConfirmPasswordPanel.Visibility = Visibility.Visible;
            GeneratePasswordButton.Visibility = Visibility.Visible;
            ContinueButton.Content = "Encrypt text";
            Height = 450;
        }
        else
        {
            DialogHeading.Text = "Enter your password";
            DialogDescription.Text = "Enter the password that was used to encrypt this text.";
            ConfirmPasswordPanel.Visibility = Visibility.Collapsed;
            ContinueButton.Content = "Decrypt text";
            Height = 380;
        }
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        PasswordInput.Focus();
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
            DragMove();
    }

    private void PasswordInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;

        e.Handled = true;
        if (_confirmPassword)
            ConfirmPasswordInput.Focus();
        else
            Continue_Click(this, new RoutedEventArgs());
    }

    private void ConfirmPasswordInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;

        e.Handled = true;
        Continue_Click(this, new RoutedEventArgs());
    }

    private void GeneratePassword_Click(object sender, RoutedEventArgs e)
    {
        var generator = new PasswordGeneratorWindow
        {
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };

        if (generator.ShowDialog() != true)
            return;

        PasswordInput.Password = generator.GeneratedPassword;
        ConfirmPasswordInput.Password = generator.GeneratedPassword;
        DialogErrorText.Visibility = Visibility.Collapsed;
    }

    private void Continue_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(PasswordInput.Password))
        {
            ShowError("Enter a password to continue.");
            PasswordInput.Focus();
            return;
        }

        int maximumPasswordLength = _confirmPassword
            ? PasswordTools.MaximumPasswordLength
            : PasswordTools.MaximumExistingPasswordLength;
        if (PasswordInput.Password.Length > maximumPasswordLength)
        {
            ShowError($"Passwords cannot exceed {maximumPasswordLength} characters.");
            PasswordInput.Focus();
            return;
        }

        if (_confirmPassword &&
            PasswordInput.Password.Length < PasswordTools.MinimumNewPasswordLength)
        {
            ShowError($"Use at least {PasswordTools.MinimumNewPasswordLength} characters for a new encryption password.");
            PasswordInput.Focus();
            return;
        }

        if (_confirmPassword &&
            !string.Equals(PasswordInput.Password, ConfirmPasswordInput.Password, StringComparison.Ordinal))
        {
            ShowError("The passwords do not match. Please try again.");
            ConfirmPasswordInput.Clear();
            ConfirmPasswordInput.Focus();
            return;
        }

        DialogErrorText.Visibility = Visibility.Collapsed;

        if (!_confirmPassword)
        {
            try
            {
                DecryptedText = TextTransformService.Decode(
                    _encryptedText,
                    "AES-256-GCM",
                    PasswordInput.Password).Output;
            }
            catch (CryptographicException)
            {
                PasswordInput.Clear();
                ShowError("Password is incorrect. The encrypted text may also have been modified.");
                PasswordInput.Focus();
                return;
            }
            catch (FormatException)
            {
                ShowError("The encrypted text is invalid or damaged.");
                PasswordInput.Focus();
                return;
            }
        }

        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }

    private void ShowError(string message)
    {
        DialogErrorText.Text = message;
        DialogErrorText.Visibility = Visibility.Visible;
    }
}
