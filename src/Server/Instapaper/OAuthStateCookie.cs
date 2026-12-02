using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;

namespace RssToInstapaper.Server.Instapaper;

/// <summary>
/// The OAuth <c>state</c> (specs/01-architecture-srs.md §5.1): a random value kept in a short-lived, HttpOnly,
/// data-protected cookie bound to the signed-in user. The callback only proceeds if the <c>state</c> query value
/// matches the cookie <b>and</b> the cookie was issued to the same user, which defeats login-CSRF on the callback.
/// </summary>
internal sealed class OAuthStateCookie(IDataProtectionProvider provider, TimeProvider clock)
{
    public const string CookieName = ".RssToInstapaper.OAuthState";
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    private readonly IDataProtector _protector = provider.CreateProtector("RssToInstapaper.OAuthState.v1");

    /// <summary>Creates a state, sets the cookie, and returns the value to send to Instapaper.</summary>
    public string Issue(HttpContext context, Guid userId)
    {
        var state = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var expires = clock.GetUtcNow().Add(Lifetime);
        var payload = $"{userId:N}|{state}|{expires.ToUnixTimeSeconds()}";

        context.Response.Cookies.Append(CookieName, _protector.Protect(payload), Options(context, Lifetime));
        return state;
    }

    /// <summary>Single use: the cookie is removed whatever the outcome.</summary>
    public bool Consume(HttpContext context, Guid userId, string? presentedState)
    {
        var cookie = context.Request.Cookies[CookieName];
        context.Response.Cookies.Delete(CookieName, Options(context, null));

        if (string.IsNullOrEmpty(cookie) || string.IsNullOrEmpty(presentedState))
        {
            return false;
        }

        string payload;
        try
        {
            payload = _protector.Unprotect(cookie);
        }
        catch (CryptographicException)
        {
            return false;
        }

        var parts = payload.Split('|');
        return parts.Length == 3
            && parts[0] == userId.ToString("N")
            && long.TryParse(parts[2], out var expiry)
            && clock.GetUtcNow().ToUnixTimeSeconds() <= expiry
            && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(parts[1]), Encoding.UTF8.GetBytes(presentedState));
    }

    // Lax (not Strict): the callback is a top-level navigation from instapaper.com, which Strict cookies would miss.
    private static CookieOptions Options(HttpContext context, TimeSpan? maxAge) => new()
    {
        HttpOnly = true,
        SameSite = SameSiteMode.Lax,
        Secure = context.Request.IsHttps,
        Path = "/api/instapaper",
        MaxAge = maxAge,
        IsEssential = true,
    };
}
