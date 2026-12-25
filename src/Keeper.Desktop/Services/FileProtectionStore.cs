using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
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
    private const int SaltSize = 16;
    private const int HashSize = 32;

    private readonly string _storageRoot;
    private readonly string _aliasRoot;
    private readonly string _databasePath;
    private readonly JsonSerializerOptions _jsonOptions = new() { WriteIndented = true };
    private readonly object _sync = new();

    public FileProtectionStore(string? storageRoot = null)
    {
        _storageRoot = storageRoot is null
            ? KeeperStoragePaths.ProtectionRoot
            : Path.GetFullPath(storageRoot);
        _aliasRoot = storageRoot is null
            ? KeeperStoragePaths.AliasesRoot
            : Path.Combine(_storageRoot, "Aliases");

        _databasePath = Path.Combine(_storageRoot, "protected-files.json");
    }

    public IReadOnlyList<ProtectedFileRecord> GetAll()
    {
        lock (_sync)
            return Load().Records
                .OrderBy(item => item.FileName, StringComparer.OrdinalIgnoreCase)
                .ToList();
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
        if (string.IsNullOrWhiteSpace(password))
            throw new ArgumentException("Enter a password.", nameof(password));
        if (string.IsNullOrWhiteSpace(defaultApplicationPath) || !File.Exists(defaultApplicationPath))
            throw new ArgumentException("The current default application could not be located.", nameof(defaultApplicationPath));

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
            var database = Load();
            if (database.Records.Any(item =>
                    PathEquals(item.FilePath, originalPath) ||
                    PathEquals(item.OriginalFilePath, originalPath) ||
                    PathEquals(item.OpenFilePath, originalPath)))
            {
                throw new InvalidOperationException("This file is already registered with KEEPER.");
            }

            var normalizedApplicationPath = Path.GetFullPath(defaultApplicationPath);
            if (database.DefaultApplications.TryGetValue(originalExtension, out var previousApplication) &&
                !string.IsNullOrWhiteSpace(previousApplication))
            {
                normalizedApplicationPath = previousApplication;
            }
            else
            {
                database.DefaultApplications[originalExtension] = normalizedApplicationPath;
            }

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

                var salt = RandomNumberGenerator.GetBytes(SaltSize);
                var hash = Rfc2898DeriveBytes.Pbkdf2(
                    password,
                    salt,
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
                    SaltBase64 = Convert.ToBase64String(salt),
                    PasswordHashBase64 = Convert.ToBase64String(hash),
                    Iterations = Iterations,
                    DefaultApplicationPath = normalizedApplicationPath,
                    CreatedAtUtc = DateTime.UtcNow
                };

                database.Records.Add(record);
                Save(database);
                return record;
            }
            catch
            {
                if (createdAlias && File.Exists(openPath))
                    File.Delete(openPath);

                if (aliasDirectory is not null && Directory.Exists(aliasDirectory))
                    Directory.Delete(aliasDirectory, recursive: true);

                if (movedOriginal && File.Exists(actualPath) && !File.Exists(originalPath))
                    File.Move(actualPath, originalPath);

                throw;
            }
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
            var record = database.Records.FirstOrDefault(item =>
                PathEquals(item.FilePath, normalizedPath) ||
                PathEquals(item.OriginalFilePath, normalizedPath) ||
                PathEquals(item.OpenFilePath, normalizedPath));

            if (record is null)
                return false;

            if (!record.KeepOriginalExtension &&
                !string.IsNullOrWhiteSpace(record.OriginalFilePath) &&
                !PathEquals(record.FilePath, record.OriginalFilePath))
            {
                if (File.Exists(record.OriginalFilePath))
                    throw new IOException("The original file name is already in use. Move that file before removing this protection.");

                // Restore the visible original path first. If the hidden app link is
                // still held open by Word/Excel, its cleanup can be deferred safely.
                File.Move(record.FilePath, record.OriginalFilePath);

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
                    // The original path is restored and the policy will be removed.
                    // A leftover hidden hard link is harmless and can be cleaned later.
                }
                catch (UnauthorizedAccessException)
                {
                    // Same best-effort cleanup behavior for a locked alias directory.
                }

                if (!string.IsNullOrWhiteSpace(aliasDirectory) && !Directory.Exists(aliasDirectory))
                    TryCleanupLegacyDesktopAliasFolders(aliasDirectory);
            }

            database.Records.Remove(record);
            Save(database);
            return true;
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
