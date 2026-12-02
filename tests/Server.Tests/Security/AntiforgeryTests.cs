using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing.Handlers;
using RssToInstapaper.Server.Security;
using RssToInstapaper.Server.Tests.Infrastructure;
using RssToInstapaper.Shared.Contracts;

namespace RssToInstapaper.Server.Tests.Security;

/// <summary>
/// specs/01-architecture-srs.md §2 "Anti-Forgery". Each test gets a fresh, unprovisioned host.
/// Mutations go to <c>POST /api/bootstrap</c> (pre-provisioning) or an unmatched API route, which returns 404
/// only after anti-forgery has passed, so 404 means "accepted" and 400 means "rejected".
/// </summary>
public sealed class AntiforgeryTests : IDisposable
{
    private static readonly Uri Origin = new("http://localhost/");

    private static readonly BootstrapRequest ValidBootstrap = new()
    {
        AdminUsername = "admin",
        AdminPassword = "SuperSecretPassword123!",
    };

    private readonly TestWebApplicationFactory _factory = new();

    [Fact]
    public async Task ApiGet_IssuesScriptReadableRequestTokenAndHttpOnlyCookieToken()
    {
        var client = _factory.CreateClient(new() { HandleCookies = false });

        var response = await client.GetAsync("/api/bootstrap/status");

        var setCookies = response.Headers.GetValues("Set-Cookie").ToList();
        var requestToken = setCookies.Should().ContainSingle(c => c.StartsWith("XSRF-TOKEN=", StringComparison.Ordinal)).Subject;
        requestToken.Should().ContainEquivalentOf("samesite=strict").And.ContainEquivalentOf("path=/")
            .And.NotContainEquivalentOf("httponly");

        var cookieToken = setCookies.Should()
            .ContainSingle(c => c.StartsWith(AntiforgeryServiceCollectionExtensions.CookieTokenName + "=", StringComparison.Ordinal)).Subject;
        cookieToken.Should().ContainEquivalentOf("httponly").And.ContainEquivalentOf("samesite=strict");
    }

    [Fact]
    public async Task NonApiGet_DoesNotIssueTokens()
    {
        var client = _factory.CreateClient(new() { HandleCookies = false });

        var response = await client.GetAsync("/healthz");

        response.Headers.Contains("Set-Cookie").Should().BeFalse();
    }

    [Fact]
    public async Task MutatingRequest_WithoutXsrfHeader_IsRejected()
    {
        var client = _factory.CreateClient(); // keeps cookies, never sends the header
        await client.GetAsync("/api/bootstrap/status"); // holds valid cookies; only the header is missing

        var response = await client.PostAsJsonAsync("/api/bootstrap", ValidBootstrap);

        await AssertAntiforgeryRejectionAsync(response);
        (await client.GetFromJsonAsync<BootstrapStatusResponse>("/api/bootstrap/status"))!.IsProvisioned
            .Should().BeFalse("a rejected request must have no side effects");
    }

    [Fact]
    public async Task MutatingRequest_WithHeaderButNoCookieToken_IsRejected()
    {
        // Steal a well-formed request token from one session...
        var token = await IssueTokenAsync(_factory.CreateBrowserClient(out var otherSession), otherSession);

        // ...and replay it from a client that does not hold the matching HttpOnly cookie token (the CSRF scenario).
        var attacker = _factory.CreateClient(new() { HandleCookies = false });
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/bootstrap") { Content = JsonContent.Create(ValidBootstrap) };
        request.Headers.Add(AntiforgeryContract.HeaderName, token);

        await AssertAntiforgeryRejectionAsync(await attacker.SendAsync(request));
    }

    [Fact]
    public async Task MutatingRequest_WithTokenFromAnotherSession_IsRejected()
    {
        var victimToken = await IssueTokenAsync(_factory.CreateBrowserClient(out var victimCookies), victimCookies);
        var client = _factory.CreateClient();
        await client.GetAsync("/api/bootstrap/status"); // own cookie token, different from the victim's

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/bootstrap") { Content = JsonContent.Create(ValidBootstrap) };
        request.Headers.Add(AntiforgeryContract.HeaderName, victimToken);

        await AssertAntiforgeryRejectionAsync(await client.SendAsync(request));
    }

