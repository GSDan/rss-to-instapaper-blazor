using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using RssToInstapaper.Server.Feeds;
using RssToInstapaper.Server.Ingestion;
using RssToInstapaper.Server.Instapaper;
using RssToInstapaper.Server.Persistence;
using RssToInstapaper.Server.Persistence.Entities;

namespace RssToInstapaper.Server.Tests.Ingestion;

public sealed class FeedPollingBackgroundServiceTests : IngestionTestBase
{
    private ServiceProvider BuildServices()
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => Database.CreateContext());
        services.AddSingleton(Fetcher);
        services.AddSingleton(Bookmarks);
        services.AddSingleton(Encryption);
        services.AddSingleton(Favicons);
        services.AddSingleton<TimeProvider>(Clock);
        services.AddSingleton(Microsoft.Extensions.Options.Options.Create(Options));
        services.AddLogging();
        services.AddScoped<FeedPoller>();
        services.AddScoped<ArticlePusher>();
        return services.BuildServiceProvider();
    }

    private FeedPollingBackgroundService NewService(ServiceProvider sp, FeedSyncTracker? tracker = null) =>
        new(sp.GetRequiredService<IServiceScopeFactory>(), tracker ?? new FeedSyncTracker(), Clock, Microsoft.Extensions.Options.Options.Create(Options),
            NullLogger<FeedPollingBackgroundService>.Instance);

    [Fact]
    public async Task Tick_PollsDueFeeds_ThenPushesTheNewArticles_AndSkipsFeedsNotDue()
    {
        FeedReturns(
            new FeedItemInfo { Id = "a", Link = "https://blog.example.com/a", Title = "A", PublishedUtc = Start.AddDays(-1) },
            new FeedItemInfo { Id = "b", Link = "https://blog.example.com/b", Title = "B", PublishedUtc = Start.AddDays(-2) });
        await using var sp = BuildServices();
        var service = NewService(sp);

        await service.RunTickAsync(default);

        await using var db = NewDb();
        (await db.FeedArticles.Select(a => a.Status).ToListAsync()).Should().AllBeEquivalentTo(SyncStatus.Pushed);
        Bookmarks.ReceivedWithAnyArgs(2).AddAsync(default!, default!, default).Ignore();

        // The feed isn't due again for an hour, so a second tick doesn't fetch it.
        Fetcher.ClearReceivedCalls();
        await service.RunTickAsync(default);
        await Fetcher.DidNotReceiveWithAnyArgs().FetchAsync(default!, default);

        Clock.Advance(TimeSpan.FromMinutes(61));
        await service.RunTickAsync(default);
        await Fetcher.ReceivedWithAnyArgs(1).FetchAsync(default!, default);
    }

    [Fact]
    public async Task Tick_KeepsTheFeedSyncing_UntilItsArticlesAreAlsoPushed()
    {
        FeedReturns(new FeedItemInfo { Id = "a", Link = "https://blog.example.com/a", Title = "A", PublishedUtc = Start.AddDays(-1) });
        var tracker = new FeedSyncTracker();
        var feedId = (await NewDb().FeedSubscriptions.SingleAsync()).Id;
        var syncingDuringPush = false;
        Bookmarks.AddAsync(default!, default!, default).ReturnsForAnyArgs(_ =>
        {
            syncingDuringPush = tracker.IsSyncing(feedId);
            return Task.FromResult<long?>(1);
        });
        await using var sp = BuildServices();

        await NewService(sp, tracker).RunTickAsync(default);

        syncingDuringPush.Should().BeTrue();
        tracker.IsSyncing(feedId).Should().BeFalse("the scope ends with the tick");
    }

    [Fact]
    public async Task Tick_OneFailingFeed_DoesNotStopTheOthers()
    {
        await using (var db = NewDb())
        {
            db.FeedSubscriptions.Add(new FeedSubscription
            {
                UserId = UserId, Title = "Second", FeedUrl = "https://second.example.com/rss", NextPollUtc = Start,
            });
            await db.SaveChangesAsync();
        }
        Fetcher.FetchAsync(Arg.Is<Uri>(u => u.Host == "feeds.example.com"), Arg.Any<CancellationToken>())
            .Returns<ParsedFeed>(_ => throw new InvalidOperationException("unexpected"));
        Fetcher.FetchAsync(Arg.Is<Uri>(u => u.Host == "second.example.com"), Arg.Any<CancellationToken>())
            .Returns(new ParsedFeed("Second", [new FeedItemInfo { Id = "x", Link = "https://second.example.com/x", Title = "X" }]));
        await using var sp = BuildServices();

        await NewService(sp).RunTickAsync(default);

        await using var check = NewDb();
        (await check.FeedArticles.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task Tick_PausedFeed_IsNeitherPolledNorPushed()
    {
        AddArticle();
        await using (var db = NewDb())
        {
            var feed = await db.FeedSubscriptions.SingleAsync();
            feed.IsPaused = true;
            feed.NextPollUtc = Start;
            await db.SaveChangesAsync();
        }
        await using var sp = BuildServices();

        await NewService(sp).RunTickAsync(default);

        await Fetcher.DidNotReceiveWithAnyArgs().FetchAsync(default!, default);
        await Bookmarks.DidNotReceiveWithAnyArgs().AddAsync(default!, default!, default);
        await using var check = NewDb();
        (await check.FeedArticles.SingleAsync()).Status.Should().Be(SyncStatus.Pending);
    }

    [Fact]
    public async Task Tick_BlockedUser_IsNotPushed_AndTheirFeedReportsError()
    {
        AddArticle();
        await using (var db = NewDb())
        {
            var feed = await db.FeedSubscriptions.SingleAsync();
            feed.NextPollUtc = Start.AddDays(1); // not due, so only the push path is exercised
            db.Users.Single().InstapaperBlockedReason = "HTTP 401: Invalid token";
            await db.SaveChangesAsync();
        }
        await using var sp = BuildServices();

        await NewService(sp).RunTickAsync(default);

        await Bookmarks.DidNotReceiveWithAnyArgs().AddAsync(default!, default!, default);
        await using var check = NewDb();
        (await check.FeedSubscriptions.SingleAsync()).HealthStatus.Should().Be(FeedHealthStatus.Error);
    }

    [Theory]
    [InlineData(0, true, false, FeedHealthStatus.Healthy)]
    [InlineData(2, true, false, FeedHealthStatus.Healthy)]
    [InlineData(3, true, false, FeedHealthStatus.Error)]
    [InlineData(0, false, false, FeedHealthStatus.Error)]
    [InlineData(0, true, true, FeedHealthStatus.Warning)]
    [InlineData(3, true, true, FeedHealthStatus.Error)]
    public void FeedHealth_Derive(int failures, bool accountUsable, bool problem, FeedHealthStatus expected) =>
        FeedHealth.Derive(failures, accountUsable, problem).Should().Be(expected);

    [Fact]
    public async Task Health_RetryingArticle_IsWarning_AndRecoversWhenPushed()
    {
        var id = AddArticle(a => { a.RetryCount = 1; a.NextRetryUtc = Start.AddMinutes(15); });
        await using (var db = NewDb()) await FeedHealth.RefreshAllAsync(db, default);
        await using (var db = NewDb()) (await db.FeedSubscriptions.SingleAsync()).HealthStatus.Should().Be(FeedHealthStatus.Warning);

        await using (var db = NewDb())
        {
            var article = await db.FeedArticles.SingleAsync(a => a.Id == id);
            article.Status = SyncStatus.Pushed;
            await db.SaveChangesAsync();
        }
        await using (var db = NewDb()) await FeedHealth.RefreshAllAsync(db, default);

        await using var check = NewDb();
        (await check.FeedSubscriptions.SingleAsync()).HealthStatus.Should().Be(FeedHealthStatus.Healthy);
    }
}

file static class TaskExtensions
{
    public static void Ignore(this Task<long?> task) { }
}
