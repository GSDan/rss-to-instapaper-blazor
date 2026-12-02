namespace RssToInstapaper.Client.Auth;

/// <summary>
/// Guards the <c>/login?returnUrl=…</c> round trip against open redirects: only app-local paths are honoured
/// (same rules as ASP.NET Core's <c>Url.IsLocalUrl</c>), anything else falls back to the dashboard.
/// </summary>
public static class ReturnUrl
{
    public const string Default = "/";

    public static string Sanitize(string? returnUrl)
    {
        if (string.IsNullOrEmpty(returnUrl) || returnUrl[0] != '/')
        {
            return Default; // absolute URLs (https://evil.example), relative paths and empty values
        }

        if (returnUrl.Length > 1 && (returnUrl[1] == '/' || returnUrl[1] == '\\'))
        {
            return Default; // protocol-relative "//evil.example" and "/\evil.example" (browsers treat \ as /)
        }

        if (returnUrl.Any(char.IsControl))
        {
            return Default; // e.g. "/\t/evil.example": browsers strip tabs/newlines, turning it into "//evil.example"
        }

        // Don't bounce back to the login page itself.
        var end = returnUrl.IndexOfAny(['?', '#']);
        var path = (end >= 0 ? returnUrl[..end] : returnUrl).TrimEnd('/');
        return string.Equals(path, "/login", StringComparison.OrdinalIgnoreCase) ? Default : returnUrl;
    }

    /// <summary>Builds the login URL for the page the user was trying to reach.</summary>
    public static string LoginUrlFor(string baseRelativePath) =>
        "login?returnUrl=" + Uri.EscapeDataString("/" + baseRelativePath.TrimStart('/'));
}
