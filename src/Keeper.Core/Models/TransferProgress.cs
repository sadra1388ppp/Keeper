namespace Keeper.Core.Models;

public sealed record TransferProgress(long BytesProcessed, long TotalBytes, string Operation)
{
    public double Percent => TotalBytes <= 0
        ? 100d
        : Math.Clamp((double)BytesProcessed / TotalBytes * 100d, 0d, 100d);
}

public sealed record DecryptionResult(string OriginalFileName, string OutputPath, long Length, string EntryType);
