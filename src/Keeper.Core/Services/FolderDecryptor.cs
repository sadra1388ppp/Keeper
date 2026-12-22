using System.IO.Compression;

namespace Keeper.Core.Services;

public sealed class FolderDecryptor
{
    public FolderDecryptionResult ExtractArchive(string decryptedArchivePath, string outputDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(decryptedArchivePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);

        if (!File.Exists(decryptedArchivePath))
            throw new FileNotFoundException("The decrypted folder archive was not found.", decryptedArchivePath);

        var folderName = Path.GetFileNameWithoutExtension(decryptedArchivePath);
        if (string.IsNullOrWhiteSpace(folderName))
            throw new InvalidDataException("The folder archive name is invalid.");

        Directory.CreateDirectory(outputDirectory);
        var destination = GetUniqueDirectoryPath(Path.Combine(outputDirectory, folderName));

        try
        {
            // ZipFile's extraction API rejects entries that escape the destination
            // directory (for example, paths containing ../).
            ZipFile.ExtractToDirectory(decryptedArchivePath, destination, overwriteFiles: false);
            var archiveLength = new FileInfo(decryptedArchivePath).Length;
            File.Delete(decryptedArchivePath);
            return new FolderDecryptionResult(folderName, destination, archiveLength);
        }
        catch
        {
            try
            {
                if (Directory.Exists(destination))
                    Directory.Delete(destination, recursive: true);
            }
            catch
            {
                // Preserve the encrypted .keeper package; cleanup is best effort.
            }
            throw;
        }
    }

    private static string GetUniqueDirectoryPath(string path)
    {
        if (!Directory.Exists(path) && !File.Exists(path))
            return path;

        for (var index = 1; index < 10_000; index++)
        {
            var candidate = path + " (" + index + ")";
            if (!Directory.Exists(candidate) && !File.Exists(candidate))
                return candidate;
        }

        throw new IOException("A unique folder name could not be created.");
    }
}

public sealed record FolderDecryptionResult(string FolderName, string OutputDirectory, long ArchiveSizeBytes);
