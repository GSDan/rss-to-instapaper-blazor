namespace RssToInstapaper.Shared.Contracts;

/// <summary>
/// The externally reachable origin used to build the OAuth redirect URI (specs/01-architecture-srs.md §5.1).
/// One implementation shared by server validation and client-side previews so they always agree.
/// </summary>
public static class PublicBaseUrl
{
    public const string CallbackPath = "/api/instapaper/callback";

    public const string ValidationMessage =
        "Public base URL must be an absolute http(s) origin such as https://rss.example.com, with no path, query or fragment.";

    /// <summary>
    /// Normalises to the bare origin without a trailing slash (e.g. <c>https://rss.example.com:8443</c>).
    /// Rejects anything with a path, query, fragment or credentials: the app is served from the root, so a path
    /// would produce a broken redirect URI.
    /// </summary>
    public static bool TryNormalize(string? value, out string origin)
    {
        origin = string.Empty;
        if (string.IsNullOrWhiteSpace(value)
            || !Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            || !string.IsNullOrEmpty(uri.UserInfo)
            || uri.AbsolutePath != "/"
            || !string.IsNullOrEmpty(uri.Query)
            || !string.IsNullOrEmpty(uri.Fragment))
        {
            return false;
        }

        origin = uri.GetLeftPart(UriPartial.Authority);
        return true;
    }

    /// <summary>The redirect URI for a normalised origin.</summary>
    public static string RedirectUri(string origin) => origin + CallbackPath;
}
