using System.Net;
using RssToInstapaper.Client.Auth;

namespace RssToInstapaper.Client.Http;

/// <summary>
/// Turns a <c>401</c> from the API into "the session has ended" (specs/04-ui-ux-blazor.md: on 401 the client goes
/// to <c>/login</c>). The auth state flips to anonymous and <c>AuthorizeRouteView</c> redirects. Login and
/// <c>/me</c> are excluded: there a 401 means "wrong credentials" / "not signed in", not an expired session.
/// </summary>
public sealed class SessionExpiryHandler(AuthSession session) : DelegatingHandler
{
    private static readonly string[] ExcludedPaths = ["/api/auth/login", "/api/auth/me"];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var response = await base.SendAsync(request, cancellationToken);

        if (response.StatusCode == HttpStatusCode.Unauthorized && !IsExcluded(request.RequestUri))
        {
            session.NotifySessionEnded();
        }

        return response;
    }

    private static bool IsExcluded(Uri? uri) =>
        uri is not null && uri.IsAbsoluteUri
        && ExcludedPaths.Any(p => string.Equals(uri.AbsolutePath, p, StringComparison.OrdinalIgnoreCase));
}
