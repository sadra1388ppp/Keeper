namespace Keeper.Desktop.Services;

public static class KeeperDiagnostics
{
    private static readonly object Sync = new();

    public static string? LogException(Exception exception, string context)
    {
        try
        {
            var directory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Keeper",
                "Logs");
            Directory.CreateDirectory(directory);

            var logPath = Path.Combine(directory, "application-errors.log");
            var entry =
                "============================================================" + Environment.NewLine +
                DateTimeOffset.Now.ToString("O") + " | " + context + Environment.NewLine +
                exception + Environment.NewLine;

            lock (Sync)
                File.AppendAllText(logPath, entry);

            return logPath;
        }
        catch
        {
            // Diagnostics must never cause or worsen an application failure.
            return null;
        }
    }
}
