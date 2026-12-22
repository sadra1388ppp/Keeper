namespace Keeper.Desktop.Models;

public sealed class EditSession
{
    public string EncryptedPath { get; init; } = string.Empty;
    public string TemporaryFilePath { get; init; } = string.Empty;
    public string WorkingDirectory { get; init; } = string.Empty;
    public string OriginalFileName { get; init; } = string.Empty;
    public DateTime OpenedAt { get; init; } = DateTime.Now;

    public override string ToString() => OriginalFileName + "  •  opened " + OpenedAt.ToString("HH:mm");
}
