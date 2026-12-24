using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using RssToInstapaper.Server.Identity;
using RssToInstapaper.Server.Persistence;
using RssToInstapaper.Server.Persistence.Entities;
using RssToInstapaper.Server.Security;
using RssToInstapaper.Shared.Contracts;

namespace RssToInstapaper.Server.Users;

/// <summary>
/// Invite-only registration (specs/03-api-contracts.md §2): admins mint single-use invites,
/// invitees redeem one to create a <see cref="UserRole.User"/> account.
/// </summary>
public static class InviteEndpoints
{
    internal const string InvalidInviteMessage = "This invite link is invalid, has expired or has already been used.";

    public static IEndpointRouteBuilder MapInviteEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/invites", CreateInviteAsync).RequireAuthorization(AuthorizationPolicies.Admin);

        app.MapPost("/api/auth/register-with-token", RegisterAsync)
            .AllowAnonymous()
            .RequireRateLimiting(AuthRateLimiting.PolicyName);

        return app;
    }

    private static async Task<IResult> CreateInviteAsync(
        CreateInviteRequest request,
        UserManager<ApplicationUser> userManager,
        AppDbContext db,
        HttpContext httpContext,
        TimeProvider clock,
        CancellationToken ct)
    {
        if (request.ExpiresInDays is < CreateInviteRequest.MinDays or > CreateInviteRequest.MaxDays)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["expiresInDays"] = [$"Expiry must be between {CreateInviteRequest.MinDays} and {CreateInviteRequest.MaxDays} days."],
            });
        }

        var adminId = Guid.Parse(userManager.GetUserId(httpContext.User)!);
        var token = InviteTokens.Generate();
        var now = clock.GetUtcNow().UtcDateTime;
        var invite = new InviteToken
        {
            TokenHash = InviteTokens.Hash(token),
            CreatedByUserId = adminId,
            CreatedUtc = now,
            ExpiresUtc = now.AddDays(request.ExpiresInDays),
        };

        db.InviteTokens.Add(invite);
        await db.SaveChangesAsync(ct);

        return TypedResults.Created(
            (string?)null,
            new CreateInviteResponse(token, InviteLinks.RelativeUrl(token), invite.ExpiresUtc));
    }

    private static async Task<IResult> RegisterAsync(
        RegisterRequest request,
        UserManager<ApplicationUser> userManager,
        SignInManager<ApplicationUser> signInManager,
        AppDbContext db,
        IAntiforgery antiforgery,
        IOptions<AuthOptions> authOptions,
        HttpContext httpContext,
        TimeProvider clock,
        CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var username = request.Username?.Trim() ?? string.Empty;
        var password = request.Password ?? string.Empty;
        var tokenHash = string.IsNullOrWhiteSpace(request.InviteToken) ? null : InviteTokens.Hash(request.InviteToken);

        var errors = new Dictionary<string, string[]>();
        if (tokenHash is null || !await db.InviteTokens.AnyAsync(
                i => i.TokenHash == tokenHash && i.ConsumedUtc == null && i.ExpiresUtc > now, ct))
        {
            errors["inviteToken"] = [InvalidInviteMessage];
        }
        if (username.Length == 0) errors["username"] = ["Username is required."];
        if (password.Length == 0) errors["password"] = ["Password is required."];

        var user = new ApplicationUser { UserName = username, Role = UserRole.User, CreatedUtc = now };
        if (authOptions.Value.AllowEmailLogin && EmailIdentifier.IsValidEmail(username))
        {
            user.Email = username;
        }
        if (password.Length > 0)
        {
            await IdentityErrors.AddPasswordErrorsAsync(errors, userManager, user, password, "password");
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            var created = await userManager.CreateAsync(user, password);
            if (!created.Succeeded)
            {
                return TypedResults.ValidationProblem(
                    IdentityErrors.ToFieldErrors(created.Errors, usernameField: "username", passwordField: "password"));
            }

            // Single use, enforced atomically: only one request can flip ConsumedUtc from null, even if two
            // registrations race with the same token after both passed the check above.
            var consumed = await db.InviteTokens
                .Where(i => i.TokenHash == tokenHash && i.ConsumedUtc == null && i.ExpiresUtc > now)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(i => i.ConsumedUtc, now)
                    .SetProperty(i => i.ConsumedByUserId, user.Id), ct);

            if (consumed != 1)
            {
                return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["inviteToken"] = [InvalidInviteMessage] });
            }

            await transaction.CommitAsync(ct);
        }

        await signInManager.SignInAsync(user, isPersistent: true);
        httpContext.User = await signInManager.CreateUserPrincipalAsync(user);
        antiforgery.IssueRequestToken(httpContext); // new principal: rotate (specs/01 §2)

        return TypedResults.Created("/api/auth/me", (object?)null);
    }
}
