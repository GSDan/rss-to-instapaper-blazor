using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using RssToInstapaper.Server.Tests.Infrastructure;
using RssToInstapaper.Shared.Contracts;

namespace RssToInstapaper.Server.Tests.Security;

/// <summary>
/// Forwarded headers, auth rate limiting and response headers (specs/01-architecture-srs.md §2).
/// A startup filter lets each request choose the socket-level client IP via <see cref="RemoteIpHeader"/>,
/// since TestServer connections have none.
/// </summary>
public sealed class TransportSecurityTests : IDisposable
{
    private const string RemoteIpHeader = "X-Test-Remote-IP";
    private const string DockerProxy = "172.18.0.2";
    private const string Internet = "203.0.113.7";

    private readonly TestWebApplicationFactory _factory = new();

    [Fact]
    public async Task ForwardedProtoHttps_FromTrustedProxy_MarksCookiesSecure()
    {
        var response = await Send(Host(), HttpMethod.Get, "/api/bootstrap/status", remoteIp: DockerProxy, forwardedProto: "https");

        response.Headers.GetValues("Set-Cookie").Should().OnlyContain(c => c.Contains("secure", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ForwardedProtoHttps_FromUntrustedClient_IsIgnored()
    {
        var response = await Send(Host(), HttpMethod.Get, "/api/bootstrap/status", remoteIp: Internet, forwardedProto: "https");

        response.Headers.GetValues("Set-Cookie").Should().NotContain(c => c.Contains("secure", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task TrustedNetworks_CanBeNarrowedByConfiguration()
    {
        var host = Host(("ReverseProxy:TrustedNetworks:0", "10.9.9.0/24"));

        var fromDefaultRange = await Send(host, HttpMethod.Get, "/api/bootstrap/status", remoteIp: DockerProxy, forwardedProto: "https");
        var fromConfigured = await Send(host, HttpMethod.Get, "/api/bootstrap/status", remoteIp: "10.9.9.5", forwardedProto: "https");

        fromDefaultRange.Headers.GetValues("Set-Cookie").Should().NotContain(c => c.Contains("secure", StringComparison.OrdinalIgnoreCase));
        fromConfigured.Headers.GetValues("Set-Cookie").Should().OnlyContain(c => c.Contains("secure", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Login_IsRateLimitedPerClientIp_WithRetryAfter()
    {
        var host = Host(("Security:AuthRateLimit:PermitLimit", "2"));
        await _factory.ProvisionAsync(); // same in-memory database as the derived host

        for (var i = 0; i < 2; i++)
        {
            (await Login(host, remoteIp: DockerProxy, forwardedFor: "198.51.100.1")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        }
        var limited = await Login(host, remoteIp: DockerProxy, forwardedFor: "198.51.100.1");
        var otherClient = await Login(host, remoteIp: DockerProxy, forwardedFor: "198.51.100.2");

        limited.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        limited.Headers.RetryAfter.Should().NotBeNull();
        otherClient.StatusCode.Should().Be(HttpStatusCode.Unauthorized, "the limit is per client IP taken from X-Forwarded-For");
    }

    [Fact]
    public async Task Bootstrap_IsRateLimited()
    {
        var host = Host(("Security:AuthRateLimit:PermitLimit", "1"));
        var weak = new BootstrapRequest { AdminUsername = "admin", AdminPassword = "weak" };

        (await Send(host, HttpMethod.Post, "/api/bootstrap", remoteIp: Internet, body: weak)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Send(host, HttpMethod.Post, "/api/bootstrap", remoteIp: Internet, body: weak)).StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/api/bootstrap/status")]
    [InlineData("/healthz")]
    public async Task EveryResponse_CarriesSecurityHeaders(string path)
    {
        var response = await _factory.CreateClient().GetAsync(path);

        response.Headers.GetValues("X-Content-Type-Options").Should().Equal("nosniff");
        response.Headers.GetValues("X-Frame-Options").Should().Equal("DENY");
        response.Headers.GetValues("Referrer-Policy").Should().Equal("same-origin");
        response.Headers.GetValues("Content-Security-Policy").Should().Equal("frame-ancestors 'none'");
    }

    private WebApplicationFactory<Program> Host(params (string Key, string Value)[] settings) =>
        _factory.WithWebHostBuilder(builder =>
        {
            foreach (var (key, value) in settings) builder.UseSetting(key, value);
            builder.ConfigureServices(services => services.AddSingleton<IStartupFilter, RemoteIpFromHeaderFilter>());
        });

    private static async Task<HttpResponseMessage> Login(WebApplicationFactory<Program> host, string remoteIp, string forwardedFor) =>
        await Send(host, HttpMethod.Post, "/api/auth/login", remoteIp, forwardedFor: forwardedFor,
            body: new LoginRequest { Username = "nobody", Password = "Wrong-Password-1" });

    /// <summary>Each call is a fresh browser session (own cookies + anti-forgery token) from <paramref name="remoteIp"/>.</summary>
    private static async Task<HttpResponseMessage> Send(
        WebApplicationFactory<Program> host, HttpMethod method, string path, string remoteIp,
        string? forwardedProto = null, string? forwardedFor = null, object? body = null)
    {
        var client = host.CreateBrowserClient();
        client.DefaultRequestHeaders.Add(RemoteIpHeader, remoteIp);
        if (forwardedProto is not null) client.DefaultRequestHeaders.Add("X-Forwarded-Proto", forwardedProto);
        if (forwardedFor is not null) client.DefaultRequestHeaders.Add("X-Forwarded-For", forwardedFor);

        using var request = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body, body.GetType()) };
        return await client.SendAsync(request);
    }

    private sealed class RemoteIpFromHeaderFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, nextMiddleware) =>
            {
                if (context.Request.Headers.TryGetValue(RemoteIpHeader, out var ip))
                {
                    context.Connection.RemoteIpAddress = IPAddress.Parse(ip.ToString());
                }
                return nextMiddleware(context);
            });
            next(app);
        };
    }

    public void Dispose() => _factory.Dispose();
}
