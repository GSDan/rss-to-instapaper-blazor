using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Components.Forms;
using RssToInstapaper.Client.Forms;
using RssToInstapaper.Client.Http;
using RssToInstapaper.Shared.Contracts;

namespace RssToInstapaper.Client.Tests.Forms;

public sealed class UserFormsTests
{
    // ---- InviteLinks (shared by server and client) -----------------------------------------------------------

    [Fact]
    public void InviteLinks_RoundTrip()
    {
        const string token = "inv_AbC-_123";

        var url = "https://rss.example.com" + InviteLinks.RelativeUrl(token);

        url.Should().Be("https://rss.example.com/register#token=inv_AbC-_123");
        InviteLinks.TryReadToken(url).Should().Be(token);
    }

    [Theory]
    [InlineData("https://rss.example.com/register")]
    [InlineData("https://rss.example.com/register#")]
    [InlineData("https://rss.example.com/register#token=")]
    [InlineData("https://rss.example.com/register?token=inv_x")] // query is not read: tokens belong in the fragment
    [InlineData("https://rss.example.com/register#other=1")]
    public void InviteLinks_MissingToken_IsNull(string url) =>
        InviteLinks.TryReadToken(url).Should().BeNull();

    [Fact]
    public void InviteLinks_TokenAmongOtherFragmentParts_IsFound() =>
        InviteLinks.TryReadToken("https://x/register#a=1&token=inv_y&b=2").Should().Be("inv_y");

    [Theory]
    [InlineData("/register#token=inv_x", "https://rss.example.com", "https://lan:8080/", "https://rss.example.com/register#token=inv_x")]
    [InlineData("/register#token=inv_x", null, "http://192.168.1.10:8080/", "http://192.168.1.10:8080/register#token=inv_x")]
    [InlineData("/register#token=inv_x", "not a url", "http://lan/", "http://lan/register#token=inv_x")]
    public void InviteLinkBuilder_PrefersThePublicBaseUrl(string relative, string? publicBaseUrl, string current, string expected) =>
        InviteLinkBuilder.Absolute(relative, publicBaseUrl, current).Should().Be(expected);

    // ---- Models ----------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(false, "Username is required.")]
    [InlineData(true, "Email is required.")]
    public void LoginModel_RequiresIdentifierWithModeAppropriateMessage(bool useEmailLogin, string expectedMessage)
    {
        var model = new LoginModel { UseEmailLogin = useEmailLogin, Username = "   ", Password = "pw" };

        var result = Validate(model).Should().ContainSingle().Subject;
        result.MemberNames.Should().Equal(nameof(LoginModel.Username));
        result.ErrorMessage.Should().Be(expectedMessage);
    }

    [Theory]
    [InlineData(false, "alice")]
    [InlineData(true, "alice@example.com")]
    public void LoginModel_ValidCredentials_PassesAndTrimsUsername(bool useEmailLogin, string identifier)
    {
        var model = new LoginModel { UseEmailLogin = useEmailLogin, Username = $"  {identifier}  ", Password = "pw" };

        Validate(model).Should().BeEmpty();
        model.ToRequest().Should().BeEquivalentTo(new LoginRequest { Username = identifier, Password = "pw" });
    }

    [Fact]
    public void RegisterModel_ValidatesAndTrimsTheUsername()
    {
        var model = new RegisterModel { Username = " newuser ", Password = "pw", ConfirmPassword = "other" };

        Validate(model).Should().ContainSingle().Which.MemberNames.Should().Equal(nameof(RegisterModel.ConfirmPassword));
        model.ToRequest("inv_x").Should().BeEquivalentTo(new RegisterRequest { InviteToken = "inv_x", Username = "newuser", Password = "pw" });
    }

    [Theory]
    [InlineData("", "Email is required.")]
    [InlineData("not-an-email", "Enter a valid email address.")]
    public void RegisterModel_UseEmailLogin_RejectsInvalidEmail(string input, string expectedMessage)
    {
        var model = new RegisterModel { UseEmailLogin = true, Username = input, Password = "pw", ConfirmPassword = "pw" };

        var result = Validate(model).Should().ContainSingle().Subject;
        result.MemberNames.Should().Equal(nameof(RegisterModel.Username));
        result.ErrorMessage.Should().Be(expectedMessage);
    }

