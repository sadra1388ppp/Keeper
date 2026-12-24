using System.Windows;
using Keeper.Desktop.Services;

namespace Keeper.Desktop;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Register only KEEPER's own package extension. This does not change
        // the default applications for PDF, DOCX, images, or other file types.
        try
        {
            KeeperPackageAssociation.RegisterForCurrentUser();
        }
        catch
        {
            // The user can retry registration from Settings if Windows denies it.
        }

        var packagePath = e.Args.FirstOrDefault(argument =>
            string.Equals(
                Path.GetExtension(argument),
                ".keeper",
                StringComparison.OrdinalIgnoreCase));

        var window = new MainWindow(packagePath);
        MainWindow = window;
        window.Show();
    }
}
