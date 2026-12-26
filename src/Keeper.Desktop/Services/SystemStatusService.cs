using System.Runtime.InteropServices;

namespace Keeper.Desktop.Services;

public sealed class SystemStatusService
{
    private ulong _previousIdleTime;
    private ulong _previousKernelTime;
    private ulong _previousUserTime;
    private bool _hasPreviousCpuSample;

    public SystemStatusSnapshot Capture()
    {
        var cpuUsage = ReadCpuUsage();
        var memory = ReadPhysicalMemory();
        var drive = ReadSystemDrive();

        return new SystemStatusSnapshot(
            cpuUsage,
            memory.TotalBytes,
            memory.AvailableBytes,
            drive.TotalBytes,
            drive.AvailableBytes,
            drive.Name,
            TimeSpan.FromMilliseconds(Math.Max(0, Environment.TickCount64)),
            Environment.MachineName,
            RuntimeInformation.OSDescription,
            Environment.ProcessorCount,
            RuntimeInformation.OSArchitecture.ToString());
    }

    private double? ReadCpuUsage()
    {
        try
        {
            if (!GetSystemTimes(out var idle, out var kernel, out var user))
                return null;

            ulong idleTime = idle.ToUInt64();
            ulong kernelTime = kernel.ToUInt64();
            ulong userTime = user.ToUInt64();

            ulong totalTime = unchecked(kernelTime + userTime);
            double? result = null;

            if (_hasPreviousCpuSample)
            {
                ulong totalDelta = unchecked(totalTime - (_previousKernelTime + _previousUserTime));
                ulong idleDelta = unchecked(idleTime - _previousIdleTime);

                if (totalDelta > 0 && idleDelta <= totalDelta)
                    result = Math.Clamp((1d - idleDelta / (double)totalDelta) * 100d, 0d, 100d);
            }

            _previousIdleTime = idleTime;
            _previousKernelTime = kernelTime;
            _previousUserTime = userTime;
            _hasPreviousCpuSample = true;

            return result;
        }
        catch
        {
            // CPU telemetry is best-effort; it must never interfere with file operations.
            return null;
        }
    }

    private static (ulong? TotalBytes, ulong? AvailableBytes) ReadPhysicalMemory()
    {
        try
        {
            var status = new MemoryStatusEx
            {
                Length = (uint)Marshal.SizeOf<MemoryStatusEx>()
            };

            return GlobalMemoryStatusEx(ref status)
                ? (status.TotalPhysicalBytes, status.AvailablePhysicalBytes)
                : (null, null);
        }
        catch
        {
            return (null, null);
        }
    }

    private static (string Name, ulong? TotalBytes, ulong? AvailableBytes) ReadSystemDrive()
    {
        try
        {
            string? root = Path.GetPathRoot(Environment.SystemDirectory);
            if (string.IsNullOrWhiteSpace(root))
                return ("System drive", null, null);

            var drive = new DriveInfo(root);
            if (!drive.IsReady || drive.TotalSize <= 0)
                return (root.TrimEnd(Path.DirectorySeparatorChar), null, null);

            return (
                root.TrimEnd(Path.DirectorySeparatorChar),
                (ulong)drive.TotalSize,
                (ulong)Math.Max(0, drive.AvailableFreeSpace));
        }
        catch
        {
            return ("System drive", null, null);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(
        out NativeFileTime idleTime,
        out NativeFileTime kernelTime,
        out NativeFileTime userTime);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeFileTime
    {
        public uint Low;
        public uint High;

        public readonly ulong ToUInt64() => ((ulong)High << 32) | Low;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhysicalBytes;
        public ulong AvailablePhysicalBytes;
        public ulong TotalPageFileBytes;
        public ulong AvailablePageFileBytes;
        public ulong TotalVirtualBytes;
        public ulong AvailableVirtualBytes;
        public ulong AvailableExtendedVirtualBytes;
    }
}

public sealed record SystemStatusSnapshot(
    double? CpuUsagePercent,
    ulong? TotalPhysicalMemoryBytes,
    ulong? AvailablePhysicalMemoryBytes,
    ulong? TotalSystemDriveBytes,
    ulong? AvailableSystemDriveBytes,
    string SystemDrive,
    TimeSpan Uptime,
    string MachineName,
    string OperatingSystem,
    int LogicalProcessorCount,
    string Architecture)
{
    public bool IsMonitoringAvailable =>
        CpuUsagePercent.HasValue ||
        TotalPhysicalMemoryBytes.HasValue ||
        TotalSystemDriveBytes.HasValue;
}
