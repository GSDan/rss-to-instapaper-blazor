using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using RssToInstapaper.Server.Configuration;
using RssToInstapaper.Server.Feeds;
using RssToInstapaper.Server.Identity;
using RssToInstapaper.Server.Ingestion;
using RssToInstapaper.Server.Instapaper;
using RssToInstapaper.Server.Persistence;
using RssToInstapaper.Server.Provisioning;
using RssToInstapaper.Server.Security;
using RssToInstapaper.Server.Users;

namespace RssToInstapaper.Server;

/// <summary>Optional customization hooks when composing <see cref="RssToInstapaperCoreExtensions"/> into a host (specs/07-extensibility.md §2, §4).</summary>
public sealed class RssToInstapaperCoreOptions
{
    public Action<AuthOptions>? ConfigureAuth { get; set; }
    public Action<IdentityBuilder>? ConfigureIdentity { get; set; }
    public Action<IHttpClientBuilder>? ConfigureFeedFetcherHttpClient { get; set; }
    public Action<IHttpClientBuilder>? ConfigureFaviconHttpClient { get; set; }
}

/// <summary>Server library composition helpers (specs/07-extensibility.md §2).</summary>
public static class RssToInstapaperCoreExtensions
{
    public static IServiceCollection AddRssToInstapaperCore(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment,
        Action<RssToInstapaperCoreOptions>? configure = null)
    {
        var options = new RssToInstapaperCoreOptions();
        configure?.Invoke(options);

        var storage = services.AddStorage(configuration, environment);
        services.AddPersistence(storage);
        services.AddSecretEncryption(storage);
        services.AddReverseProxySupport(configuration);
        services.AddAppIdentity(configuration, options);
        services.AddApiAntiforgery();
        services.AddInstapaper(configuration);
        services.AddFeeds(configuration, options);
        services.AddIngestion(configuration);
        services.AddAuthRateLimiting(configuration);
        services.TryAddSingleton<ISystemStateService, SystemStateService>();
        services.TryAddSingleton(TimeProvider.System);
        services.AddProblemDetails();
        services.AddHealthChecks();

        // specs/03-api-contracts.md: camelCase JSON (the default) with enums as strings.
        services.ConfigureHttpJsonOptions(json =>
            json.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));

        return services;
    }

    public static WebApplication UseRssToInstapaperCoreMiddleware(this WebApplication app)
    {
        // First: everything after this must see the client's real scheme and IP (Secure cookies, rate limiting).
        app.UseForwardedHeaders();

        app.UseMiddleware<SecurityHeadersMiddleware>();

        // While unprovisioned, API routes other than /api/bootstrap/* return 428.
        app.UseMiddleware<ProvisioningGateMiddleware>();

        app.UseAuthentication();
        app.UseAuthorization();
        app.UseRateLimiter();

        // After auth: tokens are user-bound, and unauthenticated calls should get 401 rather than 400.
        app.UseMiddleware<ApiAntiforgeryMiddleware>();

        return app;
    }

    public static IEndpointRouteBuilder MapRssToInstapaperCoreEndpoints(
        this IEndpointRouteBuilder app, bool mapStaticAssets = true)
    {
        // Authorization is deny-by-default (fallback policy), so public endpoints opt out explicitly.

        // Serves the referenced Client project's wwwroot and _framework files (fingerprinted, compressed).
        if (mapStaticAssets)
        {
            app.MapStaticAssets().AllowAnonymous();
        }

        app.MapHealthChecks("/healthz").AllowAnonymous();

        app.MapBootstrapEndpoints();
        app.MapAuthEndpoints();
        app.MapInviteEndpoints();
        app.MapUserEndpoints();
        app.MapInstapaperEndpoints();
        app.MapFeedEndpoints();
        app.MapAdminEndpoints();

        return app;
    }

    public static IEndpointRouteBuilder MapRssToInstapaperFallback(this IEndpointRouteBuilder app)
    {
        // Unknown API routes must 404 rather than fall through to the SPA.
        app.Map("/api/{**path}", () => Results.NotFound()).AllowAnonymous();

        app.MapFallbackToFile("index.html").AllowAnonymous();

        return app;
    }
}
