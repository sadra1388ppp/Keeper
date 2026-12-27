using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace Keeper.Desktop.Services;

/// <summary>
/// Provides Tehran time from independent Internet NTP sources without changing
/// the computer clock or Windows time-zone settings. A monotonic stopwatch keeps
/// the synchronized clock moving between network refreshes.
/// </summary>
public static class TehranTime
{
    private const long NtpToUnixEpochTicks = 2_208_988_800L * TimeSpan.TicksPerSecond;
    private static readonly string[] NtpServers =
    [
        "time.cloudflare.com",
        "time.google.com",
        "pool.ntp.org"
    ];

    private static readonly Lazy<TimeZoneInfo> TehranZone = new(ResolveTehranTimeZone);
    private static readonly object Sync = new();
    private static long _anchorUtcTicks;
    private static long _anchorStopwatchTicks;
    private static bool _hasNetworkTime;
    private static int _synchronizedSourceCount;
    private static int _backgroundSyncStarted;

    /// <summary>
    /// Current UTC instant. Uses network-synchronized time when available and
    /// falls back to the device clock only while network synchronization is unavailable.
    /// </summary>
    public static DateTime UtcNow => new(GetUtcNowTicks(), DateTimeKind.Utc);

    /// <summary>Current Tehran wall-clock time, independent of the device time zone.</summary>
    public static DateTime Now => ConvertUtcToTehran(UtcNow);

    /// <summary>Current Tehran time with its explicit UTC offset.</summary>
    public static DateTimeOffset NowOffset =>
        TimeZoneInfo.ConvertTime(new DateTimeOffset(UtcNow), TehranZone.Value);

    /// <summary>True after at least one valid NTP server has supplied a time sample.</summary>
    public static bool IsNetworkSynchronized
    {
        get
        {
            lock (Sync)
                return _hasNetworkTime;
        }
    }

    /// <summary>Number of valid NTP sources used in the latest successful sync.</summary>
    public static int SynchronizedSourceCount
    {
        get
        {
            lock (Sync)
                return _synchronizedSourceCount;
        }
    }

    public static string SynchronizationStatus =>
        IsNetworkSynchronized
            ? $"INTERNET TIME · {SynchronizedSourceCount} NTP SOURCE(S)"
            : "NOT SYNCED · DEVICE CLOCK FALLBACK";

    /// <summary>
    /// Starts periodic NTP refreshes after the initial startup synchronization.
    /// Failed initial synchronization is retried once per minute; successful
    /// synchronization is refreshed every 20 minutes. Safe to call more than once.
    /// </summary>
    public static void StartBackgroundSynchronization()
    {
        if (Interlocked.Exchange(ref _backgroundSyncStarted, 1) != 0)
            return;

        _ = Task.Run(async () =>
        {
            while (true)
            {
                await Task.Delay(
                    IsNetworkSynchronized ? TimeSpan.FromMinutes(20) : TimeSpan.FromMinutes(1))
                    .ConfigureAwait(false);
                await SynchronizeFromNetworkAsync().ConfigureAwait(false);
            }
        });
    }

    /// <summary>
    /// Queries independent NTP servers concurrently and uses the median estimate.
    /// The device clock is never modified.
    /// </summary>
    public static async Task<bool> SynchronizeFromNetworkAsync()
    {
        var tasks = NtpServers.Select(QueryNtpServerAsync);
        var results = await Task.WhenAll(tasks).ConfigureAwait(false);
        var validSamples = results.Where(sample => sample is not null)
            .Select(sample => sample!)
            .ToArray();

        if (validSamples.Length == 0)
            return false;

        long finishStopwatchTicks = Stopwatch.GetTimestamp();
        long[] estimatesAtFinish = validSamples
            .Select(sample =>
            {
                long elapsed = finishStopwatchTicks - sample.ReceiveStopwatchTicks;
                long elapsedTimeTicks = (long)(elapsed *
                    (double)TimeSpan.TicksPerSecond / Stopwatch.Frequency);
                return sample.UtcAtReceive.UtcTicks + elapsedTimeTicks;
            })
            .Order()
            .ToArray();

        long medianTicks = estimatesAtFinish.Length % 2 == 1
            ? estimatesAtFinish[estimatesAtFinish.Length / 2]
            : (estimatesAtFinish[estimatesAtFinish.Length / 2 - 1] / 2) +
              (estimatesAtFinish[estimatesAtFinish.Length / 2] / 2);

        lock (Sync)
        {
            _anchorUtcTicks = medianTicks;
            _anchorStopwatchTicks = finishStopwatchTicks;
            _synchronizedSourceCount = validSamples.Length;
            _hasNetworkTime = true;
        }

        return true;
    }

