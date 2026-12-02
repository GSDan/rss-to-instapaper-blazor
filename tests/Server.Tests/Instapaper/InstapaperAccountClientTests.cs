using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using RssToInstapaper.Server.Instapaper;

namespace RssToInstapaper.Server.Tests.Instapaper;

public sealed class InstapaperAccountClientTests
{
    private HttpRequestMessage? _request;

    private InstapaperAccountClient CreateClient(Func<HttpResponseMessage> respond, string baseUrl = "https://www.instapaper.com") =>
        new(new HttpClient(new FakeHandler(request =>
            {
                _request = request;
                return Task.FromResult(respond());
            })),
            Options.Create(new InstapaperOptions { BaseUrl = baseUrl }),
            NullLogger<InstapaperAccountClient>.Instance);

    private static HttpResponseMessage Json(HttpStatusCode status, string json) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    [Fact]
    public async Task Valid_SendsBearerTokenToMe_AndReadsTheUser()
    {
        var client = CreateClient(() => Json(HttpStatusCode.OK, """{"id": 42, "username": "reader@example.com", "premium": true}"""));

        var result = await client.GetCurrentUserAsync("tok123", default);

        result.Should().Be(new InstapaperAccountResult(TokenCheckOutcome.Valid, 42, "reader@example.com", true));
        _request!.Method.Should().Be(HttpMethod.Get);
        _request.RequestUri!.ToString().Should().Be("https://www.instapaper.com/api/2/me");
        _request.Headers.Authorization!.ToString().Should().Be("Bearer tok123");
    }

    [Fact]
    public async Task Ok_WithUnreadableBody_IsStillValid()
    {
        var result = await CreateClient(() => Json(HttpStatusCode.OK, "<html>")).GetCurrentUserAsync("t", default);

        result.Outcome.Should().Be(TokenCheckOutcome.Valid);
        result.UserId.Should().BeNull();
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, TokenCheckOutcome.Rejected)]
    [InlineData(HttpStatusCode.Forbidden, TokenCheckOutcome.Rejected)]
    [InlineData(HttpStatusCode.PaymentRequired, TokenCheckOutcome.Unavailable)]
    [InlineData(HttpStatusCode.TooManyRequests, TokenCheckOutcome.Unavailable)]
    [InlineData(HttpStatusCode.InternalServerError, TokenCheckOutcome.Unavailable)]
    [InlineData(HttpStatusCode.NotFound, TokenCheckOutcome.Unavailable)]
    public async Task Outcome_DependsOnTheStatusOnly(HttpStatusCode status, TokenCheckOutcome expected)
    {
        // The message is deliberately misleading: only the status may drive the decision.
        var client = CreateClient(() => Json(status, """{"error": {"code": 200, "message": "ok valid token"}}"""));

        (await client.GetCurrentUserAsync("t", default)).Outcome.Should().Be(expected);
    }

    [Fact]
    public async Task NetworkFailure_IsUnavailableNotThrown()
    {
        var client = new InstapaperAccountClient(
            new HttpClient(new FakeHandler(_ => Task.FromException<HttpResponseMessage>(new HttpRequestException("down")))),
            Options.Create(new InstapaperOptions()),
            NullLogger<InstapaperAccountClient>.Instance);

        (await client.GetCurrentUserAsync("t", default)).Outcome.Should().Be(TokenCheckOutcome.Unavailable);
    }

    private sealed class FakeHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            handler(request);
    }
}
