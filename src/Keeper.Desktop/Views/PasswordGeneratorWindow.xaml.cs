using System.Windows;
using System.Windows.Controls;
using Keeper.Desktop.Services;

namespace Keeper.Desktop.Views;

public partial class PasswordGeneratorWindow : Window
{
    public string GeneratedPassword => GeneratedPasswordTextBox.Text;

    public PasswordGeneratorWindow()
    {
        InitializeComponent();
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        GeneratePassword();
        GeneratedPasswordTextBox.SelectAll();
    }

    private void GenerateAnother_Click(object sender, RoutedEventArgs e)
    {
        GeneratePassword();
        GeneratedPasswordTextBox.SelectAll();
    }

    private void GeneratePassword()
    {
        int length = 20;
        if (LengthComboBox.SelectedItem is ComboBoxItem item &&
            int.TryParse(item.Tag?.ToString(), out int selectedLength))
        {
            length = selectedLength;
        }

        GeneratedPasswordTextBox.Text = PasswordTools.Generate(length);
        StatusText.Text = "Ready. Choose Use Password when you are happy with this result.";
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(GeneratedPassword);
            StatusText.Text = "Copied to clipboard. Other apps may be able to read clipboard contents.";
        }
        catch (Exception exception)
        {
            KeeperDiagnostics.LogException(exception, "CopyGeneratedPassword");
            StatusText.Text = "Clipboard is unavailable. Select the password above and copy it manually.";
        }
    }

    private void UsePassword_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(GeneratedPassword))
        {
            GeneratePassword();
            return;
        }

        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }
}
