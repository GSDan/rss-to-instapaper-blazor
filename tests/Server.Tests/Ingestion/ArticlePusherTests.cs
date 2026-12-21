using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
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

    private async Task<bool> PushNowAsync(Guid articleId)
    {
        await using var db = NewDb();
        var article = db.FeedArticles.Include(a => a.FeedSubscription).Single(a => a.Id == articleId);
        return await NewPusher(db).PushNowAsync(article, db.Users.Single(u => u.Id == UserId), default);
    }

    [Theory]
    [InlineData(SyncStatus.SkippedBacklog)]
    [InlineData(SyncStatus.Failed)]
    [InlineData(SyncStatus.Pending)]
    [InlineData(SyncStatus.Pushed)]
    public async Task PushNow_PushesAnyArticleAtOnce_WhateverItsStatusOrSchedule(SyncStatus status)
    {
        var id = AddArticle(a =>
        {
            a.Status = status;
            a.RetryCount = status == SyncStatus.Pending ? 2 : 0;
            a.NextRetryUtc = status == SyncStatus.Pending ? Start.AddHours(3) : null;
            a.LastErrorMessage = status == SyncStatus.Failed ? "boom" : null;
        });

        (await PushNowAsync(id)).Should().BeTrue();

        var article = Load(id);
        article.Status.Should().Be(SyncStatus.Pushed);
        article.PushedUtc.Should().Be(Start);
        article.NextRetryUtc.Should().BeNull();
        article.LastErrorMessage.Should().BeNull();
        await Bookmarks.Received(1).AddAsync(Token, Arg.Any<BookmarkRequest>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(SyncStatus.Failed)]
    [InlineData(SyncStatus.SkippedBacklog)]
    public async Task PushNow_FailedOrSkippedArticle_StartsOverWithAFreshRetryBudget(SyncStatus status)
    {
        var id = AddArticle(a => { a.Status = status; a.RetryCount = 3; });
        BookmarksThrow(Failure(503, InstapaperErrorCategory.Transient));

        await PushNowAsync(id);

        var article = Load(id);
        article.Status.Should().Be(SyncStatus.Pending, "a transient failure schedules retry 1 rather than failing straight away");
        article.RetryCount.Should().Be(1);
        article.NextRetryUtc.Should().BeCloseTo(Start.AddMinutes(15), TimeSpan.FromMinutes(2));
    }

    [Fact]
    public async Task PushNow_PendingArticleKeepsItsRetryCount_WhenTheTransientFailureRepeats()
    {
        var id = AddArticle(a => { a.RetryCount = 3; a.NextRetryUtc = Start.AddHours(3); });
        BookmarksThrow(Failure(503, InstapaperErrorCategory.Transient));

        await PushNowAsync(id);

        Load(id).Status.Should().Be(SyncStatus.Failed, "the normal rules apply: this was the 4th attempt");
    }

    [Fact]
    public async Task PushNow_AccountBlocked_KeepsTheArticlePendingAndPausesTheUser()
    {
        var id = AddArticle();
        BookmarksThrow(Failure(401, InstapaperErrorCategory.AccountBlocked, "Invalid token"));

        (await PushNowAsync(id)).Should().BeTrue();

        Load(id).Status.Should().Be(SyncStatus.Pending);
        Load(id).RetryCount.Should().Be(0);
        LoadUser().InstapaperBlockedReason.Should().Be("HTTP 401: Invalid token");
    }

    [Fact]
    public async Task PushNow_UnreadableToken_AttemptsNothingAndPausesTheUser()
    {
        var id = AddArticle();
        Encryption.Unprotect("cipher").Throws(new CryptographicException("no key"));

        (await PushNowAsync(id)).Should().BeFalse();

        await Bookmarks.DidNotReceiveWithAnyArgs().AddAsync(default!, default!, default);
        Load(id).Status.Should().Be(SyncStatus.Pending);
        LoadUser().InstapaperBlockedReason.Should().Be(RssToInstapaper.Server.Ingestion.ArticlePusher.UnreadableTokenReason);
    }

    [Fact]
    public async Task UrlOnly_SendsTheUrlTitleAndDescription_WithTheDecryptedToken()
    {
        var id = AddArticle(a => a.Summary = "short");

        await PushAsync();

        await Bookmarks.Received(1).AddAsync(Token,
            Arg.Is<BookmarkRequest>(r => r.Url == "https://blog.example.com/a" && r.Title == "A" && r.Author == "Blog"
                && r.Description == "short" && r.Content == null && r.PrivateSource == null),
            Arg.Any<CancellationToken>());
        var article = Load(id);
        article.Status.Should().Be(SyncStatus.Pushed);
        article.DeliveryType.Should().Be(DeliveryMethod.UrlScrapeFallback);
        article.InstapaperBookmarkId.Should().Be(1001);
        article.PushedUtc.Should().Be(Start);
    }

    [Fact]
    public async Task Push_FormatsAuthorWithFeedTitleInParentheses_WhenArticleHasAuthors()
    {
        await using (var db = NewDb())
        {
            db.FeedSubscriptions.Single().Title = "Remap Radio articles feed";
            await db.SaveChangesAsync();
        }
        AddArticle(a => a.Authors = "Patrick Klepek, Rob Zacny");

        await PushAsync();

        await Bookmarks.Received(1).AddAsync(Token,
            Arg.Is<BookmarkRequest>(r => r.Author == "Patrick Klepek, Rob Zacny (Remap Radio articles feed)"),
            Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("Patrick Klepek, Rob Zacny", "Remap Radio articles feed", "Patrick Klepek, Rob Zacny (Remap Radio articles feed)")]
    [InlineData(null, "Remap Radio articles feed", "Remap Radio articles feed")]
    [InlineData("   ", "Remap Radio articles feed", "Remap Radio articles feed")]
    [InlineData("Patrick Klepek", "", "Patrick Klepek")]
    [InlineData(null, "", null)]
    public void FormatAuthor_CombinesAuthorsAndFeedTitle(string? authors, string? feedTitle, string? expected) =>
        RssToInstapaper.Server.Ingestion.ArticlePusher.FormatAuthor(authors, feedTitle).Should().Be(expected);

    [Fact]
    public async Task Push_ImageFallback_PrefersArticleImageOverFeedImageAndFavicon()
    {
        await using (var db = NewDb())
        {
            db.FeedSubscriptions.Single().ImageUrl = "https://blog.example.com/feed.png";
            await db.SaveChangesAsync();
        }
        Favicons.GetAsync(default!, default).ReturnsForAnyArgs(
            new RssToInstapaper.Server.Feeds.Favicon([1], "image/png", new Uri("https://feeds.example.com/favicon.ico")));
        AddArticle(a => a.ImageUrl = "https://blog.example.com/article.jpg");

        await PushAsync();

        await Bookmarks.Received(1).AddAsync(Token,
            Arg.Is<BookmarkRequest>(r => r.Image == "https://blog.example.com/article.jpg"),
            Arg.Any<CancellationToken>());
        await Favicons.DidNotReceiveWithAnyArgs().GetAsync(default!, default);
    }

    [Fact]
    public async Task Push_ImageFallback_UsesFeedImageWhenArticleHasNone()
    {
        await using (var db = NewDb())
        {
            db.FeedSubscriptions.Single().ImageUrl = "https://blog.example.com/feed.png";
            await db.SaveChangesAsync();
        }
        Favicons.GetAsync(default!, default).ReturnsForAnyArgs(
            new RssToInstapaper.Server.Feeds.Favicon([1], "image/png", new Uri("https://feeds.example.com/favicon.ico")));
        AddArticle();

        await PushAsync();

        await Bookmarks.Received(1).AddAsync(Token,
            Arg.Is<BookmarkRequest>(r => r.Image == "https://blog.example.com/feed.png"),
            Arg.Any<CancellationToken>());
        await Favicons.DidNotReceiveWithAnyArgs().GetAsync(default!, default);
    }

    [Fact]
    public async Task Push_ImageFallback_UsesFaviconWhenNeitherArticleNorFeedHasImage()
    {
        Favicons.GetAsync(default!, default).ReturnsForAnyArgs(
            new RssToInstapaper.Server.Feeds.Favicon([1], "image/png", new Uri("https://feeds.example.com/favicon.ico")));
        AddArticle();

        await PushAsync();

        await Bookmarks.Received(1).AddAsync(Token,
            Arg.Is<BookmarkRequest>(r => r.Image == "https://feeds.example.com/favicon.ico"),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Push_ImageFallback_OmitsImageWhenNoArticleFeedOrFaviconImageExists()
    {
        AddArticle();

        await PushAsync();

        await Bookmarks.Received(1).AddAsync(Token,
            Arg.Is<BookmarkRequest>(r => r.Image == null && r.Tags == null),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Push_SendsAllArticleCategoriesAsTags()
    {
        AddArticle(a => a.Categories = ["Feature", "Subscriber Only", "Letter Series"]);

        await PushAsync();

        await Bookmarks.Received(1).AddAsync(Token,
            Arg.Is<BookmarkRequest>(r => r.Tags != null
                && r.Tags.Select(t => t.Name).SequenceEqual(new[] { "Feature", "Subscriber Only", "Letter Series" })),
            Arg.Any<CancellationToken>());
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
