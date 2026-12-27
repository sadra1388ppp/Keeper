using System.Text.Json.Serialization;
using Keeper.Desktop.Services;

namespace Keeper.Desktop.Models;

public sealed class ActivityEntry
{
    public DateTime Timestamp { get; set; } = TehranTime.UtcNow;

    [JsonIgnore]
    public DateTime TimestampUtc => Timestamp.Kind switch
    {
        DateTimeKind.Local => Timestamp.ToUniversalTime(),
        DateTimeKind.Utc => Timestamp,
        _ => DateTime.SpecifyKind(Timestamp, DateTimeKind.Utc)
    };

    public string Operation { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string Status { get; set; } = "Completed";
    public string TimestampText => TehranTime.ConvertUtcToTehran(TimestampUtc).ToString("yyyy-MM-dd HH:mm");
}