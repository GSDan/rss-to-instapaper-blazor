using System.Net.Http.Json;
using RssToInstapaper.Shared.Contracts;

namespace RssToInstapaper.Client.Provisioning;

/// <summary>
/// Client-side view of "has first-run setup been completed?" (specs/04-ui-ux-blazor.md).
/// Asks <c>GET /api/bootstrap/status</c> until the answer is true, then caches it: an instance never
/// becomes unprovisioned again.
/// </summary>
public sealed class ProvisioningState(HttpClient http)
{
    private bool _provisioned;

    public async Task<bool> IsProvisionedAsync(CancellationToken cancellationToken = default)
    {
        if (_provisioned)
        {
            return true;
        }

        var status = await http.GetFromJsonAsync<BootstrapStatusResponse>("api/bootstrap/status", cancellationToken)
            ?? throw new InvalidOperationException("Empty response from api/bootstrap/status.");
        _provisioned = status.IsProvisioned;
        return _provisioned;
    }

    /// <summary>Called after setup succeeds (or the server reports it already happened).</summary>
    public void MarkProvisioned() => _provisioned = true;
}
