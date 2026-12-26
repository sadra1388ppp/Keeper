using Keeper.Desktop.Services;
using Xunit;

namespace Keeper.Tests;

public sealed class SystemStatusServiceTests
{
    [Fact]
    public void Capture_ReportsBasicHostInformation()
    {
        var snapshot = new SystemStatusService().Capture();

        Assert.False(string.IsNullOrWhiteSpace(snapshot.MachineName));
        Assert.False(string.IsNullOrWhiteSpace(snapshot.OperatingSystem));
        Assert.True(snapshot.LogicalProcessorCount > 0);
        Assert.True(snapshot.Uptime >= TimeSpan.Zero);
    }

    [Fact]
    public void Capture_ReturnsCpuUsageWithinValidRangeWhenAvailable()
    {
        var service = new SystemStatusService();
        _ = service.Capture();
        Thread.Sleep(150);

        var snapshot = service.Capture();

        if (snapshot.CpuUsagePercent is double cpuUsage)
            Assert.InRange(cpuUsage, 0d, 100d);
    }
}
