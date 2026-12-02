using Microsoft.EntityFrameworkCore;
using RssToInstapaper.Server.Identity;
using RssToInstapaper.Server.Persistence;
using RssToInstapaper.Server.Persistence.Entities;
using RssToInstapaper.Server.Security;
using RssToInstapaper.Shared.Contracts;

namespace RssToInstapaper.Server.Users;

/// <summary><c>/api/admin</c> endpoints (specs/03-api-contracts.md §2). Admin role required for the whole group.</summary>
public static class AdminEndpoints
{
    public static IEndpointRouteBuilder MapAdminEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/admin").RequireAuthorization(AuthorizationPolicies.Admin);

        group.MapGet("/users", ListUsersAsync);
        group.MapGet("/settings", GetSettingsAsync);
        group.MapPut("/settings", UpdateSettingsAsync);

        return app;
    }

    /// <summary>Counts feeds but never reads their titles or URLs: feeds are private to their owner.</summary>
    private static async Task<IResult> ListUsersAsync(AppDbContext db, CancellationToken ct)
    {
        var users = await db.Users
            .AsNoTracking()
            .OrderBy(u => u.CreatedUtc)
            .Select(u => new
            {
                u.Id,
                u.UserName,
                u.Role,
                u.CreatedUtc,
                HasToken = u.EncryptedInstapaperAccessToken != null,
                FeedCount = u.Feeds.Count,
            })
            .ToListAsync(ct);

        return TypedResults.Ok(users.Select(u => new AdminUserResponse
        {
            UserId = u.Id,
            Username = u.UserName ?? string.Empty,
            Role = u.Role.ToString(),
            CreatedUtc = u.CreatedUtc,
            HasInstapaperCredentials = u.HasToken,
            FeedCount = u.FeedCount,
        }).ToList());
    }

    private static async Task<IResult> GetSettingsAsync(AppDbContext db, CancellationToken ct) =>
        TypedResults.Ok(ToResponse(await db.AppSettings.AsNoTracking().SingleAsync(ct)));

    private static async Task<IResult> UpdateSettingsAsync(
        UpdateAdminSettingsRequest request,
        AppDbContext db,
        ITokenEncryptionService encryption,
        TimeProvider clock,
        CancellationToken ct)
    {
        var settings = await db.AppSettings.SingleAsync(ct);

        var clientId = string.IsNullOrWhiteSpace(request.InstapaperClientId) ? null : request.InstapaperClientId.Trim();
        var newSecret = string.IsNullOrWhiteSpace(request.InstapaperClientSecret) ? null : request.InstapaperClientSecret;

        var errors = new Dictionary<string, string[]>();

        // A blank client ID turns OAuth off; a secret without an ID would be meaningless.
        if (clientId is null && newSecret is not null)
        {
            errors["instapaperClientId"] = ["Client ID is required when a client secret is provided."];
        }
        else if (clientId is not null && newSecret is null && settings.EncryptedInstapaperClientSecret is null)
        {
            errors["instapaperClientSecret"] = ["Client secret is required when a client ID is provided."];
        }

        string? publicBaseUrl = null; // blank clears it
        if (!string.IsNullOrWhiteSpace(request.PublicBaseUrl))
        {
            if (PublicBaseUrl.TryNormalize(request.PublicBaseUrl, out var origin))
            {
                publicBaseUrl = origin;
            }
            else
            {
                errors["publicBaseUrl"] = [PublicBaseUrl.ValidationMessage];
            }
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        settings.InstapaperClientId = clientId;
        settings.EncryptedInstapaperClientSecret = clientId is null
            ? null
            : newSecret is not null ? encryption.Protect(newSecret) : settings.EncryptedInstapaperClientSecret;
        settings.PublicBaseUrl = publicBaseUrl;
        settings.UpdatedUtc = clock.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);

        return TypedResults.Ok(ToResponse(settings));
    }

    private static AdminSettingsResponse ToResponse(AppSettings settings) => new()
    {
        InstapaperClientId = settings.InstapaperClientId,
        HasInstapaperClientSecret = settings.EncryptedInstapaperClientSecret is not null,
        PublicBaseUrl = settings.PublicBaseUrl,
        OauthRedirectUri = settings.PublicBaseUrl is { } origin ? PublicBaseUrl.RedirectUri(origin) : null,
    };
}
