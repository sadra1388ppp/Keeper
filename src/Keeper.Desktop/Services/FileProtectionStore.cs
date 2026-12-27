using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Keeper.Desktop.Models;
using Microsoft.Win32;

namespace Keeper.Desktop.Services;

/// <summary>
/// Stores password verifiers without changing file contents. New protected files use
/// the .KEEPER extension and a hidden same-volume hard link preserves the original
/// extension for the normal application. Removing protection restores the original name.
/// </summary>
public sealed class FileProtectionStore
{
    private const int Iterations = 600_000;
    private const int MinimumAcceptedIterations = 100_000;
    private const int MaximumAcceptedIterations = 2_000_000;
    private const long MaximumPolicyDatabaseBytes = 64L * 1024 * 1024;
    private const int MaximumPolicyRecords = 50_000;
    private const int SaltSize = 16;
    private const int HashSize = 32;

    private static readonly ConcurrentDictionary<string, object> SyncRoots =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly string _storageRoot;
    private readonly string _aliasRoot;
    private readonly string _databasePath;
    private readonly string _mutexName;
    private readonly JsonSerializerOptions _jsonOptions = new() { WriteIndented = true };
    private readonly object _sync;

    public FileProtectionStore(string? storageRoot = null)
    {
        _storageRoot = storageRoot is null
            ? KeeperStoragePaths.ProtectionRoot
            : Path.GetFullPath(storageRoot);
        _aliasRoot = storageRoot is null
            ? KeeperStoragePaths.AliasesRoot
            : Path.Combine(_storageRoot, "Aliases");

        _databasePath = Path.Combine(_storageRoot, "protected-files.json");
        _sync = SyncRoots.GetOrAdd(_databasePath, static _ => new object());

        string canonicalDatabasePath = Path.GetFullPath(_databasePath).ToUpperInvariant();
        string mutexId = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(canonicalDatabasePath)));
        _mutexName = @"Local\Keeper.FileProtectionStore." + mutexId;
    }

    public IReadOnlyList<ProtectedFileRecord> GetAll()
    {
        lock (_sync)
        {
            using var databaseLock = AcquireDatabaseMutex();
            return Load().Records
                .OrderBy(item => item.FileName, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }

    /// <summary>
    /// Updates stored open-file paths after KEEPER's legacy Desktop alias folder is renamed.
    /// The actual protected file paths and file contents are not changed.
    /// </summary>
    public int UpdateLegacyAliasPaths(string oldAliasRoot, string newAliasRoot)
    {
        if (string.IsNullOrWhiteSpace(oldAliasRoot))
            throw new ArgumentException("The old alias folder path is required.", nameof(oldAliasRoot));
        if (string.IsNullOrWhiteSpace(newAliasRoot))
            throw new ArgumentException("The new alias folder path is required.", nameof(newAliasRoot));

        var oldRoot = Path.GetFullPath(oldAliasRoot);
        var newRoot = Path.GetFullPath(newAliasRoot);

        lock (_sync)
        {
            using var databaseLock = AcquireDatabaseMutex();
            var database = Load();
            var updatedCount = 0;

            foreach (var record in database.Records)
            {
                if (!TryRebasePath(record.OpenFilePath, oldRoot, newRoot, out var updatedPath))
                    continue;

                record.OpenFilePath = updatedPath;
                updatedCount++;
            }

            if (updatedCount > 0)
                Save(database);

            return updatedCount;
        }
    }

    public ProtectedFileRecord? Find(string filePath)
    {
        var normalizedPath = NormalizePath(filePath);
        lock (_sync)
        {
            using var databaseLock = AcquireDatabaseMutex();
            return Load().Records.FirstOrDefault(item =>
                PathEquals(item.FilePath, normalizedPath) ||
                PathEquals(item.OriginalFilePath, normalizedPath) ||
                PathEquals(item.OpenFilePath, normalizedPath));
        }
    }

    public string? GetDefaultApplicationForExtension(string extension)
    {
        if (string.IsNullOrWhiteSpace(extension))
            return null;

        extension = extension.ToLowerInvariant();

        lock (_sync)
        {
            using var databaseLock = AcquireDatabaseMutex();
            var database = Load();
            if (database.DefaultApplications.TryGetValue(extension, out var savedApplication) &&
                !string.IsNullOrWhiteSpace(savedApplication))
            {
                return savedApplication;
            }

            return database.Records
                .Where(item => string.Equals(item.OriginalExtension, extension, StringComparison.OrdinalIgnoreCase) ||
                               string.Equals(item.Extension, extension, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(item => item.CreatedAtUtc)
                .Select(item => item.DefaultApplicationPath)
                .FirstOrDefault(path => !string.IsNullOrWhiteSpace(path));
        }
    }

    public ProtectedFileRecord Protect(
        string filePath,
        string password,
        string defaultApplicationPath)
    {
        PasswordTools.ValidateNewPassword(password);
        bool useShellDefault = DefaultApplicationLauncher.IsShellDefaultApplication(defaultApplicationPath);
        if (!useShellDefault &&
            (string.IsNullOrWhiteSpace(defaultApplicationPath) || !File.Exists(defaultApplicationPath)))
        {
            throw new ArgumentException(
                "The current default application could not be located.",
                nameof(defaultApplicationPath));
        }

        var originalPath = NormalizePath(filePath);
        var fileInfo = new FileInfo(originalPath);
        if (!fileInfo.Exists)
            throw new FileNotFoundException("The selected file no longer exists.", originalPath);

        var originalExtension = fileInfo.Extension.ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(originalExtension))
            throw new InvalidOperationException("Files without an extension are not supported.");
        if (string.Equals(
                originalExtension,
                WindowsFileAssociation.ProtectedFileExtension,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("A file that already uses the .KEEPER extension cannot be protected again.");
        }

        // Replace the previous extension: report.docx becomes report.KEEPER.
        var actualPath = Path.ChangeExtension(originalPath, WindowsFileAssociation.ProtectedFileExtension);
        var openPath = originalPath;
        string? aliasDirectory = null;
        var movedOriginal = false;
        var createdAlias = false;

        if (File.Exists(actualPath))
            throw new IOException("A file with the .KEEPER extension already exists in this folder.");

        if (!IsSameVolume(originalPath, _aliasRoot))
        {
            throw new InvalidOperationException(
                "To create the hidden .KEEPER file link, the selected file and KEEPER's LocalAppData folder must be on the same drive.");
        }

        lock (_sync)
        {
            using var databaseLock = AcquireDatabaseMutex();
            var database = Load();
            if (database.Records.Any(item =>
                    PathEquals(item.FilePath, originalPath) ||
                    PathEquals(item.OriginalFilePath, originalPath) ||
                    PathEquals(item.OpenFilePath, originalPath)))
            {
                throw new InvalidOperationException("This file is already registered with KEEPER.");
            }

            var normalizedApplicationPath = useShellDefault
                ? DefaultApplicationLauncher.ShellDefaultApplication
                : Path.GetFullPath(defaultApplicationPath);

            // Preserve a previously saved desktop app only while it still exists.
            // Old stale entries must not override the shell fallback for packaged
            // Windows apps or extensions such as .exe.
            if (!useShellDefault &&
                database.DefaultApplications.TryGetValue(originalExtension, out var previousApplication) &&
                !string.IsNullOrWhiteSpace(previousApplication) &&
                (DefaultApplicationLauncher.IsShellDefaultApplication(previousApplication) ||
                 File.Exists(previousApplication)))
            {
                normalizedApplicationPath = previousApplication;
            }
            else
            {
                database.DefaultApplications[originalExtension] = normalizedApplicationPath;
            }

            byte[] generatedSalt = [];
            byte[] generatedHash = [];

            try
            {
                // This is a same-directory rename, not a content conversion or encryption.
                File.Move(originalPath, actualPath);
                movedOriginal = true;

                if (!OperatingSystem.IsWindows())
                    throw new PlatformNotSupportedException("The .KEEPER extension requires Windows NTFS hard links.");

                Directory.CreateDirectory(_aliasRoot);
                aliasDirectory = Path.Combine(
                    _aliasRoot,
                    ".keeper-open-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(aliasDirectory);
                File.SetAttributes(aliasDirectory, File.GetAttributes(aliasDirectory) | FileAttributes.Hidden);

                openPath = Path.Combine(aliasDirectory, Path.GetFileName(originalPath));
                if (!CreateHardLink(openPath, actualPath, IntPtr.Zero))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not create the hidden original-extension file link.");

                createdAlias = true;

                generatedSalt = RandomNumberGenerator.GetBytes(SaltSize);
                generatedHash = Rfc2898DeriveBytes.Pbkdf2(
                    password,
                    generatedSalt,
                    Iterations,
                    HashAlgorithmName.SHA256,
                    HashSize);

                var record = new ProtectedFileRecord
                {
                    FilePath = actualPath,
                    FileName = Path.GetFileName(actualPath),
                    Extension = Path.GetExtension(actualPath).ToUpperInvariant(),
                    OriginalFilePath = originalPath,
                    OpenFilePath = openPath,
                    OriginalExtension = originalExtension,
                    KeepOriginalExtension = false,
                    SaltBase64 = Convert.ToBase64String(generatedSalt),
                    PasswordHashBase64 = Convert.ToBase64String(generatedHash),
                    Iterations = Iterations,
                    DefaultApplicationPath = normalizedApplicationPath,
                    CreatedAtUtc = TehranTime.UtcNow
                };

                database.Records.Add(record);
                Save(database);
                return record;
            }
            catch (Exception operationException)
            {
                var rollbackFailures = new List<Exception>();

                if (createdAlias && File.Exists(openPath))
                {
                    try
                    {
                        File.Delete(openPath);
                    }
                    catch (Exception exception)
                    {
                        rollbackFailures.Add(exception);
                    }
                }

                if (aliasDirectory is not null && Directory.Exists(aliasDirectory))
                {
                    try
                    {
                        Directory.Delete(aliasDirectory, recursive: true);
                    }
                    catch (Exception exception)
                    {
                        rollbackFailures.Add(exception);
                    }
                }

                if (movedOriginal && File.Exists(actualPath) && !File.Exists(originalPath))
                {
                    try
                    {
                        File.Move(actualPath, originalPath);
                    }
                    catch (Exception exception)
                    {
                        rollbackFailures.Add(exception);
                    }
                }

                if (rollbackFailures.Count > 0)
                {
                    rollbackFailures.Insert(0, operationException);
                    throw new AggregateException(
                        "KEEPER could not complete file protection and one or more rollback steps failed. Do not delete either file.",
                        rollbackFailures);
                }

                throw;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(generatedSalt);
                CryptographicOperations.ZeroMemory(generatedHash);
            }
        }
    }

    public bool Verify(ProtectedFileRecord record, string password)
    {
        if (record is null ||
            string.IsNullOrEmpty(password) ||
            password.Length > PasswordTools.MaximumExistingPasswordLength ||
            record.Iterations is < MinimumAcceptedIterations or > MaximumAcceptedIterations)
        {
            return false;
        }

        byte[]? salt = null;
        byte[]? expectedHash = null;
        byte[]? actualHash = null;

        try
        {
            salt = Convert.FromBase64String(record.SaltBase64);
            expectedHash = Convert.FromBase64String(record.PasswordHashBase64);
            if (salt.Length != SaltSize || expectedHash.Length != HashSize)
                return false;

            actualHash = Rfc2898DeriveBytes.Pbkdf2(
                password,
                salt,
                record.Iterations,
                HashAlgorithmName.SHA256,
                HashSize);

            return CryptographicOperations.FixedTimeEquals(actualHash, expectedHash);
        }
        catch (Exception exception) when (
            exception is FormatException or CryptographicException or ArgumentException)
        {
            return false;
        }
        finally
        {
            if (salt is not null)
                CryptographicOperations.ZeroMemory(salt);
            if (expectedHash is not null)
                CryptographicOperations.ZeroMemory(expectedHash);
            if (actualHash is not null)
                CryptographicOperations.ZeroMemory(actualHash);
        }
    }

    public bool Remove(string filePath)
    {
        var normalizedPath = NormalizePath(filePath);
        lock (_sync)
        {
            using var databaseLock = AcquireDatabaseMutex();
            var database = Load();
            var record = database.Records.FirstOrDefault(item =>
                PathEquals(item.FilePath, normalizedPath) ||
                PathEquals(item.OriginalFilePath, normalizedPath) ||
                PathEquals(item.OpenFilePath, normalizedPath));

            if (record is null)
                return false;

            if (record.KeepOriginalExtension ||
                string.IsNullOrWhiteSpace(record.OriginalFilePath) ||
                PathEquals(record.FilePath, record.OriginalFilePath))
            {
                database.Records.Remove(record);
                Save(database);
                return true;
            }

            if (File.Exists(record.OriginalFilePath))
                throw new IOException("The original file name is already in use. Move that file before removing this protection.");

            // Move the file first, then persist the policy removal. If the policy
            // write fails, put the file back so the existing record remains valid.
            File.Move(record.FilePath, record.OriginalFilePath);
            database.Records.Remove(record);

            try
            {
                Save(database);
            }
            catch (Exception saveException)
            {
                try
                {
                    if (File.Exists(record.OriginalFilePath) && !File.Exists(record.FilePath))
                        File.Move(record.OriginalFilePath, record.FilePath);
                }
                catch (Exception rollbackException)
                {
                    throw new AggregateException(
                        "KEEPER could not save the removal or restore the protected filename. Keep both files and contact support.",
                        saveException,
                        rollbackException);
                }

                throw;
            }

            // The file is now intentionally unprotected. Remove its hidden hard link
            // after the database commit; a locked alias can be cleaned up later.
            var aliasDirectory = string.IsNullOrWhiteSpace(record.OpenFilePath)
                ? null
                : Path.GetDirectoryName(record.OpenFilePath);

            try
            {
                if (!string.IsNullOrWhiteSpace(record.OpenFilePath) && File.Exists(record.OpenFilePath))
                    File.Delete(record.OpenFilePath);

                if (!string.IsNullOrWhiteSpace(aliasDirectory) && Directory.Exists(aliasDirectory))
                    Directory.Delete(aliasDirectory, recursive: true);
            }
            catch (IOException)
            {
                // A leftover hard link references the same now-unprotected file.
            }
            catch (UnauthorizedAccessException)
            {
                // Same best-effort cleanup behavior for a locked alias directory.
            }

            if (!string.IsNullOrWhiteSpace(aliasDirectory) && !Directory.Exists(aliasDirectory))
                TryCleanupLegacyDesktopAliasFolders(aliasDirectory);

            return true;
        }
    }

    private ProtectionDatabase Load()
    {
        if (!File.Exists(_databasePath))
            return new ProtectionDatabase();

        var databaseFile = new FileInfo(_databasePath);
        if (databaseFile.Length > MaximumPolicyDatabaseBytes)
        {
            throw new InvalidDataException(
                "KEEPER's protected-file database exceeds the supported size limit. The original database was preserved.");
        }

        // An empty file is treated as an empty policy only. Non-empty malformed
        // JSON remains a hard error so existing protected-file records are never
        // silently discarded.
        if (databaseFile.Length == 0)
            return new ProtectionDatabase();

        ProtectionDatabase? database;
        try
        {
            database = JsonSerializer.Deserialize<ProtectionDatabase>(
                File.ReadAllText(_databasePath),
                _jsonOptions);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                "KEEPER's protected-file database is damaged. The original database was preserved; KEEPER will not replace it with an empty database.",
                exception);
        }

        if (database is null ||
            database.Records is null ||
            database.DefaultApplications is null ||
            database.Records.Any(record => record is null) ||
            database.Records.Count > MaximumPolicyRecords)
        {
            throw new InvalidDataException(
                "KEEPER's protected-file database has an invalid structure or too many records. The original database was preserved.");
        }

        var knownFilePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var record in database.Records)
        {
            if (string.IsNullOrWhiteSpace(record.FilePath) ||
                record.FileName is null ||
                record.Extension is null ||
                record.OriginalFilePath is null ||
                record.OpenFilePath is null ||
                record.OriginalExtension is null ||
                record.SaltBase64 is null ||
                record.PasswordHashBase64 is null ||
                record.DefaultApplicationPath is null)
            {
                throw new InvalidDataException(
                    "KEEPER's protected-file database contains an incomplete record. The original database was preserved.");
            }

            if (!Path.IsPathFullyQualified(record.FilePath) ||
                (!string.IsNullOrWhiteSpace(record.OriginalFilePath) &&
                 !Path.IsPathFullyQualified(record.OriginalFilePath)) ||
                (!string.IsNullOrWhiteSpace(record.OpenFilePath) &&
                 !Path.IsPathFullyQualified(record.OpenFilePath)) ||
                (!string.IsNullOrWhiteSpace(record.DefaultApplicationPath) &&
                 !DefaultApplicationLauncher.IsShellDefaultApplication(record.DefaultApplicationPath) &&
                 !Path.IsPathFullyQualified(record.DefaultApplicationPath)))
            {
                throw new InvalidDataException(
                    "KEEPER's protected-file database contains a relative file or application path. The original database was preserved.");
            }

            string normalizedFilePath = Path.GetFullPath(record.FilePath);
            if (!knownFilePaths.Add(normalizedFilePath))
            {
                throw new InvalidDataException(
                    "KEEPER's protected-file database contains duplicate protected-file paths. The original database was preserved.");
            }
        }

        if (database.DefaultApplications.Any(entry =>
                string.IsNullOrWhiteSpace(entry.Key) || entry.Value is null))
        {
            throw new InvalidDataException(
                "KEEPER's protected-file database contains an invalid application mapping. The original database was preserved.");
        }

        return database;
    }

    private void Save(ProtectionDatabase database)
    {
        Directory.CreateDirectory(_storageRoot);
        var temporaryPath = _databasePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        byte[] serializedBytes = Encoding.UTF8.GetBytes(
            JsonSerializer.Serialize(database, _jsonOptions));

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
                stream.Write(serializedBytes);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporaryPath, _databasePath, overwrite: true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(serializedBytes);

            try
            {
                if (File.Exists(temporaryPath))
                    File.Delete(temporaryPath);
            }
            catch (IOException)
            {
                // Preserve the original storage error; leftover temp files are harmless.
            }
            catch (UnauthorizedAccessException)
            {
                // Preserve the original storage error; leftover temp files are harmless.
            }
        }
    }

    private IDisposable AcquireDatabaseMutex()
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
                // The previous process ended while holding the lock. Ownership
                // has been granted to this process; validate the database as usual.
                acquired = true;
            }

            if (!acquired)
                throw new IOException("Another KEEPER process is busy updating the protected-file database. Try again.");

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

    private static void TryCleanupLegacyDesktopAliasFolders(string aliasDirectory)
    {
        var desktopDirectory = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if (string.IsNullOrWhiteSpace(desktopDirectory))
            return;

        var legacyRoot = Path.Combine(desktopDirectory, "Keeper Data");
        var legacyAliasesRoot = Path.Combine(legacyRoot, "Aliases");
        var aliasParent = Path.GetDirectoryName(Path.GetFullPath(aliasDirectory));

        if (!string.Equals(
                Path.TrimEndingDirectorySeparator(aliasParent ?? string.Empty),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(legacyAliasesRoot)),
                StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        try
        {
            if (Directory.Exists(legacyAliasesRoot) &&
                !Directory.EnumerateFileSystemEntries(legacyAliasesRoot).Any())
            {
                Directory.Delete(legacyAliasesRoot);
            }

            if (Directory.Exists(legacyRoot) &&
                !Directory.EnumerateFileSystemEntries(legacyRoot).Any())
            {
                Directory.Delete(legacyRoot);
            }
        }
        catch (IOException)
        {
            // Keep any folder that could not be safely removed.
        }
        catch (UnauthorizedAccessException)
        {
            // Keep any folder that could not be safely removed.
        }
    }

    private static bool TryRebasePath(
        string? path,
        string oldRoot,
        string newRoot,
        out string updatedPath)
    {
        updatedPath = string.Empty;
        if (string.IsNullOrWhiteSpace(path))
            return false;

        var fullPath = Path.GetFullPath(path);
        var relativePath = Path.GetRelativePath(oldRoot, fullPath);
        if (Path.IsPathRooted(relativePath) ||
            string.Equals(relativePath, "..", StringComparison.Ordinal) ||
            relativePath.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
            relativePath.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal))
        {
            return false;
        }

        updatedPath = Path.GetFullPath(Path.Combine(newRoot, relativePath));
        return true;
    }

    private static bool IsSameVolume(string firstPath, string secondPath)
    {
        var firstRoot = Path.GetPathRoot(Path.GetFullPath(firstPath));
        var secondRoot = Path.GetPathRoot(Path.GetFullPath(secondPath));
        return !string.IsNullOrWhiteSpace(firstRoot) &&
               string.Equals(firstRoot, secondRoot, StringComparison.OrdinalIgnoreCase);
    }

    private static bool PathEquals(string? left, string right)
    {
        return !string.IsNullOrWhiteSpace(left) &&
               string.Equals(Path.GetFullPath(left), right, StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("A file path is required.", nameof(path));

        return Path.GetFullPath(path);
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLink(string fileName, string existingFileName, IntPtr securityAttributes);

    private sealed class ProtectionDatabase
    {
        public ProtectionDatabase() { }

        public List<ProtectedFileRecord> Records { get; set; } = [];
        public Dictionary<string, string> DefaultApplications { get; set; } =
            new(StringComparer.OrdinalIgnoreCase);
    }
}
