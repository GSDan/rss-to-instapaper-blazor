using Microsoft.AspNetCore.Identity;
using RssToInstapaper.Shared.Contracts;

namespace RssToInstapaper.Server.Provisioning;

/// <summary>Validates and normalises a <see cref="BootstrapRequest"/>. Error keys match the camelCase JSON fields.</summary>
internal static class BootstrapRequestValidator
{
    internal const string AdminUsername = "adminUsername";
    internal const string AdminPassword = "adminPassword";
    internal const string InstapaperClientId = "instapaperClientId";
    internal const string InstapaperClientSecret = "instapaperClientSecret";
    internal const string PublicBaseUrl = "publicBaseUrl";

    internal sealed record NormalizedSettings(
        string AdminUsername, string? InstapaperClientId, string? InstapaperClientSecret, string? PublicBaseUrl);

    /// <summary>
    /// Field-level checks. Password strength and username characters are left to Identity's validators
    /// (see <see cref="MapIdentityErrors"/>) so there is one source of truth for those rules.
    /// </summary>
    public static (NormalizedSettings Settings, Dictionary<string, string[]> Errors) Validate(BootstrapRequest request)
    {
        var errors = new Dictionary<string, string[]>();

        var username = request.AdminUsername?.Trim() ?? string.Empty;
        if (username.Length == 0)
        {
            errors[AdminUsername] = ["Admin username is required."];
        }

        if (string.IsNullOrEmpty(request.AdminPassword))
        {
            errors[AdminPassword] = ["Admin password is required."];
        }

        var clientId = NullIfBlank(request.InstapaperClientId);
        // Secrets are used verbatim (not trimmed) beyond treating all-whitespace as "not provided".
        var clientSecret = string.IsNullOrWhiteSpace(request.InstapaperClientSecret) ? null : request.InstapaperClientSecret;

        if (clientId is not null && clientSecret is null)
        {
            errors[InstapaperClientSecret] = ["Client secret is required when a client ID is provided."];
        }
        else if (clientId is null && clientSecret is not null)
        {
            errors[InstapaperClientId] = ["Client ID is required when a client secret is provided."];
        }

        string? publicBaseUrl = null;
        if (NullIfBlank(request.PublicBaseUrl) is { } rawUrl)
        {
            publicBaseUrl = NormalizePublicBaseUrl(rawUrl);
            if (publicBaseUrl is null)
            {
                errors[PublicBaseUrl] =
                    ["Public base URL must be an absolute http(s) origin such as https://rss.example.com, with no path, query or fragment."];
            }
        }

        return (new NormalizedSettings(username, clientId, clientSecret, publicBaseUrl), errors);
    }

    /// <summary>
    /// Returns the origin without a trailing slash (e.g. <c>https://rss.example.com:8443</c>), or null if invalid.
    /// The OAuth redirect URI is built as <c>{PublicBaseUrl}/api/instapaper/callback</c>, and the app is served
    /// from the root, so a path component would produce a broken redirect URI.
    /// </summary>
    internal static string? NormalizePublicBaseUrl(string value)
    {
        if (!Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            || !string.IsNullOrEmpty(uri.UserInfo)
            || uri.AbsolutePath != "/"
            || !string.IsNullOrEmpty(uri.Query)
            || !string.IsNullOrEmpty(uri.Fragment))
        {
            return null;
        }

        return uri.GetLeftPart(UriPartial.Authority);
    }

    /// <summary>Routes Identity's user/password errors to the request field they concern.</summary>
    public static Dictionary<string, string[]> MapIdentityErrors(IEnumerable<IdentityError> identityErrors) =>
        identityErrors
            .GroupBy(e => e.Code.StartsWith("Password", StringComparison.Ordinal) ? AdminPassword : AdminUsername)
            .ToDictionary(g => g.Key, g => g.Select(e => e.Description).ToArray());

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
