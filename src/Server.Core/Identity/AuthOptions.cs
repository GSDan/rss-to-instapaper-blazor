using System.Net.Mail;

namespace RssToInstapaper.Server.Identity;

/// <summary>Authentication options bound from <c>Security:Auth</c> (specs/07-extensibility.md §2.3).</summary>
public sealed class AuthOptions
{
    public const string SectionName = "Security:Auth";

    /// <summary>
    /// When true, login resolves users by email first and falls back to username; bootstrap and invite registration
    /// populate <c>Email</c> for valid email identifiers (and confirm the bootstrap admin's email).
    /// </summary>
    public bool AllowEmailLogin { get; set; }

    /// <summary>Forwarded to <c>IdentityOptions.User.RequireUniqueEmail</c>.</summary>
    public bool RequireUniqueEmail { get; set; }
}

/// <summary>Checks whether a login/registration identifier is a syntactically valid bare email address.</summary>
internal static class EmailIdentifier
{
    public static bool IsValidEmail(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && !value.Any(char.IsWhiteSpace)
        && MailAddress.TryCreate(value, out var address)
        && string.Equals(address.Address, value, StringComparison.OrdinalIgnoreCase);
}
