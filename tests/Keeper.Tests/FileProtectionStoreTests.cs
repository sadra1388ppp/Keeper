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
    public void Protect_StoresVerifierWithoutChangingOriginalFile()
    {
        var filePath = Path.Combine(_root, "sample.docx");
        var originalBytes = new byte[] { 0, 1, 2, 3, 10, 20, 30, 255 };
        File.WriteAllBytes(filePath, originalBytes);

        var store = new FileProtectionStore(Path.Combine(_root, "policy"));
        store.Protect(filePath, "Strong test password!23", _fakeApplicationPath);

        var record = Assert.Single(store.GetAll());
        Assert.Equal(Path.GetFullPath(filePath), record.FilePath);
        Assert.Equal(".docx", record.Extension);
        Assert.True(store.Verify(record, "Strong test password!23"));
        Assert.False(store.Verify(record, "wrong password"));

        Assert.Equal(originalBytes, File.ReadAllBytes(filePath));
        Assert.True(File.Exists(filePath));
        Assert.Equal("sample.docx", Path.GetFileName(filePath));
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
        Assert.Equal("persistent original content", File.ReadAllText(filePath));
    }

    [Fact]
    public void Protect_WithKeeperExtension_RenamesWithoutChangingContentsAndRestoresOnRemove()
    {
        var originalPath = Path.Combine(_root, "renamed.docx");
        var originalBytes = new byte[] { 10, 20, 30, 40, 50, 60, 70 };
        File.WriteAllBytes(originalPath, originalBytes);

        var store = new FileProtectionStore(Path.Combine(_root, "keeper-extension-policy"));
        var record = store.Protect(originalPath, "Keeper extension password!23", _fakeApplicationPath, keepOriginalExtension: false);

        Assert.EndsWith(".docx.keeperprotected", record.FilePath, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(".keeperprotected", record.Extension);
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