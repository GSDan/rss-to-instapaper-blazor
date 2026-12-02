using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using RssToInstapaper.Server.Instapaper;

namespace RssToInstapaper.Server.Tests.Instapaper;

public sealed class InstapaperOAuthClientTests
{
    private HttpRequestMessage? _request;
    private string? _requestBody;

    private InstapaperOAuthClient CreateClient(Func<HttpResponseMessage> respond, string baseUrl = "https://www.instapaper.com") =>
        new(new HttpClient(new FakeHandler(async request =>
            {
                _request = request;
                _requestBody = request.Content is null ? null : await request.Content.ReadAsStringAsync();
                return respond();
            })),
            Options.Create(new InstapaperOptions { BaseUrl = baseUrl }),
            NullLogger<InstapaperOAuthClient>.Instance);

    private static HttpResponseMessage Json(HttpStatusCode status, string json) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    [Fact]
    public async Task Exchange_PostsFormToTokenEndpoint_AndReadsNestedUser()
    {
        var client = CreateClient(() => Json(HttpStatusCode.OK,
            """{"access_token":"tok","token_type":"Bearer","user":{"id":123,"username":"me@example.com"}}"""));

        var result = await client.ExchangeCodeAsync("cid", "sec ret", "https://rss.example.com/api/instapaper/callback", "co/de", default);

        result.IsSuccess.Should().BeTrue();
        result.AccessToken.Should().Be("tok");
        result.UserId.Should().Be(123);
        result.Username.Should().Be("me@example.com");

        _request!.Method.Should().Be(HttpMethod.Post);
        _request.RequestUri!.ToString().Should().Be("https://www.instapaper.com/oauth2/token");
        _request.Content!.Headers.ContentType!.MediaType.Should().Be("application/x-www-form-urlencoded");
        var form = System.Web.HttpUtility.ParseQueryString(_requestBody!);
        form["client_id"].Should().Be("cid");
        form["client_secret"].Should().Be("sec ret");
        form["redirect_uri"].Should().Be("https://rss.example.com/api/instapaper/callback");
        form["code"].Should().Be("co/de");
    }

    [Fact]
    public async Task Exchange_TokenWithoutUserDetails_StillSucceeds()
    {
        var result = await CreateClient(() => Json(HttpStatusCode.OK, """{"access_token":"tok"}"""))
            .ExchangeCodeAsync("c", "s", "r", "code", default);

        result.IsSuccess.Should().BeTrue();
        result.UserId.Should().BeNull();
        result.Username.Should().BeNull();
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, """{"error":"invalid_grant"}""", "invalid_grant")]
    [InlineData(HttpStatusCode.Unauthorized, """{"error":"invalid_client"}""", "invalid_client")]
    [InlineData(HttpStatusCode.BadRequest, """{"error":"unauthorized_client"}""", "unauthorized_client")]
    [InlineData(HttpStatusCode.BadRequest, """{"error":"<b>surprise</b>"}""", "exchange_failed")] // unknown text is not passed on
    [InlineData(HttpStatusCode.InternalServerError, "not json", "exchange_failed")]
    [InlineData(HttpStatusCode.OK, """{"nope":1}""", "exchange_failed")]
    [InlineData(HttpStatusCode.OK, """{"access_token":""}""", "exchange_failed")]
    public async Task Exchange_Failure_MapsToKnownReason(HttpStatusCode status, string body, string expected)
    {
        var result = await CreateClient(() => Json(status, body)).ExchangeCodeAsync("c", "s", "r", "code", default);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(expected);
    }

    [Fact]
    public async Task Exchange_NetworkFailure_IsReportedNotThrown()
    {
        var client = new InstapaperOAuthClient(
            new HttpClient(new FakeHandler(_ => Task.FromException<HttpResponseMessage>(new HttpRequestException("down")))),
            Options.Create(new InstapaperOptions()),
            NullLogger<InstapaperOAuthClient>.Instance);

        (await client.ExchangeCodeAsync("c", "s", "r", "code", default)).ErrorCode.Should().Be("exchange_failed");
    }

    [Fact]
    public async Task Exchange_HonoursConfiguredBaseUrl()
    {
        var client = CreateClient(() => Json(HttpStatusCode.OK, """{"access_token":"t"}"""), baseUrl: "http://localhost:9999/");

        await client.ExchangeCodeAsync("c", "s", "r", "code", default);

        _request!.RequestUri!.ToString().Should().Be("http://localhost:9999/oauth2/token");
    }

    [Fact]
    public void AuthorizeUrl_EscapesEveryValue()
    {
        var url = InstapaperOAuth.AuthorizeUrl("https://www.instapaper.com/", "a b", "https://x/cb?y=1", "st&ate");

        url.Should().Be("https://www.instapaper.com/oauth2/authorize?client_id=a%20b&redirect_uri=https%3A%2F%2Fx%2Fcb%3Fy%3D1&response_type=code&state=st%26ate");
    }

    private sealed class FakeHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            handler(request);
    }
}
