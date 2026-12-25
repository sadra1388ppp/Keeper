namespace Keeper.Desktop.Services;

/// <summary>
/// Stores KEEPER's persistent application data under the current user's LocalAppData folder.
/// Legacy hard-link aliases are intentionally left at their original Desktop paths during migration,
/// because copying them as ordinary files would break the links to protected files.
/// </summary>
public static class KeeperStoragePaths
{
    private const string ProductFolderName = "Keeper";
    private const string LegacyDesktopFolderName = "KEEPER";

    public static string AppDataRoot => Path.Combine(GetLocalAppDataDirectory(), ProductFolderName);
    public static string ProtectionRoot => Path.Combine(AppDataRoot, "Protection");
    public static string LogsRoot => Path.Combine(AppDataRoot, "Logs");
    public static string AliasesRoot => Path.Combine(AppDataRoot, "Aliases");

    private static string LegacyDesktopRoot => Path.Combine(GetDesktopDirectory(), LegacyDesktopFolderName);

    /// <summary>
    /// Returns KEEPER's ordinary application data from Desktop\KEEPER to LocalAppData\Keeper.
    /// Existing alias directories stay in place until their protected-file records are removed.
    /// </summary>
    public static void MigrateDesktopData()
    {
        MigrateDesktopData(LegacyDesktopRoot, AppDataRoot);
    }

    /// <summary>
    /// Explicit paths allow migration tests without touching the current user's real folders.
    /// Conflicting LocalAppData files are backed up before the Desktop copy is installed.
    /// Every migrated file is byte-verified before its Desktop source is deleted.
    /// </summary>
    public static void MigrateDesktopData(string desktopRoot, string appDataRoot)
    {
        if (string.IsNullOrWhiteSpace(desktopRoot))
            throw new ArgumentException("The legacy Desktop storage path is required.", nameof(desktopRoot));
        if (string.IsNullOrWhiteSpace(appDataRoot))
            throw new ArgumentException("The LocalAppData storage path is required.", nameof(appDataRoot));

        var sourceRoot = Path.GetFullPath(desktopRoot);
        var destinationRoot = Path.GetFullPath(appDataRoot);

        if (PathsEqual(sourceRoot, destinationRoot))
            return;
        if (!Directory.Exists(sourceRoot))
            return;
        if (IsSameOrSubdirectory(destinationRoot, sourceRoot))
            throw new InvalidOperationException("The LocalAppData storage folder cannot be inside the legacy Desktop storage folder.");
        if (IsSameOrSubdirectory(sourceRoot, destinationRoot))
            throw new InvalidOperationException("The legacy Desktop storage folder cannot be inside the LocalAppData storage folder.");

        var sourceAliasesRoot = Path.Combine(sourceRoot, "Aliases");
        Directory.CreateDirectory(destinationRoot);

        var backupRoot = Path.Combine(
            destinationRoot,
            "MigrationBackups",
            DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff"));

        var sourceFiles = Directory.EnumerateFiles(sourceRoot, "*", SearchOption.AllDirectories)
            .Where(path => !IsSameOrSubdirectory(path, sourceAliasesRoot))
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var sourceFile in sourceFiles)
        {
            var relativePath = Path.GetRelativePath(sourceRoot, sourceFile);
            var destinationFile = Path.Combine(destinationRoot, relativePath);
            var destinationDirectory = Path.GetDirectoryName(destinationFile)
                                      ?? throw new InvalidOperationException("Could not resolve a LocalAppData data folder.");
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

        CleanupEmptySourceDirectories(sourceRoot, sourceAliasesRoot);
    }

    private static string GetLocalAppDataDirectory()
    {
        var localAppDataDirectory = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(localAppDataDirectory))
            throw new InvalidOperationException("Windows did not return a valid LocalAppData folder path.");

        return localAppDataDirectory;
    }

    private static string GetDesktopDirectory()
    {
        var desktopDirectory = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if (string.IsNullOrWhiteSpace(desktopDirectory))
            throw new InvalidOperationException("Windows did not return a valid Desktop folder path.");

        return desktopDirectory;
    }

    private static void CleanupEmptySourceDirectories(string sourceRoot, string sourceAliasesRoot)
    {
        foreach (var directory in Directory.EnumerateDirectories(sourceRoot, "*", SearchOption.AllDirectories)
                     .OrderByDescending(path => path.Length))
        {
            if (Directory.Exists(sourceAliasesRoot) &&
                IsSameOrSubdirectory(directory, sourceAliasesRoot))
            {
                continue;
            }

            if (!Directory.EnumerateFileSystemEntries(directory).Any())
                Directory.Delete(directory);
        }

        if (Directory.Exists(sourceAliasesRoot) &&
            !Directory.EnumerateFileSystemEntries(sourceAliasesRoot).Any())
        {
            Directory.Delete(sourceAliasesRoot);
        }

        if (Directory.Exists(sourceRoot) && !Directory.EnumerateFileSystemEntries(sourceRoot).Any())
            Directory.Delete(sourceRoot);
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

    private static bool IsSameOrSubdirectory(string candidate, string parent)
    {
        var relative = Path.GetRelativePath(parent, candidate);
        return string.Equals(relative, ".", StringComparison.Ordinal) ||
               (!Path.IsPathRooted(relative) &&
                !string.Equals(relative, "..", StringComparison.Ordinal) &&
                !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) &&
                !relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal));
    }
}
