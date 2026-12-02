namespace RssToInstapaper.Server.Provisioning;

/// <summary>
/// While the instance is unprovisioned, every API route except <c>/api/bootstrap/*</c> returns
/// <c>428 Precondition Required</c>. Non-API paths (the SPA, static assets, <c>/healthz</c>) are untouched
/// so the browser can still load the setup wizard.
/// </summary>
internal sealed class ProvisioningGateMiddleware(RequestDelegate next, ISystemStateService systemState)
{
    private static readonly PathString ApiPrefix = "/api";
    private static readonly PathString BootstrapPrefix = "/api/bootstrap";

    public async Task InvokeAsync(HttpContext context)
    {
        var path = context.Request.Path;
        if (path.StartsWithSegments(ApiPrefix)
            && !path.StartsWithSegments(BootstrapPrefix)
            && !await systemState.IsProvisionedAsync(context.RequestAborted))
        {
            await Results.Problem(
                    statusCode: StatusCodes.Status428PreconditionRequired,
                    title: "Instance not provisioned",
                    detail: "Complete first-run setup via POST /api/bootstrap.")
                .ExecuteAsync(context);
            return;
        }

        await next(context);
    }
}
