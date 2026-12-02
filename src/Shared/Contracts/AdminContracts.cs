namespace RssToInstapaper.Shared.Contracts;

/// <summary>
/// <c>GET /api/admin/users</c> item. Deliberately carries no feed titles or URLs (tenancy isolation).
/// </summary>
public sealed record AdminUserResponse
{
    public Guid UserId { get; init; }
    public string Username { get; init; } = string.Empty;
    public string Role { get; init; } = string.Empty;
    public DateTime CreatedUtc { get; init; }
    public bool HasInstapaperCredentials { get; init; }
    public int FeedCount { get; init; }
}

/// <summary><c>GET /api/admin/settings</c> response. The client secret itself is never returned.</summary>
public sealed record AdminSettingsResponse
{
    public string? InstapaperClientId { get; init; }
    public bool HasInstapaperClientSecret { get; init; }
    public string? PublicBaseUrl { get; init; }

    /// <summary><c>{PublicBaseUrl}/api/instapaper/callback</c>, to register in the Instapaper dashboard; null without a base URL.</summary>
    public string? OauthRedirectUri { get; init; }
}

/// <summary>
/// <c>PUT /api/admin/settings</c> request.
/// <list type="bullet">
/// <item>Blank <see cref="InstapaperClientId"/> disables OAuth and clears the stored secret.</item>
/// <item>Null/blank <see cref="InstapaperClientSecret"/> keeps the existing secret.</item>
/// <item>Blank <see cref="PublicBaseUrl"/> clears it.</item>
/// </list>
/// </summary>
public sealed record UpdateAdminSettingsRequest
{
    public string? InstapaperClientId { get; init; }
    public string? InstapaperClientSecret { get; init; }
    public string? PublicBaseUrl { get; init; }
}
