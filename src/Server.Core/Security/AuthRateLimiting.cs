using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

namespace RssToInstapaper.Server.Security;

/// <summary>Settings for <see cref="AuthRateLimiting"/>, bound from <c>Security:AuthRateLimit</c>.</summary>
public sealed class AuthRateLimitOptions
{
    public const string SectionName = "Security:AuthRateLimit";

    /// <summary>Attempts allowed per client IP within <see cref="Window"/>.</summary>
    public int PermitLimit { get; set; } = 10;

    public TimeSpan Window { get; set; } = TimeSpan.FromMinutes(1);
}

/// <summary>
/// Per-IP limit on credential-handling endpoints (login, bootstrap; later register-with-token).
/// Complements per-account lockout: lockout stops guessing one account's password, this stops one client
/// spraying passwords across many accounts. Client IPs come from forwarded headers behind a proxy.
/// </summary>
public static class AuthRateLimiting
{
    public const string PolicyName = "auth";

    public static IServiceCollection AddAuthRateLimiting(this IServiceCollection services, IConfiguration configuration)
    {
        var options = configuration.GetSection(AuthRateLimitOptions.SectionName).Get<AuthRateLimitOptions>() ?? new();

        services.AddRateLimiter(limiter =>
        {
            limiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            limiter.AddPolicy(PolicyName, context => RateLimitPartition.GetFixedWindowLimiter(
                partitionKey: context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                factory: _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = options.PermitLimit,
                    Window = options.Window,
                    QueueLimit = 0,
                }));

            limiter.OnRejected = async (context, ct) =>
            {
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                {
                    context.HttpContext.Response.Headers.RetryAfter = ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString();
                }

                await Results.Problem(
                        statusCode: StatusCodes.Status429TooManyRequests,
                        title: "Too many attempts",
                        detail: "Wait a minute before trying again.")
                    .ExecuteAsync(context.HttpContext);
            };
        });
        return services;
    }
}
