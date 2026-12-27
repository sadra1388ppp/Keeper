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
        UpdateLengthDisplay();
        GeneratePassword();
        GeneratedPasswordTextBox.SelectAll();
    }

    private void PasswordLengthSlider_ValueChanged(
        object sender,
        RoutedPropertyChangedEventArgs<double> e)
    {
        UpdateLengthDisplay();
    }

    private void LengthPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button button &&
            int.TryParse(button.Tag?.ToString(), out int length))
        {
            PasswordLengthSlider.Value = length;
        }
    }

    private void UpdateLengthDisplay()
    {
        if (PasswordLengthValueText is null || PasswordLengthSlider is null)
            return;

        PasswordLengthValueText.Text = ((int)PasswordLengthSlider.Value).ToString();
    }

    private void GenerateAnother_Click(object sender, RoutedEventArgs e)
    {
        GeneratePassword();
        GeneratedPasswordTextBox.SelectAll();
    }

    private void GeneratePassword()
    {
        int length = (int)PasswordLengthSlider.Value;
        GeneratedPasswordTextBox.Text = PasswordTools.Generate(length);
        StatusText.Text = $"Generated a secure {length}-character password. Choose Use Password when you are happy with this result.";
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
