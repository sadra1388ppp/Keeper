using System.Windows;
using System.Windows.Input;

namespace Keeper.Desktop.Views;

/// <summary>
/// Minimal credential prompt UI. It does not authenticate by itself.
/// A future KEEPER Agent must submit the entered secret to the service broker.
/// DialogResult=true means only that the user submitted a credential; it is not
/// proof that access was authorized.
/// </summary>
public partial class FileAccessPromptWindow : Window
{
    public FileAccessPromptWindow(string displayName)
    {
        InitializeComponent();
        FileNameText.Text = string.IsNullOrWhiteSpace(displayName)
            ? "Protected item"
            : displayName;

        Loaded += (_, _) => PasswordInput.Focus();
    }

    /// <summary>
    /// The caller must send this value directly to the authenticated broker,
    /// avoid logging it, and clear the control immediately after use.
    /// </summary>
    public string EnteredPassword => PasswordInput.Password;

    private void Continue_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(PasswordInput.Password))
        {
            ErrorText.Text = "Enter your password to continue.";
            ErrorText.Visibility = Visibility.Visible;
            PasswordInput.Focus();
            return;
        }

        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        PasswordInput.Clear();
        DialogResult = false;
    }

    private void PasswordInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            Continue_Click(sender, e);
            e.Handled = true;
        }
        else if (ErrorText.Visibility == Visibility.Visible)
        {
            ErrorText.Visibility = Visibility.Collapsed;
        }
    }
}
