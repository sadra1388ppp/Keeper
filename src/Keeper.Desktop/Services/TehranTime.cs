namespace Keeper.Desktop.Services;

/// <summary>
/// Provides application timestamps using Tehran time, independent of the
/// computer's configured time zone. This does not change Windows settings.
/// </summary>
public static class TehranTime
{
    private static readonly Lazy<TimeZoneInfo> TehranZone = new(ResolveTehranTimeZone);

    /// <summary>
    /// Current Tehran time as a DateTime suitable for the app's local timestamp fields.
    /// </summary>
    public static DateTime Now => ConvertUtcToTehran(DateTime.UtcNow);

    /// <summary>
    /// Current Tehran time with its explicit UTC offset, for diagnostic logs.
    /// </summary>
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
