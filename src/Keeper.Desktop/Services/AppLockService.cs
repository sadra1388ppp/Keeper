using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Keeper.Desktop.Services;

/// <summary>
/// Stores a salted one-way verifier for KEEPER's application master password.
/// This protects ordinary access to the interface; it does not encrypt user files
/// or defend against an administrator who can modify application data.
/// </summary>
public sealed class AppLockService
{
    private const int CurrentVersion = 1;
    private const int Pbkdf2Iterations = 600_000;
    private const int SaltSizeBytes = 16;
    private const int HashSizeBytes = 32;
    private const int MaximumStateFileBytes = 16 * 1024;

    private static readonly ConcurrentDictionary<string, object> SyncRoots =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly string _root;
    private readonly string _statePath;
    private readonly string _mutexName;
    private readonly object _sync;
    private AppLockDocument _state;

    public AppLockService(string? storageRoot = null)
    {
        _root = storageRoot is null
            ? KeeperStoragePaths.AppDataRoot
            : Path.GetFullPath(storageRoot);

        _statePath = Path.Combine(_root, "app-lock.json");
        _sync = SyncRoots.GetOrAdd(_root, static _ => new object());

        string canonicalRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(_root))
            .ToUpperInvariant();
        string mutexId = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(canonicalRoot)));
        _mutexName = @"Local\Keeper.AppLockService." + mutexId;

        lock (_sync)
        {
            using var storeLock = AcquireStoreMutex();
            _state = LoadStateCore();
        }
    }

    public bool HasPassword => !string.IsNullOrEmpty(_state.PasswordSalt) &&
                               !string.IsNullOrEmpty(_state.PasswordHash);

    public bool HasDismissedReminder => _state.HasDismissedReminder;

    public void SetPassword(string password)
    {
        PasswordTools.ValidateNewPassword(password);
        var verifier = CreatePasswordVerifier(password);

        try
        {
            lock (_sync)
            {
                using var storeLock = AcquireStoreMutex();
                var latest = LoadStateCore();
                if (HasPasswordDocument(latest))
                {
                    throw new InvalidOperationException(
                        "A master password is already configured. Use the change-password flow instead.");
                }

                latest.PasswordSalt = Convert.ToBase64String(verifier.Salt);
                latest.PasswordHash = Convert.ToBase64String(verifier.Hash);
                latest.HasDismissedReminder = true;
                SaveStateCore(latest);
                _state = latest;
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(verifier.Salt);
            CryptographicOperations.ZeroMemory(verifier.Hash);
        }
    }

    public bool ChangePassword(string currentPassword, string newPassword)
    {
        PasswordTools.ValidateNewPassword(newPassword);
        var verifier = CreatePasswordVerifier(newPassword);

        try
        {
            lock (_sync)
            {
                using var storeLock = AcquireStoreMutex();
                var latest = LoadStateCore();
                if (!VerifyPasswordCore(currentPassword, latest))
                {
                    _state = latest;
                    return false;
                }

                latest.PasswordSalt = Convert.ToBase64String(verifier.Salt);
                latest.PasswordHash = Convert.ToBase64String(verifier.Hash);
                latest.HasDismissedReminder = true;
                SaveStateCore(latest);
                _state = latest;
                return true;
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(verifier.Salt);
            CryptographicOperations.ZeroMemory(verifier.Hash);
        }
    }

    public bool RemovePassword(string currentPassword)
    {
        lock (_sync)
        {
            using var storeLock = AcquireStoreMutex();
            var latest = LoadStateCore();
            if (!VerifyPasswordCore(currentPassword, latest))
            {
                _state = latest;
                return false;
            }

            latest.PasswordSalt = null;
            latest.PasswordHash = null;
            latest.HasDismissedReminder = false;
            SaveStateCore(latest);
            _state = latest;
            return true;
        }
    }

    public bool VerifyPassword(string password)
    {
        lock (_sync)
        {
            using var storeLock = AcquireStoreMutex();
            _state = LoadStateCore();
            return VerifyPasswordCore(password, _state);
        }
    }

    public void MarkReminderDismissed()
    {
        lock (_sync)
        {
            using var storeLock = AcquireStoreMutex();
            var latest = LoadStateCore();
            if (latest.HasDismissedReminder)
            {
                _state = latest;
                return;
            }

            latest.HasDismissedReminder = true;
            SaveStateCore(latest);
            _state = latest;
        }
    }

    private static bool HasPasswordDocument(AppLockDocument document) =>
        !string.IsNullOrEmpty(document.PasswordSalt) &&
        !string.IsNullOrEmpty(document.PasswordHash);

    private static (byte[] Salt, byte[] Hash) CreatePasswordVerifier(string password)
    {
        byte[] passwordBytes = Encoding.UTF8.GetBytes(password);
        byte[] salt = RandomNumberGenerator.GetBytes(SaltSizeBytes);
        byte[]? hash = null;

        try
        {
            hash = Rfc2898DeriveBytes.Pbkdf2(
                passwordBytes, salt, Pbkdf2Iterations, HashAlgorithmName.SHA256, HashSizeBytes);
            return (salt, hash);
        }
        catch
        {
            CryptographicOperations.ZeroMemory(salt);
            if (hash is not null)
                CryptographicOperations.ZeroMemory(hash);
            throw;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(passwordBytes);
        }
    }

    private static bool VerifyPasswordCore(string password, AppLockDocument document)
    {
        if (!HasPasswordDocument(document) || string.IsNullOrWhiteSpace(password) ||
            password.Length > PasswordTools.MaximumExistingPasswordLength)
        {
            return false;
        }

        byte[] passwordBytes = Encoding.UTF8.GetBytes(password);
        byte[] salt = Convert.FromBase64String(document.PasswordSalt!);
        byte[] expectedHash = Convert.FromBase64String(document.PasswordHash!);
        byte[]? actualHash = null;

        try
        {
            actualHash = Rfc2898DeriveBytes.Pbkdf2(
                passwordBytes, salt, Pbkdf2Iterations, HashAlgorithmName.SHA256, HashSizeBytes);
            return CryptographicOperations.FixedTimeEquals(actualHash, expectedHash);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(passwordBytes);
            CryptographicOperations.ZeroMemory(salt);
            CryptographicOperations.ZeroMemory(expectedHash);
            if (actualHash is not null)
                CryptographicOperations.ZeroMemory(actualHash);
        }
    }

    private AppLockDocument LoadStateCore()
    {
        if (!File.Exists(_statePath))
            return new AppLockDocument();

        try
        {
            if (new FileInfo(_statePath).Length > MaximumStateFileBytes)
                throw new JsonException("The application lock record exceeds its supported size.");

            var document = JsonSerializer.Deserialize<AppLockDocument>(File.ReadAllText(_statePath))
                           ?? throw new JsonException("The application lock record is empty.");

            if (document.Version != CurrentVersion)
                throw new JsonException("The application lock record uses an unsupported version.");

            bool hasSalt = !string.IsNullOrEmpty(document.PasswordSalt);
            bool hasHash = !string.IsNullOrEmpty(document.PasswordHash);
            if (hasSalt != hasHash)
                throw new JsonException("The application lock record is incomplete.");

            if (hasSalt)
            {
                byte[] salt = Convert.FromBase64String(document.PasswordSalt!);
                byte[] hash = Convert.FromBase64String(document.PasswordHash!);
                try
                {
                    if (salt.Length != SaltSizeBytes || hash.Length != HashSizeBytes)
                        throw new JsonException("The application lock verifier has an invalid length.");
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(salt);
                    CryptographicOperations.ZeroMemory(hash);
                }
            }

            return document;
        }
        catch (Exception exception) when (exception is JsonException or FormatException)
        {
            KeeperDiagnostics.LogException(exception, "LoadAppLockState");
            throw new InvalidDataException(
                "KEEPER's application lock record is damaged. The workspace remains locked; do not delete the record to recover access.",
                exception);
        }
    }

    private void SaveStateCore(AppLockDocument document)
    {
        Directory.CreateDirectory(_root);
        var temporaryPath = _statePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        byte[] content = Encoding.UTF8.GetBytes(
            JsonSerializer.Serialize(document, new JsonSerializerOptions { WriteIndented = true }));

        try
        {
            using (var stream = new FileStream(
                       temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                       4096, FileOptions.WriteThrough))
            {
                stream.Write(content);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporaryPath, _statePath, overwrite: true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(content);
            try
            {
                if (File.Exists(temporaryPath))
                    File.Delete(temporaryPath);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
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
                throw new IOException("Another KEEPER process is busy updating the application lock record.");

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

    private sealed class AppLockDocument
    {
        public int Version { get; set; } = CurrentVersion;
        public string? PasswordSalt { get; set; }
        public string? PasswordHash { get; set; }
        public bool HasDismissedReminder { get; set; }
    }
}
