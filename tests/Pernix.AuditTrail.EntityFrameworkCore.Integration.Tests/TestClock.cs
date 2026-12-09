namespace Pernix.AuditTrail.EntityFrameworkCore.Integration.Tests;

// Fixed base month for row dates. It is in the past, so the partition helper never creates it from DB now().
internal static class TestClock
{
    public static readonly DateTimeOffset Base = new(2025, 3, 15, 12, 0, 0, TimeSpan.Zero);

    public static DateTimeOffset MidMonth(int months = 0) => Base.AddMonths(months);

    public static DateTimeOffset MonthStart(int months = 0)
    {
        var at = MidMonth(months);
        return new DateTimeOffset(at.Year, at.Month, 1, 0, 0, 0, TimeSpan.Zero);
    }
}
