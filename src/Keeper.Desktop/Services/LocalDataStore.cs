using System.Text.Json;
using Keeper.Desktop.Models;

namespace Keeper.Desktop.Services;

public sealed class LocalDataStore
{
    private readonly string _root;
    private readonly JsonSerializerOptions _jsonOptions = new() { WriteIndented = true };

    public LocalDataStore(string? storageRoot = null)
    {
        _root = storageRoot is null
            ? KeeperStoragePaths.DesktopRoot
            : Path.GetFullPath(storageRoot);
    }

    public KeeperSettings LoadSettings()
    {
        try
        {
            var path = Path.Combine(_root, "settings.json");
            if (File.Exists(path))
            {
                return JsonSerializer.Deserialize<KeeperSettings>(File.ReadAllText(path))
                       ?? new KeeperSettings();
            }
        }
        catch
        {
            // Invalid or outdated settings are safely replaced with defaults.
        }

        return new KeeperSettings();
    }

    public void SaveSettings(KeeperSettings settings)
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(
            Path.Combine(_root, "settings.json"),
            JsonSerializer.Serialize(settings, _jsonOptions));
    }

    public List<ActivityEntry> LoadHistory()
    {
        try
        {
            var path = Path.Combine(_root, "activity.json");
            if (File.Exists(path))
            {
                return JsonSerializer.Deserialize<List<ActivityEntry>>(File.ReadAllText(path)) ?? [];
            }
        }
        catch
        {
            // A damaged history file must not prevent KEEPER from starting.
        }

        return [];
    }

    public void SaveHistory(IEnumerable<ActivityEntry> history)
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(
            Path.Combine(_root, "activity.json"),
            JsonSerializer.Serialize(history.Take(250).ToList(), _jsonOptions));
    }
}