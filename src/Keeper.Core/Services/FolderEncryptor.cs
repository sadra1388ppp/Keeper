using System.IO.Compression;
using Keeper.Core.Models;

namespace Keeper.Core.Services;

public sealed class FolderEncryptor
{
    private readonly FileEncryptor _fileEncryptor = new();

    public async Task<FolderEncryptionResult> EncryptFolderAsync(
        string sourceDirectory,
        string destinationPath,
        string password,
        IProgress<TransferProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(password);

        var source = Path.GetFullPath(sourceDirectory);
        if (!Directory.Exists(source))
            throw new DirectoryNotFoundException("The selected folder was not found.");

        var folderName = new DirectoryInfo(source).Name;
        if (string.IsNullOrWhiteSpace(folderName))
            throw new InvalidDataException("The selected folder name is invalid.");

        var totalBytes = GetFolderSizeAndRejectReparsePoints(source, cancellationToken);
        var workDirectory = Path.Combine(Path.GetTempPath(), "Keeper", "FolderArchives", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workDirectory);
        var archivePath = Path.Combine(workDirectory, folderName + ".zip");

        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Build an uncompressed ZIP archive. The archive is temporary and is
            // encrypted immediately; original file names remain inside ciphertext.
            await Task.Run(
                () => ZipFile.CreateFromDirectory(source, archivePath, CompressionLevel.NoCompression, includeBaseDirectory: false),
                CancellationToken.None);

            cancellationToken.ThrowIfCancellationRequested();
            await _fileEncryptor.EncryptAsync(
                archivePath,
                destinationPath,
                password,
                progress,
                cancellationToken,
                originalFileName: folderName + ".zip",
                entryType: "FolderArchive");

            return new FolderEncryptionResult(folderName, destinationPath, totalBytes);
        }
        finally
        {
            try
            {
                if (Directory.Exists(workDirectory))
                    Directory.Delete(workDirectory, recursive: true);
            }
            catch
            {
                // Best-effort cleanup of the temporary plaintext archive.
            }
        }
    }

    private static long GetFolderSizeAndRejectReparsePoints(string root, CancellationToken cancellationToken)
    {
        long totalBytes = 0;
        var pending = new Stack<string>();
        pending.Push(root);

        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var current = pending.Pop();

            foreach (var entry in Directory.EnumerateFileSystemEntries(current))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Folder encryption does not follow symbolic links or reparse points.");

                if ((attributes & FileAttributes.Directory) != 0)
                {
                    pending.Push(entry);
                }
                else
                {
                    var fileLength = new FileInfo(entry).Length;
                    totalBytes = checked(totalBytes + fileLength);
                }
            }
        }

        return totalBytes;
    }
}

public sealed record FolderEncryptionResult(string FolderName, string PackagePath, long OriginalSizeBytes);
