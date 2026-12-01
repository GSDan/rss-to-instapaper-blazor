namespace RssToInstapaper.Server.Persistence.Entities;

/// <summary>Singleton row (<see cref="Id"/> is always <see cref="SingletonId"/>).</summary>
public class AppSettings
{
    public const int SingletonId = 1;

    public int Id { get; set; } = SingletonId;
    public bool IsProvisioned { get; set; } = false;

    // Instapaper OAuth 2.0 application credentials (Client ID == former v1 Consumer Key).
    // Optional: without them only the pasted-token connection method is available.
    public string? InstapaperClientId { get; set; }
    public string? EncryptedInstapaperClientSecret { get; set; }

    // Externally reachable base URL, e.g. "https://rss.example.com". Used to build the OAuth redirect_uri.
    public string? PublicBaseUrl { get; set; }

    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
}
