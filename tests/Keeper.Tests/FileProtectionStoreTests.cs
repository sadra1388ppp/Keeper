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