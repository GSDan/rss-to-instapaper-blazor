using RssToInstapaper.Client.Forms;

namespace RssToInstapaper.Client.Tests.Forms;

public sealed class InstapaperFormsTests
{
    [Fact]
    public void AccessTokenModel_TrimsTokenInRequest() =>
        new AccessTokenModel { AccessToken = "  abc123 " }.ToRequest().AccessToken.Should().Be("abc123");

    [Fact]
    public void AccessTokenModel_MapsServerFieldToInput() =>
        AccessTokenModel.ServerFields["accessToken"].Should().Be(nameof(AccessTokenModel.AccessToken));

    [Theory]
    [InlineData("connected", null, "Instapaper connected.")]
    [InlineData("error", "access_denied", "Instapaper access was denied.")]
    public void CallbackMessages_KnownOutcomes(string outcome, string? reason, string expected) =>
        InstapaperCallbackMessages.For(outcome, reason).Should().Be(expected);

    [Theory]
    [InlineData("not_configured")]
    [InlineData("state_mismatch")]
    [InlineData("invalid_grant")]
    [InlineData("invalid_client")]
    [InlineData("unauthorized_client")]
    [InlineData("server_error")]
    public void CallbackMessages_EveryKnownReasonHasItsOwnMessage(string reason) =>
        InstapaperCallbackMessages.For("error", reason)
            .Should().NotBe(InstapaperCallbackMessages.For("error", "something-else"));

    [Fact]
    public void CallbackMessages_UnknownReason_NeverEchoesTheUrlValue() =>
        InstapaperCallbackMessages.For("error", "<script>alert(1)</script>").Should().NotContain("script");

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("whatever")]
    public void CallbackMessages_NoOrUnknownOutcome_ShowsNothing(string? outcome) =>
        InstapaperCallbackMessages.For(outcome, "invalid_grant").Should().BeNull();
}
