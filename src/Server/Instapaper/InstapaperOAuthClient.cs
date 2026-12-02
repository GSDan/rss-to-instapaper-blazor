using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace RssToInstapaper.Server.Instapaper;

/// <summary>Outcome of exchanging an authorization code (specs/01-architecture-srs.md §5.1 step 4).</summary>
public sealed record InstapaperTokenResult
{
    public string? AccessToken { get; init; }
    public long? UserId { get; init; }
    public string? Username { get; init; }

    /// <summary>On failure, one of <see cref="InstapaperOAuth.ErrorCodes"/> or <see cref="InstapaperOAuth.ExchangeFailed"/>.</summary>
    public string? ErrorCode { get; init; }

    public bool IsSuccess => AccessToken is not null;

    public static InstapaperTokenResult Failure(string code) => new() { ErrorCode = code };
}

public interface IInstapaperOAuthClient
{
    /// <summary>Redeems <paramref name="code"/> at <c>/oauth2/token</c>. Never throws for provider or network failures.</summary>
    Task<InstapaperTokenResult> ExchangeCodeAsync(
        string clientId, string clientSecret, string redirectUri, string code, CancellationToken ct);
}

public static class InstapaperOAuth
{
    public const string AuthorizePath = "/oauth2/authorize";
    public const string TokenPath = "/oauth2/token";

    // Reason codes surfaced to the browser in /settings?instapaper=error&reason=… Only these ever leave the server.
    public const string NotConfigured = "not_configured";
    public const string StateMismatch = "state_mismatch";
    public const string AccessDenied = "access_denied";
    public const string InvalidGrant = "invalid_grant";
    public const string InvalidClient = "invalid_client";
    public const string UnauthorizedClient = "unauthorized_client";
    public const string ExchangeFailed = "exchange_failed";
    public const string ServerError = "server_error";

    /// <summary>Provider error codes passed through as-is; anything else becomes <see cref="ExchangeFailed"/>.</summary>
    public static readonly IReadOnlySet<string> ErrorCodes =
        new HashSet<string>(StringComparer.Ordinal) { AccessDenied, InvalidGrant, InvalidClient, UnauthorizedClient };

    public static string NormalizeError(string? providerCode) =>
        providerCode is not null && ErrorCodes.Contains(providerCode) ? providerCode : ExchangeFailed;

    public static string AuthorizeUrl(string baseUrl, string clientId, string redirectUri, string state) =>
        $"{baseUrl.TrimEnd('/')}{AuthorizePath}?client_id={Uri.EscapeDataString(clientId)}"
        + $"&redirect_uri={Uri.EscapeDataString(redirectUri)}&response_type=code&state={Uri.EscapeDataString(state)}";
}

internal sealed class InstapaperOAuthClient(HttpClient http, IOptions<InstapaperOptions> options, ILogger<InstapaperOAuthClient> logger)
    : IInstapaperOAuthClient
{
    public async Task<InstapaperTokenResult> ExchangeCodeAsync(
        string clientId, string clientSecret, string redirectUri, string code, CancellationToken ct)
    {
        var tokenUri = new Uri(options.Value.BaseUrl.TrimEnd('/') + InstapaperOAuth.TokenPath);
        using var body = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = clientId,
            ["client_secret"] = clientSecret,
            ["redirect_uri"] = redirectUri,
            ["code"] = code,
        });

        try
        {
            using var response = await http.PostAsync(tokenUri, body, ct);
            var json = await TryReadJsonAsync(response, ct);

            if (!response.IsSuccessStatusCode)
            {
                var providerCode = json is { ValueKind: JsonValueKind.Object } err
                    && err.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String
                        ? e.GetString()
                        : null;
                var reason = InstapaperOAuth.NormalizeError(providerCode);
                logger.LogWarning("Instapaper token exchange failed with HTTP {Status} ({Reason})", (int)response.StatusCode, reason);
                return InstapaperTokenResult.Failure(reason);
            }

            if (json is { ValueKind: JsonValueKind.Object } ok
                && ok.TryGetProperty("access_token", out var token)
                && token.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(token.GetString()))
            {
                var (userId, username) = ReadUser(ok);
                return new InstapaperTokenResult { AccessToken = token.GetString(), UserId = userId, Username = username };
            }

            logger.LogWarning("Instapaper token response contained no access_token");
            return InstapaperTokenResult.Failure(InstapaperOAuth.ExchangeFailed);
        }
        catch (Exception ex) when ((ex is HttpRequestException or TaskCanceledException) && !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Instapaper token exchange could not reach Instapaper");
            return InstapaperTokenResult.Failure(InstapaperOAuth.ExchangeFailed);
        }
    }

    private static async Task<JsonElement?> TryReadJsonAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            return await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Reads <c>user.id</c>/<c>user.username</c> (or flat <c>user_id</c>/<c>username</c>); both are display-only and optional.</summary>
    private static (long? UserId, string? Username) ReadUser(JsonElement root)
    {
        var scope = root.TryGetProperty("user", out var user) && user.ValueKind == JsonValueKind.Object ? user : root;

        long? id = null;
        if ((scope.TryGetProperty("id", out var idProp) || scope.TryGetProperty("user_id", out idProp))
            && idProp.ValueKind == JsonValueKind.Number && idProp.TryGetInt64(out var parsed))
        {
            id = parsed;
        }

        var name = scope.TryGetProperty("username", out var nameProp) && nameProp.ValueKind == JsonValueKind.String
            ? nameProp.GetString()
            : null;
        return (id, string.IsNullOrWhiteSpace(name) ? null : name);
    }
}
