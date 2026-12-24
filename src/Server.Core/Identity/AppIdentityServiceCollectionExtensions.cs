using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using RssToInstapaper.Server.Persistence;
using RssToInstapaper.Server.Persistence.Entities;
using RssToInstapaper.Shared.Contracts;

namespace RssToInstapaper.Server.Identity;

public static class AppIdentityServiceCollectionExtensions
{
    /// <summary>
    /// ASP.NET Core Identity with cookie authentication for the BFF (specs/01-architecture-srs.md §2):
    /// HttpOnly, SameSite=Lax, Secure when the request is HTTPS. API callers get 401/403 instead of redirects.
    /// </summary>
    public static IServiceCollection AddAppIdentity(
        this IServiceCollection services,
        IConfiguration? configuration = null,
        RssToInstapaperCoreOptions? coreOptions = null)
    {
        if (configuration is not null)
        {
            services.Configure<AuthOptions>(configuration.GetSection(AuthOptions.SectionName));
        }

        if (coreOptions?.ConfigureAuth is { } configureAuth)
        {
            services.Configure(configureAuth);
        }

        services.TryAddScoped<IUserDisplayNameProvider, NullUserDisplayNameProvider>();

        services.AddAuthentication(IdentityConstants.ApplicationScheme)
            .AddIdentityCookies();

        services.ConfigureApplicationCookie(cookie =>
        {
            cookie.Cookie.HttpOnly = true;
            cookie.Cookie.SameSite = SameSiteMode.Lax;
            cookie.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
            cookie.ExpireTimeSpan = TimeSpan.FromDays(14);
            cookie.SlidingExpiration = true;

            // The SPA owns login/denied pages; the API just reports the status.
            cookie.Events.OnRedirectToLogin = context =>
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return Task.CompletedTask;
            };
            cookie.Events.OnRedirectToAccessDenied = context =>
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return Task.CompletedTask;
            };
        });

        // Sessions are re-checked against the user's security stamp this often, so a password change,
        // deleted user or admin-forced sign-out ends other sessions within this window.
        services.Configure<SecurityStampValidatorOptions>(options => options.ValidationInterval = TimeSpan.FromMinutes(5));

        var identityBuilder = services.AddIdentityCore<ApplicationUser>(options =>
            {
                options.User.RequireUniqueEmail = false;
                options.SignIn.RequireConfirmedAccount = false;

                options.Lockout.AllowedForNewUsers = true;
                options.Lockout.MaxFailedAccessAttempts = 5;
                options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
            })
            .AddEntityFrameworkStores<AppDbContext>()
            .AddSignInManager()
            .AddClaimsPrincipalFactory<AppUserClaimsPrincipalFactory>();

        services.AddOptions<IdentityOptions>().Configure<IOptions<AuthOptions>>((identity, auth) =>
            identity.User.RequireUniqueEmail = auth.Value.RequireUniqueEmail);

        coreOptions?.ConfigureIdentity?.Invoke(identityBuilder);

        services.AddAuthorizationBuilder()
            // Deny by default: an endpoint must opt out with AllowAnonymous(), so a new API route can never be
            // public by accident (tenancy isolation, CLAUDE.md rule 3).
            .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build())
            .AddPolicy(AuthorizationPolicies.Admin, policy => policy.RequireAuthenticatedUser().RequireRole(Roles.Admin));

        return services;
    }
}
