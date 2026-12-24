using System.ComponentModel.DataAnnotations;
using RssToInstapaper.Shared.Contracts;

namespace RssToInstapaper.Client.Forms;

/// <summary><c>/login</c> form. Must be public because <see cref="CustomValidationAttribute"/> requires a public validator type.</summary>
public sealed class LoginModel
{
    public bool UseEmailLogin { get; set; }

    [CustomValidation(typeof(LoginModel), nameof(ValidateUsername))]
    public string Username { get; set; } = string.Empty;

    [Required(ErrorMessage = "Password is required.")]
    public string Password { get; set; } = string.Empty;

    public static ValidationResult? ValidateUsername(string? value, ValidationContext context)
    {
        var useEmail = context.ObjectInstance is LoginModel { UseEmailLogin: true };
        if (string.IsNullOrWhiteSpace(value))
        {
            return new ValidationResult(
                useEmail ? "Email is required." : "Username is required.",
                context.MemberName is { } m ? [m] : []);
        }

        return ValidationResult.Success;
    }

    public LoginRequest ToRequest() => new() { Username = Username.Trim(), Password = Password };
}

/// <summary><c>/register</c> form. The invite token comes from the URL fragment, not an input.</summary>
public sealed class RegisterModel
{
    public static readonly IReadOnlyDictionary<string, string> ServerFields = new Dictionary<string, string>
    {
        ["username"] = nameof(Username),
        ["password"] = nameof(Password),
        // "inviteToken" deliberately unmapped: there is no input for it, so it is shown as a general alert.
    };

    /// <summary>When true, validates <see cref="Username"/> as an email address.</summary>
    public bool UseEmailLogin { get; set; }

    [CustomValidation(typeof(RegisterModel), nameof(ValidateUsername))]
    public string Username { get; set; } = string.Empty;

    [Required(ErrorMessage = "Password is required.")]
    public string Password { get; set; } = string.Empty;

    [Compare(nameof(Password), ErrorMessage = "Passwords do not match.")]
    public string ConfirmPassword { get; set; } = string.Empty;

    public static ValidationResult? ValidateUsername(string? value, ValidationContext context)
    {
        var useEmail = context.ObjectInstance is RegisterModel { UseEmailLogin: true };
        var member = context.MemberName is { } m ? new[] { m } : [];
        if (string.IsNullOrWhiteSpace(value))
        {
            return new ValidationResult(useEmail ? "Email is required." : "Username is required.", member);
        }

        if (useEmail && !new EmailAddressAttribute().IsValid(value.Trim()))
        {
            return new ValidationResult("Enter a valid email address.", member);
        }

        return ValidationResult.Success;
    }

    public RegisterRequest ToRequest(string inviteToken) =>
        new() { InviteToken = inviteToken, Username = Username.Trim(), Password = Password };
}

/// <summary>Change-password form on <c>/settings</c>.</summary>
public sealed class ChangePasswordModel
{
    public static readonly IReadOnlyDictionary<string, string> ServerFields = new Dictionary<string, string>
    {
        ["currentPassword"] = nameof(CurrentPassword),
        ["newPassword"] = nameof(NewPassword),
    };

    [Required(ErrorMessage = "Current password is required.")]
    public string CurrentPassword { get; set; } = string.Empty;

    [Required(ErrorMessage = "New password is required.")]
    public string NewPassword { get; set; } = string.Empty;

    [Compare(nameof(NewPassword), ErrorMessage = "Passwords do not match.")]
    public string ConfirmPassword { get; set; } = string.Empty;

    public ChangePasswordRequest ToRequest() => new() { CurrentPassword = CurrentPassword, NewPassword = NewPassword };
}

/// <summary>"Paste an access token" form on <c>/settings</c>.</summary>
public sealed class AccessTokenModel
{
    public static readonly IReadOnlyDictionary<string, string> ServerFields = new Dictionary<string, string>
    {
        ["accessToken"] = nameof(AccessToken),
    };

    [Required(ErrorMessage = "Access token is required.")]
    public string AccessToken { get; set; } = string.Empty;

