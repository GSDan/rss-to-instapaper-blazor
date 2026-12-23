# 02 - Domain Models & Data Entity Specification

```
+--------------------------+            +------------------------+
|     ApplicationUser      | 1        * |       InviteToken      |
|  (IdentityUser<Guid>)    |------------|------------------------|
|--------------------------|            | Id (PK)                |
| Id (PK)                  |            | TokenHash (unique)     |
| UserName                 |            | CreatedByUserId (FK)   |
| PasswordHash             |            | ExpiresUtc             |
| Role (Admin/User)        |            | ConsumedUtc            |
| EncryptedInstapaper...   |            | ConsumedByUserId       |
| InstapaperBlockedReason  |            +------------------------+
+--------------------------+
          | 1                              +------------------------+
          |                                |  AppSettings (1 row)   |
          | *                              |------------------------|
+--------------------------+               | IsProvisioned          |
|     FeedSubscription     |               | InstapaperClientId     |
|--------------------------|               | EncryptedClientSecret  |
| Id (PK)                  |               | PublicBaseUrl          |
| UserId (FK)              |               +------------------------+
| Title                    |
| FeedUrl                  |
| ImageUrl                 |
| PollIntervalMinutes      |
| PreferFeedContent        |
| FallbackToUrl...         |
| LastPolledUtc            |
| NextPollUtc              |
| HealthStatus             |
| LastErrorMessage         |
| IsPaused                 |
+--------------------------+
          | 1
          |
          | *
+--------------------------+
|       FeedArticle        |
|--------------------------|
| Id (PK)                  |
| FeedSubscriptionId (FK)  |
| ArticleDeduplicationHash |
| ArticleUrl               |
| Title / Authors / Summary|
| ImageUrl / Categories    |
| ContentHtml              |
| PublishedUtc             |
| Status                   |
| DeliveryType             |
| RetryCount               |
| NextRetryUtc             |
| LastErrorMessage         |
| InstapaperBookmarkId     |
+--------------------------+
```

## Entity Classes

### ApplicationUser
Derives from ASP.NET Core Identity's `IdentityUser<Guid>`, which supplies `Id`, `UserName`, `NormalizedUserName`, `PasswordHash`, `SecurityStamp`, `ConcurrencyStamp` and lockout fields. Passwords use Identity's default PBKDF2 hasher. `Role` is a column (not Identity role tables) and is emitted as a role claim at sign-in.

```csharp
public enum UserRole { Admin = 1, User = 2 }

public class ApplicationUser : IdentityUser<Guid>
{
    public UserRole Role { get; set; } = UserRole.User;

    // Instapaper API v2 connection (OAuth 2.0 bearer token; tokens do not expire)
    public string? EncryptedInstapaperAccessToken { get; set; } // IDataProtector ciphertext
    public long? InstapaperUserId { get; set; }                 // from /oauth2/token or /api/2/me (account `id`); null until connected
    public string? InstapaperUsername { get; set; }             // display only (account `username` from the same response)
    public DateTime? InstapaperConnectedUtc { get; set; }

    // Set when Instapaper returns 401/402/403: all pushes for this user are paused.
    public string? InstapaperBlockedReason { get; set; }        // e.g. "HTTP 401: <message>"
    public DateTime? InstapaperBlockedUtc { get; set; }

    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

    public ICollection<FeedSubscription> Feeds { get; set; } = new List<FeedSubscription>();
    public ICollection<InviteToken> CreatedInvites { get; set; } = new List<InviteToken>();
}
```

### InviteToken
```csharp
public class InviteToken
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string TokenHash { get; set; } = string.Empty; // SHA-256 (lower-case hex) of the plain token "inv_" + base64url(32 CSPRNG bytes); plain token never stored
    public Guid CreatedByUserId { get; set; }
    public ApplicationUser CreatedByUser { get; set; } = null!;
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime ExpiresUtc { get; set; }
    public DateTime? ConsumedUtc { get; set; }
    public Guid? ConsumedByUserId { get; set; }
}
```

### AppSettings
```csharp
public class AppSettings
{
    public int Id { get; set; } = 1; // Singleton row
    public bool IsProvisioned { get; set; } = false;

    // Instapaper OAuth 2.0 application credentials (Client ID == former v1 Consumer Key).
    // Optional: without them only the pasted-token connection method is available.
    public string? InstapaperClientId { get; set; }
    public string? EncryptedInstapaperClientSecret { get; set; }

    // Externally reachable base URL, e.g. "https://rss.example.com". Used to build the OAuth redirect_uri.
    public string? PublicBaseUrl { get; set; }

    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
}
```

### FeedSubscription
```csharp
public enum FeedHealthStatus { Healthy = 1, Warning = 2, Error = 3 }

public class FeedSubscription
{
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
    public bool IsPaused { get; set; } = false; // paused feeds are visible, excluded from polling/background pushes and from active-feed limits
    public DateTime? DeletedUtc { get; set; }  // soft delete: hidden (global query filter) and never polled; re-adding the same URL clears it

    public ICollection<FeedArticle> Articles { get; set; } = new List<FeedArticle>();
}
```

### FeedArticle
```csharp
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
```

## EF Core Configuration

- **Context:** `AppDbContext : IdentityDbContext<ApplicationUser, IdentityRole<Guid>, Guid>`.
- **Connection:** `Data Source={DataDirectory}/app.db`; `PRAGMA journal_mode=WAL;` and `PRAGMA busy_timeout=5000;` executed on connection open. Migrations are applied at startup.
- **Enums:** stored as strings (`HasConversion<string>()`).
- **DateTime:** all values are UTC; a value converter sets `DateTimeKind.Utc` on read.
- **Indexes:**
  - `FeedArticle (FeedSubscriptionId, ArticleDeduplicationHash)`: unique.
  - `FeedArticle (Status, NextRetryUtc)`: retry sweep.
  - `FeedSubscription (NextPollUtc)`: poll sweep.
  - `FeedSubscription (UserId)`.
  - `InviteToken (TokenHash)`: unique.
- **Delete behaviour:** `ApplicationUser → FeedSubscription → FeedArticle` cascade. `InviteToken.CreatedByUserId` restrict.
- **Tenancy:** every feed/article query filters by the authenticated user's id; access to another user's feed returns `404`.
