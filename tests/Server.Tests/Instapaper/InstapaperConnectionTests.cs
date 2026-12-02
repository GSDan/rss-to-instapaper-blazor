using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using RssToInstapaper.Server.Instapaper;
using RssToInstapaper.Server.Persistence;
using RssToInstapaper.Server.Persistence.Entities;
using RssToInstapaper.Server.Security;
using RssToInstapaper.Server.Tests.Infrastructure;
using RssToInstapaper.Shared.Contracts;

namespace RssToInstapaper.Server.Tests.Instapaper;

/// <summary>Instapaper connection endpoints (specs/03-api-contracts.md §3, specs/01-architecture-srs.md §5).</summary>
public sealed class InstapaperConnectionTests : IAsyncLifetime, IDisposable
{
    private const string Origin = "https://rss.example.com";
    private const string RedirectUri = Origin + "/api/instapaper/callback";

    private readonly TestWebApplicationFactory _factory = new();
    private HttpClient _client = null!;
    private CookieContainer _cookies = null!;

    public async Task InitializeAsync()
    {
        await _factory.ProvisionAsync();
        await _factory.CreateUserAsync("reader");
        _client = _factory.CreateBrowserClient(out _cookies);
        (await _client.PostAsJsonAsync("/api/auth/login",
            new LoginRequest { Username = "reader", Password = TestWebApplicationFactory.DefaultPassword })).EnsureSuccessStatusCode();
    }

    public Task DisposeAsync() => Task.CompletedTask;
    public void Dispose() => _factory.Dispose();

    // ---- Pasted token ----------------------------------------------------------------------------------------

    [Fact]
    public async Task SaveToken_StoresItEncryptedAndReportsConnected()
    {
        var response = await _client.PutAsJsonAsync("/api/user/credentials", new SaveInstapaperTokenRequest { AccessToken = "  aabbccdd11223344 " });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().NotContain("aabbccdd", "the token never goes back to the browser");

        var user = await LoadUserAsync();
        user.EncryptedInstapaperAccessToken.Should().NotBeNullOrEmpty().And.NotContain("aabbccdd11223344");
        Decrypt(user.EncryptedInstapaperAccessToken!).Should().Be("aabbccdd11223344", "whitespace is trimmed");
        user.InstapaperUsername.Should().Be("reader@example.com", "taken from Instapaper's /me");
        user.InstapaperUserId.Should().Be(17596597);
        await _factory.AccountClient.Received(1).GetCurrentUserAsync("aabbccdd11223344", Arg.Any<CancellationToken>());
        user.InstapaperConnectedUtc.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromMinutes(1));

