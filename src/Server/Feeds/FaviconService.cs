using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Caching.Memory;

namespace RssToInstapaper.Server.Feeds;

public sealed record Favicon(byte[] Data, string ContentType);

public interface IFaviconService
{
    /// <summary>Finds the favicon of the site that hosts the feed, or null if it has none we can safely serve.</summary>
    Task<Favicon?> GetAsync(Uri feedUrl, CancellationToken ct);
}

/// <summary>
/// Looks up a feed site's favicon on the server, so the browser never contacts the feed's host and the feed's full
/// (private) URL is never sent anywhere but to the feed itself: only its origin is used. Results are cached per origin.
/// </summary>
public sealed partial class FaviconService(HttpClient http, IMemoryCache cache) : IFaviconService
{
    public const int MaxBytes = 128 * 1024;
    private const int MaxHtmlBytes = 256 * 1024;
    private static readonly TimeSpan Found = TimeSpan.FromHours(24);
    private static readonly TimeSpan Missing = TimeSpan.FromHours(1);

    public async Task<Favicon?> GetAsync(Uri feedUrl, CancellationToken ct)
    {
        var origin = new Uri(feedUrl.GetLeftPart(UriPartial.Authority));
        var key = "favicon:" + origin;
        if (cache.TryGetValue(key, out Favicon? cached))
        {
            return cached;
        }

        var icon = await FindAsync(origin, ct);
        cache.Set(key, icon, icon is null ? Missing : Found);
        return icon;
    }

    private async Task<Favicon?> FindAsync(Uri origin, CancellationToken ct)
    {
        if (await FetchImageAsync(new Uri(origin, "/favicon.ico"), ct) is { } direct)
        {
            return direct;
        }

        var html = await FetchTextAsync(origin, ct);
        if (html is not null && LinkHref(html) is { } href
            && Uri.TryCreate(origin, href, out var iconUrl) && iconUrl.Scheme is "http" or "https")
        {
            return await FetchImageAsync(iconUrl, ct);
        }
        return null;
    }

    private async Task<Favicon?> FetchImageAsync(Uri url, CancellationToken ct)
    {
        var bytes = await FetchBytesAsync(url, MaxBytes, ct);
        return bytes is not null && Sniff(bytes) is { } type ? new Favicon(bytes, type) : null;
    }

    private async Task<string?> FetchTextAsync(Uri url, CancellationToken ct)
    {
        var bytes = await FetchBytesAsync(url, MaxHtmlBytes, ct, truncate: true);
        return bytes is null ? null : Encoding.UTF8.GetString(bytes);
    }

    private async Task<byte[]?> FetchBytesAsync(Uri url, int limit, CancellationToken ct, bool truncate = false)
    {
        try
        {
            using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode || (!truncate && response.Content.Headers.ContentLength > limit))
            {
                return null;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var buffer = new MemoryStream();
            var chunk = new byte[8192];
            int read;
            while ((read = await stream.ReadAsync(chunk, ct)) > 0)
            {
                buffer.Write(chunk, 0, read);
                if (buffer.Length > limit)
                {
                    if (truncate) break;
                    return null;
                }
            }
            return buffer.ToArray();
        }
        catch (Exception ex) when ((ex is HttpRequestException or TaskCanceledException or UriFormatException) && !ct.IsCancellationRequested)
        {
            return null;
        }
    }

    /// <summary>
    /// The image type, judged from the bytes and not from the remote's say-so. Only raster formats are accepted:
    /// SVG can carry script and would run in this app's origin if someone opened the URL directly.
    /// </summary>
    internal static string? Sniff(ReadOnlySpan<byte> b) => b switch
    {
        [0x89, 0x50, 0x4E, 0x47, ..] => "image/png",
        [0x00, 0x00, 0x01, 0x00, ..] => "image/x-icon",
        [0x47, 0x49, 0x46, 0x38, ..] => "image/gif",
        [0xFF, 0xD8, 0xFF, ..] => "image/jpeg",
        [0x52, 0x49, 0x46, 0x46, _, _, _, _, 0x57, 0x45, 0x42, 0x50, ..] => "image/webp",
        _ => null,
    };

    internal static string? LinkHref(string html)
    {
        foreach (Match link in LinkTagRegex().Matches(html))
        {
            var tag = link.Value;
            var rel = RelAttribute.Match(tag);
            if (rel.Success && IconRelRegex().IsMatch(rel.Groups["v"].Value) && HrefAttribute.Match(tag) is { Success: true } href)
            {
                return System.Net.WebUtility.HtmlDecode(href.Groups["v"].Value.Trim());
            }
        }
        return null;
    }

    [GeneratedRegex(@"<link\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex LinkTagRegex();

    [GeneratedRegex(@"(?:^|\s)(?:shortcut\s+)?icon(?:\s|$)", RegexOptions.IgnoreCase)]
    private static partial Regex IconRelRegex();

    private static readonly Regex RelAttribute = new("""\brel\s*=\s*(?:"(?<v>[^"]*)"|'(?<v>[^']*)')""", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex HrefAttribute = new("""\bhref\s*=\s*(?:"(?<v>[^"]*)"|'(?<v>[^']*)')""", RegexOptions.IgnoreCase | RegexOptions.Compiled);
}
