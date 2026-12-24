using System.Security.Cryptography;
using System.Text.Json;
using Keeper.Desktop.Models;

namespace Keeper.Desktop.Services;

/// <summary>
/// Stores password verifiers and original shell handlers for Explorer double-click gating.
/// It never reads, rewrites, encrypts, renames, or deletes the protected file.
/// </summary>
public sealed class FileProtectionStore
{
    private const int Iterations = 600_000;
    private const int SaltSize = 16;
    private const int HashSize = 32;

    private readonly string _storageRoot;
    private readonly string _databasePath;
    private readonly JsonSerializerOptions _jsonOptions = new() { WriteIndented = true };
    private readonly object _sync = new();

    public FileProtectionStore(string? storageRoot = null)
    {
        _storageRoot = storageRoot ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Keeper",
            "Protection");

        _databasePath = Path.Combine(_storageRoot, "protected-files.json");
    }

    public IReadOnlyList<ProtectedFileRecord> GetAll()
    {
        lock (_sync)
            return Load().Records
                .OrderBy(item => item.FileName, StringComparer.OrdinalIgnoreCase)
                .ToList();
    }

    public ProtectedFileRecord? Find(string filePath)
    {
        var normalizedPath = NormalizePath(filePath);
        lock (_sync)
        {
            return Load().Records.FirstOrDefault(item =>
                string.Equals(item.FilePath, normalizedPath, StringComparison.OrdinalIgnoreCase));
        }
    }

    public string? GetDefaultApplicationForExtension(string extension)
    {
        if (string.IsNullOrWhiteSpace(extension))
            return null;

        extension = extension.ToLowerInvariant();

        lock (_sync)
        {
            var database = Load();
            if (database.DefaultApplications.TryGetValue(extension, out var savedApplication) &&
                !string.IsNullOrWhiteSpace(savedApplication))
            {
                return savedApplication;
            }

            return database.Records
                .Where(item => string.Equals(item.Extension, extension, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(item => item.CreatedAtUtc)
                .Select(item => item.DefaultApplicationPath)
                .FirstOrDefault(path => !string.IsNullOrWhiteSpace(path));
        }
    }

    public void Protect(string filePath, string password, string defaultApplicationPath)
    {
        if (string.IsNullOrWhiteSpace(password))
            throw new ArgumentException("Enter a password.", nameof(password));
        if (string.IsNullOrWhiteSpace(defaultApplicationPath) || !File.Exists(defaultApplicationPath))
            throw new ArgumentException("The current default application could not be located.", nameof(defaultApplicationPath));

        var normalizedPath = NormalizePath(filePath);
        var fileInfo = new FileInfo(normalizedPath);
        if (!fileInfo.Exists)
            throw new FileNotFoundException("The selected file no longer exists.", normalizedPath);

        var extension = fileInfo.Extension.ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(extension))
            throw new InvalidOperationException("Files without an extension are not supported by the Explorer double-click gate.");

        lock (_sync)
        {
            var database = Load();
            if (database.Records.Any(item =>
                    string.Equals(item.FilePath, normalizedPath, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException("This file is already registered with KEEPER.");
            }

            var normalizedApplicationPath = Path.GetFullPath(defaultApplicationPath);
            if (database.DefaultApplications.TryGetValue(extension, out var previousApplication) &&
                !string.IsNullOrWhiteSpace(previousApplication))
            {
                normalizedApplicationPath = previousApplication;
            }
            else
            {
                database.DefaultApplications[extension] = normalizedApplicationPath;
            }

            var salt = RandomNumberGenerator.GetBytes(SaltSize);
            var hash = Rfc2898DeriveBytes.Pbkdf2(
                password,
                salt,
                Iterations,
                HashAlgorithmName.SHA256,
                HashSize);

            database.Records.Add(new ProtectedFileRecord
            {
                FilePath = normalizedPath,
                FileName = fileInfo.Name,
                Extension = extension,
                SaltBase64 = Convert.ToBase64String(salt),
                PasswordHashBase64 = Convert.ToBase64String(hash),
                Iterations = Iterations,
                DefaultApplicationPath = normalizedApplicationPath,
                CreatedAtUtc = DateTime.UtcNow
            });

            Save(database);
        }
    }

    public bool Verify(ProtectedFileRecord record, string password)
    {
        try
        {
            var salt = Convert.FromBase64String(record.SaltBase64);
            var expectedHash = Convert.FromBase64String(record.PasswordHashBase64);
            var actualHash = Rfc2898DeriveBytes.Pbkdf2(
                password,
                salt,
                record.Iterations,
                HashAlgorithmName.SHA256,
                expectedHash.Length);

            return CryptographicOperations.FixedTimeEquals(actualHash, expectedHash);
        }
        catch (Exception exception) when (
            exception is FormatException or CryptographicException or ArgumentException)
        {
            return false;
        }
    }

    public bool Remove(string filePath)
    {
        var normalizedPath = NormalizePath(filePath);
        lock (_sync)
        {
            var database = Load();
            var removed = database.Records.RemoveAll(item =>
                string.Equals(item.FilePath, normalizedPath, StringComparison.OrdinalIgnoreCase)) > 0;

            if (removed)
                Save(database);

            // Keep the extension-to-original-app mapping. KEEPER may still be
            // the Windows default opener for that extension after the last file
            // password is removed, and must be able to forward ordinary files.
            return removed;
        }
    }

    private ProtectionDatabase Load()
    {
        try
        {
            if (!File.Exists(_databasePath))
                return new ProtectionDatabase();

            return JsonSerializer.Deserialize<ProtectionDatabase>(
                       File.ReadAllText(_databasePath),
                       _jsonOptions) ?? new ProtectionDatabase();
        }
        catch
        {
            // A damaged policy file must not crash the desktop UI.
            return new ProtectionDatabase();
        }
    }

    private void Save(ProtectionDatabase database)
    {
        Directory.CreateDirectory(_storageRoot);
        var temporaryPath = _databasePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(database, _jsonOptions));
        File.Move(temporaryPath, _databasePath, overwrite: true);
    }

    private static string NormalizePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("A file path is required.", nameof(path));

        return Path.GetFullPath(path);
    }

    private sealed class ProtectionDatabase
    {
        public ProtectionDatabase() { }

        public List<ProtectedFileRecord> Records { get; set; } = [];
        public Dictionary<string, string> DefaultApplications { get; set; } =
            new(StringComparer.OrdinalIgnoreCase);
    }
}