using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using RssToInstapaper.Server.Feeds;
using RssToInstapaper.Server.Ingestion;
using RssToInstapaper.Server.Instapaper;
using RssToInstapaper.Server.Persistence;
using RssToInstapaper.Server.Persistence.Entities;
using RssToInstapaper.Server.Security;
using RssToInstapaper.Server.Tests.Infrastructure;

namespace RssToInstapaper.Server.Tests.Ingestion;

public sealed class FakeClock(DateTime startUtc) : TimeProvider
{
    private DateTime _now = startUtc;
    public override DateTimeOffset GetUtcNow() => new(_now, TimeSpan.Zero);
    public void Advance(TimeSpan by) => _now += by;
}

/// <summary>An in-memory database with one user (connected to Instapaper) and one feed, plus stubbed collaborators.</summary>
public abstract class IngestionTestBase : IDisposable
{
    protected static readonly DateTime Start = new(2026, 11, 1, 12, 0, 0, DateTimeKind.Utc);
    protected const string Token = "plain-token";

    protected SqliteTestDatabase Database { get; } = new();
    protected FakeClock Clock { get; } = new(Start);
    protected IFeedFetcher Fetcher { get; } = Substitute.For<IFeedFetcher>();
    protected IInstapaperBookmarkClient Bookmarks { get; } = Substitute.For<IInstapaperBookmarkClient>();
    protected ITokenEncryptionService Encryption { get; } = Substitute.For<ITokenEncryptionService>();
    protected IFaviconService Favicons { get; } = Substitute.For<IFaviconService>();
    protected IngestionOptions Options { get; } = new() { PushDelay = TimeSpan.Zero };

    protected Guid UserId { get; private set; }
    protected Guid FeedId { get; private set; }

    protected IngestionTestBase()
    {
        Encryption.Unprotect("cipher").Returns(Token);
        Bookmarks.AddAsync(default!, default!, default).ReturnsForAnyArgs(Task.FromResult<long?>(1001));

        using var db = Database.CreateContext();
        var user = new ApplicationUser { UserName = "reader", EncryptedInstapaperAccessToken = "cipher" };
        var feed = new FeedSubscription
        {
            UserId = user.Id = Guid.NewGuid(),
            Title = "Blog",
            FeedUrl = "https://feeds.example.com/rss",
            PollIntervalMinutes = 60,
            BackfillCutoffUtc = Start.AddDays(-30),
            NextPollUtc = Start,
        };
        db.Users.Add(user);
        db.FeedSubscriptions.Add(feed);
        db.SaveChanges();
        UserId = user.Id;
        FeedId = feed.Id;
    }

    protected AppDbContext NewDb() => Database.CreateContext();

    protected FeedPoller NewPoller(AppDbContext db) => new(db, Fetcher, Clock, NullLogger<FeedPoller>.Instance);

    protected ArticlePusher NewPusher(AppDbContext db) =>
        new(db, Bookmarks, Encryption, Favicons, Clock, Microsoft.Extensions.Options.Options.Create(Options), NullLogger<ArticlePusher>.Instance);

    protected void FeedReturns(params FeedItemInfo[] items) => FeedReturns(feedImageUrl: null, items);

    protected void FeedReturns(string? feedImageUrl, params FeedItemInfo[] items) =>
        Fetcher.FetchAsync(default!, default).ReturnsForAnyArgs(new ParsedFeed("Blog", items, feedImageUrl));

    protected Guid AddArticle(Action<FeedArticle>? configure = null)
    {
        using var db = NewDb();
        var article = new FeedArticle
        {
            FeedSubscriptionId = FeedId,
            ArticleDeduplicationHash = Guid.NewGuid().ToString("N"),
            ArticleUrl = "https://blog.example.com/a",
            Title = "A",
            PublishedUtc = Start.AddDays(-1),
        };
        configure?.Invoke(article);
        db.FeedArticles.Add(article);
        db.SaveChanges();
        return article.Id;
    }

    protected FeedArticle Load(Guid articleId)
    {
        using var db = NewDb();
        return db.FeedArticles.Single(a => a.Id == articleId);
    }

    protected ApplicationUser LoadUser()
    {
        using var db = NewDb();
        return db.Users.Single(u => u.Id == UserId);
    }

    protected static InstapaperApiException Failure(int status, InstapaperErrorCategory category, string message = "boom", TimeSpan? retryAfter = null) =>
        new(status, category, message, retryAfter);

    public void Dispose() => Database.Dispose();
}
