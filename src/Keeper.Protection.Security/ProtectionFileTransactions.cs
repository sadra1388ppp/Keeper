using System.Security.Cryptography;

namespace Keeper.Protection.Security;

/// <summary>
/// Creates authenticated encrypted copies and restores them as new files.
/// The source is never removed or replaced. Output is written to a temporary
/// file in the destination directory and renamed into place only after the
/// complete stream (including its authenticated footer) has been verified.
/// This is a safe copy workflow, not transparent Windows file-system locking.
/// </summary>
public sealed class ProtectionFileTransactions
{
    private const int BufferSize = 1024 * 1024;
    private readonly ProtectionFileCipher _cipher;

    public ProtectionFileTransactions()
        : this(new ProtectionFileCipher())
    {
    }

    public ProtectionFileTransactions(ProtectionFileCipher cipher)
    {
        ArgumentNullException.ThrowIfNull(cipher);
        _cipher = cipher;
    }

    /// <summary>
    /// Creates a new encrypted copy. The source file remains unchanged.
    /// The destination must not already exist.
    /// </summary>
    public Task CreateEncryptedCopyAsync(
        string sourcePath,
        string destinationPath,
        string password,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(password);
        return TransformToNewFileAsync(
            sourcePath,
            destinationPath,
            password,
            _cipher.EncryptAsync,
            cancellationToken);
    }

    /// <summary>
    /// Restores a new plaintext copy. The encrypted source remains unchanged.
    /// The destination is committed only after all chunks and the final
    /// authentication tag have been successfully verified.
    /// </summary>
    public Task RestoreDecryptedCopyAsync(
        string protectedPath,
        string destinationPath,
        string password,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(password);
        return TransformToNewFileAsync(
            protectedPath,
            destinationPath,
            password,
            _cipher.DecryptAsync,
            cancellationToken);
    }

    private static async Task TransformToNewFileAsync(
        string sourcePath,
        string destinationPath,
        string password,
        StreamTransform transform,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);

        var fullSourcePath = Path.GetFullPath(sourcePath);
        var fullDestinationPath = Path.GetFullPath(destinationPath);
        var pathComparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        if (string.Equals(fullSourcePath, fullDestinationPath, pathComparison))
        {
            throw new ArgumentException(
                "The source and destination paths must be different.",
                nameof(destinationPath));
        }

        if (Directory.Exists(fullSourcePath))
        {
            throw new ArgumentException(
                "The source must be a file, not a directory.",
                nameof(sourcePath));
        }

        if (!File.Exists(fullSourcePath))
            throw new FileNotFoundException("The source file was not found.", fullSourcePath);

        var destinationDirectory = Path.GetDirectoryName(fullDestinationPath);
        if (string.IsNullOrWhiteSpace(destinationDirectory) ||
            !Directory.Exists(destinationDirectory))
        {
            throw new DirectoryNotFoundException(
                "The destination directory must already exist.");
        }

        if (File.Exists(fullDestinationPath) || Directory.Exists(fullDestinationPath))
            throw new IOException("The destination already exists. No file was overwritten.");

        var temporaryPath = Path.Combine(
            destinationDirectory,
            $".keeper-protection-{Guid.NewGuid():N}.tmp");

        try
        {
            await using var input = new FileStream(
                fullSourcePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                BufferSize,
                FileOptions.Asynchronous | FileOptions.SequentialScan);

            await using (var output = new FileStream(
                temporaryPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                BufferSize,
                FileOptions.Asynchronous | FileOptions.SequentialScan | FileOptions.WriteThrough))
            {
                await transform(input, output, password, cancellationToken);
                await output.FlushAsync(cancellationToken);
                output.Flush(flushToDisk: true);
            }

            cancellationToken.ThrowIfCancellationRequested();

            // The temporary file is in the destination directory, so this is
            // a same-volume rename. overwrite:false closes the check/use race.
            File.Move(temporaryPath, fullDestinationPath, overwrite: false);
        }
        finally
        {
            TryDeleteTemporaryFile(temporaryPath);
        }
    }

    private static void TryDeleteTemporaryFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException)
        {
            // Do not hide the original encryption, decryption, or I/O error.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort cleanup; the temporary file is never treated as final output.
        }
    }

    private delegate Task StreamTransform(
        Stream input,
        Stream output,
        string password,
        CancellationToken cancellationToken);
}
