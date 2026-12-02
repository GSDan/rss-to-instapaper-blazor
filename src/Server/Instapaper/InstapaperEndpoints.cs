using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using RssToInstapaper.Server.Persistence;
using RssToInstapaper.Server.Persistence.Entities;
using RssToInstapaper.Server.Security;
using RssToInstapaper.Shared.Contracts;

namespace RssToInstapaper.Server.Instapaper;

/// <summary>
/// Instapaper account connection (specs/03-api-contracts.md §3, specs/01-architecture-srs.md §5):
/// the OAuth 2.0 authorization-code flow plus pasted-token management. The access token is encrypted at rest
/// and is never returned to the browser.
/// </summary>
public static class InstapaperEndpoints
{
    public const string SettingsPath = "/settings";

    /// <summary>Shown beside the token field when Instapaper does not accept the pasted token.</summary>
    public const string InvalidTokenMessage = "Invalid token, please try again.";

    public static IEndpointRouteBuilder MapInstapaperEndpoints(this IEndpointRouteBuilder app)
    {
        // Browser navigations (top-level redirects can't carry the anti-forgery header); the user-bound
        // OAuth `state` protects them instead (specs/01 §2 "Supporting rules").
        app.MapGet("/api/instapaper/connect", ConnectAsync).RequireAuthorization();
        app.MapGet("/api/instapaper/callback", CallbackAsync).RequireAuthorization();

        // Rate limited: each call makes Instapaper verify an arbitrary token, so it must not be a way to probe tokens.
        app.MapPut("/api/user/credentials", SaveTokenAsync)
            .RequireAuthorization()
            .RequireRateLimiting(AuthRateLimiting.PolicyName);
        app.MapDelete("/api/user/credentials", DisconnectAsync).RequireAuthorization();
        app.MapPost("/api/user/credentials/resume", ResumeAsync).RequireAuthorization();

        return app;
    }

    // ---- OAuth flow ------------------------------------------------------------------------------------------

    private static async Task<IResult> ConnectAsync(
        UserManager<ApplicationUser> userManager,
        AppDbContext db,
        OAuthStateCookie stateCookie,
        IOptions<InstapaperOptions> options,
        HttpContext httpContext,
        CancellationToken ct)
    {
        var user = await userManager.GetUserAsync(httpContext.User);
        if (user is null)
        {
            return TypedResults.Unauthorized();
        }

        var settings = await db.AppSettings.AsNoTracking().SingleOrDefaultAsync(ct);
        if (settings is not { InstapaperClientId: { } clientId, EncryptedInstapaperClientSecret: not null, PublicBaseUrl: { } origin })
        {
            return ErrorRedirect(InstapaperOAuth.NotConfigured);
        }

        // The redirect URI comes from configuration, never from the request's Host header.
        var state = stateCookie.Issue(httpContext, user.Id);
        return TypedResults.Redirect(
            InstapaperOAuth.AuthorizeUrl(options.Value.BaseUrl, clientId, PublicBaseUrl.RedirectUri(origin), state));
    }

    private static async Task<IResult> CallbackAsync(
        string? code,
        string? state,
        string? error,
        UserManager<ApplicationUser> userManager,
        AppDbContext db,
        ITokenEncryptionService encryption,
        IInstapaperOAuthClient oauth,
        OAuthStateCookie stateCookie,
        TimeProvider clock,
        HttpContext httpContext,
        CancellationToken ct)
    {
        var user = await userManager.GetUserAsync(httpContext.User);
        if (user is null)
        {
            return TypedResults.Unauthorized();
        }

        // Validate state before anything else (and always consume it), so a forged callback does nothing.
        if (!stateCookie.Consume(httpContext, user.Id, state))
        {
            return ErrorRedirect(InstapaperOAuth.StateMismatch);
        }

        if (!string.IsNullOrEmpty(error))
        {
            return ErrorRedirect(error == InstapaperOAuth.AccessDenied
                ? InstapaperOAuth.AccessDenied
                : InstapaperOAuth.ExchangeFailed);
        }

        if (string.IsNullOrEmpty(code))
        {
            return ErrorRedirect(InstapaperOAuth.ExchangeFailed);
        }

        var settings = await db.AppSettings.AsNoTracking().SingleOrDefaultAsync(ct);
        if (settings is not { InstapaperClientId: { } clientId, EncryptedInstapaperClientSecret: { } encryptedSecret, PublicBaseUrl: { } origin })
        {
            return ErrorRedirect(InstapaperOAuth.NotConfigured);
        }

        string clientSecret;
        try
        {
            clientSecret = encryption.Unprotect(encryptedSecret);
        }
        catch (CryptographicException)
        {
            return ErrorRedirect(InstapaperOAuth.ServerError); // key ring lost: an admin must re-enter the secret
        }

        var result = await oauth.ExchangeCodeAsync(clientId, clientSecret, PublicBaseUrl.RedirectUri(origin), code, ct);
        if (!result.IsSuccess)
        {
            return ErrorRedirect(result.ErrorCode ?? InstapaperOAuth.ExchangeFailed);
        }

        await StoreAsync(userManager, user, result.AccessToken!, result.UserId, result.Username, encryption, clock);
        return TypedResults.Redirect($"{SettingsPath}?instapaper=connected");
    }

