using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using RssToInstapaper.Server.Feeds;
using RssToInstapaper.Server.Instapaper;
using RssToInstapaper.Server.Persistence;
using RssToInstapaper.Server.Persistence.Entities;
using RssToInstapaper.Server.Security;

namespace RssToInstapaper.Server.Ingestion;

public enum PushOutcome
{
    /// <summary>Carry on with the user's next article.</summary>
    Continue,

    /// <summary>Stop pushing for this user until the next tick (rate limited, or the account is blocked).</summary>
    StopUser,
}

/// <summary>Pushes pending articles to Instapaper and applies the error policy (specs/01-architecture-srs.md §4).</summary>
public sealed class ArticlePusher(
    AppDbContext db,
    IInstapaperBookmarkClient client,
    ITokenEncryptionService encryption,
    IFaviconService favicons,
    TimeProvider clock,
    IOptions<IngestionOptions> options,
    ILogger<ArticlePusher> logger)
{
    public const string UnreadableTokenReason = "The stored Instapaper token could not be read. Reconnect Instapaper.";

    private readonly IngestionOptions _options = options.Value;

    /// <summary>Pushes the user's due articles one at a time, oldest first, saving after each.</summary>
    public async Task PushDueAsync(Guid userId, CancellationToken ct)
    {
        var user = await db.Users.SingleOrDefaultAsync(u => u.Id == userId, ct);
        if (user?.EncryptedInstapaperAccessToken is null || user.InstapaperBlockedReason is not null)
        {
            return;
        }

        string token;
        try
        {
            token = encryption.Unprotect(user.EncryptedInstapaperAccessToken);
        }
        catch (CryptographicException)
        {
            await BlockAsync(user, UnreadableTokenReason, ct); // key ring lost: only reconnecting helps
            return;
        }

        var now = clock.GetUtcNow().UtcDateTime;
        var due = await db.FeedArticles
            .Include(a => a.FeedSubscription)
            .Where(a => a.FeedSubscription.UserId == userId
                && !a.FeedSubscription.IsPaused
                && a.Status == SyncStatus.Pending
                && (a.NextRetryUtc == null || a.NextRetryUtc <= now))
            .OrderBy(a => a.PublishedUtc)
            .Take(_options.MaxPushesPerUserPerTick)
            .ToListAsync(ct);

        var first = true;
        foreach (var article in due)
        {
            if (!first && _options.PushDelay > TimeSpan.Zero)
            {
                await Task.Delay(_options.PushDelay, clock, ct);
            }
            first = false;

            var outcome = await PushAsync(article, user, token, ct);
            await db.SaveChangesAsync(ct);
            if (outcome == PushOutcome.StopUser)
            {
                break;
            }
        }
    }

    /// <summary>
    /// Manual sync of one article: pushes it immediately whatever its status or schedule, then saves.
    /// A failed or skipped article starts over with a fresh retry budget; otherwise the normal error policy applies.
    /// Returns false, having attempted nothing, when the stored token can't be read (the user is then blocked).
    /// </summary>
    public async Task<bool> PushNowAsync(FeedArticle article, ApplicationUser user, CancellationToken ct)
    {
        string token;
        try
        {
            token = encryption.Unprotect(user.EncryptedInstapaperAccessToken!);
        }
        catch (CryptographicException)
        {
            await BlockAsync(user, UnreadableTokenReason, ct);
            return false;
        }

        if (article.Status is SyncStatus.Failed or SyncStatus.SkippedBacklog)
        {
            article.Status = SyncStatus.Pending;
            article.RetryCount = 0;
            article.NextRetryUtc = null;
            article.LastErrorMessage = null;
        }

        await PushAsync(article, user, token, ct);
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>Pushes one article now, regardless of its schedule, and records the result on the entities (not saved).</summary>
    public async Task<PushOutcome> PushAsync(FeedArticle article, ApplicationUser user, string token, CancellationToken ct)
    {
        var feed = article.FeedSubscription;
        var imageUrl = await ResolveImageUrlAsync(article, feed, ct);
        var plan = Plan(article, feed, imageUrl, out var problem);
        if (plan is null)
        {
            article.Status = SyncStatus.Failed;
            article.NextRetryUtc = null;
            article.LastErrorMessage = problem;
            return PushOutcome.Continue;
        }

        try
        {
            MarkPushed(article, plan.Value.Delivery, await client.AddAsync(token, plan.Value.Request, ct));
            return PushOutcome.Continue;
        }
        catch (InstapaperApiException ex)
            when (ex.Category == InstapaperErrorCategory.ArticleRejected
                && plan.Value.Delivery != DeliveryMethod.DirectContent
                && ContentPlan(article, feed, imageUrl) is { } withContent)
        {
            // URL-only was rejected (e.g. a page Instapaper can't scrape): try once more with the feed's content.
            logger.LogInformation("Instapaper rejected URL-only article {ArticleId} (HTTP {Status}); retrying with content", article.Id, ex.StatusCode);
            try
            {
                MarkPushed(article, withContent.Delivery, await client.AddAsync(token, withContent.Request, ct));
                return PushOutcome.Continue;
            }
            catch (InstapaperApiException second)
            {
                return await HandleFailureAsync(article, user, second, ct);
            }
        }
        catch (InstapaperApiException ex)
        {
            return await HandleFailureAsync(article, user, ex, ct);
        }
    }

    private async Task<PushOutcome> HandleFailureAsync(FeedArticle article, ApplicationUser user, InstapaperApiException ex, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        switch (ex.Category)
        {
            case InstapaperErrorCategory.Transient:
                IngestionRetryPolicy.HandleTransientFailure(article, now, ex.Message);
                if (article.NextRetryUtc is { } next && ex.RetryAfter is { } wait && now + wait > next)
                {
                    article.NextRetryUtc = now + wait; // honour Retry-After when it asks for longer than our schedule
                }
                // A 429 means Instapaper wants us to back off, so the rest of this user's queue waits for the next tick.
                return ex.StatusCode == 429 ? PushOutcome.StopUser : PushOutcome.Continue;

            case InstapaperErrorCategory.AccountBlocked:
                // The article stays Pending with its retry count intact: it is the account that is at fault.
                article.LastErrorMessage = ex.Message;
                await BlockAsync(user, $"HTTP {ex.StatusCode}: {ex.Message}", ct, saveNow: false);
                return PushOutcome.StopUser;

            default:
                article.Status = SyncStatus.Failed;
                article.NextRetryUtc = null;
                article.LastErrorMessage = ex.Message;
                logger.LogWarning("Instapaper rejected article {ArticleId} with HTTP {Status}", article.Id, ex.StatusCode);
                return PushOutcome.Continue;
        }
    }

    private async Task BlockAsync(ApplicationUser user, string reason, CancellationToken ct, bool saveNow = true)
    {
        user.InstapaperBlockedReason = reason;
        user.InstapaperBlockedUtc = clock.GetUtcNow().UtcDateTime;
        logger.LogWarning("Instapaper pushes paused for user {UserId}: {Reason}", user.Id, reason);
        if (saveNow)
        {
            await db.SaveChangesAsync(ct);
        }
    }

    private void MarkPushed(FeedArticle article, DeliveryMethod delivery, long? bookmarkId)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        article.Status = SyncStatus.Pushed;
        article.DeliveryType = delivery;
        article.InstapaperBookmarkId = bookmarkId;
        article.PushedUtc = now;
        article.NextRetryUtc = null;
        article.LastErrorMessage = null;
        article.ContentHtml = null; // only needed for retries
    }

    private async Task<string?> ResolveImageUrlAsync(FeedArticle article, FeedSubscription feed, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(article.ImageUrl))
        {
            return article.ImageUrl;
        }

        if (!string.IsNullOrWhiteSpace(feed.ImageUrl))
        {
            return feed.ImageUrl;
        }

        if (FeedFetcher.TryParseUrl(feed.FeedUrl, out var feedUri)
            && await favicons.GetAsync(feedUri, ct) is { } favicon)
        {
            return favicon.Url.AbsoluteUri;
        }

        return null;
    }

    private static (BookmarkRequest Request, DeliveryMethod Delivery)? Plan(FeedArticle article, FeedSubscription feed, string? imageUrl, out string? problem)
    {
        problem = null;
        var hasUrl = article.ArticleUrl.Length > 0;
        var hasContent = !string.IsNullOrWhiteSpace(article.ContentHtml);

        if (!hasUrl && !hasContent)
        {
            problem = "The feed item has neither a link nor content.";
            return null;
        }
        if (!hasUrl || (feed.PreferFeedContent && hasContent))
        {
            return ContentPlan(article, feed, imageUrl);
        }
        if (feed.PreferFeedContent && !feed.FallbackToUrlIfContentMissing)
        {
            problem = "The feed item has no content and URL fallback is switched off.";
            return null;
        }
        return (Build(article, feed, imageUrl, withContent: false), DeliveryMethod.UrlScrapeFallback);
    }

    private static (BookmarkRequest Request, DeliveryMethod Delivery)? ContentPlan(FeedArticle article, FeedSubscription feed, string? imageUrl) =>
        string.IsNullOrWhiteSpace(article.ContentHtml)
            ? null
            : (Build(article, feed, imageUrl, withContent: true), DeliveryMethod.DirectContent);

    private static BookmarkRequest Build(FeedArticle article, FeedSubscription feed, string? imageUrl, bool withContent) => new()
    {
        Url = article.ArticleUrl.Length > 0 ? article.ArticleUrl : null,
        Title = article.Title.Length > 0 ? article.Title : null,
        Author = FormatAuthor(article.Authors, feed.Title),
        Image = imageUrl,
        Tags = article.Categories.Count > 0 ? article.Categories.Select(c => new BookmarkTag(c)).ToList() : null,
        Description = article.Summary,
        Content = withContent ? article.ContentHtml : null,
        PrivateSource = withContent && article.ArticleUrl.Length == 0 ? feed.Title : null,
    };

    internal static string? FormatAuthor(string? articleAuthors, string? feedTitle)
    {
        var authors = articleAuthors?.Trim();
        var feed = feedTitle?.Trim();
        var hasAuthors = !string.IsNullOrEmpty(authors);
        var hasFeed = !string.IsNullOrEmpty(feed);

        return (hasAuthors, hasFeed) switch
        {
            (true, true) => $"{authors} ({feed})",
            (false, true) => feed,
            (true, false) => authors,
            _ => null,
        };
    }
}
