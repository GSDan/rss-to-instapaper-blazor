using System.Security.Cryptography;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using RssToInstapaper.Server.Instapaper;
using RssToInstapaper.Server.Persistence.Entities;

namespace RssToInstapaper.Server.Tests.Ingestion;

public sealed class ArticlePusherTests : IngestionTestBase
{
    private async Task PushAsync()
    {
        await using var db = NewDb();
        await NewPusher(db).PushDueAsync(UserId, default);
    }

    private void BookmarksThrow(InstapaperApiException ex) =>
        Bookmarks.AddAsync(default!, default!, default).ThrowsAsyncForAnyArgs(ex);

    [Fact]
    public async Task UrlOnly_SendsTheUrlTitleAndDescription_WithTheDecryptedToken()
    {
        var id = AddArticle(a => a.Summary = "short");

        await PushAsync();

        await Bookmarks.Received(1).AddAsync(Token,
            Arg.Is<BookmarkRequest>(r => r.Url == "https://blog.example.com/a" && r.Title == "A" && r.Description == "short"
                && r.Content == null && r.PrivateSource == null),
            Arg.Any<CancellationToken>());
        var article = Load(id);
        article.Status.Should().Be(SyncStatus.Pushed);
        article.DeliveryType.Should().Be(DeliveryMethod.UrlScrapeFallback);
        article.InstapaperBookmarkId.Should().Be(1001);
        article.PushedUtc.Should().Be(Start);
    }

    [Fact]
    public async Task PreferFeedContent_SendsContent_AndClearsItOnceStored()
    {
        await using (var db = NewDb())
        {
            db.FeedSubscriptions.Single().PreferFeedContent = true;
            await db.SaveChangesAsync();
        }
        var id = AddArticle(a => a.ContentHtml = "<p>body</p>");

        await PushAsync();

        await Bookmarks.Received(1).AddAsync(Token, Arg.Is<BookmarkRequest>(r => r.Content == "<p>body</p>" && r.Url != null), default);
        var article = Load(id);
        article.DeliveryType.Should().Be(DeliveryMethod.DirectContent);
        article.ContentHtml.Should().BeNull();
    }

    [Fact]
    public async Task PreferFeedContent_WithoutContent_FallsBackToTheUrl_OrFailsWhenFallbackIsOff()
    {
        await using (var db = NewDb())
        {
            var feed = db.FeedSubscriptions.Single();
            feed.PreferFeedContent = true;
            await db.SaveChangesAsync();
        }
        var fallback = AddArticle();
        await PushAsync();
        Load(fallback).DeliveryType.Should().Be(DeliveryMethod.UrlScrapeFallback);

        await using (var db = NewDb())
        {
            db.FeedSubscriptions.Single().FallbackToUrlIfContentMissing = false;
            await db.SaveChangesAsync();
        }
        var noFallback = AddArticle();
        await PushAsync();
        Load(noFallback).Status.Should().Be(SyncStatus.Failed);
    }

    [Fact]
    public async Task ItemWithoutLink_IsSentAsContentWithPrivateSource()
    {
        var id = AddArticle(a => { a.ArticleUrl = string.Empty; a.ContentHtml = "<p>x</p>"; });

        await PushAsync();

        await Bookmarks.Received(1).AddAsync(Token,
            Arg.Is<BookmarkRequest>(r => r.Url == null && r.Content == "<p>x</p>" && r.PrivateSource == "Blog"), default);
        Load(id).Status.Should().Be(SyncStatus.Pushed);
    }

    [Fact]
    public async Task ItemWithoutLinkOrContent_FailsWithoutCallingInstapaper()
    {
        var id = AddArticle(a => a.ArticleUrl = string.Empty);

        await PushAsync();

        Load(id).Status.Should().Be(SyncStatus.Failed);
        await Bookmarks.DidNotReceiveWithAnyArgs().AddAsync(default!, default!, default);
    }

    [Fact]
    public async Task Rejected400_UrlOnlyWithContent_RetriesOnceWithContent()
    {
        var id = AddArticle(a => a.ContentHtml = "<p>body</p>");
        Bookmarks.AddAsync(default!, default!, default).ReturnsForAnyArgs(
            _ => throw Failure(400, InstapaperErrorCategory.ArticleRejected),
            _ => Task.FromResult<long?>(7));

        await PushAsync();

        await Bookmarks.Received(2).AddAsync(Token, Arg.Any<BookmarkRequest>(), default);
        var article = Load(id);
        article.Status.Should().Be(SyncStatus.Pushed);
        article.DeliveryType.Should().Be(DeliveryMethod.DirectContent);
        article.InstapaperBookmarkId.Should().Be(7);
    }

    [Fact]
    public async Task Rejected400_WithoutContent_FailsImmediately()
    {
        var id = AddArticle();
        BookmarksThrow(Failure(400, InstapaperErrorCategory.ArticleRejected, "bad url"));

        await PushAsync();

        var article = Load(id);
        article.Status.Should().Be(SyncStatus.Failed);
        article.LastErrorMessage.Should().Be("bad url");
        article.RetryCount.Should().Be(0);
    }

