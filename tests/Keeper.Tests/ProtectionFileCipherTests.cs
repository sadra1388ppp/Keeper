using System.Security.Cryptography;
using Keeper.Protection.Security;
using Xunit;

namespace Keeper.Tests;

public sealed class ProtectionFileCipherTests
{
    private readonly ProtectionFileCipher _cipher = new();

    [Fact]
    public async Task RoundTrip_PreservesLargeFileBytes()
    {
        var expected = RandomNumberGenerator.GetBytes(2_500_000);
        await using var source = new MemoryStream(expected);
        await using var protectedFile = new MemoryStream();
        await using var restored = new MemoryStream();

        await _cipher.EncryptAsync(source, protectedFile, "test-password");
        Assert.NotEqual(expected, protectedFile.ToArray());

        protectedFile.Position = 0;
        await _cipher.DecryptAsync(protectedFile, restored, "test-password");

        Assert.Equal(expected, restored.ToArray());
    }

    [Fact]
    public async Task RoundTrip_SupportsEmptyFile()
    {
        await using var source = new MemoryStream();
        await using var protectedFile = new MemoryStream();
        await using var restored = new MemoryStream();

        await _cipher.EncryptAsync(source, protectedFile, "test-password");
        protectedFile.Position = 0;
        await _cipher.DecryptAsync(protectedFile, restored, "test-password");

        Assert.Empty(restored.ToArray());
    }

    [Fact]
    public async Task WrongPassword_IsRejected()
    {
        await using var source = new MemoryStream("private data"u8.ToArray());
        await using var protectedFile = new MemoryStream();
        await _cipher.EncryptAsync(source, protectedFile, "correct-password");

        protectedFile.Position = 0;
        await using var restored = new MemoryStream();

        await Assert.ThrowsAnyAsync<CryptographicException>(
            () => _cipher.DecryptAsync(protectedFile, restored, "wrong-password"));
    }

    [Fact]
    public async Task ModifiedCiphertext_IsRejected()
    {
        await using var source = new MemoryStream(RandomNumberGenerator.GetBytes(5000));
        await using var protectedFile = new MemoryStream();
        await _cipher.EncryptAsync(source, protectedFile, "test-password");

        var bytes = protectedFile.ToArray();
        bytes[116 + 4 + 17] ^= 0x40;

        await using var modified = new MemoryStream(bytes);
        await using var restored = new MemoryStream();

        await Assert.ThrowsAnyAsync<CryptographicException>(
            () => _cipher.DecryptAsync(modified, restored, "test-password"));
    }

    [Fact]
    public async Task TruncatedFile_IsRejected()
    {
        await using var source = new MemoryStream(RandomNumberGenerator.GetBytes(4096));
        await using var protectedFile = new MemoryStream();
        await _cipher.EncryptAsync(source, protectedFile, "test-password");

        var bytes = protectedFile.ToArray()[..^8];
        await using var truncated = new MemoryStream(bytes);
        await using var restored = new MemoryStream();

        await Assert.ThrowsAsync<EndOfStreamException>(
            () => _cipher.DecryptAsync(truncated, restored, "test-password"));
    }

    [Fact]
    public async Task SamePassword_ProducesDifferentProtectedStreams()
    {
        var input = RandomNumberGenerator.GetBytes(256);
        await using var source1 = new MemoryStream(input);
        await using var source2 = new MemoryStream(input);
        await using var first = new MemoryStream();
        await using var second = new MemoryStream();

        await _cipher.EncryptAsync(source1, first, "same-password");
        await _cipher.EncryptAsync(source2, second, "same-password");

        Assert.NotEqual(first.ToArray(), second.ToArray());
    }
}
