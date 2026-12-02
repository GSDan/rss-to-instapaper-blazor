using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Mvc.Testing.Handlers;
using RssToInstapaper.Shared.Contracts;

namespace RssToInstapaper.Server.Tests.Infrastructure;

/// <summary>
/// An <see cref="HttpClient"/> that behaves like the WASM client: it keeps cookies and echoes the
/// <c>XSRF-TOKEN</c> cookie in the <c>X-XSRF-TOKEN</c> header on mutating requests, fetching a token first
/// if it has none (mirrors src/Client/Http/AntiforgeryHandler.cs).
/// </summary>
public static class BrowserClient
{
    public static HttpClient CreateBrowserClient<TEntryPoint>(this WebApplicationFactory<TEntryPoint> factory)
        where TEntryPoint : class => CreateBrowserClient(factory, out _);

    public static HttpClient CreateBrowserClient<TEntryPoint>(this WebApplicationFactory<TEntryPoint> factory, out CookieContainer cookies)
        where TEntryPoint : class
    {
        cookies = new CookieContainer();
        // Outermost first: the token handler's own refresh GET must also pass through the cookie jar.
        return factory.CreateDefaultClient(new XsrfHeaderHandler(cookies), new CookieContainerHandler(cookies));
    }

    public static string? GetXsrfToken(this CookieContainer cookies, Uri baseAddress) =>
        cookies.GetCookies(baseAddress)[AntiforgeryContract.RequestTokenCookieName] is { } cookie
            ? Uri.UnescapeDataString(cookie.Value)
            : null;

    private sealed class XsrfHeaderHandler(CookieContainer cookies) : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method != HttpMethod.Get && request.Method != HttpMethod.Head)
            {
                var origin = new Uri(request.RequestUri!.GetLeftPart(UriPartial.Authority));
                var token = cookies.GetXsrfToken(origin);
                if (token is null)
                {
                    using var refresh = new HttpRequestMessage(HttpMethod.Get, new Uri(origin, "/api/bootstrap/status"));
                    using var _ = await base.SendAsync(refresh, cancellationToken);
                    token = cookies.GetXsrfToken(origin);
                }
                request.Headers.Add(AntiforgeryContract.HeaderName, token);
            }

            return await base.SendAsync(request, cancellationToken);
        }
    }
}
