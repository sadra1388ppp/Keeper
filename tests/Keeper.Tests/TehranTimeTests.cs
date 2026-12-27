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
    public void NowOffset_ReportsTehranUtcOffset()
    {
        Assert.Equal(TimeSpan.FromHours(3.5), TehranTime.NowOffset.Offset);
    }
}
