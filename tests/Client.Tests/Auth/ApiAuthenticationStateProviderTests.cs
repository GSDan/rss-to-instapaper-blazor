using System.Net;
using System.Security.Claims;
using RssToInstapaper.Client.Auth;
using RssToInstapaper.Client.Tests.Infrastructure;

namespace RssToInstapaper.Client.Tests.Auth;

public sealed class ApiAuthenticationStateProviderTests
{
    private const string MeJson = """
        {"userId":"3fa85f64-5717-4562-b3fc-2c963f66afa6","username":"dan","role":"Admin",
         "hasInstapaperCredentials":true,"instapaperUsername":null,"instapaperBlockedReason":null,"instapaperOAuthAvailable":false}
        """;

    private readonly AuthSession _session = new();

    [Fact]
    public async Task SignedIn_BuildsPrincipalFromMe()
    {
        var provider = Create(StubHttpHandler.Json(MeJson));

        var user = (await provider.GetAuthenticationStateAsync()).User;

        user.Identity!.IsAuthenticated.Should().BeTrue();
        user.Identity.Name.Should().Be("dan");
        user.IsInRole("Admin").Should().BeTrue();
        user.FindFirst(ClaimTypes.NameIdentifier)!.Value.Should().Be("3fa85f64-5717-4562-b3fc-2c963f66afa6");
        provider.CurrentUser!.HasInstapaperCredentials.Should().BeTrue();
        provider.CurrentUser.IsAdmin.Should().BeTrue();
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.PreconditionRequired)] // unprovisioned instance
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task NonSuccess_IsAnonymous(HttpStatusCode status)
    {
        var provider = Create(StubHttpHandler.Json("{}", status));

        (await provider.GetAuthenticationStateAsync()).User.Identity!.IsAuthenticated.Should().BeFalse();
        provider.CurrentUser.Should().BeNull();
    }

    [Fact]
    public async Task NetworkFailure_IsAnonymous()
    {
        var provider = Create(new StubHttpHandler(_ => throw new HttpRequestException("offline")));

        (await provider.GetAuthenticationStateAsync()).User.Identity!.IsAuthenticated.Should().BeFalse();
    }

    [Fact]
    public async Task State_IsCachedUntilRefresh()
    {
        var handler = StubHttpHandler.Json(MeJson);
        var provider = Create(handler);

        await provider.GetAuthenticationStateAsync();
        await provider.GetAuthenticationStateAsync();
        handler.Requests.Should().ContainSingle();

        await provider.Refresh();
        handler.Requests.Should().HaveCount(2);
    }

    [Fact]
    public async Task Refresh_NotifiesSubscribers()
    {
        var provider = Create(StubHttpHandler.Json(MeJson));
        var notified = 0;
        provider.AuthenticationStateChanged += _ => notified++;

        await provider.Refresh();

        notified.Should().Be(1);
    }

    [Fact]
    public async Task SessionEnded_FlipsToAnonymousWithoutCallingTheServer()
    {
        var handler = StubHttpHandler.Json(MeJson);
        var provider = Create(handler);
        await provider.GetAuthenticationStateAsync();
        var notified = 0;
        provider.AuthenticationStateChanged += _ => notified++;

        _session.NotifySessionEnded();

        (await provider.GetAuthenticationStateAsync()).User.Identity!.IsAuthenticated.Should().BeFalse();
        provider.CurrentUser.Should().BeNull();
        notified.Should().Be(1);
        handler.Requests.Should().ContainSingle();
    }

    [Fact]
    public async Task SessionEnded_WhileAlreadyAnonymous_DoesNothing()
    {
        var provider = Create(StubHttpHandler.Json("{}", HttpStatusCode.Unauthorized));
        await provider.GetAuthenticationStateAsync();
        var notified = 0;
        provider.AuthenticationStateChanged += _ => notified++;

        _session.NotifySessionEnded();

        notified.Should().Be(0);
    }

    [Fact]
    public void Dispose_UnsubscribesFromSessionEvents()
    {
        var provider = Create(StubHttpHandler.Json(MeJson));

        provider.Dispose();

        var act = () => _session.NotifySessionEnded();
        act.Should().NotThrow();
    }

    private ApiAuthenticationStateProvider Create(StubHttpHandler handler) => new(handler.CreateClient(), _session);
}
