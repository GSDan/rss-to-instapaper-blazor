namespace RssToInstapaper.Shared.Contracts;

/// <summary><c>POST /api/invites</c> request (specs/03-api-contracts.md §2).</summary>
public sealed record CreateInviteRequest
{
    public const int MinDays = 1;
    public const int MaxDays = 30;
    public const int DefaultDays = 7;

    public int ExpiresInDays { get; init; } = DefaultDays;
}

/// <summary>
/// <c>POST /api/invites</c> response. The plain token is shown once and never stored server-side.
/// <see cref="InviteUrl"/> is app-relative and carries the token in the fragment so it never reaches server logs.
/// </summary>
public sealed record CreateInviteResponse(string InviteToken, string InviteUrl, DateTime ExpiresUtc);

/// <summary><c>POST /api/auth/register-with-token</c> request.</summary>
public sealed record RegisterRequest
{
    public string InviteToken { get; init; } = string.Empty;
    public string Username { get; init; } = string.Empty;
    public string Password { get; init; } = string.Empty;
}

/// <summary><c>PUT /api/user/password</c> request.</summary>
public sealed record ChangePasswordRequest
{
    public string CurrentPassword { get; init; } = string.Empty;
    public string NewPassword { get; init; } = string.Empty;
}

/// <summary><c>PUT /api/user/credentials</c> request: a pasted Instapaper access token (specs/03-api-contracts.md §3).</summary>
public sealed record SaveInstapaperTokenRequest
{
    /// <summary>Generous upper bound; real tokens are far shorter. Stops absurd payloads reaching the encryptor.</summary>
    public const int MaxLength = 2048;

    public string AccessToken { get; init; } = string.Empty;
}

/// <summary>Builds and reads invite links. Shared so the server's URL and the client's parser can't drift.</summary>
public static class InviteLinks
{
    public const string TokenPrefix = "inv_";
    public const string RegisterPath = "/register";
    private const string FragmentKey = "token=";

    /// <summary>App-relative link, e.g. <c>/register#token=inv_…</c>.</summary>
    public static string RelativeUrl(string token) => $"{RegisterPath}#{FragmentKey}{Uri.EscapeDataString(token)}";

    /// <summary>Reads the token from a URL's fragment (<c>#token=…</c>); null if absent or empty.</summary>
    public static string? TryReadToken(string url)
    {
        var hash = url.IndexOf('#');
        if (hash < 0)
        {
            return null;
        }

        foreach (var part in url[(hash + 1)..].Split('&'))
        {
            if (part.StartsWith(FragmentKey, StringComparison.Ordinal))
            {
                var value = Uri.UnescapeDataString(part[FragmentKey.Length..]).Trim();
                return value.Length == 0 ? null : value;
            }
        }
        return null;
    }
}
