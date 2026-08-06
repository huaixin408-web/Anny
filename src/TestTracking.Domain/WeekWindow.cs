namespace TestTracking.Domain;

public readonly record struct WeekWindow(DateTimeOffset Start, DateTimeOffset EndExclusive)
{
    private static readonly TimeZoneInfo ShanghaiTimeZone =
        TimeZoneInfo.FindSystemTimeZoneById("Asia/Shanghai");

    public static WeekWindow ForShanghai(DateTimeOffset instant)
    {
        var shanghai = TimeZoneInfo.ConvertTime(instant, ShanghaiTimeZone);
        var daysSinceMonday = ((int)shanghai.DayOfWeek + 6) % 7;
        var monday = shanghai.Date.AddDays(-daysSinceMonday);
        var offset = ShanghaiTimeZone.GetUtcOffset(monday);
        var start = new DateTimeOffset(monday, offset);
        return new WeekWindow(start, start.AddDays(7));
    }

    public bool Contains(DateTimeOffset instant) => instant >= Start && instant < EndExclusive;
}
