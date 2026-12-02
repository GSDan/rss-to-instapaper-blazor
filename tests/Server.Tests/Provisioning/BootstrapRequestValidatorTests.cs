using RssToInstapaper.Server.Provisioning;
using RssToInstapaper.Shared.Contracts;

namespace RssToInstapaper.Server.Tests.Provisioning;

public sealed class BootstrapRequestValidatorTests
{
    [Theory]
    [InlineData("https://rss.example.com", "https://rss.example.com")]
    [InlineData("https://rss.example.com/", "https://rss.example.com")]
    [InlineData("  https://RSS.Example.com  ", "https://rss.example.com")]
    [InlineData("http://192.168.1.10:8080", "http://192.168.1.10:8080")]
    [InlineData("https://rss.example.com:443/", "https://rss.example.com")]
    public void NormalizePublicBaseUrl_ValidOrigin_ReturnsOriginWithoutTrailingSlash(string input, string expected) =>
        BootstrapRequestValidator.NormalizePublicBaseUrl(input).Should().Be(expected);

    [Theory]
    [InlineData("rss.example.com")]
    [InlineData("/relative")]
    [InlineData("ftp://rss.example.com")]
    [InlineData("https://rss.example.com/rss")]
    [InlineData("https://rss.example.com/?a=1")]
    [InlineData("https://rss.example.com/#frag")]
    [InlineData("https://user:pass@rss.example.com")]
    public void NormalizePublicBaseUrl_NotABareHttpOrigin_ReturnsNull(string input) =>
        BootstrapRequestValidator.NormalizePublicBaseUrl(input).Should().BeNull();

    [Fact]
    public void Validate_BlankOptionalFields_AreTreatedAsNotProvided()
    {
        var (settings, errors) = BootstrapRequestValidator.Validate(new BootstrapRequest
        {
            AdminUsername = " admin ",
            AdminPassword = "pw",
            InstapaperClientId = "  ",
            InstapaperClientSecret = "",
            PublicBaseUrl = " ",
        });

        errors.Should().BeEmpty();
        settings.Should().Be(new BootstrapRequestValidator.NormalizedSettings("admin", null, null, null));
    }

    [Fact]
    public void Validate_SecretWithoutClientId_IsRejected()
    {
        var (_, errors) = BootstrapRequestValidator.Validate(new BootstrapRequest
        {
            AdminUsername = "admin",
            AdminPassword = "pw",
            InstapaperClientSecret = "secret",
        });

        errors.Keys.Should().Equal(BootstrapRequestValidator.InstapaperClientId);
    }

    [Fact]
    public void Validate_ClientSecret_IsKeptVerbatim()
    {
        var (settings, _) = BootstrapRequestValidator.Validate(new BootstrapRequest
        {
            AdminUsername = "admin",
            AdminPassword = "pw",
            InstapaperClientId = "id",
            InstapaperClientSecret = " secret ",
        });

        settings.InstapaperClientSecret.Should().Be(" secret ");
    }
}
