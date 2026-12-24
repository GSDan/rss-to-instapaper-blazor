using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Caching.Memory;
using RssToInstapaper.Server.Feeds;

namespace RssToInstapaper.Server.Tests.Feeds;

/// <summary>Outbound private-network blocking policy (specs/07-extensibility.md §4, specs/05-testing-strategy.md Module M).</summary>
public sealed class OutboundNetworkPolicyTests
{
    [Theory]
    [InlineData("0.0.0.0", true)]
    [InlineData("10.0.0.1", true)]
    [InlineData("100.64.0.1", true)]
    [InlineData("127.0.0.1", true)]
    [InlineData("169.254.169.254", true)]
    [InlineData("172.16.0.1", true)]
    [InlineData("172.31.255.255", true)]
    [InlineData("192.168.1.10", true)]
    [InlineData("224.0.0.1", true)]
    [InlineData("255.255.255.255", true)]
    [InlineData("::1", true)]
    [InlineData("::", true)]
    [InlineData("fe80::1", true)]
    [InlineData("fc00::1", true)]
    [InlineData("fd12:3456:789a::1", true)]
    [InlineData("ff02::1", true)]
    [InlineData("::ffff:127.0.0.1", true)]
    [InlineData("::ffff:169.254.169.254", true)]
    [InlineData("93.184.216.34", false)]
    [InlineData("172.15.255.255", false)]
    [InlineData("172.32.0.1", false)]
    [InlineData("100.63.255.255", false)]
    [InlineData("100.128.0.1", false)]
    [InlineData("2606:2800:220:1:248:1893:25c8:1946", false)]
    [InlineData("::ffff:93.184.216.34", false)]
    public void IsBlockedAddress_ClassifiesPrivateAndPublicAddresses(string ip, bool expectedBlocked) =>
        OutboundNetworkPolicy.IsBlockedAddress(IPAddress.Parse(ip)).Should().Be(expectedBlocked);

    [Fact]
    public async Task BlockPrivateNetworks_True_BlocksLoopbackInFeedFetcherAndFaviconService()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var uri = new Uri($"http://127.0.0.1:{port}/feed.xml");

        using var blockedHandler = OutboundNetworkPolicy.CreateHandler(new OutboundNetworkOptions { BlockPrivateNetworks = true });
        using var http = new HttpClient(blockedHandler);

        var fetcher = new FeedFetcher(http);
        var act = () => fetcher.FetchAsync(uri, default);
        await act.Should().ThrowAsync<FeedFetchException>().WithMessage("The feed address is not allowed.");

        using var cache = new MemoryCache(new MemoryCacheOptions());
        var favicons = new FaviconService(http, cache);
        (await favicons.GetAsync(uri, default)).Should().BeNull();
    }

    [Fact]
    public async Task BlockPrivateNetworks_False_AllowsLoopbackFeeds()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        const string rss = """
            <?xml version="1.0" encoding="utf-8"?>
            <rss version="2.0"><channel><title>Local Feed</title></channel></rss>
            """;
        var responseBytes = Encoding.UTF8.GetBytes(
            $"HTTP/1.1 200 OK\r\nContent-Type: application/rss+xml\r\nContent-Length: {Encoding.UTF8.GetByteCount(rss)}\r\nConnection: close\r\n\r\n{rss}");

        var serverTask = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            await using var stream = client.GetStream();
            var buffer = new byte[1024];
            _ = await stream.ReadAsync(buffer);
            await stream.WriteAsync(responseBytes);
        });

        using var openHandler = OutboundNetworkPolicy.CreateHandler(new OutboundNetworkOptions { BlockPrivateNetworks = false });
        using var http = new HttpClient(openHandler);
        var fetcher = new FeedFetcher(http);

        var parsed = await fetcher.FetchAsync(new Uri($"http://127.0.0.1:{port}/feed.xml"), default);
        await serverTask;

        parsed.Title.Should().Be("Local Feed");
    }
}
