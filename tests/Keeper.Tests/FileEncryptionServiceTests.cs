using System.Security.Cryptography;
using Keeper.Desktop.Services;
using Xunit;

namespace Keeper.Tests;

public sealed class FileEncryptionServiceTests
{
    private readonly FileEncryptionService _service = new();

    [Fact]
    public async Task Encrypt_and_decrypt_round_trip_preserves_bytes_and_original_file()
    {
        string root = CreateTemporaryDirectory();
        try
        {
            string source = Path.Combine(root, "sample.bin");
            string encrypted = Path.Combine(root, "sample.bin.keeperenc");
            string outputFolder = Path.Combine(root, "restored");
            Directory.CreateDirectory(outputFolder);

            byte[] original = RandomNumberGenerator.GetBytes(
                FileEncryptionService.ChunkSizeBytes + 137);
            await File.WriteAllBytesAsync(source, original);

            FileEncryptionResult encryption = await _service.EncryptAsync(
                source, encrypted, "correct horse battery staple");
            Assert.True(File.Exists(source));
            Assert.Equal(original, await File.ReadAllBytesAsync(source));
            Assert.True(File.Exists(encrypted));
            Assert.Equal("sample.bin", encryption.OriginalFileName);

            FileEncryptionResult decryption = await _service.DecryptAsync(
                encrypted, outputFolder, "correct horse battery staple");

            string restored = Path.Combine(outputFolder, "sample.bin");
            Assert.Equal(restored, decryption.OutputPath);
            Assert.Equal(original, await File.ReadAllBytesAsync(restored));
            Assert.Equal(original.Length, decryption.BytesProcessed);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Decryption_hides_temporary_plaintext_until_the_authenticated_output_is_ready()
    {
        string root = CreateTemporaryDirectory();
        try
        {
            string source = Path.Combine(root, "sensitive.bin");
            string encrypted = Path.Combine(root, "sensitive.bin.keeperenc");
            string outputFolder = Path.Combine(root, "out");
            Directory.CreateDirectory(outputFolder);
            await File.WriteAllBytesAsync(
                source, RandomNumberGenerator.GetBytes(FileEncryptionService.ChunkSizeBytes + 1));
            await _service.EncryptAsync(source, encrypted, "hidden-temp-test-password");

            var progress = new HiddenTemporaryFileProgress(outputFolder);
            await _service.DecryptAsync(encrypted, outputFolder, "hidden-temp-test-password", progress);

            Assert.True(progress.SawHiddenTemporaryFile);
            Assert.Empty(Directory.GetFiles(outputFolder, ".keeper-*.tmp"));

            string restored = Path.Combine(outputFolder, "sensitive.bin");
            Assert.True(File.Exists(restored));
            Assert.False((File.GetAttributes(restored) & FileAttributes.Hidden) != 0);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Encrypt_rejects_short_new_passwords_without_touching_the_source()
    {
        string root = CreateTemporaryDirectory();
        try
        {
            string source = Path.Combine(root, "unchanged.txt");
            string encrypted = Path.Combine(root, "unchanged.txt.keeperenc");
            await File.WriteAllTextAsync(source, "source content");

            await Assert.ThrowsAsync<ArgumentException>(() =>
                _service.EncryptAsync(source, encrypted, "1234"));

            Assert.True(File.Exists(source));
            Assert.Equal("source content", await File.ReadAllTextAsync(source));
            Assert.False(File.Exists(encrypted));
            Assert.Empty(Directory.GetFiles(root, ".keeper-*.tmp"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Empty_file_round_trips()
    {
        string root = CreateTemporaryDirectory();
        try
        {
            string source = Path.Combine(root, "empty.dat");
            string encrypted = Path.Combine(root, "empty.dat.keeperenc");
            string outputFolder = Path.Combine(root, "out");
            Directory.CreateDirectory(outputFolder);
            await File.WriteAllBytesAsync(source, []);

            await _service.EncryptAsync(source, encrypted, "empty-file-password");
            await _service.DecryptAsync(encrypted, outputFolder, "empty-file-password");

            Assert.Empty(await File.ReadAllBytesAsync(Path.Combine(outputFolder, "empty.dat")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Wrong_password_fails_without_creating_a_final_output()
    {
        string root = CreateTemporaryDirectory();
        try
        {
            string source = Path.Combine(root, "secret.txt");
            string encrypted = Path.Combine(root, "secret.txt.keeperenc");
            string outputFolder = Path.Combine(root, "out");
            Directory.CreateDirectory(outputFolder);
            await File.WriteAllTextAsync(source, "private data");
            await _service.EncryptAsync(source, encrypted, "right-password");

            await Assert.ThrowsAnyAsync<CryptographicException>(() =>
                _service.DecryptAsync(encrypted, outputFolder, "wrong-password"));

            Assert.False(File.Exists(Path.Combine(outputFolder, "secret.txt")));
            Assert.Empty(Directory.GetFiles(outputFolder));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Tampered_encrypted_file_fails_authentication_without_output()
    {
        string root = CreateTemporaryDirectory();
        try
        {
            string source = Path.Combine(root, "data.txt");
            string encrypted = Path.Combine(root, "data.txt.keeperenc");
            string outputFolder = Path.Combine(root, "out");
            Directory.CreateDirectory(outputFolder);
            await File.WriteAllTextAsync(source, "authenticated content");
            await _service.EncryptAsync(source, encrypted, "secure-test-password");

            byte[] package = await File.ReadAllBytesAsync(encrypted);
            package[^1] ^= 0x80;
            await File.WriteAllBytesAsync(encrypted, package);

            await Assert.ThrowsAnyAsync<CryptographicException>(() =>
                _service.DecryptAsync(encrypted, outputFolder, "secure-test-password"));

            Assert.False(File.Exists(Path.Combine(outputFolder, "data.txt")));
            Assert.Empty(Directory.GetFiles(outputFolder));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Truncated_encrypted_file_is_rejected_without_output()
    {
        string root = CreateTemporaryDirectory();
        try
        {
            string source = Path.Combine(root, "data.bin");
            string encrypted = Path.Combine(root, "data.bin.keeperenc");
            string outputFolder = Path.Combine(root, "out");
            Directory.CreateDirectory(outputFolder);
            await File.WriteAllBytesAsync(source, RandomNumberGenerator.GetBytes(4096));
            await _service.EncryptAsync(source, encrypted, "secure-test-password");

            byte[] package = await File.ReadAllBytesAsync(encrypted);
            await File.WriteAllBytesAsync(encrypted, package[..^5]);

            await Assert.ThrowsAsync<InvalidDataException>(() =>
                _service.DecryptAsync(encrypted, outputFolder, "secure-test-password"));

            Assert.False(File.Exists(Path.Combine(outputFolder, "data.bin")));
            Assert.Empty(Directory.GetFiles(outputFolder));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Encryption_never_overwrites_an_existing_output()
    {
        string root = CreateTemporaryDirectory();
        try
        {
            string source = Path.Combine(root, "source.txt");
            string encrypted = Path.Combine(root, "existing.keeperenc");
            await File.WriteAllTextAsync(source, "source");
            await File.WriteAllTextAsync(encrypted, "keep this file");

            await Assert.ThrowsAsync<IOException>(() =>
                _service.EncryptAsync(source, encrypted, "secure-test-password"));

            Assert.Equal("source", await File.ReadAllTextAsync(source));
            Assert.Equal("keep this file", await File.ReadAllTextAsync(encrypted));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Decryption_never_overwrites_an_existing_restored_file()
    {
        string root = CreateTemporaryDirectory();
        try
        {
            string source = Path.Combine(root, "source.txt");
            string encrypted = Path.Combine(root, "source.txt.keeperenc");
            string outputFolder = Path.Combine(root, "out");
            Directory.CreateDirectory(outputFolder);
            await File.WriteAllTextAsync(source, "secret");
            await _service.EncryptAsync(source, encrypted, "secure-test-password");
            string conflict = Path.Combine(outputFolder, "source.txt");
            await File.WriteAllTextAsync(conflict, "keep this file");

            await Assert.ThrowsAsync<IOException>(() =>
                _service.DecryptAsync(encrypted, outputFolder, "secure-test-password"));

            Assert.Equal("keep this file", await File.ReadAllTextAsync(conflict));
            Assert.Single(Directory.GetFiles(outputFolder));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Canceled_operation_does_not_create_output()
    {
        string root = CreateTemporaryDirectory();
        try
        {
            string source = Path.Combine(root, "cancel.txt");
            string encrypted = Path.Combine(root, "cancel.txt.keeperenc");
            await File.WriteAllTextAsync(source, "cancel me");
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                _service.EncryptAsync(source, encrypted, "secure-test-password", cancellationToken: cancellation.Token));

            Assert.True(File.Exists(source));
            Assert.False(File.Exists(encrypted));
            Assert.Single(Directory.GetFiles(root));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Cancellation_during_encryption_removes_partial_output()
    {
        string root = CreateTemporaryDirectory();
        try
        {
            string source = Path.Combine(root, "large.bin");
            string encrypted = Path.Combine(root, "large.bin.keeperenc");
            await File.WriteAllBytesAsync(
                source, RandomNumberGenerator.GetBytes(FileEncryptionService.ChunkSizeBytes * 2));

            using var cancellation = new CancellationTokenSource();
            var progress = new CancelAfterFirstDataProgress(cancellation);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                _service.EncryptAsync(
                    source, encrypted, "secure-test-password", progress, cancellation.Token));

            Assert.True(File.Exists(source));
            Assert.False(File.Exists(encrypted));
            Assert.Single(Directory.GetFiles(root));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Cancellation_during_decryption_removes_partial_restored_file()
    {
        string root = CreateTemporaryDirectory();
        try
        {
            string source = Path.Combine(root, "large.bin");
            string encrypted = Path.Combine(root, "large.bin.keeperenc");
            string outputFolder = Path.Combine(root, "out");
            Directory.CreateDirectory(outputFolder);
            await File.WriteAllBytesAsync(
                source, RandomNumberGenerator.GetBytes(FileEncryptionService.ChunkSizeBytes * 2));
            await _service.EncryptAsync(source, encrypted, "secure-test-password");

            using var cancellation = new CancellationTokenSource();
            var progress = new CancelAfterFirstDataProgress(cancellation);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                _service.DecryptAsync(
                    encrypted, outputFolder, "secure-test-password", progress, cancellation.Token));

            Assert.True(File.Exists(encrypted));
            Assert.Empty(Directory.GetFiles(outputFolder));
            Assert.Single(Directory.GetFiles(root, "*.keeperenc"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private sealed class HiddenTemporaryFileProgress(string outputFolder)
        : IProgress<FileEncryptionProgress>
    {
        public bool SawHiddenTemporaryFile { get; private set; }

        public void Report(FileEncryptionProgress value)
        {
            if (value.BytesProcessed <= 0)
                return;

            foreach (var path in Directory.GetFiles(outputFolder, ".keeper-*.tmp"))
            {
                if ((File.GetAttributes(path) & FileAttributes.Hidden) != 0)
                    SawHiddenTemporaryFile = true;
            }
        }
    }

    private sealed class CancelAfterFirstDataProgress(CancellationTokenSource cancellation)
        : IProgress<FileEncryptionProgress>
    {
        public void Report(FileEncryptionProgress value)
        {
            if (value.BytesProcessed > 0)
                cancellation.Cancel();
        }
    }

    private static string CreateTemporaryDirectory()
    {
        string path = Path.Combine(Path.GetTempPath(), "KeeperFileEncryptionTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
