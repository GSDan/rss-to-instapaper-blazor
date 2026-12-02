using System.Net;
using RssToInstapaper.Client.Auth;
using RssToInstapaper.Client.Http;
using RssToInstapaper.Client.Tests.Infrastructure;

namespace RssToInstapaper.Client.Tests.Http;

public sealed class SessionExpiryHandlerTests
{
    [Theory]
    [InlineData("api/feeds")]
    [InlineData("api/auth/logout")]
    public async Task Unauthorized_FromOtherEndpoints_EndsTheSession(string path)
    {
        var (client, ended) = Create(HttpStatusCode.Unauthorized);

        await client.GetAsync(path);

        ended().Should().BeTrue();
    }

    [Theory]
    [InlineData("api/auth/login")] // 401 = wrong credentials
    [InlineData("api/auth/me")]    // 401 = simply not signed in
    [InlineData("API/Auth/Me")]
    public async Task Unauthorized_FromAuthEndpoints_IsNotASessionExpiry(string path)
    {
        var (client, ended) = Create(HttpStatusCode.Unauthorized);

        await client.GetAsync(path);

        ended().Should().BeFalse();
    }

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.BadRequest)]
    public async Task OtherStatuses_LeaveTheSessionAlone(HttpStatusCode status)
    {
        var (client, ended) = Create(status);

        await client.GetAsync("api/feeds");

        ended().Should().BeFalse();
    }

    private static (HttpClient Client, Func<bool> Ended) Create(HttpStatusCode status)
    {
        var session = new AuthSession();
        var ended = false;
        session.SessionEnded += () => ended = true;

        var handler = new SessionExpiryHandler(session) { InnerHandler = StubHttpHandler.Json("{}", status) };
        return (new HttpClient(handler) { BaseAddress = new Uri("https://rss.example.com/") }, () => ended);
    }
}
