using System.Diagnostics;

namespace Keeper.Desktop.Services;

public static class DefaultApplicationLauncher
{
    // Persisted in protected-files.json to indicate that Windows should resolve
    // the file's current default application through ShellExecute.
    public const string ShellDefaultApplication = "keeper://windows-default";

    public static bool IsShellDefaultApplication(string? applicationPath)
    {
        return string.Equals(
            applicationPath,
            ShellDefaultApplication,
            StringComparison.Ordinal);
    }

    // PDF files should always follow the user's current Windows file association.
    // The browser default and the .pdf file handler are separate Windows choices.
    public static bool ShouldUseWindowsDefault(string? extension)
    {
        return string.Equals(extension, ".pdf", StringComparison.OrdinalIgnoreCase);
    }

    public static ProcessStartInfo CreateStartInfo(string applicationPath, string filePath)
    {
        if (!File.Exists(filePath))
            throw new FileNotFoundException("The selected file could not be found.", filePath);

        var fullFilePath = Path.GetFullPath(filePath);
        if (IsShellDefaultApplication(applicationPath))
        {
            // This supports packaged/UWP file handlers and executable files.
            // It asks Windows to open/run the file using its normal shell behavior.
            return new ProcessStartInfo
            {
                FileName = fullFilePath,
                UseShellExecute = true
            };
        }

        if (string.IsNullOrWhiteSpace(applicationPath) || !File.Exists(applicationPath))
            throw new FileNotFoundException("The saved default application could not be found.", applicationPath);

        var startInfo = new ProcessStartInfo
        {
            FileName = Path.GetFullPath(applicationPath),
            UseShellExecute = true
        };
        startInfo.ArgumentList.Add(fullFilePath);
        return startInfo;
    }

    public static void Open(string applicationPath, string filePath)
    {
        Process.Start(CreateStartInfo(applicationPath, filePath));
    }
}
