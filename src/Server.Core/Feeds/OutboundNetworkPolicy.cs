using System.Net;
using System.Net.Sockets;

namespace RssToInstapaper.Server.Feeds;

/// <summary>Outbound network policy for feed and favicon HTTP clients (specs/07-extensibility.md §4).</summary>
public sealed class OutboundNetworkOptions
{
    public const string SectionName = "Feeds:OutboundNetwork";

    /// <summary>When true, outbound feed and favicon requests refuse private, loopback, link-local, and reserved IP ranges.</summary>
    public bool BlockPrivateNetworks { get; set; }
}

/// <summary>Raised when an outbound connection resolves to a disallowed network address.</summary>
internal sealed class BlockedNetworkAddressException(string message) : HttpRequestException(message);

/// <summary>DNS-rebinding-safe private-network blocking for outbound HTTP clients (specs/07-extensibility.md §4.1).</summary>
internal static class OutboundNetworkPolicy
{
    public static SocketsHttpHandler CreateHandler(OutboundNetworkOptions options)
    {
        var handler = new SocketsHttpHandler
        {
            MaxAutomaticRedirections = 5,
        };

        if (options.BlockPrivateNetworks)
        {
            handler.ConnectCallback = ConnectValidatingAddressAsync;
        }

        return handler;
    }

    internal static async ValueTask<Stream> ConnectValidatingAddressAsync(
        SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var host = context.DnsEndPoint.Host;
        IPAddress[] addresses;
        if (IPAddress.TryParse(host, out var literal))
        {
            addresses = [literal];
        }
        else
        {
            addresses = await Dns.GetHostAddressesAsync(host, ct);
        }

        if (addresses.Length == 0 || addresses.Any(IsBlockedAddress))
        {
            throw new BlockedNetworkAddressException($"Connections to private or reserved network addresses are not allowed ({host}).");
        }

        // Connect directly to a validated IP so a second lookup cannot rebind to an internal address.
        Exception? lastError = null;
        foreach (var address in addresses)
        {
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(address, context.DnsEndPoint.Port, ct);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                socket.Dispose();
                lastError = ex;
            }
        }

        throw lastError ?? new HttpRequestException($"Could not connect to {host}.");
    }

    internal static bool IsBlockedAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            Span<byte> b = stackalloc byte[4];
            address.TryWriteBytes(b, out _);

            return b[0] == 0                                  // 0.0.0.0/8 unspecified
                || b[0] == 10                                 // 10.0.0.0/8 RFC 1918
                || (b[0] == 100 && (b[1] & 0xC0) == 64)       // 100.64.0.0/10 CGNAT
                || b[0] == 127                                // 127.0.0.0/8 loopback
                || (b[0] == 169 && b[1] == 254)               // 169.254.0.0/16 link-local / cloud metadata
                || (b[0] == 172 && b[1] is >= 16 and <= 31)   // 172.16.0.0/12 RFC 1918
                || (b[0] == 192 && b[1] == 168)               // 192.168.0.0/16 RFC 1918
                || b[0] >= 224;                               // 224.0.0.0/4 multicast + 240.0.0.0/4 reserved + broadcast
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (IPAddress.IsLoopback(address)                 // ::1
                || address.Equals(IPAddress.IPv6Any)          // ::
                || address.IsIPv6LinkLocal                    // fe80::/10
                || address.IsIPv6SiteLocal                    // fec0::/10
                || address.IsIPv6Multicast)                   // ff00::/8
            {
                return true;
            }

            Span<byte> b = stackalloc byte[16];
            address.TryWriteBytes(b, out _);
            return (b[0] & 0xFE) == 0xFC;                     // fc00::/7 Unique Local
        }

        return true;
    }

    internal static bool IsBlockedException(Exception ex)
    {
        for (var current = ex; current is not null; current = current.InnerException)
        {
            if (current is BlockedNetworkAddressException)
            {
                return true;
            }
        }
        return false;
    }
}
