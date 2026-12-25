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
        store.Protect(filePath, "password!23", _fakeApplicationPath);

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