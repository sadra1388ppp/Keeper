namespace Keeper.Desktop.Services;

/// <summary>
/// Stores KEEPER's persistent application data under the current user's LocalAppData folder.
/// Legacy protected-file hard-link aliases are moved separately so their NTFS links remain intact.
/// </summary>
public static class KeeperStoragePaths
{
    private const string ProductFolderName = "Keeper";
    private const string LegacyDesktopFolderName = "KEEPER";
    private const string RenamedDesktopFolderName = "Keeper Data";

    public static string AppDataRoot => Path.Combine(GetLocalAppDataDirectory(), ProductFolderName);
    public static string ProtectionRoot => Path.Combine(AppDataRoot, "Protection");
    public static string LogsRoot => Path.Combine(AppDataRoot, "Logs");
    public static string AliasesRoot => Path.Combine(AppDataRoot, "Aliases");

    public static string LegacyDesktopRoot => Path.Combine(GetDesktopDirectory(), LegacyDesktopFolderName);
    public static string LegacyDesktopAliasesRoot => Path.Combine(LegacyDesktopRoot, "Aliases");
    public static string RenamedDesktopRoot => Path.Combine(GetDesktopDirectory(), RenamedDesktopFolderName);
    public static string RenamedDesktopAliasesRoot => Path.Combine(RenamedDesktopRoot, "Aliases");

    public static void MigrateDesktopData()
    {
        MigrateDesktopData(LegacyDesktopRoot, AppDataRoot);
    }

    /// <summary>
    /// Renames the legacy data folder. If the path is also a Git repository,
    /// only KEEPER's Aliases directory is moved; the repository root is never renamed.
    /// </summary>
    public static bool RenameLegacyDesktopFolder()
    {
        return RenameLegacyDesktopFolder(LegacyDesktopRoot, RenamedDesktopRoot);
    }

    /// <summary>
    /// Returns true only when the old alias paths are now present under the renamed folder.
    /// </summary>
    public static bool RenameLegacyDesktopFolder(string currentPath, string targetPath)
    {
        if (string.IsNullOrWhiteSpace(currentPath))
            throw new ArgumentException("The current Desktop folder path is required.", nameof(currentPath));
        if (string.IsNullOrWhiteSpace(targetPath))
            throw new ArgumentException("The new Desktop folder path is required.", nameof(targetPath));

        var sourceRoot = Path.GetFullPath(currentPath);
        var destinationRoot = Path.GetFullPath(targetPath);
        var sourceAliases = Path.Combine(sourceRoot, "Aliases");
        var destinationAliases = Path.Combine(destinationRoot, "Aliases");

        if (PathsEqual(sourceRoot, destinationRoot))
            return false;

        if (IsSameOrSubdirectory(destinationRoot, sourceRoot) ||
            IsSameOrSubdirectory(sourceRoot, destinationRoot))
        {
            throw new InvalidOperationException("The old and new Desktop folder paths cannot contain one another.");
        }

        if (!Directory.Exists(sourceRoot))
            return IsKeeperAliasDirectory(destinationAliases);

        if (IsRepositoryRoot(sourceRoot))
        {
            // Desktop\Keeper is also a common local clone path. Windows treats
            // Desktop\Keeper and Desktop\KEEPER as the same directory.
            // Move only a directory with KEEPER's exact hidden alias layout;
            // never move an ordinary Aliases folder from a source repository.
            if (!Directory.Exists(sourceAliases))
                return IsKeeperAliasDirectory(destinationAliases);

            if (!IsKeeperAliasDirectory(sourceAliases))
                return false;

            if (File.Exists(destinationRoot))
                throw new IOException("A file already exists with the new KEEPER data folder name.");

            MoveDirectorySafely(sourceAliases, destinationAliases);
            return !Directory.Exists(sourceAliases) && IsKeeperAliasDirectory(destinationAliases);
        }

        MoveDirectorySafely(sourceRoot, destinationRoot);
        return !Directory.Exists(sourceRoot) && Directory.Exists(destinationRoot);
    }