    // ---- Pasted token / lifecycle ----------------------------------------------------------------------------

    private static async Task<IResult> SaveTokenAsync(
        SaveInstapaperTokenRequest request,
        UserManager<ApplicationUser> userManager,
        ITokenEncryptionService encryption,
        IInstapaperAccountClient account,
        TimeProvider clock,
        HttpContext httpContext,
        CancellationToken ct)
    {
        var user = await userManager.GetUserAsync(httpContext.User);
        if (user is null)
        {
            return TypedResults.Unauthorized();
        }

        var token = request.AccessToken?.Trim();
        if (string.IsNullOrEmpty(token))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["accessToken"] = ["Access token is required."],
            });
        }

        if (token.Length > SaveInstapaperTokenRequest.MaxLength || token.Any(char.IsWhiteSpace))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["accessToken"] = ["That doesn't look like an access token. Paste only the token value."],
            });
        }

        // Verify before saving (specs/01 §5.2) so a typo is caught now rather than at the first push.
        var check = await account.GetCurrentUserAsync(token, ct);
        switch (check.Outcome)
        {
            case TokenCheckOutcome.Rejected:
                return TypedResults.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["accessToken"] = [InvalidTokenMessage],
                });
            case TokenCheckOutcome.Unavailable:
                // Nothing saved: we can't tell whether the token is good, so the user retries.
                return TypedResults.Problem(
                    statusCode: StatusCodes.Status502BadGateway,
                    title: "Could not verify the token",
                    detail: "Instapaper could not be reached to check this token. Nothing was saved. Try again shortly.");
        }

        await StoreAsync(userManager, user, token, check.UserId, check.Username, encryption, clock);
        return TypedResults.Ok();
    }

    private static async Task<IResult> DisconnectAsync(UserManager<ApplicationUser> userManager, HttpContext httpContext)
    {
        var user = await userManager.GetUserAsync(httpContext.User);
        if (user is null)
        {
            return TypedResults.Unauthorized();
        }

        user.EncryptedInstapaperAccessToken = null;
        user.InstapaperUserId = null;
        user.InstapaperUsername = null;
        user.InstapaperConnectedUtc = null;
        user.InstapaperBlockedReason = null;
        user.InstapaperBlockedUtc = null;
        await UpdateAsync(userManager, user);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> ResumeAsync(UserManager<ApplicationUser> userManager, HttpContext httpContext)
    {
        var user = await userManager.GetUserAsync(httpContext.User);
        if (user is null)
        {
            return TypedResults.Unauthorized();
        }

        user.InstapaperBlockedReason = null;
        user.InstapaperBlockedUtc = null;
        await UpdateAsync(userManager, user);
        return TypedResults.Ok();
    }

    // ---- Helpers ---------------------------------------------------------------------------------------------

    /// <summary>Saves a new token and clears any blocked state, so pushes resume with the fresh credentials.</summary>
    private static async Task StoreAsync(
        UserManager<ApplicationUser> userManager,
        ApplicationUser user,
        string accessToken,
        long? instapaperUserId,
        string? instapaperUsername,
        ITokenEncryptionService encryption,
        TimeProvider clock)
    {
        user.EncryptedInstapaperAccessToken = encryption.Protect(accessToken);
        user.InstapaperUserId = instapaperUserId;
        user.InstapaperUsername = instapaperUsername;
        user.InstapaperConnectedUtc = clock.GetUtcNow().UtcDateTime;
        user.InstapaperBlockedReason = null;
        user.InstapaperBlockedUtc = null;
        await UpdateAsync(userManager, user);
    }

    private static async Task UpdateAsync(UserManager<ApplicationUser> userManager, ApplicationUser user)
    {
        var result = await userManager.UpdateAsync(user);
        if (!result.Succeeded)
        {
            throw new InvalidOperationException(
                "Could not update user: " + string.Join("; ", result.Errors.Select(e => e.Code)));
        }
    }

    private static IResult ErrorRedirect(string reason) =>
        TypedResults.Redirect($"{SettingsPath}?instapaper=error&reason={Uri.EscapeDataString(reason)}");
}
