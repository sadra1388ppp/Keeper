namespace Keeper.Desktop.Services;

public static class TemporaryFileCleaner
{
    public static void CleanRoot(string root)
    {
        try
        {
            if (!Directory.Exists(root))
                return;

            foreach (var directory in Directory.GetDirectories(root))
                TryDeleteDirectory(directory);

            foreach (var file in Directory.GetFiles(root))
            {
                try { File.Delete(file); }
                catch { /* Best effort; Windows may still have the file open. */ }
            }
        }
        catch
        {
            // Temporary cleanup must not prevent startup or shutdown.
        }
    }

    public static void TryDeleteDirectory(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
        catch
        {
            // Some external applications may still hold a temporary file open.
        }
    }
}
