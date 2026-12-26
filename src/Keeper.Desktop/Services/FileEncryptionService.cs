using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Keeper.Desktop.Services;

public sealed record FileEncryptionProgress(long BytesProcessed, long TotalBytes)
{
    public double Percentage => TotalBytes <= 0
        ? 0
        : Math.Clamp(BytesProcessed * 100d / TotalBytes, 0d, 100d);
}

public sealed record FileEncryptionResult(
    string OutputPath,
    string OriginalFileName,
    long BytesProcessed);

/// <summary>
/// Authenticated, streaming file encryption for KEEPER's .keeperenc format.
/// Version 1 uses PBKDF2-HMAC-SHA256 and independently authenticated AES-256-GCM records.
/// </summary>
public sealed class FileEncryptionService
{
    private static readonly byte[] Magic = Encoding.ASCII.GetBytes("KPRF0001");
    private const int Pbkdf2Iterations = 600_000;
    private const int SaltSize = 16;
    private const int NoncePrefixSize = 8;
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private const int KeySize = 32;
    private const int HeaderSize = 8 + 4 + SaltSize + NoncePrefixSize;
    private const int RecordHeaderSize = 1 + 4 + 4;
    private const int MaxMetadataSize = 64 * 1024;
    public const int ChunkSizeBytes = 4 * 1024 * 1024;

    private const byte MetadataRecord = 0x01;
    private const byte DataRecord = 0x02;
    private const byte FinalRecord = 0xFF;

    private sealed record FileMetadata(string OriginalFileName, long OriginalLength);
    private sealed record RecordHeader(byte Type, uint Index, uint PlaintextLength);

    public async Task<FileEncryptionResult> EncryptAsync(
        string inputPath,
        string outputPath,
        string password,
        IProgress<FileEncryptionProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidatePassword(password);
        string source = Path.GetFullPath(RequirePath(inputPath, nameof(inputPath)));
        string destination = Path.GetFullPath(RequirePath(outputPath, nameof(outputPath)));

        if (PathsEqual(source, destination))
            throw new IOException("The encrypted output cannot replace the original file.");
        if (!File.Exists(source))
            throw new FileNotFoundException("The source file could not be found.", source);
        EnsureOutputDirectoryExists(destination);
        if (File.Exists(destination))
            throw new IOException("The output file already exists. Choose a different name.");

        string originalFileName = Path.GetFileName(source);
        if (string.IsNullOrWhiteSpace(originalFileName))
            throw new IOException("The source file name is not valid.");

        string? temporaryPath = null;
        byte[] passwordBytes = Encoding.UTF8.GetBytes(password);
        byte[]? key = null;
        byte[] buffer = new byte[ChunkSizeBytes];

        try
        {
            await using var input = new FileStream(
                source, FileMode.Open, FileAccess.Read, FileShare.Read,
                128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);

            long sourceLength = input.Length;
            DateTime sourceWriteTimeUtc = File.GetLastWriteTimeUtc(source);
            var metadata = new FileMetadata(originalFileName, sourceLength);
            byte[] metadataBytes = JsonSerializer.SerializeToUtf8Bytes(metadata);
            if (metadataBytes.Length is 0 or > MaxMetadataSize)
                throw new IOException("The source file metadata is too large to encrypt.");

            byte[] salt = RandomNumberGenerator.GetBytes(SaltSize);
            byte[] noncePrefix = RandomNumberGenerator.GetBytes(NoncePrefixSize);
            byte[] header = BuildFileHeader(salt, noncePrefix);
            key = Rfc2898DeriveBytes.Pbkdf2(
                passwordBytes, salt, Pbkdf2Iterations, HashAlgorithmName.SHA256, KeySize);

            temporaryPath = CreateTemporaryPath(destination);
            long processed = 0;
            ulong chunkCount = 0;
            uint nextRecordIndex = 1;

            using var aes = new AesGcm(key, TagSize);
            await using (var output = new FileStream(
                temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                await output.WriteAsync(header, cancellationToken);
                await WriteEncryptedRecordAsync(
                    output, aes, header, noncePrefix, MetadataRecord, 0, metadataBytes, cancellationToken);

                CryptographicOperations.ZeroMemory(metadataBytes);
                progress?.Report(new FileEncryptionProgress(0, sourceLength));

                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    int bytesRead = await ReadChunkAsync(input, buffer, cancellationToken);
                    if (bytesRead == 0)
                        break;

                    if (nextRecordIndex == uint.MaxValue)
                        throw new IOException("The file contains too many encryption records.");

                    byte[] chunk = buffer.AsSpan(0, bytesRead).ToArray();
                    try
                    {
                        await WriteEncryptedRecordAsync(
                            output, aes, header, noncePrefix,
                            DataRecord, nextRecordIndex, chunk, cancellationToken);
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(chunk);
                    }

                    nextRecordIndex++;
                    chunkCount++;
                    processed = checked(processed + bytesRead);
                    progress?.Report(new FileEncryptionProgress(processed, sourceLength));
                }

                if (processed != sourceLength ||
                    input.Length != sourceLength ||
                    File.GetLastWriteTimeUtc(source) != sourceWriteTimeUtc)
                {
                    throw new IOException("The source file changed while it was being encrypted.");
                }

                byte[] finalPayload = new byte[16];
                BinaryPrimitives.WriteInt64BigEndian(finalPayload.AsSpan(0, 8), processed);
                BinaryPrimitives.WriteUInt64BigEndian(finalPayload.AsSpan(8, 8), chunkCount);
                await WriteEncryptedRecordAsync(
                    output, aes, header, noncePrefix,
                    FinalRecord, nextRecordIndex, finalPayload, cancellationToken);
                CryptographicOperations.ZeroMemory(finalPayload);

                await output.FlushAsync(cancellationToken);
                output.Flush(flushToDisk: true);
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporaryPath, destination, overwrite: false);
            temporaryPath = null;
            progress?.Report(new FileEncryptionProgress(sourceLength, sourceLength));

            return new FileEncryptionResult(destination, originalFileName, processed);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(passwordBytes);
            CryptographicOperations.ZeroMemory(buffer);
            if (key is not null)
                CryptographicOperations.ZeroMemory(key);
            DeleteTemporaryFile(temporaryPath);
        }
    }