        var me = (await _client.GetFromJsonAsync<MeResponse>("/api/auth/me"))!;
        me.HasInstapaperCredentials.Should().BeTrue();
        me.InstapaperConnectedUtc.Should().NotBeNull();
    }

    [Fact]
    public async Task SaveToken_RejectedByInstapaper_Returns400AndStoresNothing()
    {
        _factory.AccountClient.GetCurrentUserAsync(default!, default)
            .ReturnsForAnyArgs(new InstapaperAccountResult(TokenCheckOutcome.Rejected));

        var response = await _client.PutAsJsonAsync("/api/user/credentials", new SaveInstapaperTokenRequest { AccessToken = "badtoken" });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var problem = (await response.Content.ReadFromJsonAsync<HttpValidationProblemDetails>())!;
        problem.Errors.Should().ContainKey("accessToken").WhoseValue.Should().Equal("Invalid token, please try again.");
        problem.Errors.Keys.Should().Equal("accessToken");
        (await LoadUserAsync()).EncryptedInstapaperAccessToken.Should().BeNull();
    }

    [Fact]
    public async Task SaveToken_RejectedByInstapaper_KeepsTheExistingConnection()
    {
        await ConnectAsync(username: "old@example.com");
        _factory.AccountClient.GetCurrentUserAsync(default!, default)
            .ReturnsForAnyArgs(new InstapaperAccountResult(TokenCheckOutcome.Rejected));

        await _client.PutAsJsonAsync("/api/user/credentials", new SaveInstapaperTokenRequest { AccessToken = "badtoken" });

        var user = await LoadUserAsync();
        Decrypt(user.EncryptedInstapaperAccessToken!).Should().Be("token");
        user.InstapaperUsername.Should().Be("old@example.com");
    }

    [Fact]
    public async Task SaveToken_InstapaperUnavailable_Returns502AndStoresNothing()
    {
        _factory.AccountClient.GetCurrentUserAsync(default!, default)
            .ReturnsForAnyArgs(new InstapaperAccountResult(TokenCheckOutcome.Unavailable));

        var response = await _client.PutAsJsonAsync("/api/user/credentials", new SaveInstapaperTokenRequest { AccessToken = "sometoken" });

        response.StatusCode.Should().Be(HttpStatusCode.BadGateway);
        (await LoadUserAsync()).EncryptedInstapaperAccessToken.Should().BeNull();
    }

    [Fact]
    public async Task SaveToken_ObviouslyMalformed_NeverCallsInstapaper()
    {
        await _client.PutAsJsonAsync("/api/user/credentials", new SaveInstapaperTokenRequest { AccessToken = "two words" });

        await _factory.AccountClient.DidNotReceiveWithAnyArgs().GetCurrentUserAsync(default!, default);
    }

    [Fact]
    public async Task SaveToken_ClearsBlockedState()
    {
        await BlockAsync();

        (await _client.PutAsJsonAsync("/api/user/credentials", new SaveInstapaperTokenRequest { AccessToken = "newtoken" }))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        (await LoadUserAsync()).InstapaperBlockedReason.Should().BeNull();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("two words")]
    public async Task SaveToken_Invalid_Returns400AndStoresNothing(string token)
    {
        var response = await _client.PutAsJsonAsync("/api/user/credentials", new SaveInstapaperTokenRequest { AccessToken = token });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadFromJsonAsync<HttpValidationProblemDetails>())!.Errors.Keys.Should().Equal("accessToken");
        (await LoadUserAsync()).EncryptedInstapaperAccessToken.Should().BeNull();
    }

    [Fact]
    public async Task SaveToken_TooLong_Returns400() =>
        (await _client.PutAsJsonAsync("/api/user/credentials",
            new SaveInstapaperTokenRequest { AccessToken = new string('a', SaveInstapaperTokenRequest.MaxLength + 1) }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);

    [Fact]
    public async Task Disconnect_RemovesTokenIdentityAndBlockedState()
    {
        await ConnectAsync(username: "reader@example.com", userId: 42, blockedReason: "HTTP 401: nope");

        (await _client.DeleteAsync("/api/user/credentials")).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var user = await LoadUserAsync();
        user.EncryptedInstapaperAccessToken.Should().BeNull();
        user.InstapaperUsername.Should().BeNull();
        user.InstapaperUserId.Should().BeNull();
        user.InstapaperConnectedUtc.Should().BeNull();
        user.InstapaperBlockedReason.Should().BeNull();
    }

    [Fact]
    public async Task Resume_ClearsBlockedReasonButKeepsToken()
    {
        await ConnectAsync(blockedReason: "HTTP 402: quota");

        (await _client.PostAsync("/api/user/credentials/resume", content: null)).StatusCode.Should().Be(HttpStatusCode.OK);

        var user = await LoadUserAsync();
        user.InstapaperBlockedReason.Should().BeNull();
        user.InstapaperBlockedUtc.Should().BeNull();
        user.EncryptedInstapaperAccessToken.Should().NotBeNull();
    }

    [Fact]
    public async Task CredentialEndpoints_OnlyTouchTheCallersOwnAccount()
    {
        var other = await _factory.CreateUserAsync("other");
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.Users.Where(u => u.Id == other.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.EncryptedInstapaperAccessToken, "other-ciphertext"));
        }

        await _client.DeleteAsync("/api/user/credentials");

        await using var check = _factory.Services.CreateAsyncScope();
        (await check.ServiceProvider.GetRequiredService<AppDbContext>().Users.SingleAsync(u => u.Id == other.Id))
            .EncryptedInstapaperAccessToken.Should().Be("other-ciphertext");
    }

    [Fact]
    public async Task Endpoints_RequireSignIn_AndAntiforgeryForMutations()
    {
        var anonymous = _factory.CreateBrowserClient();
        (await anonymous.PutAsJsonAsync("/api/user/credentials", new SaveInstapaperTokenRequest { AccessToken = "x" }))
            .StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await anonymous.DeleteAsync("/api/user/credentials")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await anonymous.PostAsync("/api/user/credentials/resume", null)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await anonymous.GetAsync("/api/instapaper/connect")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await anonymous.GetAsync("/api/instapaper/callback?code=c&state=s")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        // Signed in but without the XSRF header.
        using var bare = _factory.CreateDefaultClient();
        (await bare.DeleteAsync("/api/user/credentials")).StatusCode.Should().BeOneOf(HttpStatusCode.Unauthorized, HttpStatusCode.BadRequest);
    }

    // ---- OAuth: connect --------------------------------------------------------------------------------------

    [Fact]
    public async Task Connect_NotConfigured_RedirectsToSettingsWithReason()
    {
        var response = await _client.GetAsync("/api/instapaper/connect");

        response.StatusCode.Should().Be(HttpStatusCode.Redirect);
        response.Headers.Location!.OriginalString.Should().Be("/settings?instapaper=error&reason=not_configured");
    }

    [Fact]
    public async Task Connect_Configured_RedirectsToInstapaperAndSetsProtectedStateCookie()
    {
        await ConfigureOAuthAsync();

        var response = await _client.GetAsync("/api/instapaper/connect");

        response.StatusCode.Should().Be(HttpStatusCode.Redirect);
        var location = response.Headers.Location!;
        location.GetLeftPart(UriPartial.Path).Should().Be("https://www.instapaper.com/oauth2/authorize");
        var query = System.Web.HttpUtility.ParseQueryString(location.Query);
        query["client_id"].Should().Be("client_xyz");
        query["redirect_uri"].Should().Be(RedirectUri, "built from configuration, never from the Host header");
        query["response_type"].Should().Be("code");
        query["state"].Should().NotBeNullOrEmpty();
        query.AllKeys.Should().NotContain("client_secret");

        var setCookie = response.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith(OAuthStateCookie.CookieName));
        setCookie.ToLowerInvariant().Should().Contain("httponly").And.Contain("samesite=lax");
        setCookie.Should().NotContain(query["state"]!, "the cookie is data-protected, not the plain state");
    }

    // ---- OAuth: callback -------------------------------------------------------------------------------------

    [Fact]
    public async Task Callback_ValidState_ExchangesCodeStoresEncryptedTokenAndClearsBlock()
    {
        await ConfigureOAuthAsync();
        await BlockAsync();
        _factory.OAuthClient.ExchangeCodeAsync("client_xyz", "s3cret", RedirectUri, "the-code", Arg.Any<CancellationToken>())
            .Returns(new InstapaperTokenResult { AccessToken = "oauth-access-token", UserId = 99, Username = "reader@example.com" });
        var state = await StartConnectAsync();

        var response = await _client.GetAsync($"/api/instapaper/callback?code=the-code&state={state}");

        Redirect(response).Should().Be("/settings?instapaper=connected");
        var user = await LoadUserAsync();
        Decrypt(user.EncryptedInstapaperAccessToken!).Should().Be("oauth-access-token");
        user.EncryptedInstapaperAccessToken.Should().NotContain("oauth-access-token");
        user.InstapaperUserId.Should().Be(99);
        user.InstapaperUsername.Should().Be("reader@example.com");
        user.InstapaperBlockedReason.Should().BeNull();

        var me = (await _client.GetFromJsonAsync<MeResponse>("/api/auth/me"))!;
        me.InstapaperUsername.Should().Be("reader@example.com");
    }

    [Fact]
    public async Task Callback_WrongState_IsRejectedWithoutExchange()
    {
        await ConfigureOAuthAsync();
        await StartConnectAsync();

        var response = await _client.GetAsync("/api/instapaper/callback?code=the-code&state=forged");

        Redirect(response).Should().Be("/settings?instapaper=error&reason=state_mismatch");
        await _factory.OAuthClient.DidNotReceiveWithAnyArgs().ExchangeCodeAsync(default!, default!, default!, default!, default);
        (await LoadUserAsync()).EncryptedInstapaperAccessToken.Should().BeNull();
    }

    [Fact]
    public async Task Callback_WithoutPriorConnect_IsRejected()
    {
        await ConfigureOAuthAsync();

        Redirect(await _client.GetAsync("/api/instapaper/callback?code=c&state=anything"))
            .Should().Be("/settings?instapaper=error&reason=state_mismatch");
    }

    [Fact]
    public async Task Callback_StateIsSingleUse()
    {
        await ConfigureOAuthAsync();
        _factory.OAuthClient.ExchangeCodeAsync(default!, default!, default!, default!, default)
            .ReturnsForAnyArgs(new InstapaperTokenResult { AccessToken = "t" });
        var state = await StartConnectAsync();

        Redirect(await _client.GetAsync($"/api/instapaper/callback?code=c&state={state}")).Should().Contain("connected");
        // Replay with the cookie jar still holding whatever the server left behind.
        Redirect(await _client.GetAsync($"/api/instapaper/callback?code=c&state={state}")).Should().Contain("state_mismatch");
    }

    [Fact]
    public async Task Callback_StateIssuedToAnotherUser_IsRejected()
    {
        await ConfigureOAuthAsync();
        var state = await StartConnectAsync();
        var stateCookie = _cookies.GetCookies(new Uri(_client.BaseAddress!, "/api/instapaper/callback"))[OAuthStateCookie.CookieName]!.Value;

        // A different signed-in user presents the first user's cookie and state.
        await _factory.CreateUserAsync("mallory");
        var mallory = _factory.CreateBrowserClient(out var malloryCookies);
        (await mallory.PostAsJsonAsync("/api/auth/login",
            new LoginRequest { Username = "mallory", Password = TestWebApplicationFactory.DefaultPassword })).EnsureSuccessStatusCode();
        malloryCookies.Add(_client.BaseAddress!, new Cookie(OAuthStateCookie.CookieName, stateCookie, "/api/instapaper"));

        Redirect(await mallory.GetAsync($"/api/instapaper/callback?code=c&state={state}")).Should().Contain("state_mismatch");
        await _factory.OAuthClient.DidNotReceiveWithAnyArgs().ExchangeCodeAsync(default!, default!, default!, default!, default);
    }

    [Theory]
    [InlineData("invalid_grant")]
    [InlineData("invalid_client")]
    [InlineData("unauthorized_client")]
    [InlineData("exchange_failed")]
    public async Task Callback_ExchangeFails_RedirectsWithReasonAndStoresNothing(string reason)
    {
        await ConfigureOAuthAsync();
        _factory.OAuthClient.ExchangeCodeAsync(default!, default!, default!, default!, default)
            .ReturnsForAnyArgs(InstapaperTokenResult.Failure(reason));
        var state = await StartConnectAsync();

        Redirect(await _client.GetAsync($"/api/instapaper/callback?code=c&state={state}"))
            .Should().Be($"/settings?instapaper=error&reason={reason}");
        (await LoadUserAsync()).EncryptedInstapaperAccessToken.Should().BeNull();
    }

    [Theory]
    [InlineData("access_denied", "access_denied")]
    [InlineData("<script>", "exchange_failed")] // arbitrary provider text is never reflected
    public async Task Callback_ProviderError_MapsToFixedReason(string error, string expected)
    {
        await ConfigureOAuthAsync();
        var state = await StartConnectAsync();

        Redirect(await _client.GetAsync($"/api/instapaper/callback?error={Uri.EscapeDataString(error)}&state={state}"))
            .Should().Be($"/settings?instapaper=error&reason={expected}");
        await _factory.OAuthClient.DidNotReceiveWithAnyArgs().ExchangeCodeAsync(default!, default!, default!, default!, default);
    }

    // ---- helpers ---------------------------------------------------------------------------------------------

    private static string Redirect(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.Redirect);
        return response.Headers.Location!.OriginalString;
    }

    private async Task<string> StartConnectAsync()
    {
        var response = await _client.GetAsync("/api/instapaper/connect");
        return System.Web.HttpUtility.ParseQueryString(response.Headers.Location!.Query)["state"]!;
    }

    private async Task ConfigureOAuthAsync()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var settings = await db.AppSettings.SingleAsync();
        settings.InstapaperClientId = "client_xyz";
        settings.EncryptedInstapaperClientSecret = scope.ServiceProvider.GetRequiredService<ITokenEncryptionService>().Protect("s3cret");
        settings.PublicBaseUrl = Origin;
        await db.SaveChangesAsync();
    }

    private async Task ConnectAsync(string? username = null, long? userId = null, string? blockedReason = null)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var user = await db.Users.SingleAsync(u => u.UserName == "reader");
        user.EncryptedInstapaperAccessToken = scope.ServiceProvider.GetRequiredService<ITokenEncryptionService>().Protect("token");
        user.InstapaperUsername = username;
        user.InstapaperUserId = userId;
        user.InstapaperConnectedUtc = DateTime.UtcNow;
        user.InstapaperBlockedReason = blockedReason;
        user.InstapaperBlockedUtc = blockedReason is null ? null : DateTime.UtcNow;
        await db.SaveChangesAsync();
    }

    private Task BlockAsync() => ConnectAsync(blockedReason: "HTTP 401: Invalid token");

    private async Task<ApplicationUser> LoadUserAsync()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().Users.AsNoTracking().SingleAsync(u => u.UserName == "reader");
    }

    private string Decrypt(string ciphertext)
    {
        using var scope = _factory.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<ITokenEncryptionService>().Unprotect(ciphertext);
    }
}
