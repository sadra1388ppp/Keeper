using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Keeper.Protection.Security;

/// <summary>
/// Authenticated, chunked file-data format for the future Windows protection engine.
/// This stream format is not a shell integration or a filesystem minifilter.
/// Callers must write decrypted output to a temporary file and commit it only after
/// this method completes successfully.
/// </summary>
public sealed class ProtectionFileCipher
{
    public const int ChunkSize = 1024 * 1024;
    public const int KeyDerivationIterations = 600_000;

    private const int SaltLength = 16;
    private const int NoncePrefixLength = 8;
    private const int NonceLength = 12;
    private const int TagLength = 16;
    private const int DataKeyLength = 32;

    private const int MagicOffset = 0;
    private const int VersionOffset = 8;
    private const int ObjectIdOffset = 12;
    private const int SaltOffset = 28;
    private const int NoncePrefixOffset = 44;
    private const int WrapNonceOffset = 52;
    private const int ChunkSizeOffset = 64;
    private const int WrappedKeyOffset = 68;
    private const int WrapTagOffset = 100;
    private const int HeaderPrefixLength = 68;
    private const int HeaderLength = 116;

    private static readonly byte[] Magic = Encoding.ASCII.GetBytes("KPF00001");

    public async Task EncryptAsync(
        Stream plaintext,
        Stream protectedOutput,
        string password,
        CancellationToken cancellationToken = default)
    {
        ValidateStreams(plaintext, protectedOutput);
        ArgumentException.ThrowIfNullOrWhiteSpace(password);

        var header = new byte[HeaderLength];
        var salt = RandomNumberGenerator.GetBytes(SaltLength);
        var noncePrefix = RandomNumberGenerator.GetBytes(NoncePrefixLength);
        var wrapNonce = RandomNumberGenerator.GetBytes(NonceLength);
        var objectId = RandomNumberGenerator.GetBytes(16);
        var dataKey = RandomNumberGenerator.GetBytes(DataKeyLength);
        var wrappingKey = DeriveWrappingKey(password, salt);
        var plaintextBuffer = new byte[ChunkSize];
        var ciphertextBuffer = new byte[ChunkSize];
        var tag = new byte[TagLength];

        try
        {
            Magic.CopyTo(header, MagicOffset);
            BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(VersionOffset, 4), 1);
            objectId.CopyTo(header, ObjectIdOffset);
            salt.CopyTo(header, SaltOffset);
            noncePrefix.CopyTo(header, NoncePrefixOffset);
            wrapNonce.CopyTo(header, WrapNonceOffset);
            BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(ChunkSizeOffset, 4), ChunkSize);

            using (var wrappingAes = new AesGcm(wrappingKey, TagLength))
            {
                wrappingAes.Encrypt(
                    wrapNonce,
                    dataKey,
                    header.AsSpan(WrappedKeyOffset, DataKeyLength),
                    header.AsSpan(WrapTagOffset, TagLength),
                    header.AsSpan(0, HeaderPrefixLength));
            }

            await protectedOutput.WriteAsync(header, cancellationToken);

            using var dataAes = new AesGcm(dataKey, TagLength);
            uint chunkCount = 0;
            ulong totalLength = 0;

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var length = await ReadChunkAsync(plaintext, plaintextBuffer, cancellationToken);
                if (length == 0)
                    break;

                if (chunkCount >= uint.MaxValue - 1)
                    throw new IOException("The file is too large for this protection format.");

                var sequence = chunkCount + 1;
                var nonce = CreateChunkNonce(noncePrefix, sequence);
                var aad = CreateChunkAad(header, sequence, checked((uint)length));

                dataAes.Encrypt(
                    nonce,
                    plaintextBuffer.AsSpan(0, length),
                    ciphertextBuffer.AsSpan(0, length),
                    tag,
                    aad);

                await WriteUInt32Async(protectedOutput, checked((uint)length), cancellationToken);
                await protectedOutput.WriteAsync(ciphertextBuffer.AsMemory(0, length), cancellationToken);
                await protectedOutput.WriteAsync(tag, cancellationToken);

                CryptographicOperations.ZeroMemory(plaintextBuffer.AsSpan(0, length));
                CryptographicOperations.ZeroMemory(ciphertextBuffer.AsSpan(0, length));

