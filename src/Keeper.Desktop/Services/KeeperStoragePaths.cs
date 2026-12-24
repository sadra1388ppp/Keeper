namespace Keeper.Desktop.Services;

/// <summary>
/// All persistent KEEPER data belongs under the user's Desktop\\KEEPER folder.
/// The old LocalAppData path is used only once as a migration source.
/// </summary>
public static class KeeperStoragePaths
{
    private const string ProductFolderName = "KEEPER";

    public static string DesktopRoot => Path.Combine(GetDesktopDirectory(), ProductFolderName);
    public static string ProtectionRoot => Path.Combine(DesktopRoot, "Protection");
    public static string LogsRoot => Path.Combine(DesktopRoot, "Logs");
    public static string AliasesRoot => Path.Combine(DesktopRoot, "Aliases");

    private static string LegacyRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Keeper");

    /// <summary>
    /// Moves all data created by older KEEPER versions from LocalAppData to the
    /// Desktop folder. Files already present at the destination are backed up
    /// before the old copy is installed. Source files are deleted only after a
    /// byte-for-byte verified copy exists on the Desktop.
    /// </summary>
    public static void MigrateLegacyData()
    {
        MigrateLegacyData(LegacyRoot, DesktopRoot);
    }

    /// <summary>
    /// Explicit paths are exposed so the migration can be tested without touching
    /// the current user's real Desktop or LocalAppData folders.
    /// </summary>
    public static void MigrateLegacyData(string legacyRoot, string desktopRoot)
    {
        if (string.IsNullOrWhiteSpace(legacyRoot))
            throw new ArgumentException("The legacy storage path is required.", nameof(legacyRoot));
        if (string.IsNullOrWhiteSpace(desktopRoot))
            throw new ArgumentException("The Desktop storage path is required.", nameof(desktopRoot));

        var sourceRoot = Path.GetFullPath(legacyRoot);
        var destinationRoot = Path.GetFullPath(desktopRoot);

        if (PathsEqual(sourceRoot, destinationRoot))
            return;
        if (!Directory.Exists(sourceRoot))
            return;
        if (IsSubdirectory(destinationRoot, sourceRoot))
            throw new InvalidOperationException("The Desktop storage folder cannot be inside the legacy storage folder.");

        Directory.CreateDirectory(destinationRoot);
        var backupRoot = Path.Combine(
            destinationRoot,
            "MigrationBackups",
            DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff"));

        foreach (var sourceFile in Directory.EnumerateFiles(sourceRoot, "*", SearchOption.AllDirectories)
                     .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
        {
            var relativePath = Path.GetRelativePath(sourceRoot, sourceFile);
            var destinationFile = Path.Combine(destinationRoot, relativePath);
            var destinationDirectory = Path.GetDirectoryName(destinationFile)
                                      ?? throw new InvalidOperationException("Could not resolve a Desktop data folder.");
            Directory.CreateDirectory(destinationDirectory);

            if (File.Exists(destinationFile))
            {
                if (FilesAreIdentical(sourceFile, destinationFile))
                {
                    File.Delete(sourceFile);
                    continue;
                }

                var backupFile = Path.Combine(backupRoot, relativePath);
                var backupDirectory = Path.GetDirectoryName(backupFile)
                                      ?? throw new InvalidOperationException("Could not resolve a migration backup folder.");
                Directory.CreateDirectory(backupDirectory);
                if (File.Exists(backupFile))
                    backupFile += "." + Guid.NewGuid().ToString("N") + ".bak";

                File.Move(destinationFile, backupFile);
            }

            var temporaryFile = destinationFile + "." + Guid.NewGuid().ToString("N") + ".migrating";
            try
            {
                File.Copy(sourceFile, temporaryFile, overwrite: false);
                File.SetLastWriteTimeUtc(temporaryFile, File.GetLastWriteTimeUtc(sourceFile));
                if (!FilesAreIdentical(sourceFile, temporaryFile))
                    throw new IOException("The migrated file did not pass byte-for-byte verification: " + relativePath);

                File.Move(temporaryFile, destinationFile);
                File.Delete(sourceFile);
            }
            finally
            {
                if (File.Exists(temporaryFile))
                    File.Delete(temporaryFile);
            }
        }

        Directory.Delete(sourceRoot, recursive: true);
    }

    private static string GetDesktopDirectory()
    {
        var desktopDirectory = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if (string.IsNullOrWhiteSpace(desktopDirectory))
            throw new InvalidOperationException("Windows did not return a valid Desktop folder path.");

        return desktopDirectory;
    }

    private static bool FilesAreIdentical(string firstPath, string secondPath)
    {
        var firstInfo = new FileInfo(firstPath);
        var secondInfo = new FileInfo(secondPath);
        if (firstInfo.Length != secondInfo.Length)
            return false;

        using var first = new FileStream(firstPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var second = new FileStream(secondPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        var firstBuffer = new byte[81_920];
        var secondBuffer = new byte[81_920];

        while (true)
        {
            var firstRead = first.Read(firstBuffer, 0, firstBuffer.Length);
            var secondRead = second.Read(secondBuffer, 0, secondBuffer.Length);
            if (firstRead != secondRead)
                return false;
            if (firstRead == 0)
                return true;
            if (!firstBuffer.AsSpan(0, firstRead).SequenceEqual(secondBuffer.AsSpan(0, secondRead)))
                return false;
        }
    }

    private static bool PathsEqual(string firstPath, string secondPath)
    {
        return string.Equals(
            Path.TrimEndingDirectorySeparator(firstPath),
            Path.TrimEndingDirectorySeparator(secondPath),
            StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSubdirectory(string candidate, string parent)
    {
        var relative = Path.GetRelativePath(parent, candidate);
        return !string.Equals(relative, ".", StringComparison.Ordinal) &&
               !Path.IsPathRooted(relative) &&
               relative != ".." &&
               !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) &&
               !relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal);
    }
}
