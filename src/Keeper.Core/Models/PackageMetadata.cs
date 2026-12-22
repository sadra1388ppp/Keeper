namespace Keeper.Core.Models;

public sealed class PackageMetadata
{
    public string OriginalFileName { get; set; } = string.Empty;
    public string EntryType { get; set; } = "File";
}
