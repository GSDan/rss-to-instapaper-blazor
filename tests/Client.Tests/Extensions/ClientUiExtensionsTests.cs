using RssToInstapaper.Client.Extensions;

namespace RssToInstapaper.Client.Tests.Extensions;

public sealed class ClientUiExtensionsTests
{
    [Fact]
    public void EmptyClientUiExtensions_DefaultsToFalseAndNullSlots()
    {
        IClientUiExtensions extensions = new EmptyClientUiExtensions();

        extensions.UseEmailLogin.Should().BeFalse();
        extensions.MainBannerExtra.Should().BeNull();
        extensions.NavMenuExtra.Should().BeNull();
        extensions.SettingsExtra.Should().BeNull();
        extensions.DashboardLimitNotice.Should().BeNull();
        extensions.FeedCardStatusExtra.Should().BeNull();
        extensions.PollIntervalNotice.Should().BeNull();
        extensions.LoginFooterExtra.Should().BeNull();
        extensions.AdminUsersSectionOverride.Should().BeNull();
        extensions.AdminExtra.Should().BeNull();
        extensions.AboutPageOverride.Should().BeNull();
        extensions.AnonymousHomeOverride.Should().BeNull();
    }
}
