using System.Text;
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
            ? KeeperStoragePaths.AppDataRoot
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
        WriteJsonAtomically(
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
        WriteJsonAtomically(
            Path.Combine(_root, "activity.json"),
            JsonSerializer.Serialize(history.Take(250).ToList(), _jsonOptions));
    }

    private void WriteJsonAtomically(string destinationPath, string json)
    {
        Directory.CreateDirectory(_root);

        var temporaryPath = destinationPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        byte[] content = Encoding.UTF8.GetBytes(json);

        try
        {
            using (var stream = new FileStream(
                       temporaryPath,
                       FileMode.CreateNew,
                       FileAccess.Write,
                       FileShare.None,
                       16 * 1024,
                       FileOptions.WriteThrough))
            {
                stream.Write(content);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporaryPath, destinationPath, overwrite: true);
        }
        finally
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(content);

            try
            {
                if (File.Exists(temporaryPath))
                    File.Delete(temporaryPath);
            }
            catch (IOException)
            {
                // A leftover temporary settings/history file is safe to remove later.
            }
            catch (UnauthorizedAccessException)
            {
                // Do not mask the original persistence error.
            }
        }
    }
}