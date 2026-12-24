using Keeper.Desktop.Services;
using Xunit;

namespace Keeper.Tests;

public sealed class KeeperStoragePathsTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "Keeper.Storage.Tests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void PersistentStorageRoots_AreUnderTheUserDesktop()
    {
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var expectedRoot = Path.Combine(desktop, "KEEPER");

        Assert.Equal(expectedRoot, KeeperStoragePaths.DesktopRoot);
        Assert.Equal(Path.Combine(expectedRoot, "Protection"), KeeperStoragePaths.ProtectionRoot);
        Assert.Equal(Path.Combine(expectedRoot, "Logs"), KeeperStoragePaths.LogsRoot);
        Assert.Equal(Path.Combine(expectedRoot, "Aliases"), KeeperStoragePaths.AliasesRoot);
    }

    [Fact]
    public void MigrateLegacyData_MovesSettingsProtectionAndLogsToDesktopRoot()
    {
        var legacy = Path.Combine(_root, "OldAppData", "Keeper");
        var desktop = Path.Combine(_root, "Desktop", "KEEPER");
        Directory.CreateDirectory(Path.Combine(legacy, "Protection"));
        Directory.CreateDirectory(Path.Combine(legacy, "Logs"));
        File.WriteAllText(Path.Combine(legacy, "settings.json"), "{\"theme\":\"dark\"}");
        File.WriteAllText(Path.Combine(legacy, "Protection", "protected-files.json"), "{\"records\":[]}");
        File.WriteAllText(Path.Combine(legacy, "Logs", "application-errors.log"), "old log");

        KeeperStoragePaths.MigrateLegacyData(legacy, desktop);

        Assert.Equal("{\"theme\":\"dark\"}", File.ReadAllText(Path.Combine(desktop, "settings.json")));
        Assert.Equal("{\"records\":[]}", File.ReadAllText(Path.Combine(desktop, "Protection", "protected-files.json")));
        Assert.Equal("old log", File.ReadAllText(Path.Combine(desktop, "Logs", "application-errors.log")));
        Assert.False(Directory.Exists(legacy));
    }

    [Fact]
    public void MigrateLegacyData_PreservesConflictingDesktopDataInBackup()
    {
        var legacy = Path.Combine(_root, "OldAppData", "Keeper");
        var desktop = Path.Combine(_root, "Desktop", "KEEPER");
        Directory.CreateDirectory(legacy);
        Directory.CreateDirectory(desktop);
        File.WriteAllText(Path.Combine(legacy, "settings.json"), "legacy-settings");
        File.WriteAllText(Path.Combine(desktop, "settings.json"), "desktop-settings");

        KeeperStoragePaths.MigrateLegacyData(legacy, desktop);

        Assert.Equal("legacy-settings", File.ReadAllText(Path.Combine(desktop, "settings.json")));
        var backupFiles = Directory.GetFiles(
            Path.Combine(desktop, "MigrationBackups"), "settings.json", SearchOption.AllDirectories);
        Assert.Single(backupFiles);
        Assert.Equal("desktop-settings", File.ReadAllText(backupFiles[0]));
        Assert.False(Directory.Exists(legacy));
    }

    [Fact]
    public void MigrateLegacyData_DoesNothingWhenThereIsNoLegacyFolder()
    {
        var legacy = Path.Combine(_root, "missing-legacy");
        var desktop = Path.Combine(_root, "Desktop", "KEEPER");

        KeeperStoragePaths.MigrateLegacyData(legacy, desktop);

        Assert.False(Directory.Exists(desktop));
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
