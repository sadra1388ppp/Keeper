using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Keeper.Core.Format;

internal static class KeeperFormat
{
    internal static readonly byte[] Magic = Encoding.ASCII.GetBytes("KEEPER01");
    internal const int HeaderLength = 40;
    internal const int SaltLength = 16;
    internal const int NoncePrefixLength = 8;
    internal const int TagLength = 16;
    internal const int ChunkSize = 1024 * 1024;
    internal const int ManifestLimit = 64 * 1024;
    internal const int Iterations = 600_000;

    internal sealed record Header(byte[] Bytes, byte[] Salt, byte[] NoncePrefix);

    internal static byte[] CreateHeader(byte[] salt, byte[] noncePrefix)
    {
        if (salt.Length != SaltLength || noncePrefix.Length != NoncePrefixLength)
            throw new ArgumentException("Invalid header parameters.");

        var bytes = new byte[HeaderLength];
        Magic.CopyTo(bytes, 0);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(8, 4), Iterations);
        salt.CopyTo(bytes, 12);
        noncePrefix.CopyTo(bytes, 28);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(36, 4), ChunkSize);
        return bytes;
    }

    internal static Header ParseHeader(byte[] bytes)
    {
        if (bytes.Length != HeaderLength || !bytes.AsSpan(0, Magic.Length).SequenceEqual(Magic))
            throw new InvalidDataException("This is not a valid Keeper package.");

        var iterations = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(8, 4));
        var chunkSize = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(36, 4));

        // Version 1 intentionally accepts only its fixed parameters. This avoids
        // attacker-controlled KDF work factors and incompatible chunk layouts.
        if (iterations != Iterations || chunkSize != ChunkSize)
            throw new InvalidDataException("Unsupported Keeper package parameters.");

        return new Header(
            bytes,
            bytes.AsSpan(12, SaltLength).ToArray(),
            bytes.AsSpan(28, NoncePrefixLength).ToArray());
    }

    internal static byte[] CreateNonce(byte[] prefix, uint sequence)
    {
        var nonce = new byte[12];
        prefix.CopyTo(nonce, 0);
        BinaryPrimitives.WriteUInt32BigEndian(nonce.AsSpan(8, 4), sequence);
        return nonce;
    }

    internal static byte[] CreateRecordAad(byte[] header, uint sequence, uint length)
    {
        var aad = new byte[HeaderLength + 8];
        header.CopyTo(aad, 0);
        BinaryPrimitives.WriteUInt32BigEndian(aad.AsSpan(HeaderLength, 4), sequence);
        BinaryPrimitives.WriteUInt32BigEndian(aad.AsSpan(HeaderLength + 4, 4), length);
        return aad;
    }

    internal static byte[] CreateFooter(uint chunkCount, ulong totalLength)
    {
        var footer = new byte[16];
        BinaryPrimitives.WriteUInt32BigEndian(footer.AsSpan(0, 4), 0);
        BinaryPrimitives.WriteUInt64BigEndian(footer.AsSpan(4, 8), totalLength);
        BinaryPrimitives.WriteUInt32BigEndian(footer.AsSpan(12, 4), chunkCount);
        return footer;
    }

    internal static byte[] CreateFooterAad(byte[] header, byte[] footer)
    {
        var aad = new byte[HeaderLength + footer.Length];
        header.CopyTo(aad, 0);
        footer.CopyTo(aad, HeaderLength);
        return aad;
    }

    internal static async Task ReadExactlyAsync(Stream stream, byte[] buffer, CancellationToken cancellationToken)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), cancellationToken);
            if (read == 0)
                throw new EndOfStreamException("The Keeper package is incomplete.");
            offset += read;
        }
    }

    internal static async Task<uint> ReadUInt32Async(Stream stream, CancellationToken cancellationToken)
    {
        var bytes = new byte[4];
        await ReadExactlyAsync(stream, bytes, cancellationToken);
        return BinaryPrimitives.ReadUInt32BigEndian(bytes);
    }

    internal static void ValidateOriginalFileName(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName) ||
            fileName is "." or ".." ||
            !string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal) ||
            fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            fileName.Contains('/') || fileName.Contains('\\'))
        {
            throw new InvalidDataException("The package contains an invalid original file name.");
        }

        var stem = fileName.Split('.')[0];
        if (new[] { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" }
            .Contains(stem, StringComparer.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("The package contains a reserved file name.");
        }
    }
}
