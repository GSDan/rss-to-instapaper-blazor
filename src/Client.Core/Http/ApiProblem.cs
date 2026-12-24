using System.Net.Http.Json;
using System.Text.Json;
using RssToInstapaper.Shared.Contracts;

namespace RssToInstapaper.Client.Http;

/// <summary>
/// RFC 7807 problem details as returned by the API (specs/03-api-contracts.md). <see cref="Errors"/> is
/// populated for validation failures and keyed by camelCase request field name.
/// </summary>
public sealed record ApiProblem
{
    public string? Type { get; init; }
    public string? Title { get; init; }
    public int? Status { get; init; }
    public string? Detail { get; init; }
    public Dictionary<string, string[]> Errors { get; init; } = [];

    public bool IsAntiforgeryFailure => Type == AntiforgeryContract.ProblemType;

    /// <summary>Reads a problem body, or returns a minimal problem when the body is absent or not JSON.</summary>
    public static async Task<ApiProblem> ReadAsync(HttpResponseMessage response, CancellationToken cancellationToken = default)
    {
        var fallback = new ApiProblem { Status = (int)response.StatusCode, Title = response.ReasonPhrase };

        var mediaType = response.Content.Headers.ContentType?.MediaType;
        if (mediaType is not ("application/problem+json" or "application/json"))
        {
            return fallback;
        }

        try
        {
            return await response.Content.ReadFromJsonAsync<ApiProblem>(cancellationToken) ?? fallback;
        }
        catch (JsonException)
        {
            return fallback;
        }
    }
}
