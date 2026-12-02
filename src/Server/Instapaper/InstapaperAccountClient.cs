using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;

namespace RssToInstapaper.Server.Instapaper;

public enum TokenCheckOutcome
{
    /// <summary><c>200</c>: the token belongs to an account.</summary>
    Valid,

    /// <summary><c>401</c>/<c>403</c>: Instapaper says this token can't be used.</summary>
    Rejected,

    /// <summary>Anything else (429, 5xx, timeout, network, unexpected status): the token could not be judged.</summary>
    Unavailable,
}

/// <summary>Result of <c>GET /api/2/me</c> (https://www.instapaper.com/developers/v2/reference/account).</summary>
public sealed record InstapaperAccountResult(
    TokenCheckOutcome Outcome, long? UserId = null, string? Username = null, bool? Premium = null);

public interface IInstapaperAccountClient
{
    /// <summary>Checks a token by asking Instapaper who it belongs to. Never throws for provider or network failures.</summary>
    Task<InstapaperAccountResult> GetCurrentUserAsync(string accessToken, CancellationToken ct);
}

internal sealed class InstapaperAccountClient(HttpClient http, IOptions<InstapaperOptions> options, ILogger<InstapaperAccountClient> logger)
    : IInstapaperAccountClient
{
    public const string MePath = "/api/2/me";

    private sealed record MeBody(
        [property: JsonPropertyName("id")] long? Id,
        [property: JsonPropertyName("username")] string? Username,
        [property: JsonPropertyName("premium")] bool? Premium);

    public async Task<InstapaperAccountResult> GetCurrentUserAsync(string accessToken, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, options.Value.BaseUrl.TrimEnd('/') + MePath);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        try
        {
            using var response = await http.SendAsync(request, ct);

            // Branch on the status only, never on the error message (CLAUDE.md rule 6).
            switch (response.StatusCode)
            {
                case HttpStatusCode.OK:
                    var me = await TryReadAsync(response, ct);
                    return me is { Id: not null }
                        ? new InstapaperAccountResult(TokenCheckOutcome.Valid, me.Id, me.Username, me.Premium)
                        : new InstapaperAccountResult(TokenCheckOutcome.Valid); // 200 is the verdict; the body is extra
                case HttpStatusCode.Unauthorized:
                case HttpStatusCode.Forbidden:
                    return new InstapaperAccountResult(TokenCheckOutcome.Rejected);
                default:
                    logger.LogWarning("Instapaper {Path} answered HTTP {Status}", MePath, (int)response.StatusCode);
                    return new InstapaperAccountResult(TokenCheckOutcome.Unavailable);
            }
        }
        catch (Exception ex) when ((ex is HttpRequestException or TaskCanceledException) && !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Instapaper {Path} could not be reached", MePath);
            return new InstapaperAccountResult(TokenCheckOutcome.Unavailable);
        }
    }

    private static async Task<MeBody?> TryReadAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            return await response.Content.ReadFromJsonAsync<MeBody>(ct);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            return null;
        }
    }
}
