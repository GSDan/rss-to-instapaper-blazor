using IPNetwork = System.Net.IPNetwork;
using Microsoft.AspNetCore.HttpOverrides;

namespace RssToInstapaper.Server.Security;

/// <summary>Settings for honouring <c>X-Forwarded-*</c> headers, bound from <c>ReverseProxy</c>.</summary>
public sealed class ReverseProxyOptions
{
    public const string SectionName = "ReverseProxy";

    /// <summary>
    /// CIDR ranges whose <c>X-Forwarded-For</c>/<c>X-Forwarded-Proto</c> headers are trusted. Loopback is always
    /// trusted. Defaults to the private (RFC 1918 / RFC 4193) ranges, which covers a reverse proxy on a Docker
    /// bridge network or elsewhere on the LAN with no configuration. Narrow it (e.g. to the proxy's address) if
    /// untrusted clients can reach port 8080 directly.
    /// </summary>
    public List<string> TrustedNetworks { get; set; } = ["10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "fc00::/7"];
}

public static class ReverseProxyServiceCollectionExtensions
{
    /// <summary>
    /// Lets a TLS-terminating proxy convey the original scheme and client IP: cookies get <c>Secure</c> when the
    /// browser used HTTPS, and rate limiting sees real client addresses (specs/01-architecture-srs.md §2).
    /// Only the nearest hop is believed (<c>ForwardLimit = 1</c>), and only from trusted networks.
    /// </summary>
    public static IServiceCollection AddReverseProxySupport(this IServiceCollection services, IConfiguration configuration)
    {
        // Read the list directly: binding onto ReverseProxyOptions would append to the defaults, not replace them.
        var configured = configuration.GetSection($"{ReverseProxyOptions.SectionName}:{nameof(ReverseProxyOptions.TrustedNetworks)}");
        var trustedNetworks = configured.Exists() ? configured.Get<List<string>>() ?? [] : new ReverseProxyOptions().TrustedNetworks;

        services.Configure<ForwardedHeadersOptions>(options =>
        {
            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            options.ForwardLimit = 1;
            options.KnownProxies.Clear();
            options.KnownIPNetworks.Clear();
            options.KnownIPNetworks.Add(IPNetwork.Parse("127.0.0.0/8"));
            options.KnownIPNetworks.Add(IPNetwork.Parse("::1/128"));
            foreach (var cidr in trustedNetworks)
            {
                options.KnownIPNetworks.Add(IPNetwork.Parse(cidr));
            }
        });
        return services;
    }
}
