namespace RssToInstapaper.Shared.Contracts;

/// <summary><c>GET /api/bootstrap/status</c> response (specs/03-api-contracts.md §1).</summary>
public sealed record BootstrapStatusResponse(bool IsProvisioned);

/// <summary><c>POST /api/bootstrap</c> request. The Instapaper and public URL fields are optional.</summary>
public sealed record BootstrapRequest
{
    public string AdminUsername { get; init; } = string.Empty;
    public string AdminPassword { get; init; } = string.Empty;

    public string? InstapaperClientId { get; init; }

    /// <summary>Required when <see cref="InstapaperClientId"/> is set.</summary>
    public string? InstapaperClientSecret { get; init; }

    /// <summary>Externally reachable origin, e.g. <c>https://rss.example.com</c>; used to build the OAuth redirect URI.</summary>
    public string? PublicBaseUrl { get; init; }
}