    [Fact]
    public void RegisterModel_UseEmailLogin_AcceptsValidEmail()
    {
        var model = new RegisterModel { UseEmailLogin = true, Username = "user@example.com", Password = "pw", ConfirmPassword = "pw" };

        Validate(model).Should().BeEmpty();
    }

    [Fact]
    public void ChangePasswordModel_RequiresAllFieldsAndAMatchingConfirmation()
    {
        Validate(new ChangePasswordModel()).SelectMany(r => r.MemberNames)
            .Should().BeEquivalentTo(nameof(ChangePasswordModel.CurrentPassword), nameof(ChangePasswordModel.NewPassword));
        Validate(new ChangePasswordModel { CurrentPassword = "a", NewPassword = "b", ConfirmPassword = "c" })
            .Should().ContainSingle().Which.MemberNames.Should().Equal(nameof(ChangePasswordModel.ConfirmPassword));
    }

    [Fact]
    public void AdminSettingsModel_BlankSecretMeansKeep()
    {
        var model = AdminSettingsModel.From(new AdminSettingsResponse
        {
            InstapaperClientId = "client", HasInstapaperClientSecret = true, PublicBaseUrl = "https://rss.example.com",
        });
        model.InstapaperClientSecret = "   ";

        model.HasStoredSecret.Should().BeTrue();
        model.ToRequest().InstapaperClientSecret.Should().BeNull("null tells the server to keep the stored secret");
        model.RedirectUriPreview.Should().Be("https://rss.example.com/api/instapaper/callback");
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("https://rss.example.com", true)]
    [InlineData("https://rss.example.com/sub", false)]
    public void AdminSettingsModel_PublicBaseUrlRule(string? url, bool valid) =>
        Validate(new AdminSettingsModel { PublicBaseUrl = url }).Should().HaveCount(valid ? 0 : 1);

    // ---- ServerValidation ------------------------------------------------------------------------------------

    [Fact]
    public void ServerValidation_PutsMappedErrorsOnFields_AndReturnsTheRest()
    {
        var model = new RegisterModel();
        var context = new EditContext(model);
        var validation = new ServerValidation(context, RegisterModel.ServerFields);

        var general = validation.Apply(new ApiProblem
        {
            Errors = new() { ["password"] = ["Too short."], ["inviteToken"] = ["Link expired."] },
        });

        context.GetValidationMessages(context.Field(nameof(RegisterModel.Password))).Should().Equal("Too short.");
        general.Should().Equal("Link expired.");
    }

    [Fact]
    public void ServerValidation_FieldErrorClearsWhenTheFieldIsEdited()
    {
        var model = new ChangePasswordModel();
        var context = new EditContext(model);
        var validation = new ServerValidation(context, ChangePasswordModel.ServerFields);
        validation.Apply(new ApiProblem { Errors = new() { ["CurrentPassword"] = ["Incorrect."] } }); // keys are case-insensitive
        var field = context.Field(nameof(ChangePasswordModel.CurrentPassword));
        context.GetValidationMessages(field).Should().Equal("Incorrect.");

        context.NotifyFieldChanged(field);

        context.GetValidationMessages(field).Should().BeEmpty();
    }

    [Fact]
    public void ServerValidation_ProblemWithoutFieldErrors_BecomesAGeneralMessage()
    {
        var validation = new ServerValidation(new EditContext(new RegisterModel()), RegisterModel.ServerFields);

        validation.Apply(new ApiProblem { Title = "Server exploded" }).Should().Equal("Server exploded");
    }

    private static List<ValidationResult> Validate(object model)
    {
        var results = new List<ValidationResult>();
        Validator.TryValidateObject(model, new ValidationContext(model), results, validateAllProperties: true);
        return results;
    }
}
