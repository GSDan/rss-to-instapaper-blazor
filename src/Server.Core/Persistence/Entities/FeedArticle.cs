namespace RssToInstapaper.Server.Persistence.Entities;

public enum SyncStatus { SkippedBacklog = 1, Pending = 2, Pushed = 3, Failed = 4 }
public enum DeliveryMethod { None = 0, DirectContent = 1, UrlScrapeFallback = 2 }

public class FeedArticle
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid FeedSubscriptionId { get; set; }
    public FeedSubscription FeedSubscription { get; set; } = null!;

    public string ArticleDeduplicationHash { get; set; } = string.Empty; // SHA256(FeedId + (guid ?? link ?? title + published))
    public string ArticleUrl { get; set; } = string.Empty;               // empty when the item has no link (pushed via private_source)
    public string Title { get; set; } = string.Empty;
    public string? Authors { get; set; }      // comma-separated authors captured at ingest; combined with feed title for Instapaper `author`
    public string? ImageUrl { get; set; }     // explicit article image/thumbnail URL or first <img> in content, captured at ingest
    public List<string> Categories { get; set; } = []; // feed item categories (stored as JSON); sent as Instapaper `tags`
    public string? Summary { get; set; }      // plain text, sent as Instapaper `description`
    public string? ContentHtml { get; set; }  // full HTML captured at ingest so retries need no re-fetch; cleared when Pushed
    public DateTime PublishedUtc { get; set; }

    public SyncStatus Status { get; set; } = SyncStatus.Pending;
    public DeliveryMethod DeliveryType { get; set; } = DeliveryMethod.None;

    public int RetryCount { get; set; } = 0;  // 0..3, see 01 §4
    public DateTime? NextRetryUtc { get; set; }
    public string? LastErrorMessage { get; set; }

    public long? InstapaperBookmarkId { get; set; } // bookmark id returned by Instapaper on success
    public DateTime? PushedUtc { get; set; }
    public DateTime ProcessedUtc { get; set; } = DateTime.UtcNow;
}
