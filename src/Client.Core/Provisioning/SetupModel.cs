using System.ComponentModel.DataAnnotations;
using RssToInstapaper.Shared.Contracts;

namespace RssToInstapaper.Client.Provisioning;

/// <summary>
/// Form model for the first-run wizard. Client-side rules give fast feedback only; the server
/// (<c>POST /api/bootstrap</c>) is authoritative, including Identity's password policy.
/// </summary>
public sealed class SetupModel
{
    /// <summary>When true, validates <see cref="AdminUsername"/> as an email address.</summary>
    public bool UseEmailLogin { get; set; }

    [CustomValidation(typeof(SetupModel), nameof(ValidateAdminUsername))]
    [Display(Name = "Admin username")]
    public string AdminUsername { get; set; } = string.Empty;

    [Required(ErrorMessage = "Admin password is required.")]
    [Display(Name = "Admin password")]
    public string AdminPassword { get; set; } = string.Empty;

    [Compare(nameof(AdminPassword), ErrorMessage = "Passwords do not match.")]
    [Display(Name = "Confirm password")]
    public string ConfirmPassword { get; set; } = string.Empty;

    /// <summary>Whether the optional "Instapaper OAuth app" section is in use; its fields are ignored otherwise.</summary>
    public bool ConfigureOAuth { get; set; }

    // The OAuth rules are property-level (not IValidatableObject) on purpose: DataAnnotations only runs
    // object-level validation once every property passes, which would hide these errors behind e.g. a
    // password mismatch until a second submit.
    [CustomValidation(typeof(SetupModel), nameof(ValidateClientId))]
    public string? InstapaperClientId { get; set; }

    [CustomValidation(typeof(SetupModel), nameof(ValidateClientSecret))]
    public string? InstapaperClientSecret { get; set; }

    [CustomValidation(typeof(SetupModel), nameof(ValidatePublicBaseUrl))]
    public string? PublicBaseUrl { get; set; }

    /// <summary>Starts with the public base URL pre-filled from the browser's origin, as the spec requires.</summary>
    public static SetupModel ForOrigin(string baseUri, bool useEmailLogin = false) =>
        new() { PublicBaseUrl = baseUri.TrimEnd('/'), UseEmailLogin = useEmailLogin };

    /// <summary>
    /// The redirect URI to register in the Instapaper developer dashboard, previewed from the current input
    /// (the server normalises the URL the same way), or null if the input isn't a usable origin.
    /// </summary>
    public string? RedirectUriPreview =>
        TryGetOrigin(PublicBaseUrl, out var origin) ? Shared.Contracts.PublicBaseUrl.RedirectUri(origin) : null;

    public BootstrapRequest ToRequest() => new()
    {
        AdminUsername = AdminUsername.Trim(),
        AdminPassword = AdminPassword,
        InstapaperClientId = ConfigureOAuth ? NullIfBlank(InstapaperClientId) : null,
        InstapaperClientSecret = ConfigureOAuth ? NullIfBlank(InstapaperClientSecret) : null,
        PublicBaseUrl = ConfigureOAuth ? NullIfBlank(PublicBaseUrl) : null,
    };

    public static ValidationResult? ValidateAdminUsername(string? value, ValidationContext context)
    {
        var useEmail = context.ObjectInstance is SetupModel { UseEmailLogin: true };
        if (string.IsNullOrWhiteSpace(value))
        {
            return Error(useEmail ? "Admin email is required." : "Admin username is required.", context);
        }

        if (useEmail && !new EmailAddressAttribute().IsValid(value.Trim()))
        {
            return Error("Enter a valid email address.", context);
        }

        return ValidationResult.Success;
    }

    public static ValidationResult? ValidateClientId(string? value, ValidationContext context) =>
        context.ObjectInstance is SetupModel { ConfigureOAuth: true } model
        && string.IsNullOrWhiteSpace(value) && !string.IsNullOrWhiteSpace(model.InstapaperClientSecret)
            ? Error("Client ID is required when a client secret is provided.", context)
            : ValidationResult.Success;

    public static ValidationResult? ValidateClientSecret(string? value, ValidationContext context) =>
        context.ObjectInstance is SetupModel { ConfigureOAuth: true } model
        && string.IsNullOrWhiteSpace(value) && !string.IsNullOrWhiteSpace(model.InstapaperClientId)
            ? Error("Client secret is required when a client ID is provided.", context)
            : ValidationResult.Success;

    public static ValidationResult? ValidatePublicBaseUrl(string? value, ValidationContext context) =>
        context.ObjectInstance is SetupModel { ConfigureOAuth: true }
        && !string.IsNullOrWhiteSpace(value) && !TryGetOrigin(value, out _)
            ? Error("Enter an http(s) address with no path, e.g. https://rss.example.com.", context)
            : ValidationResult.Success;

    private static ValidationResult Error(string message, ValidationContext context) =>
        new(message, context.MemberName is { } member ? [member] : []);

    /// <summary>
    /// Maps a server validation error key (camelCase request field) to the model property it concerns,
    /// or null if it doesn't correspond to an input on this form.
    /// </summary>
    public static string? PropertyForServerField(string serverField) =>
        ServerFieldToProperty.GetValueOrDefault(serverField);

    private static readonly Dictionary<string, string> ServerFieldToProperty = new(StringComparer.OrdinalIgnoreCase)
    {
        ["adminUsername"] = nameof(AdminUsername),
        ["adminPassword"] = nameof(AdminPassword),
        ["instapaperClientId"] = nameof(InstapaperClientId),
        ["instapaperClientSecret"] = nameof(InstapaperClientSecret),
        ["publicBaseUrl"] = nameof(PublicBaseUrl),
    };

    // Same rule the server applies (shared implementation).
    private static bool TryGetOrigin(string? value, out string origin) =>
        Shared.Contracts.PublicBaseUrl.TryNormalize(value, out origin);

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
