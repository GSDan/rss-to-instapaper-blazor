using Microsoft.AspNetCore.Antiforgery;
using RssToInstapaper.Shared.Contracts;

namespace RssToInstapaper.Server.Security;

/// <summary>
/// Double-submit anti-forgery for the JSON API (specs/01-architecture-srs.md §2 "Anti-Forgery").
/// Two cookies are involved:
/// <list type="bullet">
/// <item><see cref="CookieTokenName"/>: the HttpOnly cookie token, unreadable by script.</item>
/// <item><see cref="RequestTokenCookieName"/>: the request token, readable by the WASM client, which echoes it
/// in the <see cref="HeaderName"/> header. The request token is bound to the cookie token and to the signed-in
/// user, so a cross-site attacker can neither read nor forge a matching pair.</item>
/// </list>
/// </summary>
public static class AntiforgeryServiceCollectionExtensions
{
    public const string HeaderName = AntiforgeryContract.HeaderName;
    public const string RequestTokenCookieName = AntiforgeryContract.RequestTokenCookieName;
    public const string CookieTokenName = ".RssToInstapaper.Antiforgery";

    public static IServiceCollection AddApiAntiforgery(this IServiceCollection services)
    {
        services.AddAntiforgery(options =>
        {
            options.HeaderName = HeaderName;
            options.Cookie.Name = CookieTokenName;
            options.Cookie.HttpOnly = true;
            options.Cookie.SameSite = SameSiteMode.Strict;
            // Not __Host- prefixed: that requires Secure, and plain-HTTP LAN access is a supported deployment.
            options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        });
        return services;
    }

    /// <summary>
    /// Issues a request token for <see cref="HttpContext.User"/> into the script-readable
    /// <see cref="RequestTokenCookieName"/> cookie (also creating the cookie token if needed).
    /// After a sign-in or sign-out, set <see cref="HttpContext.User"/> to the new principal first:
    /// tokens are bound to the user they were issued for.
    /// </summary>
    public static void IssueRequestToken(this IAntiforgery antiforgery, HttpContext context)
    {
        var tokens = antiforgery.GetAndStoreTokens(context);
        context.Response.Cookies.Append(RequestTokenCookieName, tokens.RequestToken!, new CookieOptions
        {
            HttpOnly = false, // the client must read it to echo it in the header
            SameSite = SameSiteMode.Strict,
            Secure = context.Request.IsHttps,
            Path = "/",
            IsEssential = true,
        });
    }
}
