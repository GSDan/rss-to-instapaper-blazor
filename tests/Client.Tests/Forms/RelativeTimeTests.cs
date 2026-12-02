using RssToInstapaper.Client.Feeds;

namespace RssToInstapaper.Client.Tests.Forms;

public sealed class RelativeTimeTests
{
    private static readonly DateTime Now = new(2026, 12, 2, 12, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(-5, "a few seconds ago")]
    [InlineData(5, "in a few seconds")]
    [InlineData(0, "a few seconds ago")]
    [InlineData(-60, "a minute ago")]
    [InlineData(60, "in a minute")]
    [InlineData(-5 * 60, "5 minutes ago")]
    [InlineData(30 * 60, "in 30 minutes")]
    [InlineData(-60 * 60, "an hour ago")]
    [InlineData(-2 * 3600, "2 hours ago")]
    [InlineData(3 * 3600, "in 3 hours")]
    [InlineData(-24 * 3600, "a day ago")]
    [InlineData(-3 * 86400, "3 days ago")]
    [InlineData(10 * 86400, "in 10 days")]
    [InlineData(-30 * 86400, "a month ago")]
    [InlineData(-90 * 86400, "3 months ago")]
    [InlineData(-400 * 86400, "a year ago")]
    [InlineData(-800 * 86400, "2 years ago")]
    public void Format_IsInformal(int secondsFromNow, string expected) =>
        RelativeTime.Format(Now.AddSeconds(secondsFromNow), Now).Should().Be(expected);

    [Fact]
    public void Format_NeverSaysOneOfAUnit()
    {
        for (var seconds = 1; seconds < 60 * 86400; seconds += 997)
        {
            RelativeTime.Format(Now.AddSeconds(-seconds), Now).Should().NotMatchRegex(@"\b1 (minute|hour|day|month|year)s?\b");
        }
    }
}
