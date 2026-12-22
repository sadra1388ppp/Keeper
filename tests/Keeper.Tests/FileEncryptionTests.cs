using System.Security.Cryptography;
using Keeper.Core.Services;
using Xunit;

namespace Keeper.Tests;

public sealed class FileEncryptionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "Keeper.Tests", Guid.NewGuid().ToString("N"));
    private readonly FileEncryptor _encryptor = new();
    private readonly FileDecryptor _decryptor = new();

    public FileEncryptionTests()
    {
        Directory.CreateDirectory(_root);
    }

    [Fact]
    public async Task RoundTrip_PreservesBytesAndOriginalName()
    {
        var originalName = "notes and image.bin";
        var source = Path.Combine(_root, originalName);
        var package = Path.Combine(_root, "notes.keeper");
        var expected = RandomNumberGenerator.GetBytes(2_500_000);
        await File.WriteAllBytesAsync(source, expected);

        await _encryptor.EncryptAsync(source, package, "correct horse battery staple");
        Assert.True(File.Exists(package));
        Assert.NotEqual(expected, await File.ReadAllBytesAsync(package));

        var result = await _decryptor.DecryptAsync(package, Path.Combine(_root, "restored"), "correct horse battery staple");
        Assert.Equal(originalName, result.OriginalFileName);
        Assert.Equal(expected, await File.ReadAllBytesAsync(result.OutputPath));
    }

    [Fact]
    public async Task RoundTrip_SupportsAnEmptyFile()
    {
        var source = Path.Combine(_root, "empty.txt");
        var package = Path.Combine(_root, "empty.keeper");
        await File.WriteAllBytesAsync(source, []);

        await _encryptor.EncryptAsync(source, package, "a password");
        var result = await _decryptor.DecryptAsync(package, Path.Combine(_root, "empty-out"), "a password");

        Assert.Equal(0, result.Length);
        Assert.Empty(await File.ReadAllBytesAsync(result.OutputPath));
    }

    [Fact]
    public async Task SamePassword_ProducesDifferentPackages()
    {
        var source = Path.Combine(_root, "randomized.txt");
        await File.WriteAllTextAsync(source, "same content");
        var first = Path.Combine(_root, "first.keeper");
        var second = Path.Combine(_root, "second.keeper");

        await _encryptor.EncryptAsync(source, first, "same password");
        await _encryptor.EncryptAsync(source, second, "same password");

        Assert.NotEqual(await File.ReadAllBytesAsync(first), await File.ReadAllBytesAsync(second));
    }

    [Fact]
    public async Task Package_DoesNotExposeOriginalFileName()
    {
        var source = Path.Combine(_root, "private-original-name.txt");
        var package = Path.Combine(_root, "private.keeper");
        await File.WriteAllTextAsync(source, "private data");
        await _encryptor.EncryptAsync(source, package, "name protection password");

        var packageText = System.Text.Encoding.UTF8.GetString(await File.ReadAllBytesAsync(package));
        Assert.DoesNotContain("private-original-name.txt", packageText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WrongPassword_IsRejected()
    {
        var source = Path.Combine(_root, "secret.txt");
        var package = Path.Combine(_root, "secret.keeper");
        await File.WriteAllTextAsync(source, "private data");
        await _encryptor.EncryptAsync(source, package, "right password");

        await Assert.ThrowsAsync<CryptographicException>(() =>
            _decryptor.DecryptAsync(package, Path.Combine(_root, "wrong-password"), "wrong password"));
    }

    [Fact]
    public async Task ModifiedPackage_IsRejected()
    {
        var source = Path.Combine(_root, "tamper.txt");
        var package = Path.Combine(_root, "tamper.keeper");
        await File.WriteAllTextAsync(source, "contents that must be authenticated");
        await _encryptor.EncryptAsync(source, package, "test password");

        var bytes = await File.ReadAllBytesAsync(package);
        bytes[60] ^= 0x40;
        await File.WriteAllBytesAsync(package, bytes);

        await Assert.ThrowsAsync<CryptographicException>(() =>
            _decryptor.DecryptAsync(package, Path.Combine(_root, "tampered-out"), "test password"));
    }

    [Fact]
    public async Task TruncatedPackage_IsRejected()
    {
        var source = Path.Combine(_root, "truncated.txt");
        var package = Path.Combine(_root, "truncated.keeper");
        await File.WriteAllTextAsync(source, new string('x', 2000));
        await _encryptor.EncryptAsync(source, package, "test password");

        var bytes = await File.ReadAllBytesAsync(package);
        await File.WriteAllBytesAsync(package, bytes[..^5]);

        await Assert.ThrowsAnyAsync<Exception>(() =>
            _decryptor.DecryptAsync(package, Path.Combine(_root, "truncated-out"), "test password"));
    }

    [Fact]
    public async Task FolderRoundTrip_PreservesNestedFileNamesAndContents()
    {
        var sourceFolder = Path.Combine(_root, "Project Files");
        var nestedFolder = Path.Combine(sourceFolder, "Assets", "Images");
        Directory.CreateDirectory(nestedFolder);
        await File.WriteAllTextAsync(Path.Combine(sourceFolder, "readme.txt"), "folder root file");
        await File.WriteAllBytesAsync(Path.Combine(nestedFolder, "picture.bin"), RandomNumberGenerator.GetBytes(128_000));

        var package = Path.Combine(_root, "Project Files.keeper");
        var encrypted = new FolderEncryptor();
        var decrypted = new FileDecryptor();
        var extractor = new FolderDecryptor();

        var encryptionResult = await encrypted.EncryptFolderAsync(sourceFolder, package, "folder password");
        Assert.Equal("Project Files", encryptionResult.FolderName);

        var archiveResult = await decrypted.DecryptAsync(package, Path.Combine(_root, "archive-output"), "folder password");
        Assert.Equal("FolderArchive", archiveResult.EntryType);
        Assert.Equal("Project Files.zip", archiveResult.OriginalFileName);

        var extractionResult = extractor.ExtractArchive(archiveResult.OutputPath, Path.Combine(_root, "folder-output"));
        Assert.Equal("Project Files", extractionResult.FolderName);
        Assert.Equal("folder root file", await File.ReadAllTextAsync(Path.Combine(extractionResult.OutputDirectory, "readme.txt")));
        Assert.Equal(
            await File.ReadAllBytesAsync(Path.Combine(nestedFolder, "picture.bin")),
            await File.ReadAllBytesAsync(Path.Combine(extractionResult.OutputDirectory, "Assets", "Images", "picture.bin")));
        Assert.False(File.Exists(archiveResult.OutputPath));
    }

    [Fact]
    public async Task CancelledEncryption_LeavesNoPartialPackage()
    {
        var source = Path.Combine(_root, "cancel-source.bin");
        var package = Path.Combine(_root, "cancel.keeper");
        await File.WriteAllBytesAsync(source, RandomNumberGenerator.GetBytes(2_000_000));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            _encryptor.EncryptAsync(source, package, "cancellation test", cancellationToken: cancellation.Token));

        Assert.False(File.Exists(package));
        Assert.Empty(Directory.GetFiles(_root, "cancel.keeper.*.tmp"));
    }

    [Fact]
    public async Task Encrypt_DoesNotOverwriteExistingDestination()
    {
        var source = Path.Combine(_root, "source.txt");
        var package = Path.Combine(_root, "exists.keeper");
        await File.WriteAllTextAsync(source, "source");
        await File.WriteAllTextAsync(package, "do not replace");

        await Assert.ThrowsAsync<IOException>(() => _encryptor.EncryptAsync(source, package, "password"));
        Assert.Equal("do not replace", await File.ReadAllTextAsync(package));
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); }
        catch { }
    }
}
