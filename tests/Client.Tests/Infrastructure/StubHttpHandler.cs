using System.Net;
using System.Text;

namespace RssToInstapaper.Client.Tests.Infrastructure;

/// <summary>Answers every request with a canned response and records what was asked.</summary>
public sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
{
    public List<HttpRequestMessage> Requests { get; } = [];

    public static StubHttpHandler Json(string json, HttpStatusCode status = HttpStatusCode.OK, string mediaType = "application/json") =>
        new(_ => Response(json, status, mediaType));

    public static HttpResponseMessage Response(string body, HttpStatusCode status, string mediaType) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, mediaType) };

    public HttpClient CreateClient() => new(this) { BaseAddress = new Uri("https://rss.example.com/") };

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        return Task.FromResult(respond(request));
    }
}
