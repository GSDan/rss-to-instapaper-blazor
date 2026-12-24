namespace RssToInstapaper.Server.Persistence.Entities;

public enum FeedHealthStatus { Healthy = 1, Warning = 2, Error = 3 }

public class FeedSubscription
{
    public const int MinPollIntervalMinutes = 15;
    public const int MaxPollIntervalMinutes = 1440;

    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public ApplicationUser User { get; set; } = null!;

    public string Title { get; set; } = string.Empty;
    public string FeedUrl { get; set; } = string.Empty; // Private RSS URL; never exposed to other users
    public string? ImageUrl { get; set; } // Feed-level image URL (<image>/<logo>/<itunes:image>), refreshed on poll

    public int PollIntervalMinutes { get; set; } = 60;  // allowed range 15..1440
    public bool PreferFeedContent { get; set; } = false;
    public bool FallbackToUrlIfContentMissing { get; set; } = true;

    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime? LastPolledUtc { get; set; }
    public DateTime NextPollUtc { get; set; } = DateTime.UtcNow;
    public DateTime? BackfillCutoffUtc { get; set; }    // first poll stores items published before this as SkippedBacklog

    public FeedHealthStatus HealthStatus { get; set; } = FeedHealthStatus.Healthy; // derived, see 01 §4
    public string? LastErrorMessage { get; set; }
    public int ConsecutiveFailureCount { get; set; } = 0;

    /// <summary>Paused feeds are visible and editable, but excluded from polling, background pushes, and active-feed limits.</summary>
    public bool IsPaused { get; set; }

    /// <summary>Soft delete: a deleted feed is hidden and never polled. Adding the same URL again revives it.</summary>
    public DateTime? DeletedUtc { get; set; }

    public ICollection<FeedArticle> Articles { get; set; } = new List<FeedArticle>();
}
