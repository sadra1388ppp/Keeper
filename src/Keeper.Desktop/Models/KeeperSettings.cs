namespace Keeper.Desktop.Models;

public sealed class KeeperSettings
{
    public string OutputFolder { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Keeper");

    public bool IsDarkTheme { get; set; } = true;
    public string SelectedApplicationPath { get; set; } = string.Empty;
}
