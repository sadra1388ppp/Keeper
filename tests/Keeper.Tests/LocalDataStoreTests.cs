using Keeper.Desktop.Models;
using Keeper.Desktop.Services;
using Xunit;

namespace Keeper.Tests;

public sealed class LocalDataStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "Keeper.LocalData.Tests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void LoadSettings_PreservesDamagedFileBeforeSavingDefaults()
    {
        Directory.CreateDirectory(_root);
        var settingsPath = Path.Combine(_root, "settings.json");
        const string damagedContents = "{ not a valid settings document";
        File.WriteAllText(settingsPath, damagedContents);

        var store = new LocalDataStore(_root);
        var settings = store.LoadSettings();

        Assert.True(settings.IsDarkTheme);
        var backup = Assert.Single(Directory.GetFiles(_root, "settings.json.corrupt-*"));
        Assert.Equal(damagedContents, File.ReadAllText(backup));

        store.SaveSettings(new KeeperSettings { IsDarkTheme = false });

        var saved = System.Text.Json.JsonSerializer.Deserialize<KeeperSettings>(
            File.ReadAllText(settingsPath));
        Assert.NotNull(saved);
        Assert.False(saved.IsDarkTheme);
        Assert.Equal(damagedContents, File.ReadAllText(backup));
    }

    [Fact]
    public void AppendHistory_MergesEventsWrittenBySeparateStoreInstances()
    {
        var firstStore = new LocalDataStore(_root);
        var secondStore = new LocalDataStore(_root);

        firstStore.AppendHistory(new ActivityEntry
        {
            Timestamp = new DateTime(2026, 1, 1, 10, 0, 0),
            Operation = "Access granted",
            FileName = "first.docx",
            Status = "Completed"
        });

        secondStore.AppendHistory(new ActivityEntry
        {
            Timestamp = new DateTime(2026, 1, 1, 10, 1, 0),
            Operation = "Access denied",
            FileName = "second.pdf",
            Status = "Denied"
        });

        var history = firstStore.LoadHistory();

        Assert.Equal(2, history.Count);
        Assert.Equal("second.pdf", history[0].FileName);
        Assert.Equal("first.docx", history[1].FileName);
    }

    [Fact]
    public void AppendHistory_PreservesDamagedHistoryBeforeStartingANewFile()
    {
        Directory.CreateDirectory(_root);
        var historyPath = Path.Combine(_root, "activity.json");
        const string damagedContents = "{ definitely not json";
        File.WriteAllText(historyPath, damagedContents);

        var store = new LocalDataStore(_root);
        var appended = store.AppendHistory(new ActivityEntry
        {
            Operation = "Access denied",
            FileName = "sample.docx",
            Status = "Denied"
        });

        Assert.Single(appended);
        Assert.Equal("sample.docx", appended[0].FileName);

        var backup = Assert.Single(Directory.GetFiles(_root, "activity.json.corrupt-*"));
        Assert.Equal(damagedContents, File.ReadAllText(backup));
        Assert.Single(store.LoadHistory());
    }

    [Fact]
    public void ClearHistory_RemovesAllStoredEvents()
    {
        var store = new LocalDataStore(_root);
        store.AppendHistory(new ActivityEntry
        {
            Operation = "Access granted",
            FileName = "sample.docx",
            Status = "Completed"
        });

        store.ClearHistory();

        Assert.Empty(store.LoadHistory());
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