    /// <summary>
    /// Converts a UTC instant to Tehran wall-clock time.
    /// Unspecified input is treated as UTC; local input is first converted to UTC.
    /// </summary>
    public static DateTime ConvertUtcToTehran(DateTime utcDateTime)
    {
        var normalizedUtc = utcDateTime.Kind switch
        {
            DateTimeKind.Local => utcDateTime.ToUniversalTime(),
            DateTimeKind.Utc => utcDateTime,
            _ => DateTime.SpecifyKind(utcDateTime, DateTimeKind.Utc)
        };

        return TimeZoneInfo.ConvertTimeFromUtc(normalizedUtc, TehranZone.Value);
    }

    private static long GetUtcNowTicks()
    {
        lock (Sync)
        {
            if (!_hasNetworkTime)
                return DateTime.UtcNow.Ticks;

            long elapsedStopwatchTicks = Math.Max(
                0,
                Stopwatch.GetTimestamp() - _anchorStopwatchTicks);
            long elapsedTimeTicks = (long)(elapsedStopwatchTicks *
                (double)TimeSpan.TicksPerSecond / Stopwatch.Frequency);

            return _anchorUtcTicks + elapsedTimeTicks;
        }
    }

    private static async Task<NtpSample?> QueryNtpServerAsync(string host)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));

        try
        {
            var addresses = await Dns.GetHostAddressesAsync(host, timeout.Token)
                .ConfigureAwait(false);
            var address = addresses.FirstOrDefault(item =>
                              item.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                          ?? addresses.FirstOrDefault();

            if (address is null)
                return null;

            using var client = new UdpClient(address.AddressFamily);
            client.Connect(new IPEndPoint(address, 123));

            var request = new byte[48];
            request[0] = 0x23; // NTP version 4, client mode.

            DateTimeOffset t1 = DateTimeOffset.UtcNow;
            long sendStopwatchTicks = Stopwatch.GetTimestamp();
            WriteNtpTimestamp(request, 40, t1);
            await client.SendAsync(request.AsMemory(), timeout.Token).ConfigureAwait(false);

            var response = await client.ReceiveAsync(timeout.Token).ConfigureAwait(false);
            long receiveStopwatchTicks = Stopwatch.GetTimestamp();
            long localElapsedTicks = (long)((receiveStopwatchTicks - sendStopwatchTicks) *
                (double)TimeSpan.TicksPerSecond / Stopwatch.Frequency);
            DateTimeOffset t4 = t1.AddTicks(localElapsedTicks);
            byte[] packet = response.Buffer;

            if (packet.Length < 48 ||
                !packet.AsSpan(24, 8).SequenceEqual(request.AsSpan(40, 8)))
            {
                return null;
            }

            int leapIndicator = packet[0] >> 6;
            int version = (packet[0] >> 3) & 0x07;
            int mode = packet[0] & 0x07;
            int stratum = packet[1];

            if (leapIndicator == 3 || version < 3 || mode != 4 ||
                stratum is < 1 or > 15)
            {
                return null;
            }

            DateTimeOffset t2 = ReadNtpTimestamp(packet, 32);
            DateTimeOffset t3 = ReadNtpTimestamp(packet, 40);
            var earliestSupportedServerTime = new DateTimeOffset(
                2020, 1, 1, 0, 0, 0, TimeSpan.Zero);
            var latestSupportedServerTime = new DateTimeOffset(
                2100, 1, 1, 0, 0, 0, TimeSpan.Zero);

            // Validate the server's own timestamps. Do not compare them with
            // the device clock: the latter may be intentionally or accidentally wrong.
            if (t2 < earliestSupportedServerTime || t2 >= latestSupportedServerTime ||
                t3 < t2 - TimeSpan.FromSeconds(1) ||
                t3 > t2 + TimeSpan.FromSeconds(10))
            {
                return null;
            }

            long offsetTicks =
                ((t2.UtcTicks - t1.UtcTicks) + (t3.UtcTicks - t4.UtcTicks)) / 2;
            long roundTripTicks =
                (t4.UtcTicks - t1.UtcTicks) - (t3.UtcTicks - t2.UtcTicks);

            if (roundTripTicks < -TimeSpan.FromMilliseconds(250).Ticks ||
                roundTripTicks > TimeSpan.FromSeconds(3).Ticks)
            {
                return null;
            }

            return new NtpSample(
                new DateTimeOffset(t4.UtcTicks + offsetTicks, TimeSpan.Zero),
                receiveStopwatchTicks);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (SocketException)
        {
            return null;
        }
        catch (Exception)
        {
            // A failed time server must not prevent KEEPER from starting.
            return null;
        }
    }

    private static DateTimeOffset ReadNtpTimestamp(byte[] packet, int offset)
    {
        uint secondsSinceEraStart = BinaryPrimitives.ReadUInt32BigEndian(
            packet.AsSpan(offset, sizeof(uint)));
        uint fraction = BinaryPrimitives.ReadUInt32BigEndian(
            packet.AsSpan(offset + sizeof(uint), sizeof(uint)));

        // NTP seconds roll over every 136 years. Pick the era nearest the
        // device's approximate date; its clock may be off by minutes or hours,
        // but that does not affect the NTP offset calculation itself.
        long approximateNtpSeconds =
            (DateTimeOffset.UtcNow.UtcTicks + NtpToUnixEpochTicks) /
            TimeSpan.TicksPerSecond;
        long era = (long)Math.Round(
            (approximateNtpSeconds - secondsSinceEraStart) / 4_294_967_296d);
        long fullNtpSeconds = secondsSinceEraStart + era * 4_294_967_296L;

        long fractionTicks = (long)(((ulong)fraction * TimeSpan.TicksPerSecond) >> 32);
        long utcTicks = checked(fullNtpSeconds * TimeSpan.TicksPerSecond +
                                fractionTicks - NtpToUnixEpochTicks);

        return new DateTimeOffset(utcTicks, TimeSpan.Zero);
    }

    private static void WriteNtpTimestamp(byte[] packet, int offset, DateTimeOffset utc)
    {
        long ntpTicks = checked(utc.UtcTicks + NtpToUnixEpochTicks);
        uint seconds = unchecked((uint)(ntpTicks / TimeSpan.TicksPerSecond));
        uint fraction = (uint)(((ulong)(ntpTicks % TimeSpan.TicksPerSecond) << 32) /
                               TimeSpan.TicksPerSecond);

        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(offset, sizeof(uint)), seconds);
        BinaryPrimitives.WriteUInt32BigEndian(
            packet.AsSpan(offset + sizeof(uint), sizeof(uint)), fraction);
    }

    private static TimeZoneInfo ResolveTehranTimeZone()
    {
        foreach (var timeZoneId in new[] { "Iran Standard Time", "Asia/Tehran" })
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
            }
            catch (TimeZoneNotFoundException)
            {
                // Try the alternate Windows/IANA identifier.
            }
            catch (InvalidTimeZoneException)
            {
                // Try the alternate Windows/IANA identifier.
            }
        }

        throw new TimeZoneNotFoundException(
            "The Tehran time zone is not available on this computer.");
    }

    private sealed record NtpSample(
        DateTimeOffset UtcAtReceive,
        long ReceiveStopwatchTicks);
}