    /// <summary>
    /// Decrypts a .keeperenc file into the selected existing folder.
    /// The original filename is restored from authenticated, encrypted metadata.
    /// No final output file appears until every record and the final marker authenticate.
    /// </summary>
    public async Task<FileEncryptionResult> DecryptAsync(
        string inputPath,
        string outputDirectory,
        string password,
        IProgress<FileEncryptionProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidatePassword(password);
        string source = Path.GetFullPath(RequirePath(inputPath, nameof(inputPath)));
        string destinationDirectory = Path.GetFullPath(RequirePath(outputDirectory, nameof(outputDirectory)));

        if (!File.Exists(source))
            throw new FileNotFoundException("The encrypted file could not be found.", source);
        if (!Directory.Exists(destinationDirectory))
            throw new DirectoryNotFoundException("Choose an existing output folder.");

        string? temporaryPath = null;
        byte[] passwordBytes = Encoding.UTF8.GetBytes(password);
        byte[]? key = null;

        try
        {
            await using var input = new FileStream(
                source, FileMode.Open, FileAccess.Read, FileShare.Read,
                128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);

            long encryptedSourceLength = input.Length;
            DateTime encryptedSourceWriteTimeUtc = File.GetLastWriteTimeUtc(source);
            byte[] header = new byte[HeaderSize];
            await ReadExactlyAsync(input, header, cancellationToken);
            if (!header.AsSpan(0, Magic.Length).SequenceEqual(Magic))
                throw new InvalidDataException("This is not a supported KEEPER encrypted file.");

            uint chunkSize = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(Magic.Length, 4));
            if (chunkSize != ChunkSizeBytes)
                throw new InvalidDataException("The encrypted file uses an unsupported chunk size.");

            int saltOffset = Magic.Length + 4;
            byte[] salt = header.AsSpan(saltOffset, SaltSize).ToArray();
            byte[] noncePrefix = header.AsSpan(saltOffset + SaltSize, NoncePrefixSize).ToArray();
            key = Rfc2898DeriveBytes.Pbkdf2(
                passwordBytes, salt, Pbkdf2Iterations, HashAlgorithmName.SHA256, KeySize);

            using var aes = new AesGcm(key, TagSize);
            RecordHeader? metadataRecord = await ReadNextRecordHeaderAsync(input, cancellationToken);
            if (metadataRecord is null ||
                metadataRecord.Type != MetadataRecord ||
                metadataRecord.Index != 0 ||
                metadataRecord.PlaintextLength is 0 or > MaxMetadataSize)
            {
                throw new InvalidDataException("The encrypted file metadata is missing or invalid.");
            }

            byte[] metadataBytes = await DecryptRecordAsync(
                input, aes, header, noncePrefix, metadataRecord, cancellationToken);
            FileMetadata metadata;
            try
            {
                metadata = JsonSerializer.Deserialize<FileMetadata>(metadataBytes)
                           ?? throw new InvalidDataException("The encrypted file metadata is invalid.");
            }
            catch (JsonException exception)
            {
                throw new InvalidDataException("The encrypted file metadata is invalid.", exception);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(metadataBytes);
            }

            ValidateOriginalFileName(metadata.OriginalFileName);
            if (metadata.OriginalLength < 0)
                throw new InvalidDataException("The encrypted file contains an invalid original length.");

            string outputPath = Path.GetFullPath(Path.Combine(
                destinationDirectory, metadata.OriginalFileName));
            if (!PathsEqual(Path.GetDirectoryName(outputPath)!, destinationDirectory))
                throw new InvalidDataException("The encrypted file contains an unsafe output filename.");
            if (File.Exists(outputPath))
                throw new IOException(
                    $"A file named '{metadata.OriginalFileName}' already exists in the selected folder. Choose another folder.");

            temporaryPath = CreateHiddenTemporaryFile(outputPath);
            long processed = 0;
            ulong chunkCount = 0;
            uint expectedRecordIndex = 1;
            int previousChunkLength = ChunkSizeBytes;
            bool completed = false;

            progress?.Report(new FileEncryptionProgress(0, metadata.OriginalLength));

            await using (var output = new FileStream(
                temporaryPath, FileMode.Open, FileAccess.Write, FileShare.None,
                128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                while (!completed)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    RecordHeader? record = await ReadNextRecordHeaderAsync(input, cancellationToken);
                    if (record is null)
                        throw new InvalidDataException("The encrypted file is incomplete: its final authentication record is missing.");

                    if (record.Index != expectedRecordIndex)
                        throw new InvalidDataException("The encrypted file contains records in an invalid order.");

                    if (record.Type == DataRecord)
                    {
                        if (previousChunkLength != ChunkSizeBytes ||
                            record.PlaintextLength is 0 or > ChunkSizeBytes ||
                            expectedRecordIndex == uint.MaxValue)
                        {
                            throw new InvalidDataException("The encrypted file contains an invalid data record.");
                        }

                        byte[] plaintext = await DecryptRecordAsync(
                            input, aes, header, noncePrefix, record, cancellationToken);
                        try
                        {
                            processed = checked(processed + plaintext.Length);
                            if (processed > metadata.OriginalLength)
                                throw new InvalidDataException("The decrypted data is longer than the original file.");

                            await output.WriteAsync(plaintext, cancellationToken);
                            previousChunkLength = plaintext.Length;
                        }
                        finally
                        {
                            CryptographicOperations.ZeroMemory(plaintext);
                        }

                        chunkCount++;
                        expectedRecordIndex++;
                        progress?.Report(new FileEncryptionProgress(processed, metadata.OriginalLength));
                        continue;
                    }

                    if (record.Type != FinalRecord || record.PlaintextLength != 16)
                        throw new InvalidDataException("The encrypted file contains an unknown record.");

                    byte[] finalPayload = await DecryptRecordAsync(
                        input, aes, header, noncePrefix, record, cancellationToken);
                    try
                    {
                        long declaredLength = BinaryPrimitives.ReadInt64BigEndian(finalPayload.AsSpan(0, 8));
                        ulong declaredChunkCount = BinaryPrimitives.ReadUInt64BigEndian(finalPayload.AsSpan(8, 8));
                        if (declaredLength != processed ||
                            declaredLength != metadata.OriginalLength ||
                            declaredChunkCount != chunkCount)
                        {
                            throw new InvalidDataException("The encrypted file is incomplete or inconsistent.");
                        }
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(finalPayload);
                    }

                    byte[] trailingByte = new byte[1];
                    if (await input.ReadAsync(trailingByte, cancellationToken) != 0)
                        throw new InvalidDataException("The encrypted file contains unexpected trailing data.");

                    if (input.Length != encryptedSourceLength ||
                        File.GetLastWriteTimeUtc(source) != encryptedSourceWriteTimeUtc)
                    {
                        throw new InvalidDataException("The encrypted source file changed during decryption.");
                    }

                    completed = true;
                }

                await output.FlushAsync(cancellationToken);
                output.Flush(flushToDisk: true);
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.SetAttributes(temporaryPath, FileAttributes.Normal);
            File.Move(temporaryPath, outputPath, overwrite: false);
            temporaryPath = null;
            progress?.Report(new FileEncryptionProgress(metadata.OriginalLength, metadata.OriginalLength));

            return new FileEncryptionResult(outputPath, metadata.OriginalFileName, processed);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(passwordBytes);
            if (key is not null)
                CryptographicOperations.ZeroMemory(key);
            DeleteTemporaryFile(temporaryPath);
        }
    }

