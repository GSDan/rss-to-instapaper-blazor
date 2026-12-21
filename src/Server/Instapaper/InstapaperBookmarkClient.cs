using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;

namespace RssToInstapaper.Server.Instapaper;

/// <summary>How the ingestion worker reacts to a failed push (specs/01-architecture-srs.md §4).</summary>
public enum InstapaperErrorCategory
{
    /// <summary><c>429</c>, <c>5xx</c>, timeout or network failure: retry on the persisted schedule.</summary>
    Transient,

    /// <summary><c>400</c>, <c>404</c> and anything else unexpected: this article will not be accepted.</summary>
    ArticleRejected,

    /// <summary><c>401</c>/<c>402</c>/<c>403</c>: the account can't be used, so pause all of the user's pushes.</summary>
    AccountBlocked,
}

public sealed class InstapaperApiException(
    int? statusCode, InstapaperErrorCategory category, string message, TimeSpan? retryAfter = null) : Exception(message)
{
    /// <summary>Null for network failures and timeouts.</summary>
    public int? StatusCode { get; } = statusCode;
    public InstapaperErrorCategory Category { get; } = category;
    public TimeSpan? RetryAfter { get; } = retryAfter;
}

/// <summary>A tag entry on <see cref="BookmarkRequest.Tags"/> (<c>{"name": "Recipes"}</c>).</summary>
public sealed record BookmarkTag([property: JsonPropertyName("name")] string Name);

/// <summary>Payload of <c>POST /api/2/bookmarks</c> (specs/01-architecture-srs.md §3). Null members are omitted.</summary>
public sealed record BookmarkRequest
{
    [JsonPropertyName("url")] public string? Url { get; init; }
    [JsonPropertyName("title")] public string? Title { get; init; }
    [JsonPropertyName("author")] public string? Author { get; init; }
    [JsonPropertyName("image")] public string? Image { get; init; }
    [JsonPropertyName("tags")] public IReadOnlyList<BookmarkTag>? Tags { get; init; }
    [JsonPropertyName("description")] public string? Description { get; init; }
    [JsonPropertyName("content")] public string? Content { get; init; }
    [JsonPropertyName("private_source")] public string? PrivateSource { get; init; }
}

public interface IInstapaperBookmarkClient
{
    /// <summary>Saves a bookmark and returns its id (null if the response carried none).</summary>
    /// <exception cref="InstapaperApiException">Instapaper refused the call or could not be reached.</exception>
    Task<long?> AddAsync(string accessToken, BookmarkRequest bookmark, CancellationToken ct);
}

internal sealed class InstapaperBookmarkClient(HttpClient http, IOptions<InstapaperOptions> options)
    : IInstapaperBookmarkClient
{
    public const string BookmarksPath = "/api/2/bookmarks";

    private static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public async Task<long?> AddAsync(string accessToken, BookmarkRequest bookmark, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, options.Value.BaseUrl.TrimEnd('/') + BookmarksPath)
        {
            Content = JsonContent.Create(bookmark, options: Json),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, ct);
        }
        catch (HttpRequestException)
        {
            throw new InstapaperApiException(null, InstapaperErrorCategory.Transient, "Instapaper could not be reached.");
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new InstapaperApiException(null, InstapaperErrorCategory.Transient, "Instapaper took too long to respond.");
        }

        using (response)
        {
            var body = await response.Content.ReadAsStringAsync(ct);
            if (response.IsSuccessStatusCode)
            {
                return ReadBookmarkId(body);
            }

            // Branch on the status only; the message is for display (CLAUDE.md rule 6).
            var status = (int)response.StatusCode;
            var category = status switch
            {
                429 or >= 500 => InstapaperErrorCategory.Transient,
                401 or 402 or 403 => InstapaperErrorCategory.AccountBlocked,
                _ => InstapaperErrorCategory.ArticleRejected,
            };
            var retryAfter = response.Headers.RetryAfter is { } ra
                ? ra.Delta ?? (ra.Date is { } date ? date - DateTimeOffset.UtcNow : null)
                : null;
            throw new InstapaperApiException(status, category, ReadErrorMessage(body) ?? $"HTTP {status}", retryAfter);
        }
    }

    private static string? ReadErrorMessage(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("error", out var error)
                && error.ValueKind == JsonValueKind.Object
                && error.TryGetProperty("message", out var message)
                && message.ValueKind == JsonValueKind.String)
            {
                var text = message.GetString();
                return string.IsNullOrWhiteSpace(text) ? null : text.Length > 300 ? text[..300] : text;
            }
        }
        catch (JsonException)
        {
        }
        return null;
    }

    /// <summary>Accepts a bookmark object or an array holding one, with <c>bookmark_id</c> or <c>id</c>.</summary>
    internal static long? ReadBookmarkId(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 0)
            {
                root = root[0];
            }
            if (root.ValueKind == JsonValueKind.Object)
            {
                foreach (var name in new[] { "bookmark_id", "id" })
                {
                    if (root.TryGetProperty(name, out var id) && id.TryGetInt64(out var value))
                    {
                        return value;
                    }
                }
            }
        }
        catch (JsonException)
        {
        }
        return null;
    }
}
