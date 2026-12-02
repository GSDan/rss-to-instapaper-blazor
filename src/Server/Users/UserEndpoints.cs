using Microsoft.AspNetCore.Identity;
using RssToInstapaper.Server.Identity;
using RssToInstapaper.Server.Persistence.Entities;
using RssToInstapaper.Server.Security;
using RssToInstapaper.Shared.Contracts;

namespace RssToInstapaper.Server.Users;

/// <summary>Self-service account endpoints for the signed-in user (specs/03-api-contracts.md §2).</summary>
public static class UserEndpoints
{
    public static IEndpointRouteBuilder MapUserEndpoints(this IEndpointRouteBuilder app)
    {
        // Rate limited: it verifies a password, so it must not become a way to guess one.
        app.MapPut("/api/user/password", ChangePasswordAsync)
            .RequireAuthorization()
            .RequireRateLimiting(AuthRateLimiting.PolicyName);

        return app;
    }

    private static async Task<IResult> ChangePasswordAsync(
        ChangePasswordRequest request,
        UserManager<ApplicationUser> userManager,
        SignInManager<ApplicationUser> signInManager,
        HttpContext httpContext)
    {
        var user = await userManager.GetUserAsync(httpContext.User);
        if (user is null)
        {
            return TypedResults.Unauthorized();
        }

        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrEmpty(request.CurrentPassword)) errors["currentPassword"] = ["Current password is required."];
        if (string.IsNullOrEmpty(request.NewPassword))
        {
            errors["newPassword"] = ["New password is required."];
        }
        else
        {
            await IdentityErrors.AddPasswordErrorsAsync(errors, userManager, user, request.NewPassword, "newPassword");
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var result = await userManager.ChangePasswordAsync(user, request.CurrentPassword, request.NewPassword);
        if (!result.Succeeded)
        {
            var mismatch = result.Errors.Any(e => e.Code == nameof(IdentityErrorDescriber.PasswordMismatch));
            return TypedResults.ValidationProblem(mismatch
                ? new Dictionary<string, string[]> { ["currentPassword"] = ["Current password is incorrect."] }
                : IdentityErrors.ToFieldErrors(result.Errors, usernameField: "newPassword", passwordField: "newPassword"));
        }

        // ChangePasswordAsync rotated the security stamp, which ends the user's other sessions at their next
        // validation (≤ 5 min). Re-issue this session's cookie with the new stamp so it isn't ended too.
        await signInManager.RefreshSignInAsync(user);
        return TypedResults.Ok();
    }
}