    public SaveInstapaperTokenRequest ToRequest() => new() { AccessToken = AccessToken.Trim() };
}

/// <summary>
/// Turns the <c>?instapaper=…&amp;reason=…</c> query the OAuth callback redirects to into a user-facing message.
/// Reasons are matched against a fixed set, so nothing from the URL is ever echoed back.
/// </summary>
public static class InstapaperCallbackMessages
{
    public static string? For(string? outcome, string? reason) => outcome switch
    {
        "connected" => "Instapaper connected.",
        "error" => reason switch
        {
            "not_configured" => "Instapaper sign-in isn't set up on this server. Paste an access token instead, or ask an admin.",
            "state_mismatch" => "The sign-in attempt expired or didn't match. Please try connecting again.",
            "access_denied" => "Instapaper access was denied.",
            "invalid_grant" => "Instapaper rejected the sign-in code. Please try connecting again.",
            "invalid_client" or "unauthorized_client" =>
                "This server's Instapaper app isn't allowed to connect your account. Owner Only apps only work for the app owner.",
            "server_error" => "The server could not read its Instapaper app secret. Ask an admin to re-enter it.",
            _ => "Could not connect to Instapaper. Please try again.",
        },
        _ => null,
    };
}

/// <summary>Instapaper OAuth app form on <c>/admin</c>. The secret is write-only: blank keeps the stored one.</summary>
public sealed class AdminSettingsModel
{
    public static readonly IReadOnlyDictionary<string, string> ServerFields = new Dictionary<string, string>
    {
        ["instapaperClientId"] = nameof(InstapaperClientId),
        ["instapaperClientSecret"] = nameof(InstapaperClientSecret),
        ["publicBaseUrl"] = nameof(PublicBaseUrl),
    };

    public string? InstapaperClientId { get; set; }

    /// <summary>New secret, or blank to keep the stored one.</summary>
    public string? InstapaperClientSecret { get; set; }

    [CustomValidation(typeof(AdminSettingsModel), nameof(ValidatePublicBaseUrl))]
    public string? PublicBaseUrl { get; set; }

    /// <summary>Whether a secret is already stored (from the server); drives the "leave blank to keep" hint.</summary>
    public bool HasStoredSecret { get; private set; }

    public string? RedirectUriPreview =>
        Shared.Contracts.PublicBaseUrl.TryNormalize(PublicBaseUrl, out var origin) ? Shared.Contracts.PublicBaseUrl.RedirectUri(origin) : null;

    public static AdminSettingsModel From(AdminSettingsResponse settings) => new()
    {
        InstapaperClientId = settings.InstapaperClientId,
        PublicBaseUrl = settings.PublicBaseUrl,
        HasStoredSecret = settings.HasInstapaperClientSecret,
    };

    public UpdateAdminSettingsRequest ToRequest() => new()
    {
        InstapaperClientId = InstapaperClientId,
        InstapaperClientSecret = string.IsNullOrWhiteSpace(InstapaperClientSecret) ? null : InstapaperClientSecret,
        PublicBaseUrl = PublicBaseUrl,
    };

    public static ValidationResult? ValidatePublicBaseUrl(string? value, ValidationContext context) =>
        string.IsNullOrWhiteSpace(value) || Shared.Contracts.PublicBaseUrl.TryNormalize(value, out _)
            ? ValidationResult.Success
            : new ValidationResult(Shared.Contracts.PublicBaseUrl.ValidationMessage, context.MemberName is { } m ? [m] : []);
}

/// <summary>Builds the absolute invite link the admin hands out.</summary>
public static class InviteLinkBuilder
{
    /// <summary>
    /// Prefers the configured public base URL (what invitees can reach) over the admin's current origin
    /// (which may be a LAN address).
    /// </summary>
    public static string Absolute(string relativeInviteUrl, string? publicBaseUrl, string currentBaseUri)
    {
        var origin = PublicBaseUrl.TryNormalize(publicBaseUrl, out var configured) ? configured : currentBaseUri.TrimEnd('/');
        return origin + relativeInviteUrl;
    }
}
