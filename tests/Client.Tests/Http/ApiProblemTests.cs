using System.Net;
using RssToInstapaper.Client.Http;
using RssToInstapaper.Client.Tests.Infrastructure;

namespace RssToInstapaper.Client.Tests.Http;

public sealed class ApiProblemTests
{
    [Fact]
    public async Task ReadAsync_ValidationProblem_ExposesFieldErrors()
    {
        using var response = StubHttpHandler.Response("""
            {"type":"https://tools.ietf.org/html/rfc9110#section-15.5.1","title":"One or more validation errors occurred.",
             "status":400,"errors":{"adminPassword":["Too short.","Needs a digit."],"publicBaseUrl":["Bad URL."]}}
            """, HttpStatusCode.BadRequest, "application/problem+json");

        var problem = await ApiProblem.ReadAsync(response);

        problem.Status.Should().Be(400);
        problem.IsAntiforgeryFailure.Should().BeFalse();
        problem.Errors.Should().BeEquivalentTo(new Dictionary<string, string[]>
        {
            ["adminPassword"] = ["Too short.", "Needs a digit."],
            ["publicBaseUrl"] = ["Bad URL."],
        });
    }

    [Fact]
    public async Task ReadAsync_AntiforgeryProblem_IsRecognised()
    {
        using var response = StubHttpHandler.Response(
            """{"type":"urn:rss-to-instapaper:antiforgery","title":"Invalid anti-forgery token","status":400}""",
            HttpStatusCode.BadRequest, "application/problem+json");

        var problem = await ApiProblem.ReadAsync(response);

        problem.IsAntiforgeryFailure.Should().BeTrue();
        problem.Errors.Should().BeEmpty();
    }

    [Theory]
    [InlineData("<html>Bad gateway</html>", "text/html")]
    [InlineData("{not json", "application/problem+json")]
    public async Task ReadAsync_NonProblemBody_FallsBackToStatusLine(string body, string mediaType)
    {
        using var response = StubHttpHandler.Response(body, HttpStatusCode.BadGateway, mediaType);

        var problem = await ApiProblem.ReadAsync(response);

        problem.Status.Should().Be(502);
        problem.Title.Should().Be("Bad Gateway");
        problem.Errors.Should().BeEmpty();
    }
}
