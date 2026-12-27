using System.Security.Cryptography;
using Keeper.Desktop.Models;
using Keeper.Desktop.Services;
using Xunit;

namespace Keeper.Tests;

public sealed class FileProtectionStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "Keeper.FileProtection.Tests", Guid.NewGuid().ToString("N"));
    private readonly string _fakeApplicationPath;

    public FileProtectionStoreTests()
    {
        Directory.CreateDirectory(_root);
        _fakeApplicationPath = Path.Combine(_root, "DefaultApp.exe");
        File.WriteAllText(_fakeApplicationPath, "test executable placeholder");
    }

    [Fact]
    public void Protect_RejectsShortNewPasswordsWithoutRenamingTheSource()
    {
        var filePath = Path.Combine(_root, "short-password.docx");
        File.WriteAllText(filePath, "original content");

        var store = new FileProtectionStore(Path.Combine(_root, "short-password-policy"));

        Assert.Throws<ArgumentException>(() =>
            store.Protect(filePath, "1234", _fakeApplicationPath));

        Assert.True(File.Exists(filePath));
        Assert.Equal("original content", File.ReadAllText(filePath));
        Assert.False(File.Exists(Path.ChangeExtension(filePath, ".KEEPER")));
    }

    [Fact]
    public void Verify_ContinuesToAcceptLegacyShortPasswords()
    {
        const string legacyPassword = "1234";
        byte[] salt = RandomNumberGenerator.GetBytes(16);
        byte[] hash = Rfc2898DeriveBytes.Pbkdf2(
            legacyPassword, salt, 600_000, HashAlgorithmName.SHA256, 32);

        var record = new ProtectedFileRecord
        {
            SaltBase64 = Convert.ToBase64String(salt),
            PasswordHashBase64 = Convert.ToBase64String(hash),
            Iterations = 600_000
        };

        try
        {
            var store = new FileProtectionStore(Path.Combine(_root, "legacy-password-policy"));
            Assert.True(store.Verify(record, legacyPassword));
            Assert.False(store.Verify(record, "wrong-password"));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(salt);
            CryptographicOperations.ZeroMemory(hash);
        }
    }

    [Fact]
    public void Protect_StoresVerifierWithoutChangingFileContents()
    {
        var filePath = Path.Combine(_root, "sample.docx");
        var originalBytes = new byte[] { 0, 1, 2, 3, 10, 20, 30, 255 };
        File.WriteAllBytes(filePath, originalBytes);

        var store = new FileProtectionStore(Path.Combine(_root, "policy"));
        store.Protect(filePath, "Strong test password!23", _fakeApplicationPath);

        var record = Assert.Single(store.GetAll());
        Assert.Equal(Path.ChangeExtension(Path.GetFullPath(filePath), ".KEEPER"), record.FilePath);
        Assert.Equal(".KEEPER", record.Extension);
        Assert.True(store.Verify(record, "Strong test password!23"));
        Assert.False(store.Verify(record, "wrong password"));

        Assert.False(File.Exists(filePath));
        Assert.Equal(originalBytes, File.ReadAllBytes(record.FilePath));
        Assert.Equal(originalBytes, File.ReadAllBytes(record.OpenFilePath));
        Assert.Equal("sample.KEEPER", Path.GetFileName(record.FilePath));
    }

    [Fact]
    public void Remove_DeletesOnlyThePasswordRecordAndRetainsDefaultHandler()
    {
        var filePath = Path.Combine(_root, "notes.rtf");
        File.WriteAllText(filePath, "the original document must remain");

        var store = new FileProtectionStore(Path.Combine(_root, "policy"));
        store.Protect(filePath, "another password!23", _fakeApplicationPath);

        Assert.True(store.Remove(filePath));
        Assert.Empty(store.GetAll());
        Assert.Equal(_fakeApplicationPath, store.GetDefaultApplicationForExtension(".rtf"));
        Assert.Equal("the original document must remain", File.ReadAllText(filePath));
    }

    [Fact]
    public void GetDefaultApplicationForExtension_ReturnsSavedHandler()
    {
        var filePath = Path.Combine(_root, "report.pdf");
        File.WriteAllText(filePath, "pdf placeholder");

        var store = new FileProtectionStore(Path.Combine(_root, "policy"));
        store.Protect(filePath, "password!23AB", _fakeApplicationPath);

        Assert.Equal(_fakeApplicationPath, store.GetDefaultApplicationForExtension(".pdf"));
    }

    [Fact]
    public void ProtectedRecord_RemainsAvailableFromANewStoreInstance()
    {
        var filePath = Path.Combine(_root, "reopen-me.docx");
        var policyPath = Path.Combine(_root, "persistent-policy");
        File.WriteAllText(filePath, "persistent original content");

        var firstStore = new FileProtectionStore(policyPath);
        firstStore.Protect(filePath, "Persistent password!23", _fakeApplicationPath);

        var reopenedStore = new FileProtectionStore(policyPath);
        var reopenedRecord = reopenedStore.Find(filePath);

        Assert.NotNull(reopenedRecord);
        Assert.True(reopenedStore.Verify(reopenedRecord!, "Persistent password!23"));
        Assert.False(reopenedStore.Verify(reopenedRecord!, "wrong password"));
        Assert.False(File.Exists(filePath));
        Assert.Equal("persistent original content", File.ReadAllText(reopenedRecord!.FilePath));
        Assert.Equal("persistent original content", File.ReadAllText(reopenedRecord.OpenFilePath));
    }

    [Fact]
    public void Protect_UsesKeeperExtension_RenamesWithoutChangingContentsAndRestoresOnRemove()
    {
        var originalPath = Path.Combine(_root, "renamed.docx");
        var originalBytes = new byte[] { 10, 20, 30, 40, 50, 60, 70 };
        File.WriteAllBytes(originalPath, originalBytes);

        var store = new FileProtectionStore(Path.Combine(_root, "keeper-extension-policy"));
        var record = store.Protect(originalPath, "Keeper extension password!23", _fakeApplicationPath);

        Assert.Equal("renamed.KEEPER", Path.GetFileName(record.FilePath));
        Assert.Equal(".KEEPER", record.Extension);
        Assert.Equal(".docx", record.OriginalExtension);
        Assert.False(File.Exists(originalPath));
        Assert.True(File.Exists(record.FilePath));
        Assert.True(File.Exists(record.OpenFilePath));
        Assert.Equal(originalBytes, File.ReadAllBytes(record.FilePath));
        Assert.Equal(originalBytes, File.ReadAllBytes(record.OpenFilePath));
        Assert.NotNull(store.Find(record.OpenFilePath));
        Assert.True(store.Verify(record, "Keeper extension password!23"));

        Assert.True(store.Remove(record.FilePath));
        Assert.True(File.Exists(originalPath));
        Assert.False(File.Exists(record.FilePath));
        Assert.Equal(originalBytes, File.ReadAllBytes(originalPath));
        Assert.False(Directory.Exists(Path.GetDirectoryName(record.OpenFilePath)));
    }

    [Fact]
    public void Protect_Remove_ProtectAgain_AllowsTheSameFileToBeProtectedRepeatedly()
    {
        var originalPath = Path.Combine(_root, "reusable.docx");
        var policyPath = Path.Combine(_root, "repeat-protection-policy");
        var originalBytes = new byte[] { 1, 3, 5, 7, 9, 11, 13, 255 };
        File.WriteAllBytes(originalPath, originalBytes);

        var store = new FileProtectionStore(policyPath);

        var firstRecord = store.Protect(
            originalPath,
            "First password!23",
            _fakeApplicationPath);

        Assert.Single(store.GetAll());
        Assert.True(File.Exists(firstRecord.FilePath));
        Assert.False(File.Exists(originalPath));

        Assert.True(store.Remove(firstRecord.FilePath));
        Assert.Empty(store.GetAll());
        Assert.Null(store.Find(originalPath));
        Assert.True(File.Exists(originalPath));
        Assert.Equal(originalBytes, File.ReadAllBytes(originalPath));

        var secondRecord = store.Protect(
            originalPath,
            "Second password!45",
            _fakeApplicationPath);

        var onlyRecord = Assert.Single(store.GetAll());
        Assert.Equal(secondRecord.FilePath, onlyRecord.FilePath);
        Assert.NotEqual(firstRecord.SaltBase64, secondRecord.SaltBase64);
        Assert.True(store.Verify(secondRecord, "Second password!45"));
        Assert.False(store.Verify(secondRecord, "First password!23"));
        Assert.False(File.Exists(originalPath));
        Assert.Equal(originalBytes, File.ReadAllBytes(secondRecord.FilePath));
        Assert.Equal(originalBytes, File.ReadAllBytes(secondRecord.OpenFilePath));

        Assert.True(store.Remove(secondRecord.FilePath));
        Assert.Empty(store.GetAll());
        Assert.True(File.Exists(originalPath));
        Assert.Equal(originalBytes, File.ReadAllBytes(originalPath));
    }

    [Fact]
    public void Protect_WhenKeeperTargetAlreadyExists_LeavesBothFilesUntouched()
    {
        var originalPath = Path.Combine(_root, "collision.docx");
        var protectedPath = Path.ChangeExtension(originalPath, ".KEEPER");
        File.WriteAllText(originalPath, "original content");
        File.WriteAllText(protectedPath, "existing protected file");

        var store = new FileProtectionStore(Path.Combine(_root, "collision-policy"));

        Assert.Throws<IOException>(() =>
            store.Protect(originalPath, "Collision password!23", _fakeApplicationPath));

        Assert.Equal("original content", File.ReadAllText(originalPath));
        Assert.Equal("existing protected file", File.ReadAllText(protectedPath));
    }

    [Fact]
    public void Remove_LegacyKeeperProtectedRecord_RestoresOriginalFileName()
    {
        var originalPath = Path.Combine(_root, "legacy.docx");
        var legacyPath = originalPath + ".keeperprotected";
        var policyPath = Path.Combine(_root, "legacy-policy");
        Directory.CreateDirectory(policyPath);
        File.WriteAllText(legacyPath, "legacy file content");

        var legacyRecord = new Keeper.Desktop.Models.ProtectedFileRecord
        {
            FilePath = legacyPath,
            FileName = Path.GetFileName(legacyPath),
            Extension = ".keeperprotected",
            OriginalFilePath = originalPath,
            OpenFilePath = string.Empty,
            OriginalExtension = ".docx",
            KeepOriginalExtension = false,
            DefaultApplicationPath = _fakeApplicationPath
        };

        var databaseJson = System.Text.Json.JsonSerializer.Serialize(new
        {
            Records = new[] { legacyRecord },
            DefaultApplications = new Dictionary<string, string>()
        });
        File.WriteAllText(Path.Combine(policyPath, "protected-files.json"), databaseJson);

        var store = new FileProtectionStore(policyPath);
        Assert.True(store.Remove(legacyPath));

        Assert.True(File.Exists(originalPath));
        Assert.False(File.Exists(legacyPath));
        Assert.Equal("legacy file content", File.ReadAllText(originalPath));
        Assert.Empty(store.GetAll());
    }

    [Fact]
    public void UpdateLegacyAliasPaths_UpdatesOnlyTheStoredOpenFilePath()
    {
        var policyPath = Path.Combine(_root, "legacy-alias-policy");
        Directory.CreateDirectory(policyPath);

        var oldAliasRoot = Path.Combine(_root, "Desktop", "KEEPER", "Aliases");
        var newAliasRoot = Path.Combine(_root, "Desktop", "Keeper Data", "Aliases");
        var record = new Keeper.Desktop.Models.ProtectedFileRecord
        {
            FilePath = Path.Combine(_root, "files", "report.KEEPER"),
            OriginalFilePath = Path.Combine(_root, "files", "report.docx"),
            OpenFilePath = Path.Combine(oldAliasRoot, ".keeper-open-test", "report.docx"),
            FileName = "report.KEEPER",
            Extension = ".KEEPER",
            OriginalExtension = ".docx"
        };

        var databaseJson = System.Text.Json.JsonSerializer.Serialize(new
        {
            Records = new[] { record },
            DefaultApplications = new Dictionary<string, string>()
        });
        File.WriteAllText(Path.Combine(policyPath, "protected-files.json"), databaseJson);

        var store = new FileProtectionStore(policyPath);
        var updatedCount = store.UpdateLegacyAliasPaths(oldAliasRoot, newAliasRoot);

        var updatedRecord = Assert.Single(store.GetAll());
        Assert.Equal(1, updatedCount);
        Assert.Equal(
            Path.Combine(newAliasRoot, ".keeper-open-test", "report.docx"),
            updatedRecord.OpenFilePath);
        Assert.Equal(record.FilePath, updatedRecord.FilePath);
        Assert.Equal(record.OriginalFilePath, updatedRecord.OriginalFilePath);
    }

    [Fact]
    public void PolicyDatabase_RejectsRelativePathsWithoutChangingTheOriginalFile()
    {
        var policyPath = Path.Combine(_root, "relative-path-policy");
        Directory.CreateDirectory(policyPath);
        var databasePath = Path.Combine(policyPath, "protected-files.json");
        var record = new Keeper.Desktop.Models.ProtectedFileRecord
        {
            FilePath = @"..\\outside.KEEPER",
            FileName = "outside.KEEPER",
            Extension = ".KEEPER",
            OriginalFilePath = @"..\\outside.docx",
            OpenFilePath = string.Empty,
            OriginalExtension = ".docx",
            DefaultApplicationPath = _fakeApplicationPath
        };
        File.WriteAllText(databasePath, System.Text.Json.JsonSerializer.Serialize(new
        {
            Records = new[] { record },
            DefaultApplications = new Dictionary<string, string>()
        }));

        var sourcePath = Path.Combine(_root, "relative-path-source.docx");
        File.WriteAllText(sourcePath, "must remain unchanged");
        var store = new FileProtectionStore(policyPath);
        string originalDatabase = File.ReadAllText(databasePath);

        Assert.Throws<InvalidDataException>(() =>
            store.Protect(sourcePath, "Relative path password!23", _fakeApplicationPath));

        Assert.Equal("must remain unchanged", File.ReadAllText(sourcePath));
        Assert.False(File.Exists(Path.ChangeExtension(sourcePath, ".KEEPER")));
        Assert.Equal(originalDatabase, File.ReadAllText(databasePath));
    }

    [Fact]
    public void EmptyPolicyDatabase_IsTreatedAsAnEmptyPolicy()
    {
        var policyPath = Path.Combine(_root, "empty-policy");
        Directory.CreateDirectory(policyPath);
        var databasePath = Path.Combine(policyPath, "protected-files.json");
        File.WriteAllText(databasePath, string.Empty);

        var store = new FileProtectionStore(policyPath);

        Assert.Empty(store.GetAll());
        Assert.Equal(string.Empty, File.ReadAllText(databasePath));
    }

    [Fact]
    public void CorruptedPolicyDatabase_IsPreservedAndDoesNotAllowNewRecordsToOverwriteIt()
    {
        var policyPath = Path.Combine(_root, "corrupted-policy");
        Directory.CreateDirectory(policyPath);
        var databasePath = Path.Combine(policyPath, "protected-files.json");
        const string corruptedJson = "{ this is not valid json";
        File.WriteAllText(databasePath, corruptedJson);

        var sourcePath = Path.Combine(_root, "must-stay-original.docx");
        File.WriteAllText(sourcePath, "original content");
        var store = new FileProtectionStore(policyPath);

        Assert.Throws<InvalidDataException>(() =>
            store.Protect(sourcePath, "Safe password!23", _fakeApplicationPath));

        Assert.Equal(corruptedJson, File.ReadAllText(databasePath));
        Assert.Equal("original content", File.ReadAllText(sourcePath));
        Assert.False(File.Exists(Path.ChangeExtension(sourcePath, ".KEEPER")));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(99_999)]
    [InlineData(2_000_001)]
    public void Verify_RejectsOutOfRangePbkdf2Iterations(int iterations)
    {
        var record = new Keeper.Desktop.Models.ProtectedFileRecord
        {
            SaltBase64 = Convert.ToBase64String(new byte[16]),
            PasswordHashBase64 = Convert.ToBase64String(new byte[32]),
            Iterations = iterations
        };

        var store = new FileProtectionStore(Path.Combine(_root, "iteration-policy"));

        Assert.False(store.Verify(record, "password"));
    }

    [Fact]
    public void Verify_RejectsMalformedSaltOrPasswordVerifierLength()
    {
        var store = new FileProtectionStore(Path.Combine(_root, "malformed-verifier-policy"));
        var shortSalt = new Keeper.Desktop.Models.ProtectedFileRecord
        {
            SaltBase64 = Convert.ToBase64String(new byte[8]),
            PasswordHashBase64 = Convert.ToBase64String(new byte[32]),
            Iterations = 600_000
        };
        var shortHash = new Keeper.Desktop.Models.ProtectedFileRecord
        {
            SaltBase64 = Convert.ToBase64String(new byte[16]),
            PasswordHashBase64 = Convert.ToBase64String(new byte[8]),
            Iterations = 600_000
        };

        Assert.False(store.Verify(shortSalt, "password"));
        Assert.False(store.Verify(shortHash, "password"));
    }

    [Fact]
    public void Verify_AllowsLegacyPasswordsLongerThanTheNewPasswordLimit()
    {
        string legacyPassword = new string('L', PasswordTools.MaximumPasswordLength + 1);
        byte[] salt = RandomNumberGenerator.GetBytes(16);
        byte[] hash = Rfc2898DeriveBytes.Pbkdf2(
            legacyPassword, salt, 600_000, HashAlgorithmName.SHA256, 32);

        var record = new Keeper.Desktop.Models.ProtectedFileRecord
        {
            SaltBase64 = Convert.ToBase64String(salt),
            PasswordHashBase64 = Convert.ToBase64String(hash),
            Iterations = 600_000
        };

        try
        {
            var store = new FileProtectionStore(Path.Combine(_root, "legacy-long-password-policy"));
            Assert.True(store.Verify(record, legacyPassword));
            Assert.False(store.Verify(record, "wrong-password"));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(salt);
            CryptographicOperations.ZeroMemory(hash);
        }
    }

    [Fact]
    public void Remove_WhenPolicyCommitFails_RestoresTheProtectedFilenameAndKeepsTheRecord()
    {
        var originalPath = Path.Combine(_root, "rollback-remove.docx");
        var policyPath = Path.Combine(_root, "rollback-remove-policy");
        Directory.CreateDirectory(policyPath);
        File.WriteAllText(originalPath, "protected content");

        var store = new FileProtectionStore(policyPath);
        var record = store.Protect(originalPath, "Rollback password!23", _fakeApplicationPath);
        var databasePath = Path.Combine(policyPath, "protected-files.json");

        using (var databaseLock = new FileStream(
                   databasePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Exception exception = Assert.ThrowsAny<Exception>(() => store.Remove(record.FilePath));
            Assert.True(
                exception is IOException or UnauthorizedAccessException,
                $"Expected a file-lock persistence failure, but got {exception.GetType().Name}.");
        }

        Assert.True(File.Exists(record.FilePath));
        Assert.True(File.Exists(record.OpenFilePath));
        Assert.False(File.Exists(originalPath));
        Assert.True(store.Verify(Assert.Single(store.GetAll()), "Rollback password!23"));
        Assert.Equal("protected content", File.ReadAllText(record.FilePath));
    }

    [Theory]
    [InlineData(".png")]
    [InlineData(".exe")]
    public void Protect_SupportsFilesWithoutAResolvedDesktopApplication(string extension)
    {
        var filePath = Path.Combine(_root, "shell-default" + extension);
        var originalBytes = new byte[] { 0, 1, 2, 3, 10, 20, 30, 255 };
        File.WriteAllBytes(filePath, originalBytes);

        var store = new FileProtectionStore(Path.Combine(_root, "shell-default-policy"));
        var record = store.Protect(
            filePath,
            "Shell default password!23",
            DefaultApplicationLauncher.ShellDefaultApplication);

        Assert.Equal(DefaultApplicationLauncher.ShellDefaultApplication, record.DefaultApplicationPath);
        Assert.Equal(DefaultApplicationLauncher.ShellDefaultApplication,
            store.GetDefaultApplicationForExtension(extension));
        Assert.False(File.Exists(filePath));
        Assert.Equal(originalBytes, File.ReadAllBytes(record.FilePath));
        Assert.Equal(originalBytes, File.ReadAllBytes(record.OpenFilePath));
        Assert.True(store.Verify(record, "Shell default password!23"));

        Assert.True(store.Remove(record.FilePath));
        Assert.True(File.Exists(filePath));
        Assert.Equal(originalBytes, File.ReadAllBytes(filePath));
        Assert.False(File.Exists(record.FilePath));
    }

    [Fact]
    public void Protect_ReplacesAStaleSavedApplicationWithTheShellDefault()
    {
        var firstPath = Path.Combine(_root, "first.png");
        var secondPath = Path.Combine(_root, "second.png");
        File.WriteAllText(firstPath, "first image");
        File.WriteAllText(secondPath, "second image");

        var policyPath = Path.Combine(_root, "stale-application-policy");
        var store = new FileProtectionStore(policyPath);
        var firstRecord = store.Protect(
            firstPath,
            "First saved app password!23",
            _fakeApplicationPath);

        File.Delete(_fakeApplicationPath);

        var secondRecord = store.Protect(
            secondPath,
            "Second saved app password!23",
            DefaultApplicationLauncher.ShellDefaultApplication);

        Assert.Equal(DefaultApplicationLauncher.ShellDefaultApplication, secondRecord.DefaultApplicationPath);
        Assert.Equal(DefaultApplicationLauncher.ShellDefaultApplication,
            store.GetDefaultApplicationForExtension(".png"));

        Assert.True(store.Remove(firstRecord.FilePath));
        Assert.True(store.Remove(secondRecord.FilePath));
        Assert.Equal("first image", File.ReadAllText(firstPath));
        Assert.Equal("second image", File.ReadAllText(secondPath));
    }

    [Fact]
    public void Protect_UsesShellDefaultWhenExplicitlyRequestedEvenIfAnOldAppIsSaved()
    {
        var firstPath = Path.Combine(_root, "first.exe");
        var secondPath = Path.Combine(_root, "second.exe");
        File.WriteAllText(firstPath, "first executable");
        File.WriteAllText(secondPath, "second executable");

        var policyPath = Path.Combine(_root, "shell-default-overrides-saved-app-policy");
        var store = new FileProtectionStore(policyPath);
        var firstRecord = store.Protect(
            firstPath,
            "First executable password!23",
            _fakeApplicationPath);

        var secondRecord = store.Protect(
            secondPath,
            "Second executable password!23",
            DefaultApplicationLauncher.ShellDefaultApplication);

        Assert.Equal(DefaultApplicationLauncher.ShellDefaultApplication, secondRecord.DefaultApplicationPath);
        Assert.Equal(DefaultApplicationLauncher.ShellDefaultApplication,
            store.GetDefaultApplicationForExtension(".exe"));

        Assert.True(store.Remove(firstRecord.FilePath));
        Assert.True(store.Remove(secondRecord.FilePath));
        Assert.Equal("first executable", File.ReadAllText(firstPath));
        Assert.Equal("second executable", File.ReadAllText(secondPath));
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