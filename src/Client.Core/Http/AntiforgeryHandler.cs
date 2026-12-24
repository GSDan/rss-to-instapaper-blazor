using Microsoft.JSInterop;
using RssToInstapaper.Shared.Contracts;

namespace RssToInstapaper.Client.Http;

/// <summary>
/// Copies the <c>XSRF-TOKEN</c> cookie into the <c>X-XSRF-TOKEN</c> header on mutating requests to the
/// app's own origin (specs/04-ui-ux-blazor.md). The token is read fresh for every request because the
/// server rotates it whenever the signed-in user changes. It is never attached to other origins.
/// </summary>
public sealed class AntiforgeryHandler(IJSRuntime js, Uri appBaseAddress) : DelegatingHandler
{
    // Any GET /api request issues a token; this one is anonymous and allowed before provisioning.
    private const string TokenRefreshPath = "api/bootstrap/status";

    private IJSObjectReference? _cookies;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (IsMutating(request.Method) && IsSameOrigin(request.RequestUri))
        {
            var token = await ReadTokenAsync(cancellationToken);
            if (token is null)
            {
                // No token yet (e.g. the first call of the session is a mutation): obtain one first.
                using var refresh = new HttpRequestMessage(HttpMethod.Get, new Uri(appBaseAddress, TokenRefreshPath));
                using var _ = await base.SendAsync(refresh, cancellationToken);
                token = await ReadTokenAsync(cancellationToken);
            }

            if (token is not null)
            {
                request.Headers.Remove(AntiforgeryContract.HeaderName);
                request.Headers.Add(AntiforgeryContract.HeaderName, token);
            }
        }

        return await base.SendAsync(request, cancellationToken);
    }

    private async Task<string?> ReadTokenAsync(CancellationToken cancellationToken)
    {
        try
        {
            _cookies ??= await js.InvokeAsync<IJSObjectReference>("import", cancellationToken, "./_content/RssToInstapaper.Client.Core/js/cookies.js");
            return await _cookies.InvokeAsync<string?>("getCookie", cancellationToken, AntiforgeryContract.RequestTokenCookieName);
        }
        catch (JSException)
        {
            return null;
        }
    }

    private static bool IsMutating(HttpMethod method) =>
        method == HttpMethod.Post || method == HttpMethod.Put || method == HttpMethod.Patch || method == HttpMethod.Delete;

    private bool IsSameOrigin(Uri? requestUri)
    {
        var absolute = requestUri is null ? appBaseAddress
            : requestUri.IsAbsoluteUri ? requestUri
            : new Uri(appBaseAddress, requestUri);
        return Uri.Compare(absolute, appBaseAddress, UriComponents.SchemeAndServer, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) == 0;
    }
}
