namespace Keeper.Desktop.Services;

/// <summary>
/// Provides Tehran time using the computer's built-in clock as a UTC source.
/// It does not access the Internet, contact time servers, or change Windows settings.
/// </summary>
public static class TehranTime
{
    private static readonly Lazy<TimeZoneInfo> TehranZone = new(ResolveTehranTimeZone);

    /// <summary>
    /// Current UTC time from the local operating system clock.
    /// UTC is used so the computer's configured time zone does not affect the result.
    /// </summary>
    public static DateTime UtcNow => DateTime.UtcNow;

    /// <summary>Current Tehran wall-clock time, independent of the computer's time zone.</summary>
    public static DateTime Now => ConvertUtcToTehran(UtcNow);

    /// <summary>Current Tehran time with its explicit UTC offset.</summary>
    public static DateTimeOffset NowOffset =>
        TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TehranZone.Value);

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
}
