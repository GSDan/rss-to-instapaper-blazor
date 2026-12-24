using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using RssToInstapaper.Server.Identity;
using RssToInstapaper.Server.Persistence;
using RssToInstapaper.Server.Persistence.Entities;
using RssToInstapaper.Server.Security;
using RssToInstapaper.Shared.Contracts;

namespace RssToInstapaper.Server.Provisioning;

/// <summary><c>/api/bootstrap</c> endpoints (specs/03-api-contracts.md §1, specs/01-architecture-srs.md §2).</summary>
public static class BootstrapEndpoints
{
    public static IEndpointRouteBuilder MapBootstrapEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/bootstrap").AllowAnonymous();

        group.MapGet("/status", async (ISystemStateService systemState, CancellationToken ct) =>
            TypedResults.Ok(new BootstrapStatusResponse(await systemState.IsProvisionedAsync(ct))));

        group.MapPost("", BootstrapAsync).RequireRateLimiting(AuthRateLimiting.PolicyName);

        return app;
    }

    private static async Task<IResult> BootstrapAsync(
        BootstrapRequest request,
        ISystemStateService systemState,
        AppDbContext db,
        UserManager<ApplicationUser> userManager,
        SignInManager<ApplicationUser> signInManager,
        ITokenEncryptionService encryption,
        IAntiforgery antiforgery,
        IOptions<AuthOptions> authOptions,
        HttpContext httpContext,
        CancellationToken ct)
    {
        // Cheap rejection without taking the lock once setup is done.
        if (await systemState.IsProvisionedAsync(ct))
        {
            return AlreadyProvisioned();
        }

        var (settings, errors) = BootstrapRequestValidator.Validate(request);
        var admin = new ApplicationUser { UserName = settings.AdminUsername, Role = UserRole.Admin };
        if (authOptions.Value.AllowEmailLogin && EmailIdentifier.IsValidEmail(settings.AdminUsername))
        {
            admin.Email = settings.AdminUsername;
            admin.EmailConfirmed = true;
        }

        // Run Identity's password rules now so the wizard gets every field error in one response.
        if (!string.IsNullOrEmpty(request.AdminPassword))
        {
            await IdentityErrors.AddPasswordErrorsAsync(
                errors, userManager, admin, request.AdminPassword, BootstrapRequestValidator.AdminPassword);
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        using var bootstrapLock = await systemState.AcquireBootstrapLockAsync(ct);

        // Re-check under the lock: a concurrent request may have provisioned while we waited.
        if (await systemState.IsProvisionedAsync(ct))
        {
            return AlreadyProvisioned();
        }

        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            var created = await userManager.CreateAsync(admin, request.AdminPassword);
            if (!created.Succeeded)
            {
                return TypedResults.ValidationProblem(BootstrapRequestValidator.MapIdentityErrors(created.Errors));
            }

            db.AppSettings.Add(new AppSettings
            {
                Id = AppSettings.SingletonId,
                IsProvisioned = true,
                InstapaperClientId = settings.InstapaperClientId,
                EncryptedInstapaperClientSecret = settings.InstapaperClientSecret is { } secret ? encryption.Protect(secret) : null,
                PublicBaseUrl = settings.PublicBaseUrl,
                UpdatedUtc = DateTime.UtcNow,
            });
            await db.SaveChangesAsync(ct);

            await transaction.CommitAsync(ct);
        }

        systemState.MarkProvisioned();
        await signInManager.SignInAsync(admin, isPersistent: true);

        // The request token in hand was issued to an anonymous user and stops validating now the admin is
        // signed in. Issue one for the admin in this response so the client's next mutation just works.
        httpContext.User = await signInManager.CreateUserPrincipalAsync(admin);
        antiforgery.IssueRequestToken(httpContext);

        return TypedResults.Ok();
    }

    private static IResult AlreadyProvisioned() =>
        TypedResults.Problem(
            statusCode: StatusCodes.Status403Forbidden,
            title: "Already provisioned",
            detail: "First-run setup has already been completed.");
}
