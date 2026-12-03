using Microsoft.EntityFrameworkCore;
using RssToInstapaper.Server.Persistence;
using RssToInstapaper.Server.Persistence.Entities;

namespace RssToInstapaper.Server.Ingestion;

/// <summary>Derives <see cref="FeedSubscription.HealthStatus"/> (specs/01-architecture-srs.md §4 "Feed Health Derivation").</summary>
public static class FeedHealth
{
    public const int ErrorFailureThreshold = 3;

    public static FeedHealthStatus Derive(int consecutiveFailures, bool accountUsable, bool hasFailedOrRetryingArticles) =>
        consecutiveFailures >= ErrorFailureThreshold || !accountUsable ? FeedHealthStatus.Error
        : hasFailedOrRetryingArticles ? FeedHealthStatus.Warning
        : FeedHealthStatus.Healthy;

    /// <summary>Recomputes every feed's status (and the error text for blocked accounts) and saves what changed.</summary>
    public static Task RefreshAllAsync(AppDbContext db, CancellationToken ct) => RefreshAsync(db, feedId: null, ct);

    /// <summary>Recomputes one feed's status, or every feed's when <paramref name="feedId"/> is null.</summary>
    public static async Task RefreshAsync(AppDbContext db, Guid? feedId, CancellationToken ct)
    {
        var rows = await db.FeedSubscriptions
            .Where(f => feedId == null || f.Id == feedId)
            .Select(f => new
            {
                Feed = f,
                AccountUsable = f.User.EncryptedInstapaperAccessToken != null && f.User.InstapaperBlockedReason == null,
                Problem = f.Articles.Any(a => a.Status == SyncStatus.Failed || (a.Status == SyncStatus.Pending && a.RetryCount > 0)),
            })
            .ToListAsync(ct);

        foreach (var row in rows)
        {
            row.Feed.HealthStatus = Derive(row.Feed.ConsecutiveFailureCount, row.AccountUsable, row.Problem);
        }
        await db.SaveChangesAsync(ct);
    }
}
