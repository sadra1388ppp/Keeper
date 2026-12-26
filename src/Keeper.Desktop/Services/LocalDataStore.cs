using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Keeper.Desktop.Models;

namespace Keeper.Desktop.Services;

public sealed class LocalDataStore
{
    private static readonly ConcurrentDictionary<string, object> SyncRoots =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly string _root;
    private readonly string _mutexName;
    private readonly object _sync;
    private readonly JsonSerializerOptions _jsonOptions = new() { WriteIndented = true };
    private bool _settingsCanBeSaved = true;

    public LocalDataStore(string? storageRoot = null)
    {
        _root = storageRoot is null
            ? KeeperStoragePaths.AppDataRoot
            : Path.GetFullPath(storageRoot);

        _sync = SyncRoots.GetOrAdd(_root, static _ => new object());
        string canonicalRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(_root))
            .ToUpperInvariant();
        string mutexId = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(canonicalRoot)));
        _mutexName = @"Local\Keeper.LocalDataStore." + mutexId;
    }

    public KeeperSettings LoadSettings()
    {
        lock (_sync)
        {
            using var storeLock = AcquireStoreMutex();
            var path = Path.Combine(_root, "settings.json");
            if (!File.Exists(path))
                return new KeeperSettings();

            try
            {
                if (new FileInfo(path).Length > 1024 * 1024)
                    throw new JsonException("The settings document is larger than KEEPER's supported limit.");

                var settings = JsonSerializer.Deserialize<KeeperSettings>(File.ReadAllText(path))
                               ?? throw new JsonException("The settings document contained no settings object.");
                _settingsCanBeSaved = true;
                return settings;
            }
            catch (JsonException exception)
            {
                PreserveCorruptedSettings(exception);
                return new KeeperSettings();
            }
            catch (IOException exception)
            {
                _settingsCanBeSaved = false;
                KeeperDiagnostics.LogException(exception, "LoadSettings");
                return new KeeperSettings();
            }
            catch (UnauthorizedAccessException exception)
            {
                _settingsCanBeSaved = false;
                KeeperDiagnostics.LogException(exception, "LoadSettings");
                return new KeeperSettings();
            }
        }
    }

    public void SaveSettings(KeeperSettings settings)
    {
        lock (_sync)
        {
            using var storeLock = AcquireStoreMutex();
            if (!_settingsCanBeSaved)
            {
                throw new IOException(
                    "KEEPER did not overwrite settings because the existing settings file could not be read safely.");
            }

            WriteJsonAtomically(
                Path.Combine(_root, "settings.json"),
                JsonSerializer.Serialize(settings, _jsonOptions));
        }
    }

    public List<ActivityEntry> LoadHistory()
    {
        lock (_sync)
        {
            using var storeLock = AcquireStoreMutex();
            return LoadHistoryCore();
        }
    }

    private List<ActivityEntry> LoadHistoryCore()
    {
        try
        {
            var path = Path.Combine(_root, "activity.json");
            if (!File.Exists(path))
                return [];

            var fileInfo = new FileInfo(path);
            if (fileInfo.Length > 2 * 1024 * 1024)
                throw new JsonException("The activity history is larger than KEEPER's supported limit.");

            var history = JsonSerializer.Deserialize<List<ActivityEntry>>(File.ReadAllText(path));
            if (history is null)
                return [];

            if (history.Count > 250 ||
                history.Any(entry => entry is null ||
                                     entry.Operation is null ||
                                     entry.FileName is null ||
                                     entry.Status is null))
            {
                throw new JsonException("The activity history contains invalid or excessive records.");
            }

            return history;
        }
        catch (JsonException exception)
        {
            PreserveCorruptedHistory(exception);
            return [];
        }
    }

    /// <summary>
    /// Appends one activity event using a cross-process lock so separate KEEPER
    /// password prompts cannot overwrite events written by the main window.
    /// Returns the complete, newest-first history retained on disk.
    /// </summary>
    public List<ActivityEntry> AppendHistory(ActivityEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        lock (_sync)
        {
            using var storeLock = AcquireStoreMutex();
            var history = LoadHistoryCore();
            history.Insert(0, entry);

            if (history.Count > 250)
                history.RemoveRange(250, history.Count - 250);

            WriteJsonAtomically(
                Path.Combine(_root, "activity.json"),
                JsonSerializer.Serialize(history, _jsonOptions));

            return history;
        }
    }

    public void ClearHistory()
    {
        lock (_sync)
        {
            using var storeLock = AcquireStoreMutex();
            WriteJsonAtomically(
                Path.Combine(_root, "activity.json"),
                JsonSerializer.Serialize(new List<ActivityEntry>(), _jsonOptions));
        }
    }

    /// <summary>
    /// Compatibility method for callers that intentionally replace the whole history.
    /// New event writers should use AppendHistory to avoid stale-snapshot lost updates.
    /// </summary>
    public void SaveHistory(IEnumerable<ActivityEntry> history)
    {
        lock (_sync)
        {
            using var storeLock = AcquireStoreMutex();
            WriteJsonAtomically(
                Path.Combine(_root, "activity.json"),
                JsonSerializer.Serialize(history.Take(250).ToList(), _jsonOptions));
        }
    }

    private void PreserveCorruptedSettings(JsonException exception)
    {
        var path = Path.Combine(_root, "settings.json");
        if (!File.Exists(path))
            return;

        try
        {
            var backupPath = path + ".corrupt-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff");
            if (File.Exists(backupPath))
                backupPath += "-" + Guid.NewGuid().ToString("N");

            File.Move(path, backupPath);
            KeeperDiagnostics.LogException(exception, "PreserveCorruptedSettings");
        }
        catch (IOException backupException)
        {
            KeeperDiagnostics.LogException(backupException, "PreserveCorruptedSettings");
            throw new InvalidDataException(
                "KEEPER's settings file is damaged and could not be backed up. The original file was left untouched.",
                exception);
        }
        catch (UnauthorizedAccessException backupException)
        {
            KeeperDiagnostics.LogException(backupException, "PreserveCorruptedSettings");
            throw new InvalidDataException(
                "KEEPER's settings file is damaged and could not be backed up. The original file was left untouched.",
                exception);
        }
    }

    private void PreserveCorruptedHistory(JsonException exception)
    {
        var path = Path.Combine(_root, "activity.json");
        if (!File.Exists(path))
            return;

        try
        {
            var backupPath = path + ".corrupt-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff");
            if (File.Exists(backupPath))
                backupPath += "-" + Guid.NewGuid().ToString("N");

            File.Move(path, backupPath);
            KeeperDiagnostics.LogException(exception, "LoadHistory");
        }
        catch (IOException backupException)
        {
            KeeperDiagnostics.LogException(backupException, "PreserveCorruptedHistory");
            throw new InvalidDataException(
                "KEEPER's activity history is damaged and could not be backed up. The original file was left untouched.",
                exception);
        }
        catch (UnauthorizedAccessException backupException)
        {
            KeeperDiagnostics.LogException(backupException, "PreserveCorruptedHistory");
            throw new InvalidDataException(
                "KEEPER's activity history is damaged and could not be backed up. The original file was left untouched.",
                exception);
        }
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
            CryptographicOperations.ZeroMemory(content);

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

    private IDisposable AcquireStoreMutex()
    {
        var mutex = new Mutex(initiallyOwned: false, name: _mutexName);
        bool acquired = false;

        try
        {
            try
            {
                acquired = mutex.WaitOne(TimeSpan.FromSeconds(30));
            }
            catch (AbandonedMutexException)
            {
                acquired = true;
            }

            if (!acquired)
                throw new IOException("Another KEEPER process is busy updating local data. Try again.");

            return new MutexReleaser(mutex);
        }
        catch
        {
            if (!acquired)
                mutex.Dispose();
            throw;
        }
    }

    private sealed class MutexReleaser(Mutex mutex) : IDisposable
    {
        public void Dispose()
        {
            try
            {
                mutex.ReleaseMutex();
            }
            finally
            {
                mutex.Dispose();
            }
        }
    }
}
