namespace RssToInstapaper.Server.Security;

/// <summary>
/// Baseline response hardening for every response (specs/01-architecture-srs.md §2 "Response Headers").
/// A full Content-Security-Policy is deliberately not set here: Blazor WebAssembly needs
/// <c>'wasm-unsafe-eval'</c> plus hashes for its inline import map, which belongs with a tested CSP change.
/// </summary>
internal sealed class SecurityHeadersMiddleware(RequestDelegate next)
{
    public Task InvokeAsync(HttpContext context)
    {
        var headers = context.Response.Headers;
        headers.XContentTypeOptions = "nosniff";
        headers.XFrameOptions = "DENY"; // set before anti-forgery, which would otherwise add SAMEORIGIN
        headers["Referrer-Policy"] = "same-origin";
        headers["Cross-Origin-Opener-Policy"] = "same-origin";
        headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=(), payment=()";
        headers.ContentSecurityPolicy = "frame-ancestors 'none'";
        return next(context);
    }
}
