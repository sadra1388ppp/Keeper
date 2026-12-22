using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using Keeper.Core.Format;
using Keeper.Core.Models;

namespace Keeper.Core.Services;

public sealed class FileDecryptor
{
    public async Task<DecryptionResult> DecryptAsync(
        string encryptedPath,
        string outputDirectory,
        string password,
        IProgress<TransferProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(encryptedPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(password);

        if (!File.Exists(encryptedPath))
            throw new FileNotFoundException("The Keeper package was not found.", encryptedPath);

        Directory.CreateDirectory(outputDirectory);
        var packageLength = new FileInfo(encryptedPath).Length;

        await using var input = new FileStream(
            encryptedPath, FileMode.Open, FileAccess.Read, FileShare.Read,
            KeeperFormat.ChunkSize, FileOptions.Asynchronous | FileOptions.SequentialScan);

        var headerBytes = new byte[KeeperFormat.HeaderLength];
        await KeeperFormat.ReadExactlyAsync(input, headerBytes, cancellationToken);
        var header = KeeperFormat.ParseHeader(headerBytes);
        var key = PasswordKeyDerivation.Derive(password, header.Salt);

        string? temporaryPath = null;
        var plainBuffer = Array.Empty<byte>();
        var manifest = Array.Empty<byte>();
        try
        {
            using var aes = new AesGcm(key, KeeperFormat.TagLength);

            var manifestLength = await KeeperFormat.ReadUInt32Async(input, cancellationToken);
            if (manifestLength == 0 || manifestLength > KeeperFormat.ManifestLimit)
                throw new InvalidDataException("The Keeper package metadata is invalid.");

            var manifestCipher = new byte[checked((int)manifestLength)];
            var manifestTag = new byte[KeeperFormat.TagLength];
            await KeeperFormat.ReadExactlyAsync(input, manifestCipher, cancellationToken);
            await KeeperFormat.ReadExactlyAsync(input, manifestTag, cancellationToken);

            manifest = new byte[checked((int)manifestLength)];
            aes.Decrypt(
                KeeperFormat.CreateNonce(header.NoncePrefix, 0),
                manifestCipher,
                manifestTag,
                manifest,
                KeeperFormat.CreateRecordAad(header.Bytes, 0, manifestLength));

            var metadata = JsonSerializer.Deserialize<PackageMetadata>(manifest)
                ?? throw new InvalidDataException("The Keeper package metadata is invalid.");
            KeeperFormat.ValidateOriginalFileName(metadata.OriginalFileName);
            if (metadata.EntryType is not ("File" or "FolderArchive"))
                throw new InvalidDataException("This Keeper package contains an unsupported entry type.");

            var outputPath = GetUniquePath(Path.Combine(outputDirectory, metadata.OriginalFileName));
            temporaryPath = outputPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            await using var output = new FileStream(
                temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                KeeperFormat.ChunkSize, FileOptions.Asynchronous | FileOptions.SequentialScan);

            plainBuffer = new byte[KeeperFormat.ChunkSize];
            var tag = new byte[KeeperFormat.TagLength];
            uint chunkCount = 0;
            ulong totalLength = 0;

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var recordLength = await KeeperFormat.ReadUInt32Async(input, cancellationToken);

                if (recordLength == 0)
                {
                    var footerTail = new byte[12];
                    await KeeperFormat.ReadExactlyAsync(input, footerTail, cancellationToken);
                    var footer = new byte[16];
                    footerTail.CopyTo(footer, 4);
                    var footerAad = KeeperFormat.CreateFooterAad(header.Bytes, footer);
                    await KeeperFormat.ReadExactlyAsync(input, tag, cancellationToken);

                    var footerCount = BinaryPrimitives.ReadUInt32BigEndian(footer.AsSpan(12, 4));
                    var footerLength = BinaryPrimitives.ReadUInt64BigEndian(footer.AsSpan(4, 8));
                    if (footerCount != chunkCount || footerLength != totalLength)
                        throw new InvalidDataException("The Keeper package footer does not match its contents.");

                    aes.Decrypt(
                        KeeperFormat.CreateNonce(header.NoncePrefix, chunkCount + 1),
                        ReadOnlySpan<byte>.Empty,
                        tag,
                        Span<byte>.Empty,
                        footerAad);

                    if (input.ReadByte() != -1)
                        throw new InvalidDataException("Unexpected data was found after the Keeper package footer.");

                    break;
                }

                if (recordLength > KeeperFormat.ChunkSize || chunkCount >= uint.MaxValue - 1)
                    throw new InvalidDataException("The Keeper package contains an invalid data block.");

                var sequence = chunkCount + 1;
                var length = checked((int)recordLength);
                var encryptedChunk = new byte[length];
                await KeeperFormat.ReadExactlyAsync(input, encryptedChunk, cancellationToken);
                await KeeperFormat.ReadExactlyAsync(input, tag, cancellationToken);

                aes.Decrypt(
                    KeeperFormat.CreateNonce(header.NoncePrefix, sequence),
                    encryptedChunk,
                    tag,
                    plainBuffer.AsSpan(0, length),
                    KeeperFormat.CreateRecordAad(header.Bytes, sequence, recordLength));

                await output.WriteAsync(plainBuffer.AsMemory(0, length), cancellationToken);
                CryptographicOperations.ZeroMemory(plainBuffer.AsSpan(0, length));
                chunkCount++;
                totalLength += recordLength;
                if (totalLength > long.MaxValue)
                    throw new InvalidDataException("The decrypted file is too large.");

                progress?.Report(new TransferProgress(
                    Math.Clamp(input.Position, 0, packageLength),
                    packageLength,
                    "Decrypting"));
            }

            await output.FlushAsync(cancellationToken);
            output.Flush(flushToDisk: true);
            await output.DisposeAsync();
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporaryPath, outputPath);
            temporaryPath = null;
            progress?.Report(new TransferProgress(packageLength, packageLength, "Decrypted"));
            return new DecryptionResult(metadata.OriginalFileName, outputPath, checked((long)totalLength), metadata.EntryType);
        }
        catch (CryptographicException ex)
        {
            throw new CryptographicException("The password is incorrect or the Keeper package has been modified.", ex);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(plainBuffer);
            CryptographicOperations.ZeroMemory(manifest);
            if (temporaryPath is not null)
            {
                try { if (File.Exists(temporaryPath)) File.Delete(temporaryPath); }
                catch { /* Best-effort cleanup; the app cleans its temp directory on next start. */ }
            }
        }
    }

    private static string GetUniquePath(string path)
    {
        if (!File.Exists(path))
            return path;

        var directory = Path.GetDirectoryName(path)!;
        var name = Path.GetFileNameWithoutExtension(path);
        var extension = Path.GetExtension(path);

        for (var index = 1; index < 10_000; index++)
        {
            var candidate = Path.Combine(directory, name + " (" + index + ")" + extension);
            if (!File.Exists(candidate))
                return candidate;
        }

        throw new IOException("A unique output file name could not be created.");
    }
}
