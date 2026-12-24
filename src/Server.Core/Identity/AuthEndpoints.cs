using System.Security.Claims;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using RssToInstapaper.Server.Feeds;
using RssToInstapaper.Server.Persistence;
using RssToInstapaper.Server.Persistence.Entities;
using RssToInstapaper.Server.Security;
using RssToInstapaper.Shared.Contracts;

namespace RssToInstapaper.Server.Identity;

/// <summary><c>/api/auth</c> endpoints (specs/03-api-contracts.md §1, specs/01-architecture-srs.md §2).</summary>
public static class AuthEndpoints
{
    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/auth");

        group.MapPost("/login", LoginAsync)
            .AllowAnonymous()
            .RequireRateLimiting(AuthRateLimiting.PolicyName);

        group.MapPost("/logout", LogoutAsync).RequireAuthorization();
        group.MapGet("/me", MeAsync).RequireAuthorization();

        return app;
    }

    private static async Task<IResult> LoginAsync(
        LoginRequest request,
        UserManager<ApplicationUser> userManager,
        SignInManager<ApplicationUser> signInManager,
        IAntiforgery antiforgery,
        IOptions<AuthOptions> authOptions,
        HttpContext httpContext)
    {
        var allowEmail = authOptions.Value.AllowEmailLogin;
        var username = request.Username?.Trim() ?? string.Empty;
        var password = request.Password ?? string.Empty;

        var errors = new Dictionary<string, string[]>();
        if (username.Length == 0) errors["username"] = [allowEmail ? "Email is required." : "Username is required."];
        if (password.Length == 0) errors["password"] = ["Password is required."];
        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var user = allowEmail
            ? (await userManager.FindByEmailAsync(username) ?? await userManager.FindByNameAsync(username))
            : await userManager.FindByNameAsync(username);
        if (user is null)
        {
            // Spend the same PBKDF2 time as a real check so response timing doesn't reveal which usernames exist.
            userManager.PasswordHasher.VerifyHashedPassword(DummyUser, DummyHash.Value(userManager), password);
            return InvalidCredentials(allowEmail);
        }

        // Counts failures towards lockout; a locked-out account fails even with the right password.
        var check = await signInManager.CheckPasswordSignInAsync(user, password, lockoutOnFailure: true);
        if (!check.Succeeded)
        {
            return InvalidCredentials(allowEmail);
        }

        await signInManager.SignInAsync(user, isPersistent: true);
        IssueTokenFor(httpContext, antiforgery, await signInManager.CreateUserPrincipalAsync(user));
        return TypedResults.Ok();
    }

    private static async Task<IResult> LogoutAsync(
        SignInManager<ApplicationUser> signInManager, IAntiforgery antiforgery, HttpContext httpContext)
    {
        await signInManager.SignOutAsync();
        IssueTokenFor(httpContext, antiforgery, new ClaimsPrincipal(new ClaimsIdentity()));
        return TypedResults.Ok();
    }

    private static async Task<IResult> MeAsync(
        ClaimsPrincipal principal,
        UserManager<ApplicationUser> userManager,
        SignInManager<ApplicationUser> signInManager,
        AppDbContext db,
        IFeedLimitsService feedLimits,
        IUserDisplayNameProvider displayNames,
        CancellationToken ct)
    {
        var user = await userManager.GetUserAsync(principal);
        if (user is null)
        {
            // Valid cookie for a user that no longer exists: end the session.
            await signInManager.SignOutAsync();
            return TypedResults.Unauthorized();
        }

        var settings = await db.AppSettings.AsNoTracking().SingleOrDefaultAsync(ct);
        var limits = (await feedLimits.GetLimitsAsync(user.Id, ct)).Normalize();
        var rawDisplayName = await displayNames.GetDisplayNameAsync(user.Id, ct);
        var displayName = string.IsNullOrWhiteSpace(rawDisplayName) ? null : rawDisplayName.Trim();

        return TypedResults.Ok(new MeResponse
        {
            UserId = user.Id,
            Username = user.UserName ?? string.Empty,
            DisplayName = displayName,
            Role = user.Role.ToString(),
            HasInstapaperCredentials = user.EncryptedInstapaperAccessToken is not null,
            InstapaperUsername = user.InstapaperUsername,
            InstapaperConnectedUtc = user.InstapaperConnectedUtc,
            InstapaperBlockedReason = user.InstapaperBlockedReason,
            InstapaperOAuthAvailable = settings is
            {
                InstapaperClientId: not null, EncryptedInstapaperClientSecret: not null, PublicBaseUrl: not null,
            },
            FeedLimits = limits.ToDto(),
        });
    }

    /// <summary>
    /// The principal changed, so the request token in the client's hands no longer validates
    /// (specs/01-architecture-srs.md §2 "Issuance &amp; rotation"). Issue one for the new principal.
    /// </summary>
    private static void IssueTokenFor(HttpContext httpContext, IAntiforgery antiforgery, ClaimsPrincipal principal)
    {
        httpContext.User = principal;
        antiforgery.IssueRequestToken(httpContext);
    }

    // Same body for unknown user, wrong password and locked-out account: none of them is revealed.
    private static IResult InvalidCredentials(bool allowEmail) =>
        TypedResults.Problem(
            statusCode: StatusCodes.Status401Unauthorized,
            title: allowEmail ? "Invalid email or password" : "Invalid username or password",
            detail: "Check your details and try again. Repeated failures temporarily lock the account.");

    private static readonly ApplicationUser DummyUser = new() { UserName = "dummy" };

    private static class DummyHash
    {
        private static string? _hash;

        public static string Value(UserManager<ApplicationUser> userManager) =>
            _hash ??= userManager.PasswordHasher.HashPassword(DummyUser, Guid.NewGuid().ToString());
    }
}
