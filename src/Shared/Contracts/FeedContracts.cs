namespace RssToInstapaper.Shared.Contracts;

public enum BackfillUnit { Days = 1, Weeks = 2, Months = 3 }

/// <summary>Backfill window shared by inspect and create; the server turns it into a cutoff date.</summary>
public static class Backfill
{
    public const int MaxValue = 120;
    public const int DefaultValue = 1;
    public const BackfillUnit DefaultUnit = BackfillUnit.Months;

    public static DateTime Cutoff(DateTime nowUtc, int value, BackfillUnit unit) => unit switch
    {
        BackfillUnit.Days => nowUtc.AddDays(-value),
        BackfillUnit.Weeks => nowUtc.AddDays(-7 * value),
        _ => nowUtc.AddMonths(-value),
    };
}

/// <summary><c>POST /api/feeds/inspect</c> request (specs/03-api-contracts.md §4).</summary>
public sealed record InspectFeedRequest
{
    public string FeedUrl { get; init; } = string.Empty;
    public int BackfillValue { get; init; } = Backfill.DefaultValue;
    public BackfillUnit BackfillUnit { get; init; } = Backfill.DefaultUnit;
}

public sealed record InspectFeedResponse(
    string Title,
    int TotalItemsInFeed,
    int ItemsMatchingBackfill,
    bool HasFullContentBodies,
    int ItemsMissingContentCount,
    string? Warning);

/// <summary><c>POST /api/feeds</c> request.</summary>
public sealed record CreateFeedRequest
{
    public const int MaxUrlLength = 2048;
    public const int MaxTitleLength = 200;

    public string FeedUrl { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public int PollIntervalMinutes { get; init; } = 60;
    public bool PreferFeedContent { get; init; }
    public bool FallbackToUrlIfContentMissing { get; init; } = true;
    public int BackfillValue { get; init; } = Backfill.DefaultValue;
    public BackfillUnit BackfillUnit { get; init; } = Backfill.DefaultUnit;
}

/// <summary>Whether a feed is waiting for, or in the middle of, a sync (the worker runs once a minute).</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter))]
public enum FeedSyncState { Idle = 1, Scheduled = 2, Syncing = 3 }

/// <summary>A feed as listed on the dashboard (<c>GET /api/feeds</c>).</summary>
public sealed record FeedSummaryDto
{
    public Guid Id { get; init; }
    public string Title { get; init; } = string.Empty;
    public string FeedUrl { get; init; } = string.Empty;
    public string? ImageUrl { get; init; }
    public int PollIntervalMinutes { get; init; }
    public bool PreferFeedContent { get; init; }
    public bool FallbackToUrlIfContentMissing { get; init; }
    public string HealthStatus { get; init; } = "Healthy";
    public string? LastErrorMessage { get; init; }
    public DateTime? LastPolledUtc { get; init; }
    public DateTime NextPollUtc { get; init; }
    public int TotalArticlesTracked { get; init; }
    public int PushedArticlesCount { get; init; }
    public int FailedArticlesCount { get; init; }

    /// <summary>True when scheduled polling and background pushes are paused for this feed.</summary>
    public bool IsPaused { get; init; }

    /// <summary><c>Scheduled</c> means due at the next tick (a manual sync, or a new feed); <c>Syncing</c> means being read now.</summary>
    public FeedSyncState SyncState { get; init; } = FeedSyncState.Idle;
}

/// <summary>An article tracked for a feed (<c>GET /api/feeds/{id}/articles</c>).</summary>
public sealed record FeedArticleDto
{
    public Guid Id { get; init; }
    public string Title { get; init; } = string.Empty;
    public string? Authors { get; init; }
    public string? ImageUrl { get; init; }
    public IReadOnlyList<string> Categories { get; init; } = [];
    public string ArticleUrl { get; init; } = string.Empty;
    public DateTime PublishedUtc { get; init; }

    /// <summary><c>Pending</c>, <c>Pushed</c>, <c>Failed</c> or <c>SkippedBacklog</c>.</summary>
    public string Status { get; init; } = string.Empty;

    /// <summary><c>None</c>, <c>DirectContent</c> or <c>UrlScrapeFallback</c>.</summary>
    public string DeliveryType { get; init; } = string.Empty;
    public int RetryCount { get; init; }
    public DateTime? NextRetryUtc { get; init; }
    public string? LastErrorMessage { get; init; }
}

/// <summary>Outcome of a manual article sync (<c>POST /api/feeds/{id}/articles/{articleId}/sync</c>).</summary>
/// <param name="Status"><c>Pushed</c>, <c>Pending</c> (transient failure, retry scheduled) or <c>Failed</c>.</param>
/// <param name="SyncedAtUtc">When it was pushed; null unless <paramref name="Status"/> is <c>Pushed</c>.</param>
public sealed record ArticleSyncResponse(string Status, DateTime? SyncedAtUtc, string? LastErrorMessage);

public sealed record FeedArticlePage(IReadOnlyList<FeedArticleDto> Items, int TotalCount, int Page, int PageSize);

/// <summary><c>PUT /api/feeds/{id}</c> request. The feed URL and backfill cannot be changed.</summary>
public sealed record UpdateFeedRequest
{
    public string Title { get; init; } = string.Empty;
    public int PollIntervalMinutes { get; init; } = 60;
    public bool PreferFeedContent { get; init; }
    public bool FallbackToUrlIfContentMissing { get; init; } = true;
}
