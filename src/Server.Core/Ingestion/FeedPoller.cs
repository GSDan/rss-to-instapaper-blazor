using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using RssToInstapaper.Server.Feeds;
using RssToInstapaper.Server.Persistence;
using RssToInstapaper.Server.Persistence.Entities;

namespace RssToInstapaper.Server.Ingestion;

/// <summary>Reads one feed and stores its new items (specs/01-architecture-srs.md §3 "Per-Poll Article Processing").</summary>
public sealed partial class FeedPoller(
    AppDbContext db,
    IFeedFetcher fetcher,
    TimeProvider clock,
    ILogger<FeedPoller> logger,
    IFeedLimitsService? feedLimits = null)
{
    public const int MaxSummaryLength = 500;

    public async Task PollAsync(Guid feedId, CancellationToken ct)
    {
        var feed = await db.FeedSubscriptions.SingleOrDefaultAsync(f => f.Id == feedId, ct);
        if (feed is null || feed.IsPaused || !FeedFetcher.TryParseUrl(feed.FeedUrl, out var url))
        {
            return;
        }

        var now = clock.GetUtcNow().UtcDateTime;
        var firstPoll = feed.LastPolledUtc is null;
        var limits = feedLimits is null ? UserFeedLimits.Unlimited : (await feedLimits.GetLimitsAsync(feed.UserId, ct)).Normalize();
        var effectiveInterval = limits.ClampPollInterval(feed.PollIntervalMinutes);
        feed.NextPollUtc = now.AddMinutes(effectiveInterval); // set up front: a failed poll still waits a full interval

        ParsedFeed parsed;
        try
        {
            parsed = await fetcher.FetchAsync(url, ct);
        }
        catch (FeedFetchException ex)
        {
            feed.ConsecutiveFailureCount++;
            feed.LastErrorMessage = ex.Message;
            logger.LogWarning("Polling feed {FeedId} failed: {Message}", feed.Id, ex.Message);
            await db.SaveChangesAsync(ct);
            return;
        }

        var known = (await db.FeedArticles
            .Where(a => a.FeedSubscriptionId == feed.Id)
            .Select(a => a.ArticleDeduplicationHash)
            .ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);

        foreach (var item in parsed.Items)
        {
            var hash = DeduplicationHash(feed.Id, item);
            if (hash is null || !known.Add(hash))
            {
                continue;
            }

            var published = item.PublishedUtc ?? now;
            var skip = firstPoll && feed.BackfillCutoffUtc is { } cutoff && item.PublishedUtc is { } date && date < cutoff;
            db.FeedArticles.Add(new FeedArticle
            {
                FeedSubscriptionId = feed.Id,
                ArticleDeduplicationHash = hash,
                ArticleUrl = item.Link ?? string.Empty,
                Title = item.Title,
                Authors = item.Authors,
                ImageUrl = item.ImageUrl,
                Categories = [.. item.Categories],
                Summary = ToPlainText(item.Summary, MaxSummaryLength),
                ContentHtml = skip ? null : item.ContentHtml, // backlog items are never pushed, so don't keep their bodies
                PublishedUtc = published,
                Status = skip ? SyncStatus.SkippedBacklog : SyncStatus.Pending,
                ProcessedUtc = now,
            });
        }

        feed.ImageUrl = parsed.ImageUrl;
        feed.LastPolledUtc = now;
        feed.ConsecutiveFailureCount = 0;
        feed.LastErrorMessage = null;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>SHA256(FeedId + (guid ?? link ?? title + published)); null when the item has nothing to identify it.</summary>
    internal static string? DeduplicationHash(Guid feedId, FeedItemInfo item)
    {
        var key = !string.IsNullOrWhiteSpace(item.Id) ? item.Id
            : !string.IsNullOrWhiteSpace(item.Link) ? item.Link
            : !string.IsNullOrWhiteSpace(item.Title) ? item.Title + "|" + item.PublishedUtc?.ToString("O")
            : null;
        return key is null
            ? null
            : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{feedId:D}|{key}")));
    }

    /// <summary>Strips tags and entities and truncates; used for Instapaper's plain-text <c>description</c>.</summary>
    internal static string? ToPlainText(string? html, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return null;
        }

        var text = WhitespaceRegex().Replace(WebUtility.HtmlDecode(TagRegex().Replace(html, " ")), " ").Trim();
        if (text.Length == 0)
        {
            return null;
        }
        return text.Length > maxLength ? text[..maxLength] : text;
    }

    [GeneratedRegex("<[^>]*>")]
    private static partial Regex TagRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();
}
