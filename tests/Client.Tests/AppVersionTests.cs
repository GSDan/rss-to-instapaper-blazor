namespace RssToInstapaper.Client.Tests;

public sealed class AppVersionTests
{
    [Theory]
    [InlineData("0.3.1", "0.3.1")]
    [InlineData("0.3.1+abcdef1234", "0.3.1")]
    [InlineData("  dev  ", "dev")]
    public void Format_PrefersInformationalVersion_AndStripsBuildMetadata(string informational, string expected) =>
        AppVersion.Format(informational, new Version(1, 0, 0, 0)).Should().Be(expected);

    [Fact]
    public void Format_FallsBackToAssemblyVersion_ThenDev()
    {
        AppVersion.Format(null, new Version(1, 2, 3, 4)).Should().Be("1.2.3");
        AppVersion.Format("   ", new Version(1, 2, 3, 4)).Should().Be("1.2.3");
        AppVersion.Format("+shaonly", new Version(1, 2, 3, 4)).Should().Be("1.2.3");
        AppVersion.Format(null, null).Should().Be("dev");
    }
}
