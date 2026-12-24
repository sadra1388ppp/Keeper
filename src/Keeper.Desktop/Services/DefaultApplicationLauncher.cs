using System.Diagnostics;

namespace Keeper.Desktop.Services;

public static class DefaultApplicationLauncher
{
    public static void Open(string applicationPath, string filePath)
    {
        if (string.IsNullOrWhiteSpace(applicationPath) || !File.Exists(applicationPath))
            throw new FileNotFoundException("The saved default application could not be found.", applicationPath);

        if (!File.Exists(filePath))
            throw new FileNotFoundException("The selected file could not be found.", filePath);

        var startInfo = new ProcessStartInfo
        {
            FileName = applicationPath,
            UseShellExecute = true
        };
        startInfo.ArgumentList.Add(filePath);

        Process.Start(startInfo);
    }
}