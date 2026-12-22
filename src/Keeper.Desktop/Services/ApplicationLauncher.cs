using System.Diagnostics;

namespace Keeper.Desktop.Services;

public static class ApplicationLauncher
{
    public static void Open(string filePath, string applicationPath = "")
    {
        if (!File.Exists(filePath))
            throw new FileNotFoundException("The temporary file is no longer available.", filePath);

        if (string.IsNullOrWhiteSpace(applicationPath))
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = filePath,
                UseShellExecute = true
            });
            return;
        }

        if (!File.Exists(applicationPath))
            throw new FileNotFoundException("The selected application was not found.", applicationPath);

        var startInfo = new ProcessStartInfo
        {
            FileName = applicationPath,
            UseShellExecute = false
        };
        startInfo.ArgumentList.Add(filePath);
        Process.Start(startInfo);
    }
}
