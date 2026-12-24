namespace Keeper.Desktop.Services;

/// <summary>
/// Gives each KEEPER process an isolated plaintext working directory.
/// An exclusive lock file lets the next process remove abandoned workspaces
/// after a crash without touching another live process's decrypted files.
/// </summary>
public sealed class TemporaryWorkspace : IDisposable
{
    private readonly string _lockPath;
    private readonly FileStream _lease;
    private bool _disposed;

    public string RootPath { get; }

    public TemporaryWorkspace(string sharedRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sharedRoot);
        Directory.CreateDirectory(sharedRoot);
        CleanAbandonedWorkspaces(sharedRoot);

        var id = Guid.NewGuid().ToString("N");
        _lockPath = Path.Combine(sharedRoot, id + ".lock");
        RootPath = Path.Combine(sharedRoot, id);

        _lease = new FileStream(
            _lockPath,
            FileMode.CreateNew,
            FileAccess.ReadWrite,
            FileShare.None,
            bufferSize: 1,
            options: FileOptions.None);

        try
        {
            Directory.CreateDirectory(RootPath);
        }
        catch
        {
            _lease.Dispose();
            TryDeleteFile(_lockPath);
            throw;
        }
    }

    private static void CleanAbandonedWorkspaces(string sharedRoot)
    {
        foreach (var directory in Directory.EnumerateDirectories(sharedRoot))
        {
            var id = Path.GetFileName(directory);
            var lockPath = Path.Combine(sharedRoot, id + ".lock");

            // Leave directories created by older builds or other software
            // untouched when they do not have a KEEPER workspace lease.
            if (!File.Exists(lockPath))
                continue;

            var leaseAvailable = false;
            try
            {
                using (new FileStream(
                    lockPath,
                    FileMode.Open,
                    FileAccess.ReadWrite,
                    FileShare.None))
                {
                    leaseAvailable = true;
                }
            }
            catch (IOException)
            {
                // A live KEEPER instance still owns this workspace.
            }
            catch (UnauthorizedAccessException)
            {
                // An inaccessible workspace is safer to leave untouched.
            }

            if (!leaseAvailable)
                continue;

            try
            {
                if (Directory.Exists(directory))
                    Directory.Delete(directory, recursive: true);
                TryDeleteFile(lockPath);
            }
            catch (IOException)
            {
                // Best-effort cleanup; the next launch can retry.
            }
            catch (UnauthorizedAccessException)
            {
                // Never interfere with a workspace we cannot safely remove.
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _lease.Dispose();

        try
        {
            if (Directory.Exists(RootPath))
                Directory.Delete(RootPath, recursive: true);
        }
        catch (IOException)
        {
            // Best-effort cleanup. A later launch can remove this stale workspace.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort cleanup.
        }

        TryDeleteFile(_lockPath);
        GC.SuppressFinalize(this);
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException)
        {
            // Best-effort cleanup.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort cleanup.
        }
    }
}
