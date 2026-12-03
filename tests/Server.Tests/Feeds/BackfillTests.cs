using RssToInstapaper.Shared.Contracts;

namespace RssToInstapaper.Server.Tests.Feeds;

public sealed class BackfillTests
{
    private static readonly DateTime Now = new(2026, 11, 11, 12, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(BackfillUnit.Days, 5, "2026-11-06T12:00:00Z")]
    [InlineData(BackfillUnit.Days, 30, "2026-10-12T12:00:00Z")]
    [InlineData(BackfillUnit.Weeks, 1, "2026-11-04T12:00:00Z")]
    [InlineData(BackfillUnit.Weeks, 3, "2026-10-21T12:00:00Z")]
    [InlineData(BackfillUnit.Months, 1, "2026-10-11T12:00:00Z")]
    [InlineData(BackfillUnit.Months, 3, "2026-08-11T12:00:00Z")]
    [InlineData(BackfillUnit.Months, 12, "2025-11-11T12:00:00Z")]
    public void Cutoff_SubtractsTheWindowInTheChosenUnit(BackfillUnit unit, int value, string expected) =>
        Backfill.Cutoff(Now, value, unit).Should().Be(DateTime.Parse(expected, null, System.Globalization.DateTimeStyles.AdjustToUniversal));

    [Fact]
    public void Cutoff_Months_ClampsToTheEndOfShorterMonths()
    {
        var endOfMonth = new DateTime(2026, 3, 31, 0, 0, 0, DateTimeKind.Utc);

        Backfill.Cutoff(endOfMonth, 1, BackfillUnit.Months).Should().Be(new DateTime(2026, 2, 28, 0, 0, 0, DateTimeKind.Utc));
    }
}
