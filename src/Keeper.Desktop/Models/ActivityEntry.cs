namespace Keeper.Desktop.Models;

public sealed class ActivityEntry
{
    public DateTime Timestamp { get; set; } = DateTime.Now;
    public string Operation { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string Status { get; set; } = "Completed";
    public long SizeBytes { get; set; }
    public string SizeText => FormatSize(SizeBytes);
    public string TimestampText => Timestamp.ToString("yyyy-MM-dd HH:mm");

    private static string FormatSize(long bytes)
    {
        if (bytes < 1024) return bytes + " B";
        if (bytes < 1024 * 1024) return (bytes / 1024d).ToString("0.0") + " KB";
        if (bytes < 1024L * 1024 * 1024) return (bytes / (1024d * 1024)).ToString("0.0") + " MB";
        return (bytes / (1024d * 1024 * 1024)).ToString("0.00") + " GB";
    }
}