                chunkCount++;
                totalLength += checked((uint)length);
            }

            var footer = CreateFooter(chunkCount, totalLength);
            var footerTag = new byte[TagLength];
            var footerNonce = CreateChunkNonce(noncePrefix, chunkCount + 1);
            var footerAad = CreateFooterAad(header, footer);

            dataAes.Encrypt(
                footerNonce,
                ReadOnlySpan<byte>.Empty,
                Span<byte>.Empty,
                footerTag,
                footerAad);

            await protectedOutput.WriteAsync(footer, cancellationToken);
            await protectedOutput.WriteAsync(footerTag, cancellationToken);
            await protectedOutput.FlushAsync(cancellationToken);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(salt);
            CryptographicOperations.ZeroMemory(noncePrefix);
            CryptographicOperations.ZeroMemory(wrapNonce);
            CryptographicOperations.ZeroMemory(objectId);
            CryptographicOperations.ZeroMemory(dataKey);
            CryptographicOperations.ZeroMemory(wrappingKey);
            CryptographicOperations.ZeroMemory(plaintextBuffer);
            CryptographicOperations.ZeroMemory(ciphertextBuffer);
            CryptographicOperations.ZeroMemory(tag);
            CryptographicOperations.ZeroMemory(header);
        }
    }

    public async Task DecryptAsync(
        Stream protectedInput,
        Stream plaintextOutput,
        string password,
        CancellationToken cancellationToken = default)
    {
        ValidateStreams(protectedInput, plaintextOutput);
        ArgumentException.ThrowIfNullOrWhiteSpace(password);

        var header = new byte[HeaderLength];
        var plaintextBuffer = new byte[ChunkSize];
        var tag = new byte[TagLength];
        byte[]? wrappingKey = null;
        byte[]? dataKey = null;

        try
        {
            await ReadExactlyAsync(protectedInput, header, cancellationToken);
            ValidateHeader(header);

            var salt = header.AsSpan(SaltOffset, SaltLength).ToArray();
            wrappingKey = DeriveWrappingKey(password, salt);
            CryptographicOperations.ZeroMemory(salt);
            dataKey = new byte[DataKeyLength];

            using (var wrappingAes = new AesGcm(wrappingKey, TagLength))
            {
                wrappingAes.Decrypt(
                    header.AsSpan(WrapNonceOffset, NonceLength),
                    header.AsSpan(WrappedKeyOffset, DataKeyLength),
                    header.AsSpan(WrapTagOffset, TagLength),
                    dataKey,
                    header.AsSpan(0, HeaderPrefixLength));
            }

            var noncePrefix = header.AsSpan(NoncePrefixOffset, NoncePrefixLength).ToArray();
            try
            {
                using var dataAes = new AesGcm(dataKey, TagLength);
                uint chunkCount = 0;
                ulong totalLength = 0;

                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var recordLength = await ReadUInt32Async(protectedInput, cancellationToken);

                    if (recordLength == 0)
                    {
                        var footer = new byte[16];
                        await ReadExactlyAsync(protectedInput, footer.AsMemory(4, 12), cancellationToken);
                        await ReadExactlyAsync(protectedInput, tag, cancellationToken);

                        var expectedCount = BinaryPrimitives.ReadUInt32BigEndian(footer.AsSpan(12, 4));
                        var expectedLength = BinaryPrimitives.ReadUInt64BigEndian(footer.AsSpan(4, 8));

                        if (expectedCount != chunkCount || expectedLength != totalLength)
                            throw new InvalidDataException("The protected file footer does not match its contents.");

                        var footerNonce = CreateChunkNonce(noncePrefix, chunkCount + 1);
                        var footerAad = CreateFooterAad(header, footer);
                        dataAes.Decrypt(
                            footerNonce,
                            ReadOnlySpan<byte>.Empty,
                            tag,
                            Span<byte>.Empty,
                            footerAad);

                        if (protectedInput.ReadByte() != -1)
                            throw new InvalidDataException("Unexpected data follows the protected file footer.");

                        break;
                    }

                    if (recordLength > ChunkSize || chunkCount >= uint.MaxValue - 1)
                        throw new InvalidDataException("The protected file contains an invalid chunk.");

                    var length = checked((int)recordLength);
                    var ciphertext = new byte[length];
                    await ReadExactlyAsync(protectedInput, ciphertext, cancellationToken);
                    await ReadExactlyAsync(protectedInput, tag, cancellationToken);

                    var sequence = chunkCount + 1;
                    var nonce = CreateChunkNonce(noncePrefix, sequence);
                    var aad = CreateChunkAad(header, sequence, recordLength);

                    dataAes.Decrypt(
                        nonce,
                        ciphertext,
                        tag,
                        plaintextBuffer.AsSpan(0, length),
                        aad);

                    await plaintextOutput.WriteAsync(plaintextBuffer.AsMemory(0, length), cancellationToken);
                    CryptographicOperations.ZeroMemory(ciphertext);
                    CryptographicOperations.ZeroMemory(plaintextBuffer.AsSpan(0, length));

                    chunkCount++;
                    totalLength += recordLength;
                    if (totalLength > long.MaxValue)
                        throw new InvalidDataException("The protected file is too large.");
                }
            }
            finally
            {
                CryptographicOperations.ZeroMemory(noncePrefix);
            }

            await plaintextOutput.FlushAsync(cancellationToken);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(header);
            CryptographicOperations.ZeroMemory(plaintextBuffer);
            CryptographicOperations.ZeroMemory(tag);
            if (wrappingKey is not null)
                CryptographicOperations.ZeroMemory(wrappingKey);
            if (dataKey is not null)
                CryptographicOperations.ZeroMemory(dataKey);
        }
    }

    private static void ValidateStreams(Stream input, Stream output)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        if (!input.CanRead)
            throw new ArgumentException("The input stream must be readable.", nameof(input));
        if (!output.CanWrite)
            throw new ArgumentException("The output stream must be writable.", nameof(output));
        if (ReferenceEquals(input, output))
            throw new ArgumentException("Input and output streams must be different.");
    }

    private static byte[] DeriveWrappingKey(string password, byte[] salt)
    {
        var passwordBytes = Encoding.UTF8.GetBytes(password);
        try
        {
            return Rfc2898DeriveBytes.Pbkdf2(
                passwordBytes,
                salt,
                KeyDerivationIterations,
                HashAlgorithmName.SHA256,
                DataKeyLength);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(passwordBytes);
        }
    }

    private static void ValidateHeader(byte[] header)
    {
        if (!header.AsSpan(MagicOffset, Magic.Length).SequenceEqual(Magic))
            throw new InvalidDataException("This is not a KEEPER protected file.");

        var version = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(VersionOffset, 4));
        var chunkSize = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(ChunkSizeOffset, 4));
        if (version != 1 || chunkSize != ChunkSize)
            throw new InvalidDataException("The protected file format version is not supported.");
    }

    private static byte[] CreateChunkNonce(byte[] prefix, uint sequence)
    {
        var nonce = new byte[NonceLength];
        prefix.CopyTo(nonce, 0);
        BinaryPrimitives.WriteUInt32BigEndian(nonce.AsSpan(NoncePrefixLength, 4), sequence);
        return nonce;
    }

    private static byte[] CreateChunkAad(byte[] header, uint sequence, uint length)
    {
        var aad = new byte[HeaderLength + 8];
        header.CopyTo(aad, 0);
        BinaryPrimitives.WriteUInt32BigEndian(aad.AsSpan(HeaderLength, 4), sequence);
        BinaryPrimitives.WriteUInt32BigEndian(aad.AsSpan(HeaderLength + 4, 4), length);
        return aad;
    }

    private static byte[] CreateFooter(uint chunkCount, ulong totalLength)
    {
        var footer = new byte[16];
        BinaryPrimitives.WriteUInt64BigEndian(footer.AsSpan(4, 8), totalLength);
        BinaryPrimitives.WriteUInt32BigEndian(footer.AsSpan(12, 4), chunkCount);
        return footer;
    }

    private static byte[] CreateFooterAad(byte[] header, byte[] footer)
    {
        var aad = new byte[HeaderLength + footer.Length];
        header.CopyTo(aad, 0);
        footer.CopyTo(aad, HeaderLength);
        return aad;
    }

    private static async Task<int> ReadChunkAsync(
        Stream input,
        byte[] buffer,
        CancellationToken cancellationToken)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await input.ReadAsync(
                buffer.AsMemory(offset, buffer.Length - offset),
                cancellationToken);
            if (read == 0)
                break;
            offset += read;
        }

        return offset;
    }

    private static async Task ReadExactlyAsync(
        Stream input,
        byte[] buffer,
        CancellationToken cancellationToken) =>
        await ReadExactlyAsync(input, buffer.AsMemory(), cancellationToken);

    private static async Task ReadExactlyAsync(
        Stream input,
        Memory<byte> buffer,
        CancellationToken cancellationToken)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await input.ReadAsync(buffer[offset..], cancellationToken);
            if (read == 0)
                throw new EndOfStreamException("The protected file is incomplete.");
            offset += read;
        }
    }

    private static async Task<uint> ReadUInt32Async(
        Stream input,
        CancellationToken cancellationToken)
    {
        var bytes = new byte[4];
        await ReadExactlyAsync(input, bytes, cancellationToken);
        return BinaryPrimitives.ReadUInt32BigEndian(bytes);
    }

    private static async Task WriteUInt32Async(
        Stream output,
        uint value,
        CancellationToken cancellationToken)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        await output.WriteAsync(bytes, cancellationToken);
    }
}
