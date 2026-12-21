using System.Net;
using Microsoft.Extensions.Caching.Memory;
using RssToInstapaper.Server.Feeds;

namespace RssToInstapaper.Server.Tests.Feeds;

public sealed class FaviconServiceTests
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];
    private static readonly Uri FeedUrl = new("https://feeds.example.com/private/rss?token=secret");

    private readonly List<Uri> _requests = [];
    private readonly Dictionary<string, Func<HttpResponseMessage>> _routes = [];
    private readonly MemoryCache _cache = new(new MemoryCacheOptions());

    private FaviconService Create() => new(new HttpClient(new FakeHandler(request =>
    {
        _requests.Add(request.RequestUri!);
        return _routes.TryGetValue(request.RequestUri!.ToString(), out var respond)
            ? respond()
            : new HttpResponseMessage(HttpStatusCode.NotFound);
    })), _cache);

    private static HttpResponseMessage Bytes(byte[] body) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(body) };
    private static HttpResponseMessage Html(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };

    [Fact]
    public async Task UsesFaviconIcoOnTheFeedsOrigin_NeverTheFeedPathOrQuery()
    {
        _routes["https://feeds.example.com/favicon.ico"] = () => Bytes(Png);

        var icon = await Create().GetAsync(FeedUrl, default);

        icon!.ContentType.Should().Be("image/png");
        icon.Data.Should().Equal(Png);
        icon.Url.Should().Be(new Uri("https://feeds.example.com/favicon.ico"));
        _requests.Should().OnlyContain(u => u.Host == "feeds.example.com" && !u.ToString().Contains("secret") && !u.ToString().Contains("private"));
    }

    [Fact]
    public async Task FallsBackToTheLinkTagOnTheHomePage()
    {
        _routes["https://feeds.example.com/"] = () => Html("""<html><head><link rel="stylesheet" href="/a.css"><link rel='shortcut icon' href='/static/icon.png?v=2&amp;x=1'></head></html>""");
        _routes["https://feeds.example.com/static/icon.png?v=2&x=1"] = () => Bytes(Png);

        var icon = await Create().GetAsync(FeedUrl, default);

        icon.Should().NotBeNull();
        icon!.ContentType.Should().Be("image/png");
        icon.Url.Should().Be(new Uri("https://feeds.example.com/static/icon.png?v=2&x=1"));
    }

    [Fact]
    public async Task RejectsNonRasterContent_EvenIfServedAsAnImage()
    {
        _routes["https://feeds.example.com/favicon.ico"] = () => Bytes("<svg xmlns=\"http://www.w3.org/2000/svg\"><script>alert(1)</script></svg>"u8.ToArray());

        (await Create().GetAsync(FeedUrl, default)).Should().BeNull();
    }

    [Fact]
    public async Task RejectsOversizedIcons()
    {
        _routes["https://feeds.example.com/favicon.ico"] = () => Bytes([0x89, 0x50, 0x4E, 0x47, .. new byte[FaviconService.MaxBytes + 1]]);

        (await Create().GetAsync(FeedUrl, default)).Should().BeNull();
    }

    [Fact]
    public async Task RemembersTheResult_IncludingAbsence()
    {
        var service = Create();

        (await service.GetAsync(FeedUrl, default)).Should().BeNull();
        var requestsAfterFirst = _requests.Count;
        (await service.GetAsync(new Uri("https://feeds.example.com/other"), default)).Should().BeNull();

        _requests.Count.Should().Be(requestsAfterFirst, "the same origin is answered from the cache");
    }

    [Fact]
    public async Task SubdomainWithoutAnIcon_FallsBackToTheParentDomain()
    {
        _routes["https://example.com/favicon.ico"] = () => Bytes(Png);

        var icon = await Create().GetAsync(new Uri("https://feeds.example.com/rss?token=secret"), default);

        icon.Should().NotBeNull();
        icon!.Url.Should().Be(new Uri("https://example.com/favicon.ico"));
        _requests.Select(u => u.Host).Distinct().Should().Equal("feeds.example.com", "example.com");
        _requests.Should().OnlyContain(u => !u.ToString().Contains("secret"));
    }

    [Fact]
    public async Task SubdomainWithItsOwnIcon_DoesNotLookAtTheParent()
    {
        _routes["https://feeds.example.com/favicon.ico"] = () => Bytes(Png);

        await Create().GetAsync(FeedUrl, default);

        _requests.Should().OnlyContain(u => u.Host == "feeds.example.com");
    }

    [Fact]
    public async Task ParentLookups_AreCachedToo()
    {
        _routes["https://example.com/favicon.ico"] = () => Bytes(Png);
        var service = Create();

        await service.GetAsync(FeedUrl, default);
        var count = _requests.Count;
        (await service.GetAsync(new Uri("https://other.example.com/rss"), default)).Should().NotBeNull();

        _requests.Skip(count).Select(u => u.Host).Should().OnlyContain(h => h == "other.example.com",
            "example.com is already cached, so only the new subdomain is asked");
    }

    [Theory]
    [InlineData("https://example.com/rss", "https://example.com/")]
    [InlineData("https://feeds.example.com/rss", "https://feeds.example.com/ https://example.com/")]
    [InlineData("http://a.b.example.com/x?y=1", "http://a.b.example.com/ http://b.example.com/ http://example.com/")]
    [InlineData("https://feeds.example.co.uk/", "https://feeds.example.co.uk/ https://example.co.uk/")]
    [InlineData("https://blog.example.com.au/", "https://blog.example.com.au/ https://example.com.au/")]
    [InlineData("https://example.co.uk/", "https://example.co.uk/")]
    [InlineData("https://feeds.example.com:8443/rss", "https://feeds.example.com:8443/")]
    [InlineData("http://192.168.1.10/rss", "http://192.168.1.10/")]
    [InlineData("http://nas/rss", "http://nas/")]
    [InlineData("http://rss.nas.local/rss", "http://rss.nas.local/ http://nas.local/")]
    public void CandidateOrigins_StopAtTheRegistrableDomain(string feedUrl, string expected) =>
        string.Join(' ', FaviconService.CandidateOrigins(new Uri(feedUrl))).Should().Be(expected);

    [Fact]
    public void Sniff_RecognisesRasterFormatsOnly()
    {
        FaviconService.Sniff([0, 0, 1, 0, 1]).Should().Be("image/x-icon");
        FaviconService.Sniff([0x47, 0x49, 0x46, 0x38, 0x39]).Should().Be("image/gif");
        FaviconService.Sniff([0xFF, 0xD8, 0xFF, 0xE0]).Should().Be("image/jpeg");
        FaviconService.Sniff("RIFF\0\0\0\0WEBPVP8 "u8).Should().Be("image/webp");
        FaviconService.Sniff("<svg"u8).Should().BeNull();
        FaviconService.Sniff("<!DOCTYPE html>"u8).Should().BeNull();
    }

    private sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(handler(request));
    }
}
