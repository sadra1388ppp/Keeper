using System.Security.Cryptography;
using System.Text.Json;
using Keeper.Core.Format;
using Keeper.Core.Models;

namespace Keeper.Core.Services;

public sealed class FileEncryptor
{
    public async Task EncryptAsync(
        string sourcePath,
        string destinationPath,
        string password,
        IProgress<TransferProgress>? progress = null,
        CancellationToken cancellationToken = default,
        string? originalFileName = null,
        string entryType = "File")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(password);

        if (!File.Exists(sourcePath))
            throw new FileNotFoundException("The source file was not found.", sourcePath);

        var sourceFullPath = Path.GetFullPath(sourcePath);
        var destinationFullPath = Path.GetFullPath(destinationPath);
        if (string.Equals(sourceFullPath, destinationFullPath, StringComparison.OrdinalIgnoreCase))
            throw new IOException("The source and destination paths must be different.");

        var destinationDirectory = Path.GetDirectoryName(destinationFullPath)
            ?? throw new IOException("The destination folder is invalid.");
        Directory.CreateDirectory(destinationDirectory);

        if (File.Exists(destinationFullPath))
            throw new IOException("A file with that name already exists.");

        var temporaryPath = destinationFullPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var totalBytes = new FileInfo(sourceFullPath).Length;
        var salt = RandomNumberGenerator.GetBytes(KeeperFormat.SaltLength);
        var noncePrefix = RandomNumberGenerator.GetBytes(KeeperFormat.NoncePrefixLength);
        var header = KeeperFormat.CreateHeader(salt, noncePrefix);
        var key = PasswordKeyDerivation.Derive(password, salt);
        var plainBuffer = Array.Empty<byte>();
        var cipherBuffer = Array.Empty<byte>();
        var manifest = Array.Empty<byte>();

        try
        {
            await using var input = new FileStream(
                sourceFullPath, FileMode.Open, FileAccess.Read, FileShare.Read,
                KeeperFormat.ChunkSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
            await using var output = new FileStream(
                temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                KeeperFormat.ChunkSize, FileOptions.Asynchronous | FileOptions.SequentialScan);

            using var aes = new AesGcm(key, KeeperFormat.TagLength);
            await output.WriteAsync(header, cancellationToken);

            if (entryType is not ("File" or "FolderArchive"))
                throw new ArgumentException("Unsupported Keeper package entry type.", nameof(entryType));

            var storedFileName = originalFileName ?? Path.GetFileName(sourceFullPath);
            KeeperFormat.ValidateOriginalFileName(storedFileName);
            var metadata = new PackageMetadata
            {
                OriginalFileName = storedFileName,
                EntryType = entryType
            };
            manifest = JsonSerializer.SerializeToUtf8Bytes(metadata);
            var manifestCipher = new byte[manifest.Length];
            var manifestTag = new byte[KeeperFormat.TagLength];
            aes.Encrypt(
                KeeperFormat.CreateNonce(noncePrefix, 0),
                manifest,
                manifestCipher,
                manifestTag,
                KeeperFormat.CreateRecordAad(header, 0, checked((uint)manifest.Length)));

            await WriteUInt32Async(output, checked((uint)manifest.Length), cancellationToken);
            await output.WriteAsync(manifestCipher, cancellationToken);
            await output.WriteAsync(manifestTag, cancellationToken);
            CryptographicOperations.ZeroMemory(manifest);
            manifest = Array.Empty<byte>();

            plainBuffer = new byte[KeeperFormat.ChunkSize];
            cipherBuffer = new byte[KeeperFormat.ChunkSize];
            var tag = new byte[KeeperFormat.TagLength];
            uint chunkCount = 0;
            ulong totalProcessed = 0;

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var length = await ReadChunkAsync(input, plainBuffer, cancellationToken);
                if (length == 0)
                    break;

                if (chunkCount >= uint.MaxValue - 1)
                    throw new IOException("The file is too large for Keeper format version 1.");

                var sequence = chunkCount + 1;
                aes.Encrypt(
                    KeeperFormat.CreateNonce(noncePrefix, sequence),
                    plainBuffer.AsSpan(0, length),
                    cipherBuffer.AsSpan(0, length),
                    tag,
                    KeeperFormat.CreateRecordAad(header, sequence, checked((uint)length)));

                await WriteUInt32Async(output, checked((uint)length), cancellationToken);
                await output.WriteAsync(cipherBuffer.AsMemory(0, length), cancellationToken);
                await output.WriteAsync(tag, cancellationToken);

                CryptographicOperations.ZeroMemory(plainBuffer.AsSpan(0, length));
                chunkCount++;
                totalProcessed += checked((ulong)length);
                progress?.Report(new TransferProgress(
                    checked((long)Math.Min(totalProcessed, (ulong)long.MaxValue)),
                    totalBytes,
                    "Encrypting"));
            }

            var footer = KeeperFormat.CreateFooter(chunkCount, totalProcessed);
            var footerTag = new byte[KeeperFormat.TagLength];
            aes.Encrypt(
                KeeperFormat.CreateNonce(noncePrefix, chunkCount + 1),
                ReadOnlySpan<byte>.Empty,
                Span<byte>.Empty,
                footerTag,
                KeeperFormat.CreateFooterAad(header, footer));

            await output.WriteAsync(footer, cancellationToken);
            await output.WriteAsync(footerTag, cancellationToken);
            await output.FlushAsync(cancellationToken);
            output.Flush(flushToDisk: true);
            await output.DisposeAsync();

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporaryPath, destinationFullPath);
            progress?.Report(new TransferProgress(totalBytes, totalBytes, "Encrypted"));
        }
        catch
        {
            TryDelete(temporaryPath);
            throw;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(plainBuffer);
            CryptographicOperations.ZeroMemory(cipherBuffer);
            CryptographicOperations.ZeroMemory(manifest);
        }
    }

    private static async Task<int> ReadChunkAsync(Stream input, byte[] buffer, CancellationToken cancellationToken)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await input.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), cancellationToken);
            if (read == 0)
                break;
            offset += read;
        }
        return offset;
    }

    private static async Task WriteUInt32Async(Stream stream, uint value, CancellationToken cancellationToken)
    {
        var bytes = new byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        await stream.WriteAsync(bytes, cancellationToken);
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch { /* A later startup cleanup can remove a leftover temporary file. */ }
    }
}
