using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.Extensions.Options;
using RssToInstapaper.Server.Instapaper;

namespace RssToInstapaper.Server.Tests.Instapaper;

public sealed class InstapaperBookmarkClientTests
{
    private HttpRequestMessage? _request;
    private string? _body;

    private InstapaperBookmarkClient CreateClient(Func<HttpResponseMessage> respond) =>
        new(new HttpClient(new FakeHandler(async request =>
            {
                _request = request;
                _body = request.Content is null ? null : await request.Content.ReadAsStringAsync();
                return respond();
            })),
            Options.Create(new InstapaperOptions { BaseUrl = "https://www.instapaper.com/" }));

    private static HttpResponseMessage Json(HttpStatusCode status, string json) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    [Fact]
    public async Task Add_PostsJsonWithBearerToken_OmitsNullFields_AndReturnsTheId()
    {
        var client = CreateClient(() => Json(HttpStatusCode.Created, """[{"type":"bookmark","bookmark_id":55}]"""));

        var id = await client.AddAsync("tok", new BookmarkRequest { Url = "https://a.example/x", Title = "T" }, default);

        id.Should().Be(55);
        _request!.Method.Should().Be(HttpMethod.Post);
        _request.RequestUri!.ToString().Should().Be("https://www.instapaper.com/api/2/bookmarks");
        _request.Headers.Authorization!.ToString().Should().Be("Bearer tok");
        _request.Content!.Headers.ContentType!.MediaType.Should().Be("application/json");
        _body.Should().Be("""{"url":"https://a.example/x","title":"T"}""");
    }

    [Fact]
    public async Task Add_SerializesAuthorField_WhenProvided()
    {
        var client = CreateClient(() => Json(HttpStatusCode.OK, """{"id": 10}"""));

        await client.AddAsync("t", new BookmarkRequest
        {
            Url = "https://remapradio.com/articles/memory-holed",
            Title = "Memory-Holed",
            Author = "Patrick Klepek, Rob Zacny (Remap Radio articles feed)",
            Image = "https://cdn.remapradio.com/thumb.jpg",
            Tags = [new BookmarkTag("Recipes"), new BookmarkTag("Dinner")],
        }, default);

        using var doc = System.Text.Json.JsonDocument.Parse(_body!);
        doc.RootElement.GetProperty("author").GetString().Should().Be("Patrick Klepek, Rob Zacny (Remap Radio articles feed)");
        doc.RootElement.GetProperty("image").GetString().Should().Be("https://cdn.remapradio.com/thumb.jpg");
        doc.RootElement.GetProperty("tags").GetRawText().Should().Be("""[{"name":"Recipes"},{"name":"Dinner"}]""");
    }

    [Fact]
    public async Task Add_SendsPrivateSourceUnderItsSnakeCaseName()
    {
        var client = CreateClient(() => Json(HttpStatusCode.OK, """{"id": 9}"""));

        await client.AddAsync("t", new BookmarkRequest { Content = "<p>x</p>", PrivateSource = "Blog" }, default);

        using var doc = System.Text.Json.JsonDocument.Parse(_body!);
        doc.RootElement.GetProperty("private_source").GetString().Should().Be("Blog");
        doc.RootElement.GetProperty("content").GetString().Should().Be("<p>x</p>");
        doc.RootElement.TryGetProperty("url", out _).Should().BeFalse();
    }

    [Fact]
    public async Task Add_SuccessWithUnreadableBody_ReturnsNullId() =>
        (await CreateClient(() => Json(HttpStatusCode.OK, "<html>")).AddAsync("t", new BookmarkRequest(), default)).Should().BeNull();

    [Theory]
    [InlineData(429, InstapaperErrorCategory.Transient)]
    [InlineData(500, InstapaperErrorCategory.Transient)]
    [InlineData(503, InstapaperErrorCategory.Transient)]
    [InlineData(400, InstapaperErrorCategory.ArticleRejected)]
    [InlineData(404, InstapaperErrorCategory.ArticleRejected)]
    [InlineData(418, InstapaperErrorCategory.ArticleRejected)]
    [InlineData(401, InstapaperErrorCategory.AccountBlocked)]
    [InlineData(402, InstapaperErrorCategory.AccountBlocked)]
    [InlineData(403, InstapaperErrorCategory.AccountBlocked)]
    public async Task Add_ClassifiesFailuresByStatusOnly(int status, InstapaperErrorCategory category)
    {
        var client = CreateClient(() => Json((HttpStatusCode)status, """{"error":{"code":1,"message":"Invalid token"}}"""));

        var ex = (await client.Invoking(c => c.AddAsync("t", new BookmarkRequest(), default))
            .Should().ThrowAsync<InstapaperApiException>()).Which;

        ex.Category.Should().Be(category);
        ex.StatusCode.Should().Be(status);
        ex.Message.Should().Be("Invalid token");
    }

    [Fact]
    public async Task Add_ReadsRetryAfter()
    {
        var client = CreateClient(() =>
        {
            var response = Json(HttpStatusCode.TooManyRequests, "{}");
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(120));
            return response;
        });

        var ex = (await client.Invoking(c => c.AddAsync("t", new BookmarkRequest(), default))
            .Should().ThrowAsync<InstapaperApiException>()).Which;

        ex.RetryAfter.Should().Be(TimeSpan.FromSeconds(120));
        ex.Message.Should().Be("HTTP 429", "falls back to the status when the body has no message");
    }

    [Fact]
    public async Task Add_NetworkFailure_IsTransientWithoutAStatus()
    {
        var client = new InstapaperBookmarkClient(
            new HttpClient(new FakeHandler(_ => throw new HttpRequestException("down"))),
            Options.Create(new InstapaperOptions()));

        var ex = (await client.Invoking(c => c.AddAsync("t", new BookmarkRequest(), default))
            .Should().ThrowAsync<InstapaperApiException>()).Which;

        ex.Category.Should().Be(InstapaperErrorCategory.Transient);
        ex.StatusCode.Should().BeNull();
    }

    [Fact]
    public async Task Add_Timeout_IsTransientWithoutAStatus()
    {
        var client = new InstapaperBookmarkClient(
            new HttpClient(new FakeHandler(_ => throw new TaskCanceledException("timed out"))),
            Options.Create(new InstapaperOptions()));

        var ex = (await client.Invoking(c => c.AddAsync("t", new BookmarkRequest(), default))
            .Should().ThrowAsync<InstapaperApiException>()).Which;

        ex.Category.Should().Be(InstapaperErrorCategory.Transient);
        ex.StatusCode.Should().BeNull();
    }

    private sealed class FakeHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            handler(request);
    }
}
