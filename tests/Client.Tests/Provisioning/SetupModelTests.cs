using System.ComponentModel.DataAnnotations;
using RssToInstapaper.Client.Provisioning;

namespace RssToInstapaper.Client.Tests.Provisioning;

public sealed class SetupModelTests
{
    [Fact]
    public void ForOrigin_PrefillsPublicBaseUrlWithoutTrailingSlash()
    {
        var model = SetupModel.ForOrigin("https://rss.example.com/");

        model.PublicBaseUrl.Should().Be("https://rss.example.com");
        model.RedirectUriPreview.Should().Be("https://rss.example.com/api/instapaper/callback");
    }

    [Theory]
    [InlineData("http://192.168.1.10:8080/", "http://192.168.1.10:8080/api/instapaper/callback")]
    [InlineData(" https://RSS.Example.com ", "https://rss.example.com/api/instapaper/callback")]
    [InlineData("https://rss.example.com/sub", null)]
    [InlineData("rss.example.com", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void RedirectUriPreview_FollowsTheInput(string? publicBaseUrl, string? expected) =>
        new SetupModel { PublicBaseUrl = publicBaseUrl }.RedirectUriPreview.Should().Be(expected);

    [Fact]
    public void ToRequest_OAuthSectionOff_SendsNoOAuthFields()
    {
        var model = SetupModel.ForOrigin("https://rss.example.com/");
        model.AdminUsername = " admin ";
        model.AdminPassword = "Pa$$w0rd";
        model.InstapaperClientId = "id"; // typed, then the section was switched off
        model.ConfigureOAuth = false;

        var request = model.ToRequest();

        request.AdminUsername.Should().Be("admin");
        request.AdminPassword.Should().Be("Pa$$w0rd");
        request.InstapaperClientId.Should().BeNull();
        request.InstapaperClientSecret.Should().BeNull();
        request.PublicBaseUrl.Should().BeNull("the pre-filled origin is only sent when the admin opts in");
    }

    [Fact]
    public void ToRequest_OAuthSectionOn_SendsOAuthFieldsAndBlanksAsNull()
    {
        var model = new SetupModel
        {
            AdminUsername = "admin",
            AdminPassword = "pw",
            ConfigureOAuth = true,
            InstapaperClientId = "client_xyz",
            InstapaperClientSecret = " secret ",
            PublicBaseUrl = "  ",
        };

        var request = model.ToRequest();

        request.InstapaperClientId.Should().Be("client_xyz");
        request.InstapaperClientSecret.Should().Be(" secret ", "secrets are sent verbatim");
        request.PublicBaseUrl.Should().BeNull();
    }

    [Fact]
    public void Validate_ValidRequiredFields_Passes() =>
        Validate(new SetupModel { AdminUsername = "admin", AdminPassword = "pw", ConfirmPassword = "pw" })
            .Should().BeEmpty();

    [Fact]
    public void Validate_MissingCredentials_ReportsEachField() =>
        Validate(new SetupModel()).SelectMany(r => r.MemberNames)
            .Should().BeEquivalentTo(nameof(SetupModel.AdminUsername), nameof(SetupModel.AdminPassword));

    [Fact]
    public void Validate_ConfirmationMismatch_IsReportedOnConfirmPassword() =>
        Validate(new SetupModel { AdminUsername = "admin", AdminPassword = "pw", ConfirmPassword = "other" })
            .Should().ContainSingle().Which.MemberNames.Should().Equal(nameof(SetupModel.ConfirmPassword));

    [Theory]
    [InlineData("id", null, nameof(SetupModel.InstapaperClientSecret))]
    [InlineData(null, "secret", nameof(SetupModel.InstapaperClientId))]
    public void Validate_HalfConfiguredOAuth_IsRejected(string? clientId, string? secret, string expectedField) =>
        Validate(ValidWithOAuth(clientId, secret, null))
            .Should().ContainSingle().Which.MemberNames.Should().Equal(expectedField);

    [Fact]
    public void Validate_PublicBaseUrlWithPath_IsRejected() =>
        Validate(ValidWithOAuth(null, null, "https://rss.example.com/rss"))
            .Should().ContainSingle().Which.MemberNames.Should().Equal(nameof(SetupModel.PublicBaseUrl));

    [Fact]
    public void Validate_ReportsOAuthErrorsAlongsideCredentialErrors()
    {
        // Regression: object-level validation is skipped while any property fails, which used to hide these.
        var model = ValidWithOAuth("id", null, "https://rss.example.com/rss");
        model.ConfirmPassword = "mismatch";

        Validate(model).SelectMany(r => r.MemberNames).Should().BeEquivalentTo(
            nameof(SetupModel.ConfirmPassword), nameof(SetupModel.InstapaperClientSecret), nameof(SetupModel.PublicBaseUrl));
    }

    [Fact]
    public void Validate_OAuthSectionOff_IgnoresItsFields()
    {
        var model = ValidWithOAuth("id", null, "not a url");
        model.ConfigureOAuth = false;

        Validate(model).Should().BeEmpty();
    }

    [Theory]
    [InlineData("adminUsername", nameof(SetupModel.AdminUsername))]
    [InlineData("AdminPassword", nameof(SetupModel.AdminPassword))]
    [InlineData("instapaperClientId", nameof(SetupModel.InstapaperClientId))]
    [InlineData("instapaperClientSecret", nameof(SetupModel.InstapaperClientSecret))]
    [InlineData("publicBaseUrl", nameof(SetupModel.PublicBaseUrl))]
    [InlineData("somethingElse", null)]
    public void PropertyForServerField_MapsServerErrorKeys(string serverField, string? expected) =>
        SetupModel.PropertyForServerField(serverField).Should().Be(expected);

    [Theory]
    [InlineData("", "Admin email is required.")]
    [InlineData("not-an-email", "Enter a valid email address.")]
    public void Validate_UseEmailLogin_RejectsInvalidAdminEmail(string input, string expectedMessage)
    {
        var model = new SetupModel { UseEmailLogin = true, AdminUsername = input, AdminPassword = "pw", ConfirmPassword = "pw" };

        var result = Validate(model).Should().ContainSingle().Subject;
        result.MemberNames.Should().Equal(nameof(SetupModel.AdminUsername));
        result.ErrorMessage.Should().Be(expectedMessage);
    }

    [Fact]
    public void Validate_UseEmailLogin_AcceptsValidAdminEmail()
    {
        var model = SetupModel.ForOrigin("https://rss.example.com", useEmailLogin: true);
        model.AdminUsername = "admin@example.com";
        model.AdminPassword = "pw";
        model.ConfirmPassword = "pw";

        Validate(model).Should().BeEmpty();
    }

    private static SetupModel ValidWithOAuth(string? clientId, string? secret, string? url) => new()
    {
        AdminUsername = "admin",
        AdminPassword = "pw",
        ConfirmPassword = "pw",
        ConfigureOAuth = true,
        InstapaperClientId = clientId,
        InstapaperClientSecret = secret,
        PublicBaseUrl = url,
    };

    private static List<ValidationResult> Validate(SetupModel model)
    {
        var results = new List<ValidationResult>();
        Validator.TryValidateObject(model, new ValidationContext(model), results, validateAllProperties: true);
        return results;
    }
}
