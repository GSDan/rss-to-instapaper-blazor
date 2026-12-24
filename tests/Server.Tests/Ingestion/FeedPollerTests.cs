using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using RssToInstapaper.Server.Feeds;
using RssToInstapaper.Server.Ingestion;
using RssToInstapaper.Server.Persistence.Entities;

namespace RssToInstapaper.Server.Tests.Ingestion;

public sealed class FeedPollerTests : IngestionTestBase
{
    private static FeedItemInfo Item(string id, int daysAgo, string? content = null, string? authors = null, string? imageUrl = null, IReadOnlyList<string>? categories = null) => new()
    {
        Id = id, Link = $"https://blog.example.com/{id}", Title = $"Post {id}", Authors = authors, ImageUrl = imageUrl,
        Categories = categories ?? [],
        Summary = "<p>Hello &amp; <b>welcome</b></p>", ContentHtml = content, PublishedUtc = Start.AddDays(-daysAgo),
    };

    private async Task PollAsync()
    {
        await using var db = NewDb();
        await NewPoller(db).PollAsync(FeedId, default);
    }

    [Fact]
    public async Task FirstPoll_SkipsItemsOlderThanTheBackfillCutoff_AndQueuesTheRest()
    {
        FeedReturns("https://blog.example.com/feed-logo.png",
            Item("new", 2, "<p>full</p>", "Patrick Klepek, Rob Zacny", "https://blog.example.com/new.jpg", ["Feature", "Subscriber Only", "Letter Series"]),
            Item("old", 90, "<p>old body</p>", imageUrl: "https://blog.example.com/old.jpg", categories: ["Archive"]));

        await PollAsync();

        await using var db = NewDb();
        (await db.FeedSubscriptions.SingleAsync()).ImageUrl.Should().Be("https://blog.example.com/feed-logo.png");
        var articles = await db.FeedArticles.ToListAsync();
        var fresh = articles.Single(a => a.Title == "Post new");
        fresh.Status.Should().Be(SyncStatus.Pending);
        fresh.Authors.Should().Be("Patrick Klepek, Rob Zacny");
        fresh.ImageUrl.Should().Be("https://blog.example.com/new.jpg");
        fresh.Categories.Should().Equal("Feature", "Subscriber Only", "Letter Series");
        fresh.ContentHtml.Should().Be("<p>full</p>");
        fresh.Summary.Should().Be("Hello & welcome", "tags are stripped and entities decoded");
        var old = articles.Single(a => a.Title == "Post old");
        old.Status.Should().Be(SyncStatus.SkippedBacklog);
        old.ImageUrl.Should().Be("https://blog.example.com/old.jpg");
        old.Categories.Should().Equal("Archive");
        old.ContentHtml.Should().BeNull();
    }

    [Fact]
    public async Task LaterPolls_QueueNewItemsEvenWhenOld_AndIgnoreKnownOnes()
    {
        FeedReturns(Item("a", 2));
        await PollAsync();
        FeedReturns(Item("a", 2), Item("b", 90));

        await PollAsync();

        await using var db = NewDb();
        var articles = await db.FeedArticles.ToListAsync();
        articles.Should().HaveCount(2);
        articles.Single(a => a.Title == "Post b").Status.Should().Be(SyncStatus.Pending, "the backfill cutoff only applies to the first poll");
    }

    [Fact]
    public async Task Poll_SchedulesTheNextPollAndResetsFailures()
    {
        FeedReturns(Item("a", 1));
        await using (var db = NewDb())
        {
            var feed = await db.FeedSubscriptions.SingleAsync();
            feed.ConsecutiveFailureCount = 2;
            feed.LastErrorMessage = "old";
            await db.SaveChangesAsync();
        }

        await PollAsync();

        await using var check = NewDb();
        var polled = await check.FeedSubscriptions.SingleAsync();
        polled.LastPolledUtc.Should().Be(Start);
        polled.NextPollUtc.Should().Be(Start.AddMinutes(60));
        polled.ConsecutiveFailureCount.Should().Be(0);
        polled.LastErrorMessage.Should().BeNull();
    }

    [Fact]
    public async Task FetchFailure_CountsAFailure_KeepsFirstPollPending_AndWaitsAFullInterval()
    {
        Fetcher.FetchAsync(default!, default).ThrowsAsyncForAnyArgs(new FeedFetchException("The feed could not be reached."));

        await PollAsync();

        await using var db = NewDb();
        var feed = await db.FeedSubscriptions.SingleAsync();
        feed.ConsecutiveFailureCount.Should().Be(1);
        feed.LastErrorMessage.Should().Be("The feed could not be reached.");
        feed.LastPolledUtc.Should().BeNull("the backfill still has to be applied on the first successful poll");
        feed.NextPollUtc.Should().Be(Start.AddMinutes(60));
        (await db.FeedArticles.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task DuplicateItemsInOneFeed_AreStoredOnce()
    {
        FeedReturns(Item("a", 1), Item("a", 1));

        await PollAsync();

        await using var db = NewDb();
        (await db.FeedArticles.CountAsync()).Should().Be(1);
    }

    [Fact]
    public void DeduplicationHash_PrefersIdThenLinkThenTitleAndDate_AndIsPerFeed()
    {
        var feed = Guid.NewGuid();
        var byId = FeedPoller.DeduplicationHash(feed, new FeedItemInfo { Id = "g", Link = "l", Title = "t" });

        byId.Should().Be(FeedPoller.DeduplicationHash(feed, new FeedItemInfo { Id = "g", Link = "other" }));
        byId.Should().NotBe(FeedPoller.DeduplicationHash(Guid.NewGuid(), new FeedItemInfo { Id = "g" }));
        FeedPoller.DeduplicationHash(feed, new FeedItemInfo { Link = "l" }).Should().NotBe(byId);
        FeedPoller.DeduplicationHash(feed, new FeedItemInfo()).Should().BeNull();
    }

    [Fact]
    public void ToPlainText_TruncatesTo500()
    {
        FeedPoller.ToPlainText(new string('x', 800), FeedPoller.MaxSummaryLength)!.Length.Should().Be(500);
        FeedPoller.ToPlainText("  <br/> ", 500).Should().BeNull();
    }

    [Fact]
    public async Task Poll_ClampsScheduledNextPollToUserLimits_WithoutMutatingStoredInterval()
    {
        FeedReturns(Item("a", 1));
        var limits = Substitute.For<IFeedLimitsService>();
        limits.GetLimitsAsync(UserId, Arg.Any<CancellationToken>())
            .Returns(UserFeedLimits.Unlimited with { MinPollIntervalMinutes = 360 });

        await using (var db = NewDb())
        {
            var poller = new FeedPoller(db, Fetcher, Clock, NullLogger<FeedPoller>.Instance, limits);
            await poller.PollAsync(FeedId, default);
        }

        await using var check = NewDb();
        var polled = await check.FeedSubscriptions.SingleAsync();
        polled.PollIntervalMinutes.Should().Be(60, "stored preference is preserved");
        polled.NextPollUtc.Should().Be(Start.AddMinutes(360), "effective next poll respects the user's minimum interval");
    }

    [Fact]
    public async Task Poll_PausedFeed_IsSkipped()
    {
        FeedReturns(Item("a", 1));
        await using (var db = NewDb())
        {
            (await db.FeedSubscriptions.SingleAsync()).IsPaused = true;
            await db.SaveChangesAsync();
        }

        await PollAsync();

        await Fetcher.DidNotReceiveWithAnyArgs().FetchAsync(default!, default);
    }
}
