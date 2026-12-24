namespace Keeper.Desktop.Models;

public sealed class ActivityEntry
{
    public DateTime Timestamp { get; set; } = DateTime.Now;
    public string Operation { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string Status { get; set; } = "Completed";
    public string TimestampText => Timestamp.ToString("yyyy-MM-dd HH:mm");
}