    [Fact]
    public async Task MutatingRequest_WithTamperedToken_IsRejected()
    {
        var client = _factory.CreateClient();
        await client.GetAsync("/api/bootstrap/status");

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/bootstrap") { Content = JsonContent.Create(ValidBootstrap) };
        request.Headers.Add(AntiforgeryContract.HeaderName, "CfDJ8-not-a-real-token");

        await AssertAntiforgeryRejectionAsync(await client.SendAsync(request));
    }

    [Theory]
    [InlineData("POST")]
    [InlineData("PUT")]
    [InlineData("PATCH")]
    [InlineData("DELETE")]
    public async Task EveryUnsafeMethod_RequiresToken(string method)
    {
        await _factory.ProvisionAsync();
        var client = _factory.CreateClient();
        await client.GetAsync("/api/bootstrap/status");

        var response = await client.SendAsync(new HttpRequestMessage(new HttpMethod(method), "/api/anything"));

        await AssertAntiforgeryRejectionAsync(response);
    }

    [Theory]
    [InlineData("POST")]
    [InlineData("PUT")]
    [InlineData("PATCH")]
    [InlineData("DELETE")]
    public async Task EveryUnsafeMethod_WithValidToken_IsAccepted(string method)
    {
        await _factory.ProvisionAsync();
        var client = _factory.CreateBrowserClient();

        var response = await client.SendAsync(new HttpRequestMessage(new HttpMethod(method), "/api/anything"));

        response.StatusCode.Should().Be(HttpStatusCode.NotFound); // passed anti-forgery, then no such route
    }

    [Fact]
    public async Task NonJsonBody_WithValidToken_NeverReachesTheHandler()
    {
        var client = _factory.CreateBrowserClient();
        var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["adminUsername"] = ValidBootstrap.AdminUsername,
            ["adminPassword"] = ValidBootstrap.AdminPassword,
        });

        var response = await client.PostAsync("/api/bootstrap", form);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound); // JSON endpoint doesn't match; API catch-all answers
        (await client.GetFromJsonAsync<BootstrapStatusResponse>("/api/bootstrap/status"))!.IsProvisioned.Should().BeFalse();
    }

    [Fact]
    public async Task UnprovisionedGate_AnswersBeforeAntiforgery()
    {
        var response = await _factory.CreateClient().PostAsync("/api/feeds", content: null);

        response.StatusCode.Should().Be(HttpStatusCode.PreconditionRequired);
    }

    [Fact]
    public async Task SignIn_RotatesTokenToTheNewUser()
    {
        var client = _factory.CreateBrowserClient(out var cookies);
        var anonymousToken = await IssueTokenAsync(client, cookies);

        (await client.PostAsJsonAsync("/api/bootstrap", ValidBootstrap)).StatusCode.Should().Be(HttpStatusCode.OK);
        var adminToken = cookies.GetXsrfToken(Origin);

        adminToken.Should().NotBeNull().And.NotBe(anonymousToken, "bootstrap must issue a token bound to the signed-in admin");

        // The admin's token works for the next mutation without any extra GET...
        (await client.PostAsync("/api/anything", content: null)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // ...while the token issued before sign-in no longer validates for the signed-in session
        // (same auth and cookie-token cookies, only the header carries the stale token).
        using var sameSessionNoAutoHeader = _factory.CreateDefaultClient(new CookieContainerHandler(cookies));
        using var stale = new HttpRequestMessage(HttpMethod.Post, "/api/anything");
        stale.Headers.Add(AntiforgeryContract.HeaderName, anonymousToken);
        await AssertAntiforgeryRejectionAsync(await sameSessionNoAutoHeader.SendAsync(stale));
    }

    private static async Task<string> IssueTokenAsync(HttpClient client, CookieContainer cookies)
    {
        (await client.GetAsync("/api/bootstrap/status")).EnsureSuccessStatusCode();
        return cookies.GetXsrfToken(Origin) ?? throw new InvalidOperationException("No XSRF-TOKEN cookie was issued.");
    }

    private static async Task AssertAntiforgeryRejectionAsync(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();
        problem!.Type.Should().Be(AntiforgeryContract.ProblemType);
    }

    public void Dispose() => _factory.Dispose();
}
