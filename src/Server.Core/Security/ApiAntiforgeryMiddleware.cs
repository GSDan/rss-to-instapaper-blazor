using Microsoft.AspNetCore.Antiforgery;
using RssToInstapaper.Shared.Contracts;

namespace RssToInstapaper.Server.Security;

/// <summary>
/// Anti-forgery for <c>/api/*</c>. The built-in <c>UseAntiforgery()</c> only covers form-bound endpoints,
/// and this API is JSON, so this middleware does two jobs:
/// <list type="bullet">
/// <item>Unsafe methods (anything but GET/HEAD/OPTIONS/TRACE) must carry a valid
/// <c>X-XSRF-TOKEN</c> header matching the cookie token and the current user, or get <c>400</c>.</item>
/// <item>Safe methods get a fresh <c>XSRF-TOKEN</c> cookie for the current user, so the client always holds
/// a usable token after any GET (its first call is <c>GET /api/bootstrap/status</c> or <c>/api/auth/me</c>).</item>
/// </list>
/// Runs after authentication (tokens are user-bound) and authorization (so unauthenticated calls get 401, not 400).
/// </summary>
internal sealed class ApiAntiforgeryMiddleware(RequestDelegate next, IAntiforgery antiforgery, ILogger<ApiAntiforgeryMiddleware> logger)
{
    private static readonly PathString ApiPrefix = "/api";

    public async Task InvokeAsync(HttpContext context)
    {
        if (!context.Request.Path.StartsWithSegments(ApiPrefix))
        {
            await next(context);
            return;
        }

        if (IsSafeMethod(context.Request.Method))
        {
            antiforgery.IssueRequestToken(context);
        }
        else
        {
            try
            {
                await antiforgery.ValidateRequestAsync(context);
            }
            catch (AntiforgeryValidationException ex)
            {
                logger.LogWarning("Rejected {Method} {Path}: anti-forgery validation failed ({Reason})",
                    context.Request.Method, context.Request.Path, ex.Message);

                await Results.Problem(
                        statusCode: StatusCodes.Status400BadRequest,
                        title: "Invalid anti-forgery token",
                        detail: "Send the XSRF-TOKEN cookie value in the X-XSRF-TOKEN header. "
                                + "Refresh it with any GET /api request after signing in or out.",
                        type: AntiforgeryContract.ProblemType)
                    .ExecuteAsync(context);
                return;
            }
        }

        await next(context);
    }

    private static bool IsSafeMethod(string method) =>
        HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method) || HttpMethods.IsTrace(method);
}
