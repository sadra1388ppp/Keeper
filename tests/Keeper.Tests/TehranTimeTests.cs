using Keeper.Desktop.Models;
using Keeper.Desktop.Services;
using Xunit;

namespace Keeper.Tests;

public sealed class TehranTimeTests
{
    [Fact]
    public void ConvertUtcToTehran_UsesTehranOffset()
    {
        var utc = new DateTime(2026, 1, 15, 0, 0, 0, DateTimeKind.Utc);

        var tehran = TehranTime.ConvertUtcToTehran(utc);

        Assert.Equal(new DateTime(2026, 1, 15, 3, 30, 0), tehran);
    }

    [Fact]
    public void UtcNow_ReturnsUtcKind()
    {
        Assert.Equal(DateTimeKind.Utc, TehranTime.UtcNow.Kind);
    }

    [Fact]
    public void NowOffset_ReportsTehranUtcOffset()
    {
        Assert.Equal(TimeSpan.FromHours(3.5), TehranTime.NowOffset.Offset);
    }

    [Fact]
    public void ActivityTimestampText_DisplaysUtcValuesInTehranTime()
    {
        var entry = new ActivityEntry
        {
            Timestamp = new DateTime(2026, 1, 15, 0, 0, 0, DateTimeKind.Utc)
        };

        Assert.Equal("2026-01-15 03:30", entry.TimestampText);
    }

    [Fact]
    public void ActivityTimestampText_ConvertsLegacyLocalValuesToTehranTime()
    {
        var localTimestamp = new DateTime(2026, 1, 15, 0, 0, 0, DateTimeKind.Local);
        var entry = new ActivityEntry { Timestamp = localTimestamp };
        var expected = TehranTime.ConvertUtcToTehran(localTimestamp.ToUniversalTime())
            .ToString("yyyy-MM-dd HH:mm");

        Assert.Equal(expected, entry.TimestampText);
    }
}
