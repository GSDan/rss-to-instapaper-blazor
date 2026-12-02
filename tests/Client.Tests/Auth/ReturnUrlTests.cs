using RssToInstapaper.Client.Auth;

namespace RssToInstapaper.Client.Tests.Auth;

public sealed class ReturnUrlTests
{
    [Theory]
    [InlineData("/")]
    [InlineData("/feeds/3fa85f64-5717-4562-b3fc-2c963f66afa6")]
    [InlineData("/settings?instapaper=connected")]
    [InlineData("/admin#users")]
    [InlineData("/login-help")]
    public void Sanitize_LocalPaths_AreKept(string url) =>
        ReturnUrl.Sanitize(url).Should().Be(url);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("https://evil.example/")]
    [InlineData("http:/evil.example")]
    [InlineData("javascript:alert(1)")]
    [InlineData("//evil.example")]
    [InlineData("/\\evil.example")]
    [InlineData("/\t/evil.example")]
    [InlineData("/\n/evil.example")]
    [InlineData("feeds")]
    [InlineData("/login")]
    [InlineData("/login?returnUrl=%2Fsettings")]
    [InlineData("/LOGIN/")]
    public void Sanitize_ExternalOrUnsafe_FallsBackToDashboard(string? url) =>
        ReturnUrl.Sanitize(url).Should().Be("/");

    [Theory]
    [InlineData("", "login?returnUrl=%2F")]
    [InlineData("feeds/abc", "login?returnUrl=%2Ffeeds%2Fabc")]
    [InlineData("settings?instapaper=connected", "login?returnUrl=%2Fsettings%3Finstapaper%3Dconnected")]
    public void LoginUrlFor_EncodesTheCurrentPage(string baseRelativePath, string expected) =>
        ReturnUrl.LoginUrlFor(baseRelativePath).Should().Be(expected);

    [Theory]
    [InlineData("feeds/abc")]
    [InlineData("settings?instapaper=connected")]
    public void LoginUrlFor_RoundTripsThroughSanitize(string baseRelativePath)
    {
        var query = ReturnUrl.LoginUrlFor(baseRelativePath).Split("returnUrl=")[1];

        ReturnUrl.Sanitize(Uri.UnescapeDataString(query)).Should().Be("/" + baseRelativePath);
    }
}
