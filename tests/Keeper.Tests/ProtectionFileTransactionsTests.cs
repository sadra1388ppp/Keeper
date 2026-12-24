using System.Security.Cryptography;
using System.Text;
using Keeper.Protection.Security;
using Xunit;

namespace Keeper.Tests;

public sealed class ProtectionFileTransactionsTests
{
    private readonly ProtectionFileTransactions _transactions = new();

    [Fact]
    public async Task EncryptedCopy_LeavesOriginalUntouched_AndCanBeRestored()
    {
        await InTemporaryDirectoryAsync(async directory =>
        {
            var originalPath = Path.Combine(directory, "report.pdf");
            var encryptedPath = Path.Combine(directory, "report.pdf.protected");
            var restoredPath = Path.Combine(directory, "restored-report.pdf");
            var originalBytes = RandomNumberGenerator.GetBytes(2_100_000);
            await File.WriteAllBytesAsync(originalPath, originalBytes);

            await _transactions.CreateEncryptedCopyAsync(
                originalPath, encryptedPath, "correct horse battery staple");

            Assert.Equal(originalBytes, await File.ReadAllBytesAsync(originalPath));
            var encryptedBytes = await File.ReadAllBytesAsync(encryptedPath);
            Assert.NotEqual(originalBytes, encryptedBytes);
            Assert.Equal("KPF00001", Encoding.ASCII.GetString(encryptedBytes, 0, 8));

            await _transactions.RestoreDecryptedCopyAsync(
                encryptedPath, restoredPath, "correct horse battery staple");

            Assert.Equal(originalBytes, await File.ReadAllBytesAsync(restoredPath));
            Assert.True(File.Exists(encryptedPath));
        });
    }

    [Fact]
    public async Task WrongPassword_DoesNotCommitPartialPlaintext()
    {
        await InTemporaryDirectoryAsync(async directory =>
        {
            var sourcePath = Path.Combine(directory, "source.bin");
            var encryptedPath = Path.Combine(directory, "source.bin.protected");
            var restoredPath = Path.Combine(directory, "restored.bin");
            await File.WriteAllBytesAsync(sourcePath, RandomNumberGenerator.GetBytes(80_000));
            await _transactions.CreateEncryptedCopyAsync(
                sourcePath, encryptedPath, "correct-password");

            await Assert.ThrowsAnyAsync<CryptographicException>(
                () => _transactions.RestoreDecryptedCopyAsync(
                    encryptedPath, restoredPath, "incorrect-password"));

            Assert.False(File.Exists(restoredPath));
            Assert.Empty(Directory.GetFiles(directory, ".keeper-protection-*.tmp"));
        });
    }

    [Fact]
    public async Task TamperedProtectedFile_DoesNotCommitRestoredOutput()
    {
        await InTemporaryDirectoryAsync(async directory =>
        {
            var sourcePath = Path.Combine(directory, "source.bin");
            var encryptedPath = Path.Combine(directory, "source.bin.protected");
            var restoredPath = Path.Combine(directory, "restored.bin");
            await File.WriteAllBytesAsync(sourcePath, RandomNumberGenerator.GetBytes(90_000));
            await _transactions.CreateEncryptedCopyAsync(
                sourcePath, encryptedPath, "test-password");

            var encryptedBytes = await File.ReadAllBytesAsync(encryptedPath);
            encryptedBytes[116 + 4 + 19] ^= 0x20;
            await File.WriteAllBytesAsync(encryptedPath, encryptedBytes);

            await Assert.ThrowsAnyAsync<CryptographicException>(
                () => _transactions.RestoreDecryptedCopyAsync(
                    encryptedPath, restoredPath, "test-password"));

            Assert.False(File.Exists(restoredPath));
            Assert.Empty(Directory.GetFiles(directory, ".keeper-protection-*.tmp"));
        });
    }

    [Fact]
    public async Task ExistingDestination_IsNeverOverwritten()
    {
        await InTemporaryDirectoryAsync(async directory =>
        {
            var sourcePath = Path.Combine(directory, "source.txt");
            var destinationPath = Path.Combine(directory, "existing.txt");
            var originalDestination = Encoding.UTF8.GetBytes("keep this file");
            await File.WriteAllTextAsync(sourcePath, "source data");
            await File.WriteAllBytesAsync(destinationPath, originalDestination);

            await Assert.ThrowsAsync<IOException>(
                () => _transactions.CreateEncryptedCopyAsync(
                    sourcePath, destinationPath, "test-password"));

            Assert.Equal(originalDestination, await File.ReadAllBytesAsync(destinationPath));
        });
    }

    [Fact]
    public async Task SameSourceAndDestination_IsRejected()
    {
        await InTemporaryDirectoryAsync(async directory =>
        {
            var path = Path.Combine(directory, "same.txt");
            var original = Encoding.UTF8.GetBytes("do not replace");
            await File.WriteAllBytesAsync(path, original);

            await Assert.ThrowsAsync<ArgumentException>(
                () => _transactions.CreateEncryptedCopyAsync(
                    path, path, "test-password"));

            Assert.Equal(original, await File.ReadAllBytesAsync(path));
        });
    }

    [Fact]
    public async Task Cancellation_RemovesTemporaryOutputAndKeepsSource()
    {
        await InTemporaryDirectoryAsync(async directory =>
        {
            var sourcePath = Path.Combine(directory, "source.txt");
            var destinationPath = Path.Combine(directory, "source.txt.protected");
            var original = RandomNumberGenerator.GetBytes(256_000);
            await File.WriteAllBytesAsync(sourcePath, original);

            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => _transactions.CreateEncryptedCopyAsync(
                    sourcePath, destinationPath, "test-password", cancellation.Token));

            Assert.Equal(original, await File.ReadAllBytesAsync(sourcePath));
            Assert.False(File.Exists(destinationPath));
            Assert.Empty(Directory.GetFiles(directory, ".keeper-protection-*.tmp"));
        });
    }

    private static async Task InTemporaryDirectoryAsync(Func<string, Task> action)
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "KeeperProtectionTests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);

        try
        {
            await action(directory);
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }
}
