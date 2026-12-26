using Keeper.Desktop.Services;
using Xunit;

namespace Keeper.Tests;

public sealed class KeeperStoragePathsTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "Keeper.Storage.Tests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void PersistentStorageRoots_AreUnderLocalAppData()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var expectedRoot = Path.Combine(localAppData, "Keeper");

        Assert.Equal(expectedRoot, KeeperStoragePaths.AppDataRoot);
        Assert.Equal(Path.Combine(expectedRoot, "Protection"), KeeperStoragePaths.ProtectionRoot);
        Assert.Equal(Path.Combine(expectedRoot, "Logs"), KeeperStoragePaths.LogsRoot);
        Assert.Equal(Path.Combine(expectedRoot, "Aliases"), KeeperStoragePaths.AliasesRoot);
    }

    [Fact]
    public void MigrateDesktopData_MovesApplicationDataToLocalAppDataAndKeepsLegacyAliases()
    {
        var desktop = Path.Combine(_root, "Desktop", "KEEPER");
        var appData = Path.Combine(_root, "AppData", "Keeper");
        var legacyAliasDirectory = Path.Combine(desktop, "Aliases", ".keeper-open-existing");
        Directory.CreateDirectory(Path.Combine(desktop, "Protection"));
        Directory.CreateDirectory(Path.Combine(desktop, "Logs"));
        Directory.CreateDirectory(legacyAliasDirectory);

        File.WriteAllText(Path.Combine(desktop, "settings.json"), "{\"theme\":\"dark\"}");
        File.WriteAllText(Path.Combine(desktop, "Protection", "protected-files.json"), "{\"records\":[]}");
        File.WriteAllText(Path.Combine(desktop, "Logs", "application-errors.log"), "old log");
        File.WriteAllText(Path.Combine(legacyAliasDirectory, "report.docx"), "existing hard-link placeholder");

        KeeperStoragePaths.MigrateDesktopData(desktop, appData);

        Assert.Equal("{\"theme\":\"dark\"}", File.ReadAllText(Path.Combine(appData, "settings.json")));
        Assert.Equal("{\"records\":[]}", File.ReadAllText(Path.Combine(appData, "Protection", "protected-files.json")));
        Assert.Equal("old log", File.ReadAllText(Path.Combine(appData, "Logs", "application-errors.log")));
        Assert.False(File.Exists(Path.Combine(desktop, "settings.json")));
        Assert.False(Directory.Exists(Path.Combine(desktop, "Protection")));
        Assert.False(Directory.Exists(Path.Combine(desktop, "Logs")));

        // Existing records contain absolute alias paths. Keep these paths intact:
        // copying an alias as a normal file would break its hard link to the protected file.
        Assert.Equal(
            "existing hard-link placeholder",
            File.ReadAllText(Path.Combine(legacyAliasDirectory, "report.docx")));
        Assert.True(Directory.Exists(desktop));
    }

    [Fact]
    public void MigrateDesktopData_PreservesConflictingLocalAppDataDataInBackup()
    {
        var desktop = Path.Combine(_root, "Desktop", "KEEPER");
        var appData = Path.Combine(_root, "AppData", "Keeper");
        Directory.CreateDirectory(desktop);
        Directory.CreateDirectory(appData);
        File.WriteAllText(Path.Combine(desktop, "settings.json"), "desktop-settings");
        File.WriteAllText(Path.Combine(appData, "settings.json"), "appdata-settings");

        KeeperStoragePaths.MigrateDesktopData(desktop, appData);

        Assert.Equal("desktop-settings", File.ReadAllText(Path.Combine(appData, "settings.json")));
        var backupFiles = Directory.GetFiles(
            Path.Combine(appData, "MigrationBackups"), "settings.json", SearchOption.AllDirectories);
        Assert.Single(backupFiles);
        Assert.Equal("appdata-settings", File.ReadAllText(backupFiles[0]));
        Assert.False(Directory.Exists(desktop));
    }

    [Fact]
    public void MigrateDesktopData_DoesNothingWhenThereIsNoDesktopFolder()
    {
        var desktop = Path.Combine(_root, "missing-desktop", "KEEPER");
        var appData = Path.Combine(_root, "AppData", "Keeper");

        KeeperStoragePaths.MigrateDesktopData(desktop, appData);

        Assert.False(Directory.Exists(appData));
    }

    [Fact]
    public void MigrateDesktopData_RemovesEmptyDesktopFolderAfterMovingAllData()
    {
        var desktop = Path.Combine(_root, "Desktop", "KEEPER");
        var appData = Path.Combine(_root, "AppData", "Keeper");
        Directory.CreateDirectory(desktop);
        File.WriteAllText(Path.Combine(desktop, "settings.json"), "settings");

        KeeperStoragePaths.MigrateDesktopData(desktop, appData);

        Assert.Equal("settings", File.ReadAllText(Path.Combine(appData, "settings.json")));
        Assert.False(Directory.Exists(desktop));
    }

    [Fact]
    public void RenameLegacyDesktopFolder_PreservesAliasFilesAndChangesTheFolderName()
    {
        var desktop = Path.Combine(_root, "Desktop");
        var oldRoot = Path.Combine(desktop, "KEEPER");
        var newRoot = Path.Combine(desktop, "Keeper Data");
        var aliasDirectory = Path.Combine(oldRoot, "Aliases", ".keeper-open-existing");
        Directory.CreateDirectory(aliasDirectory);
        File.WriteAllText(Path.Combine(aliasDirectory, "report.docx"), "existing alias");

        KeeperStoragePaths.RenameLegacyDesktopFolder(oldRoot, newRoot);

        Assert.False(Directory.Exists(oldRoot));
        Assert.Equal(
            "existing alias",
            File.ReadAllText(Path.Combine(newRoot, "Aliases", ".keeper-open-existing", "report.docx")));
    }

    [Fact]
    public void RenameLegacyDesktopFolder_MergesWithoutOverwritingWhenBothFoldersExist()
    {
        var desktop = Path.Combine(_root, "Desktop");
        var oldRoot = Path.Combine(desktop, "KEEPER");
        var newRoot = Path.Combine(desktop, "Keeper Data");
        var oldAlias = Path.Combine(oldRoot, "Aliases", ".keeper-open-old");
        var newAlias = Path.Combine(newRoot, "Aliases", ".keeper-open-new");
        Directory.CreateDirectory(oldAlias);
        Directory.CreateDirectory(newAlias);
        File.WriteAllText(Path.Combine(oldAlias, "old.docx"), "old alias");
        File.WriteAllText(Path.Combine(newAlias, "new.docx"), "new alias");

        KeeperStoragePaths.RenameLegacyDesktopFolder(oldRoot, newRoot);

        Assert.False(Directory.Exists(oldRoot));
        Assert.Equal("old alias", File.ReadAllText(Path.Combine(newRoot, "Aliases", ".keeper-open-old", "old.docx")));
        Assert.Equal("new alias", File.ReadAllText(Path.Combine(newRoot, "Aliases", ".keeper-open-new", "new.docx")));
    }

    [Fact]
    public void RenameLegacyDesktopFolder_RefusesConflictsWithoutOverwritingFiles()
    {
        var desktop = Path.Combine(_root, "Desktop");
        var oldRoot = Path.Combine(desktop, "KEEPER");
        var newRoot = Path.Combine(desktop, "Keeper Data");
        var oldAlias = Path.Combine(oldRoot, "Aliases", ".keeper-open-same");
        var newAlias = Path.Combine(newRoot, "Aliases", ".keeper-open-same");
        Directory.CreateDirectory(oldAlias);
        Directory.CreateDirectory(newAlias);
        File.WriteAllText(Path.Combine(oldAlias, "report.docx"), "source data");
        File.WriteAllText(Path.Combine(newAlias, "report.docx"), "destination data");

        Assert.Throws<IOException>(() =>
            KeeperStoragePaths.RenameLegacyDesktopFolder(oldRoot, newRoot));

        Assert.Equal("source data", File.ReadAllText(Path.Combine(oldAlias, "report.docx")));
        Assert.Equal("destination data", File.ReadAllText(Path.Combine(newAlias, "report.docx")));
    }

    [Fact]
    public void MigrateDesktopData_WhenSourceIsRepositoryRootOnlyMovesKnownKeeperData()
    {
        var desktopRepo = Path.Combine(_root, "Desktop", "Keeper");
        var appData = Path.Combine(_root, "AppData", "Keeper");
        Directory.CreateDirectory(Path.Combine(desktopRepo, ".git", "objects", "00"));
        Directory.CreateDirectory(Path.Combine(desktopRepo, "Protection"));
        Directory.CreateDirectory(Path.Combine(desktopRepo, "Protection", "Documentation"));
        Directory.CreateDirectory(Path.Combine(desktopRepo, "Logs"));
        Directory.CreateDirectory(Path.Combine(desktopRepo, "Logs", "Archive"));
        Directory.CreateDirectory(Path.Combine(desktopRepo, "Aliases", ".keeper-open-existing"));

        File.WriteAllText(Path.Combine(desktopRepo, ".git", "config"), "[core]");
        File.WriteAllText(Path.Combine(desktopRepo, ".git", "objects", "00", "git-object"), "git data");
        File.WriteAllText(Path.Combine(desktopRepo, "Keeper.sln"), "solution");
        File.WriteAllText(Path.Combine(desktopRepo, "README.md"), "repository readme");
        File.WriteAllText(Path.Combine(desktopRepo, "settings.json"), "{\"theme\":\"dark\"}");
        File.WriteAllText(Path.Combine(desktopRepo, "Protection", "protected-files.json"), "{\"records\":[]}");
        File.WriteAllText(Path.Combine(desktopRepo, "Protection", "Documentation", "notes.txt"), "repository documentation");
        File.WriteAllText(Path.Combine(desktopRepo, "Logs", "application-errors.log"), "log");
        File.WriteAllText(Path.Combine(desktopRepo, "Logs", "Archive", "previous-build.log"), "repository build artifact");
        File.WriteAllText(
            Path.Combine(desktopRepo, "Aliases", ".keeper-open-existing", "report.docx"),
            "hard link placeholder");

        KeeperStoragePaths.MigrateDesktopData(desktopRepo, appData);

        Assert.Equal("{\"theme\":\"dark\"}", File.ReadAllText(Path.Combine(appData, "settings.json")));
        Assert.Equal("{\"records\":[]}", File.ReadAllText(Path.Combine(appData, "Protection", "protected-files.json")));
        Assert.Equal("log", File.ReadAllText(Path.Combine(appData, "Logs", "application-errors.log")));
        Assert.True(File.Exists(Path.Combine(desktopRepo, ".git", "config")));
        Assert.Equal("git data", File.ReadAllText(Path.Combine(desktopRepo, ".git", "objects", "00", "git-object")));
        Assert.Equal("solution", File.ReadAllText(Path.Combine(desktopRepo, "Keeper.sln")));
        Assert.Equal("repository readme", File.ReadAllText(Path.Combine(desktopRepo, "README.md")));
        Assert.Equal(
            "repository documentation",
            File.ReadAllText(Path.Combine(desktopRepo, "Protection", "Documentation", "notes.txt")));
        Assert.Equal(
            "repository build artifact",
            File.ReadAllText(Path.Combine(desktopRepo, "Logs", "Archive", "previous-build.log")));
        Assert.False(File.Exists(Path.Combine(appData, "Protection", "Documentation", "notes.txt")));
        Assert.False(File.Exists(Path.Combine(appData, "Logs", "Archive", "previous-build.log")));
        Assert.True(File.Exists(Path.Combine(
            desktopRepo, "Aliases", ".keeper-open-existing", "report.docx")));
    }

    [Fact]
    public void RenameLegacyDesktopFolder_WhenSourceIsRepositoryRootMovesOnlyRecognizedKeeperAliases()
    {
        var desktop = Path.Combine(_root, "Desktop");
        var desktopRepo = Path.Combine(desktop, "Keeper");
        var newDataRoot = Path.Combine(desktop, "Keeper Data");
        var aliasName = ".keeper-open-" + Guid.NewGuid().ToString("N");
        var sourceAliasDirectory = Path.Combine(desktopRepo, "Aliases", aliasName);
        Directory.CreateDirectory(Path.Combine(desktopRepo, ".git", "objects"));
        Directory.CreateDirectory(sourceAliasDirectory);
        File.SetAttributes(sourceAliasDirectory, File.GetAttributes(sourceAliasDirectory) | FileAttributes.Hidden);
        File.WriteAllText(Path.Combine(desktopRepo, "Keeper.csproj"), "project");
        File.WriteAllText(Path.Combine(desktopRepo, ".git", "config"), "[core]");
        File.WriteAllText(Path.Combine(sourceAliasDirectory, "report.docx"), "existing alias");

        bool moved = KeeperStoragePaths.RenameLegacyDesktopFolder(desktopRepo, newDataRoot);

        Assert.True(moved);
        Assert.True(Directory.Exists(desktopRepo));
        Assert.True(File.Exists(Path.Combine(desktopRepo, "Keeper.csproj")));
        Assert.True(File.Exists(Path.Combine(desktopRepo, ".git", "config")));
        Assert.False(Directory.Exists(Path.Combine(desktopRepo, "Aliases")));
        Assert.Equal(
            "existing alias",
            File.ReadAllText(Path.Combine(newDataRoot, "Aliases", aliasName, "report.docx")));
    }

    [Fact]
    public void RenameLegacyDesktopFolder_DoesNotMoveOrdinaryAliasesFromARepository()
    {
        var desktop = Path.Combine(_root, "Desktop");
        var desktopRepo = Path.Combine(desktop, "Keeper");
        var newDataRoot = Path.Combine(desktop, "Keeper Data");
        var ordinaryAliasDirectory = Path.Combine(desktopRepo, "Aliases", "build-cache");
        Directory.CreateDirectory(Path.Combine(desktopRepo, ".git", "objects"));
        Directory.CreateDirectory(ordinaryAliasDirectory);
        File.WriteAllText(Path.Combine(desktopRepo, ".git", "config"), "[core]");
        File.WriteAllText(Path.Combine(desktopRepo, "Keeper.sln"), "solution");
        File.WriteAllText(Path.Combine(ordinaryAliasDirectory, "cache.txt"), "repository cache");

        bool moved = KeeperStoragePaths.RenameLegacyDesktopFolder(desktopRepo, newDataRoot);

        Assert.False(moved);
        Assert.True(Directory.Exists(desktopRepo));
        Assert.True(File.Exists(Path.Combine(desktopRepo, ".git", "config")));
        Assert.True(File.Exists(Path.Combine(desktopRepo, "Keeper.sln")));
        Assert.Equal(
            "repository cache",
            File.ReadAllText(Path.Combine(ordinaryAliasDirectory, "cache.txt")));
        Assert.False(Directory.Exists(newDataRoot));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
        catch
        {
            // Best-effort cleanup.
        }
    }
}