    private static byte[] BuildFileHeader(byte[] salt, byte[] noncePrefix)
    {
        byte[] header = new byte[HeaderSize];
        Magic.CopyTo(header, 0);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(Magic.Length, 4), ChunkSizeBytes);
        salt.CopyTo(header, Magic.Length + 4);
        noncePrefix.CopyTo(header, Magic.Length + 4 + SaltSize);
        return header;
    }

    private static async Task WriteEncryptedRecordAsync(
        FileStream output,
        AesGcm aes,
        byte[] fileHeader,
        byte[] noncePrefix,
        byte recordType,
        uint recordIndex,
        byte[] plaintext,
        CancellationToken cancellationToken)
    {
        byte[] recordHeader = BuildRecordHeader(recordType, recordIndex, checked((uint)plaintext.Length));
        byte[] ciphertext = new byte[plaintext.Length];
        byte[] tag = new byte[TagSize];
        byte[] nonce = BuildNonce(noncePrefix, recordIndex);
        byte[] associatedData = BuildAssociatedData(fileHeader, recordHeader);

        try
        {
            aes.Encrypt(nonce, plaintext, ciphertext, tag, associatedData);
            await output.WriteAsync(recordHeader, cancellationToken);
            await output.WriteAsync(ciphertext, cancellationToken);
            await output.WriteAsync(tag, cancellationToken);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(ciphertext);
            CryptographicOperations.ZeroMemory(nonce);
            CryptographicOperations.ZeroMemory(associatedData);
            CryptographicOperations.ZeroMemory(tag);
        }
    }

    private static async Task<byte[]> DecryptRecordAsync(
        FileStream input,
        AesGcm aes,
        byte[] fileHeader,
        byte[] noncePrefix,
        RecordHeader record,
        CancellationToken cancellationToken)
    {
        int length = checked((int)record.PlaintextLength);
        byte[] ciphertext = new byte[length];
        byte[] tag = new byte[TagSize];
        byte[] plaintext = new byte[length];
        byte[] recordHeader = BuildRecordHeader(record.Type, record.Index, record.PlaintextLength);
        byte[] nonce = BuildNonce(noncePrefix, record.Index);
        byte[] associatedData = BuildAssociatedData(fileHeader, recordHeader);

        try
        {
            await ReadExactlyAsync(input, ciphertext, cancellationToken);
            await ReadExactlyAsync(input, tag, cancellationToken);
            aes.Decrypt(nonce, ciphertext, tag, plaintext, associatedData);
            return plaintext;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(plaintext);
            throw;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(ciphertext);
            CryptographicOperations.ZeroMemory(tag);
            CryptographicOperations.ZeroMemory(nonce);
            CryptographicOperations.ZeroMemory(associatedData);
        }
    }

    private static byte[] BuildRecordHeader(byte type, uint index, uint plaintextLength)
    {
        byte[] result = new byte[RecordHeaderSize];
        result[0] = type;
        BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(1, 4), index);
        BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(5, 4), plaintextLength);
        return result;
    }

    private static byte[] BuildNonce(byte[] prefix, uint index)
    {
        byte[] nonce = new byte[NonceSize];
        prefix.CopyTo(nonce, 0);
        BinaryPrimitives.WriteUInt32BigEndian(nonce.AsSpan(NoncePrefixSize, 4), index);
        return nonce;
    }

    private static byte[] BuildAssociatedData(byte[] fileHeader, byte[] recordHeader)
    {
        byte[] associatedData = new byte[fileHeader.Length + recordHeader.Length];
        fileHeader.CopyTo(associatedData, 0);
        recordHeader.CopyTo(associatedData, fileHeader.Length);
        return associatedData;
    }

    private static async Task<RecordHeader?> ReadNextRecordHeaderAsync(
        FileStream input,
        CancellationToken cancellationToken)
    {
        byte[] bytes = new byte[RecordHeaderSize];
        int firstRead = await input.ReadAsync(bytes.AsMemory(0, 1), cancellationToken);
        if (firstRead == 0)
            return null;

        await ReadExactlyAsync(input, bytes.AsMemory(1), cancellationToken);
        uint index = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(1, 4));
        uint length = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(5, 4));
        return new RecordHeader(bytes[0], index, length);
    }

    private static async Task<int> ReadChunkAsync(
        FileStream input,
        byte[] buffer,
        CancellationToken cancellationToken)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            int read = await input.ReadAsync(buffer.AsMemory(total), cancellationToken);
            if (read == 0)
                break;
            total += read;
        }

        return total;
    }

    private static async Task ReadExactlyAsync(
        Stream stream,
        byte[] buffer,
        CancellationToken cancellationToken) =>
        await ReadExactlyAsync(stream, buffer.AsMemory(), cancellationToken);

    private static async Task ReadExactlyAsync(
        Stream stream,
        Memory<byte> buffer,
        CancellationToken cancellationToken)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer[total..], cancellationToken);
            if (read == 0)
                throw new InvalidDataException("The encrypted file ended unexpectedly.");
            total += read;
        }
    }

    private static string CreateHiddenTemporaryFile(string destinationPath)
    {
        string temporaryPath = CreateTemporaryPath(destinationPath);

        try
        {
            using (new FileStream(
                       temporaryPath,
                       FileMode.CreateNew,
                       FileAccess.Write,
                       FileShare.None,
                       4096,
                       FileOptions.WriteThrough))
            {
                // Mark the empty temporary file hidden before any plaintext is written.
                File.SetAttributes(temporaryPath, FileAttributes.Hidden);
            }

            return temporaryPath;
        }
        catch
        {
            DeleteTemporaryFile(temporaryPath);
            throw;
        }
    }

    private static string CreateTemporaryPath(string destinationPath)
    {
        string directory = Path.GetDirectoryName(destinationPath)
                           ?? throw new IOException("The output folder could not be resolved.");
        return Path.Combine(directory, $".keeper-{Guid.NewGuid():N}.tmp");
    }

    private static void DeleteTemporaryFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return;

        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception exception)
        {
            // Cleanup failure must not mask the cryptographic or I/O error that
            // caused the operation to stop, but it must remain diagnosable.
            KeeperDiagnostics.LogException(exception, "DeleteTemporaryFile");
        }
    }

    private static void EnsureOutputDirectoryExists(string outputPath)
    {
        string directory = Path.GetDirectoryName(outputPath)
                           ?? throw new IOException("The output folder could not be resolved.");
        if (!Directory.Exists(directory))
            throw new DirectoryNotFoundException("Choose an existing output folder.");
    }

    private static void ValidateOriginalFileName(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
            throw new InvalidDataException("The encrypted file contains an invalid original filename.");

        int extensionSeparator = fileName.IndexOf('.');
        string deviceName = (extensionSeparator >= 0
            ? fileName[..extensionSeparator]
            : fileName).TrimEnd(' ', '.');

        bool isReservedDeviceName =
            deviceName.Equals("CON", StringComparison.OrdinalIgnoreCase) ||
            deviceName.Equals("PRN", StringComparison.OrdinalIgnoreCase) ||
            deviceName.Equals("AUX", StringComparison.OrdinalIgnoreCase) ||
            deviceName.Equals("NUL", StringComparison.OrdinalIgnoreCase) ||
            deviceName.Equals("CONIN$", StringComparison.OrdinalIgnoreCase) ||
            deviceName.Equals("CONOUT$", StringComparison.OrdinalIgnoreCase) ||
            IsReservedNumberedDeviceName(deviceName, "COM") ||
            IsReservedNumberedDeviceName(deviceName, "LPT");

        if (fileName.Length > 255 ||
            fileName is "." or ".." ||
            fileName.EndsWith(' ') ||
            fileName.EndsWith('.') ||
            fileName.IndexOfAny(['/', '\\', ':']) >= 0 ||
            fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            isReservedDeviceName ||
            !string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal))
        {
            throw new InvalidDataException("The encrypted file contains an invalid original filename.");
        }
    }

    private static bool IsReservedNumberedDeviceName(string deviceName, string prefix)
    {
        if (!deviceName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return false;

        string suffix = deviceName[prefix.Length..];
        return suffix is "1" or "2" or "3" or "4" or "5" or "6" or "7" or "8" or "9"
            or "¹" or "²" or "³";
    }

    private static void ValidatePassword(string password)
    {
        if (string.IsNullOrWhiteSpace(password))
            throw new ArgumentException("An encryption password is required.", nameof(password));
    }

    private static string RequirePath(string path, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("A file path is required.", parameterName);
        return path;
    }

    private static bool PathsEqual(string first, string second) =>
        string.Equals(
            Path.TrimEndingDirectorySeparator(first),
            Path.TrimEndingDirectorySeparator(second),
            StringComparison.OrdinalIgnoreCase);
}