    /// <summary>
    /// Explicit paths allow migration tests without touching the current user's real folders.
    /// If the source is a repository root, only known KEEPER-owned data entries are considered.
    /// </summary>
    public static void MigrateDesktopData(string desktopRoot, string appDataRoot)
    {
        if (string.IsNullOrWhiteSpace(desktopRoot))
            throw new ArgumentException("The legacy Desktop storage path is required.", nameof(desktopRoot));
        if (string.IsNullOrWhiteSpace(appDataRoot))
            throw new ArgumentException("The LocalAppData storage path is required.", nameof(appDataRoot));

        var sourceRoot = Path.GetFullPath(desktopRoot);
        var destinationRoot = Path.GetFullPath(appDataRoot);

        if (PathsEqual(sourceRoot, destinationRoot) || !Directory.Exists(sourceRoot))
            return;
        if (IsSameOrSubdirectory(destinationRoot, sourceRoot))
            throw new InvalidOperationException("The LocalAppData storage folder cannot be inside the legacy Desktop storage folder.");
        if (IsSameOrSubdirectory(sourceRoot, destinationRoot))
            throw new InvalidOperationException("The legacy Desktop storage folder cannot be inside the LocalAppData storage folder.");

        var isRepository = IsRepositoryRoot(sourceRoot);
        var sourceAliasesRoot = Path.Combine(sourceRoot, "Aliases");
        var sourceFiles = GetLegacyDataFiles(sourceRoot, sourceAliasesRoot, isRepository);

        if (sourceFiles.Count == 0)
            return;

        Directory.CreateDirectory(destinationRoot);

        var backupRoot = Path.Combine(
            destinationRoot,
            "MigrationBackups",
            DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff"));

        foreach (var sourceFile in sourceFiles)
        {
            if (!File.Exists(sourceFile))
                continue;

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

        if (isRepository)
            CleanupKnownLegacyDataDirectories(sourceRoot);
        else
            CleanupEmptySourceDirectories(sourceRoot, sourceAliasesRoot);
    }

    private static List<string> GetLegacyDataFiles(
        string sourceRoot,
        string sourceAliasesRoot,
        bool isRepository)
    {
        if (!isRepository)
        {
            return Directory.EnumerateFiles(sourceRoot, "*", SearchOption.AllDirectories)
                .Where(path => !IsSameOrSubdirectory(path, sourceAliasesRoot))
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        // Do not recursively enumerate a Git repository. Only inspect the
        // exact root-level settings/history files and KEEPER-owned data folders.
        var files = new List<string>();
        foreach (var fileName in new[] { "settings.json", "activity.json" })
        {
            var filePath = Path.Combine(sourceRoot, fileName);
            if (File.Exists(filePath))
                files.Add(filePath);
        }

        var protectedFilesDatabase = Path.Combine(
            sourceRoot, "Protection", "protected-files.json");
        if (File.Exists(protectedFilesDatabase))
            files.Add(protectedFilesDatabase);

        var diagnosticLog = Path.Combine(
            sourceRoot, "Logs", "application-errors.log");
        if (File.Exists(diagnosticLog))
            files.Add(diagnosticLog);

        return files.OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static void MoveDirectorySafely(string sourceRoot, string destinationRoot)
    {
        if (!Directory.Exists(sourceRoot))
            return;

        if (!Directory.Exists(destinationRoot) && !File.Exists(destinationRoot))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(destinationRoot)!);
            Directory.Move(sourceRoot, destinationRoot);
            return;
        }

        if (File.Exists(destinationRoot))
            throw new IOException("A file already exists with the new KEEPER data folder name.");

        MoveDirectoryContentsWithoutOverwrite(sourceRoot, destinationRoot);
        if (!Directory.EnumerateFileSystemEntries(sourceRoot).Any())
            Directory.Delete(sourceRoot);
    }

    private static void MoveDirectoryContentsWithoutOverwrite(string sourceRoot, string destinationRoot)
    {
        Directory.CreateDirectory(destinationRoot);

        foreach (var sourceEntry in Directory.EnumerateFileSystemEntries(sourceRoot).ToList())
        {
            var entryName = Path.GetFileName(sourceEntry);
            var destinationEntry = Path.Combine(destinationRoot, entryName);
            var attributes = File.GetAttributes(sourceEntry);
            var isDirectory = (attributes & FileAttributes.Directory) != 0;
            var isReparsePoint = (attributes & FileAttributes.ReparsePoint) != 0;

            if (isDirectory && !isReparsePoint && Directory.Exists(destinationEntry))
            {
                MoveDirectoryContentsWithoutOverwrite(sourceEntry, destinationEntry);
                if (!Directory.EnumerateFileSystemEntries(sourceEntry).Any())
                    Directory.Delete(sourceEntry);
                continue;
            }

            if (File.Exists(destinationEntry) || Directory.Exists(destinationEntry))
                throw new IOException("The folder rename would overwrite an existing item: " + destinationEntry);

            if (isDirectory)
                Directory.Move(sourceEntry, destinationEntry);
            else
                File.Move(sourceEntry, destinationEntry);
        }
    }

    private static bool IsKeeperAliasDirectory(string path)
    {
        if (!Directory.Exists(path))
            return false;

        var aliasDirectories = Directory.EnumerateFileSystemEntries(path).ToList();
        if (aliasDirectories.Count == 0)
            return false;

        foreach (var aliasDirectory in aliasDirectories)
        {
            var attributes = File.GetAttributes(aliasDirectory);
            if ((attributes & FileAttributes.Directory) == 0 ||
                (attributes & FileAttributes.ReparsePoint) != 0 ||
                (attributes & FileAttributes.Hidden) == 0)
            {
                return false;
            }

            var directoryName = Path.GetFileName(aliasDirectory);
            const string prefix = ".keeper-open-";
            if (!directoryName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                !Guid.TryParseExact(directoryName[prefix.Length..], "N", out _))
            {
                return false;
            }

            var entries = Directory.EnumerateFileSystemEntries(aliasDirectory).ToList();
            if (entries.Count == 0 ||
                entries.Any(entry =>
                {
                    var entryAttributes = File.GetAttributes(entry);
                    return (entryAttributes & FileAttributes.Directory) != 0 ||
                           (entryAttributes & FileAttributes.ReparsePoint) != 0;
                }))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsRepositoryRoot(string path)
    {
        return Directory.Exists(Path.Combine(path, ".git")) ||
               File.Exists(Path.Combine(path, ".git")) ||
               File.Exists(Path.Combine(path, "Keeper.sln")) ||
               File.Exists(Path.Combine(path, "Keeper.csproj"));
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

    private static void CleanupKnownLegacyDataDirectories(string sourceRoot)
    {
        foreach (var directoryName in new[] { "Protection", "Logs" })
        {
            var path = Path.Combine(sourceRoot, directoryName);
            if (Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any())
                Directory.Delete(path);
        }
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
