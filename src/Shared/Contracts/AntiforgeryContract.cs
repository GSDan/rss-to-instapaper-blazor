namespace RssToInstapaper.Shared.Contracts;

/// <summary>Anti-forgery wire contract shared by the host and the WASM client (specs/03-api-contracts.md).</summary>
public static class AntiforgeryContract
{
    /// <summary>Script-readable cookie carrying the current request token.</summary>
    public const string RequestTokenCookieName = "XSRF-TOKEN";

    /// <summary>Header in which the client echoes the request token on POST/PUT/PATCH/DELETE.</summary>
    public const string HeaderName = "X-XSRF-TOKEN";

    /// <summary>ProblemDetails <c>type</c> of the 400 returned when the token is missing, stale or invalid.</summary>
    public const string ProblemType = "urn:rss-to-instapaper:antiforgery";
}