    [Fact]
    public async Task Rejected400_ThenRejectedAgainWithContent_Fails()
    {
        var id = AddArticle(a => a.ContentHtml = "<p>x</p>");
        BookmarksThrow(Failure(400, InstapaperErrorCategory.ArticleRejected));

        await PushAsync();

        Load(id).Status.Should().Be(SyncStatus.Failed);
        await Bookmarks.ReceivedWithAnyArgs(2).AddAsync(default!, default!, default);
    }

    [Fact]
    public async Task Transient503_SchedulesARetry_AndKeepsGoing()
    {
        var first = AddArticle(a => a.PublishedUtc = Start.AddDays(-2));
        var second = AddArticle(a => a.PublishedUtc = Start.AddDays(-1));
        Bookmarks.AddAsync(default!, default!, default).ReturnsForAnyArgs(
            _ => throw Failure(503, InstapaperErrorCategory.Transient), _ => Task.FromResult<long?>(1));

        await PushAsync();

        var failed = Load(first);
        failed.Status.Should().Be(SyncStatus.Pending);
        failed.RetryCount.Should().Be(1);
        failed.NextRetryUtc.Should().BeCloseTo(Start.AddMinutes(15), TimeSpan.FromMinutes(2));
        Load(second).Status.Should().Be(SyncStatus.Pushed);
    }

    [Fact]
    public async Task Transient429_StopsTheUsersQueue_AndHonoursRetryAfter()
    {
        var first = AddArticle(a => a.PublishedUtc = Start.AddDays(-2));
        var second = AddArticle(a => a.PublishedUtc = Start.AddDays(-1));
        BookmarksThrow(Failure(429, InstapaperErrorCategory.Transient, retryAfter: TimeSpan.FromHours(2)));

        await PushAsync();

        await Bookmarks.ReceivedWithAnyArgs(1).AddAsync(default!, default!, default);
        Load(first).NextRetryUtc.Should().Be(Start.AddHours(2), "Retry-After is longer than the 15 minute step");
        Load(second).Status.Should().Be(SyncStatus.Pending);
        Load(second).RetryCount.Should().Be(0);
    }

    [Theory]
    [InlineData(401)]
    [InlineData(402)]
    [InlineData(403)]
    public async Task AccountBlocked_PausesTheUser_AndLeavesTheArticlePending(int status)
    {
        var id = AddArticle();
        var other = AddArticle();
        BookmarksThrow(Failure(status, InstapaperErrorCategory.AccountBlocked, "nope"));

        await PushAsync();

        var user = LoadUser();
        user.InstapaperBlockedReason.Should().Be($"HTTP {status}: nope");
        user.InstapaperBlockedUtc.Should().Be(Start);
        var article = Load(id);
        article.Status.Should().Be(SyncStatus.Pending);
        article.RetryCount.Should().Be(0, "a blocked account doesn't consume retries");
        await Bookmarks.ReceivedWithAnyArgs(1).AddAsync(default!, default!, default);

        // While blocked, nothing more is pushed.
        await PushAsync();
        await Bookmarks.ReceivedWithAnyArgs(1).AddAsync(default!, default!, default);
        Load(other).Status.Should().Be(SyncStatus.Pending);
    }

    [Fact]
    public async Task OnlyDueArticles_ArePushed()
    {
        var notYet = AddArticle(a => { a.RetryCount = 1; a.NextRetryUtc = Start.AddMinutes(10); });
        var due = AddArticle(a => { a.RetryCount = 1; a.NextRetryUtc = Start.AddMinutes(-1); });
        var skipped = AddArticle(a => a.Status = SyncStatus.SkippedBacklog);

        await PushAsync();

        Load(notYet).Status.Should().Be(SyncStatus.Pending);
        Load(due).Status.Should().Be(SyncStatus.Pushed);
        Load(skipped).Status.Should().Be(SyncStatus.SkippedBacklog);
    }

    [Fact]
    public async Task UnreadableToken_PausesTheUser_WithoutCallingInstapaper()
    {
        var id = AddArticle();
        Encryption.Unprotect("cipher").Throws(new CryptographicException("key ring lost"));

        await PushAsync();

        LoadUser().InstapaperBlockedReason.Should().NotBeNull();
        Load(id).Status.Should().Be(SyncStatus.Pending);
        await Bookmarks.DidNotReceiveWithAnyArgs().AddAsync(default!, default!, default);
    }

    [Fact]
    public async Task UserWithoutAToken_IsSkipped()
    {
        AddArticle();
        await using (var db = NewDb())
        {
            db.Users.Single().EncryptedInstapaperAccessToken = null;
            await db.SaveChangesAsync();
        }

        await PushAsync();

        await Bookmarks.DidNotReceiveWithAnyArgs().AddAsync(default!, default!, default);
    }

    [Fact]
    public async Task AtMostMaxPushesPerUserPerTick()
    {
        Options.MaxPushesPerUserPerTick = 2;
        for (var i = 0; i < 4; i++) AddArticle();

        await PushAsync();

        await Bookmarks.ReceivedWithAnyArgs(2).AddAsync(default!, default!, default);
    }
}
