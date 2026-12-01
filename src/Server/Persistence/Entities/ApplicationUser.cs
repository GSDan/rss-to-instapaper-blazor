using Microsoft.AspNetCore.Identity;

namespace RssToInstapaper.Server.Persistence.Entities;

public enum UserRole { Admin = 1, User = 2 }

/// <summary>
/// Identity user. <see cref="Role"/> is a plain column (not Identity role tables) emitted as a role claim at sign-in.
/// See specs/02-data-models.md.
/// </summary>
public class ApplicationUser : IdentityUser<Guid>
{
    public UserRole Role { get; set; } = UserRole.User;

    // Instapaper API v2 connection (OAuth 2.0 bearer token; tokens do not expire)
    public string? EncryptedInstapaperAccessToken { get; set; } // IDataProtector ciphertext
    public long? InstapaperUserId { get; set; }                 // from /oauth2/token response; null for pasted tokens
    public string? InstapaperUsername { get; set; }             // display only
    public DateTime? InstapaperConnectedUtc { get; set; }

    // Set when Instapaper returns 401/402/403: all pushes for this user are paused.
    public string? InstapaperBlockedReason { get; set; }        // e.g. "HTTP 401: <message>"
    public DateTime? InstapaperBlockedUtc { get; set; }

    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;

    public ICollection<FeedSubscription> Feeds { get; set; } = new List<FeedSubscription>();
    public ICollection<InviteToken> CreatedInvites { get; set; } = new List<InviteToken>();
}
