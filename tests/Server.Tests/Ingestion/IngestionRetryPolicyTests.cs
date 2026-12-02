using RssToInstapaper.Server.Ingestion;
using RssToInstapaper.Server.Persistence.Entities;

namespace RssToInstapaper.Server.Tests.Ingestion;

public sealed class IngestionRetryPolicyTests
{
    private static readonly DateTime Now = new(2026, 11, 1, 12, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(1, 15)]
    [InlineData(2, 60)]
    [InlineData(3, 240)]
    public void DelayFor_FollowsTheScheduleWithTenPercentJitter(int retry, int minutes)
    {
        IngestionRetryPolicy.DelayFor(retry, 0.5).Should().Be(TimeSpan.FromMinutes(minutes));
        IngestionRetryPolicy.DelayFor(retry, 0).Should().Be(TimeSpan.FromMinutes(minutes * 0.9));
        IngestionRetryPolicy.DelayFor(retry, 1).Should().Be(TimeSpan.FromMinutes(minutes * 1.1));
    }

    [Fact]
    public void HandleTransientFailure_SchedulesRetriesThenFails()
    {
        var article = new FeedArticle { Status = SyncStatus.Pending };

        for (var n = 1; n <= 3; n++)
        {
            IngestionRetryPolicy.HandleTransientFailure(article, Now, "HTTP 503");
            article.Status.Should().Be(SyncStatus.Pending);
            article.RetryCount.Should().Be(n);
            article.NextRetryUtc.Should().BeAfter(Now);
        }

        IngestionRetryPolicy.HandleTransientFailure(article, Now, "HTTP 503 again");

        article.Status.Should().Be(SyncStatus.Failed, "the 4th attempt is the last");
        article.NextRetryUtc.Should().BeNull();
        article.LastErrorMessage.Should().Be("HTTP 503 again");
        article.RetryCount.Should().Be(3);
    }
}
