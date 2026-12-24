namespace RssToInstapaper.Shared.Contracts;

/// <summary><c>POST /api/auth/login</c> request (specs/03-api-contracts.md §1).</summary>
public sealed record LoginRequest
{
    public string Username { get; init; } = string.Empty;
    public string Password { get; init; } = string.Empty;
}

/// <summary><c>GET /api/auth/me</c> response: the signed-in user as the client needs to see them.</summary>
public sealed record MeResponse
{
    public Guid UserId { get; init; }
    public string Username { get; init; } = string.Empty;

    /// <summary>Optional friendly display name resolved by <c>IUserDisplayNameProvider</c> (specs/07-extensibility.md §2.3).</summary>
    public string? DisplayName { get; init; }

    /// <summary><c>"Admin"</c> or <c>"User"</c>.</summary>
    public string Role { get; init; } = string.Empty;

    public bool HasInstapaperCredentials { get; init; }

    /// <summary>Null for pasted tokens or when not connected.</summary>
    public string? InstapaperUsername { get; init; }

    /// <summary>When the current token was saved; null when not connected.</summary>
    public DateTime? InstapaperConnectedUtc { get; init; }

    /// <summary>Set when Instapaper rejected the account (401/402/403) and pushes are paused, e.g. "HTTP 401: Invalid token".</summary>
    public string? InstapaperBlockedReason { get; init; }

    /// <summary>True when Client ID, Client Secret and Public Base URL are all configured.</summary>
    public bool InstapaperOAuthAvailable { get; init; }

    /// <summary>Effective feed limits for the user (specs/07-extensibility.md §3.4).</summary>
    public FeedLimitsDto FeedLimits { get; init; } = new();

    public bool IsAdmin => string.Equals(Role, Roles.Admin, StringComparison.Ordinal);
}

public static class Roles
{
    public const string Admin = "Admin";
    public const string User = "User";
}
