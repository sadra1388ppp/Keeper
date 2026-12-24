using System.Windows;
using Keeper.Desktop.Views;

namespace Keeper.Desktop;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var openFileIndex = Array.FindIndex(
            e.Args,
            argument => string.Equals(argument, "--open-file", StringComparison.OrdinalIgnoreCase));

        if (openFileIndex >= 0 && openFileIndex + 1 < e.Args.Length)
        {
            // Explorer file-open requests get only the small access prompt.
            // The main KEEPER dashboard is not created for this launch path.
            var prompt = new AccessPromptWindow(e.Args[openFileIndex + 1]);
            MainWindow = prompt;
            prompt.Show();
            return;
        }

        var window = new MainWindow();
        MainWindow = window;
        window.Show();
    }
}