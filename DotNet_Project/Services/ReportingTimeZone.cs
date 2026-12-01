namespace DotNet_Project.Services;

/// <summary>
/// Centralizes the application's reporting timezone policy (Asia/Kolkata, IST UTC+05:30).
/// All date-window boundaries and local calendar dates for reporting use this helper
/// instead of implicit server-local or mixed UTC/local dates.
/// </summary>
public static class ReportingTimeZone
{
    public const string DefaultTimeZoneId = "Asia/Kolkata";

    private static readonly Lazy<TimeZoneInfo> LazyKolkataZone = new(ResolveKolkataTimeZone);

    public static TimeZoneInfo KolkataTimeZone => LazyKolkataZone.Value;

    public static DateOnly GetToday(DateTime? utcNowOverride = null)
    {
        var utcNow = NormalizeUtc(utcNowOverride ?? DateTime.UtcNow);
        var local = TimeZoneInfo.ConvertTimeFromUtc(utcNow, KolkataTimeZone);
        return DateOnly.FromDateTime(local);
    }

    public static DateOnly ToReportingDate(DateTime utcTimestamp)
    {
        var utc = NormalizeUtc(utcTimestamp);
        var local = TimeZoneInfo.ConvertTimeFromUtc(utc, KolkataTimeZone);
        return DateOnly.FromDateTime(local);
    }

    public static DateTime LocalStartToUtc(DateOnly localDate)
    {
        var localMidnight = DateTime.SpecifyKind(localDate.ToDateTime(TimeOnly.MinValue), DateTimeKind.Unspecified);
        return TimeZoneInfo.ConvertTimeToUtc(localMidnight, KolkataTimeZone);
    }

    private static DateTime NormalizeUtc(DateTime dt) =>
        dt.Kind == DateTimeKind.Utc ? dt : DateTime.SpecifyKind(dt, DateTimeKind.Utc);

    private static TimeZoneInfo ResolveKolkataTimeZone()
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata");
        }
        catch (TimeZoneNotFoundException)
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById("India Standard Time");
            }
            catch (TimeZoneNotFoundException)
            {
                return TimeZoneInfo.CreateCustomTimeZone("Asia/Kolkata", TimeSpan.FromHours(5.5), "IST", "IST");
            }
        }
    }
}
