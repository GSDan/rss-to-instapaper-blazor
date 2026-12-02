using System.ServiceModel.Syndication;
using System.Xml;

namespace RssToInstapaper.Server.Feeds;

public sealed record FeedItemInfo(DateTime? PublishedUtc, bool HasFullContent);

public sealed record ParsedFeed(string Title, IReadOnlyList<FeedItemInfo> Items);

public sealed class FeedFetchException(string message, Exception? inner = null) : Exception(message, inner);

public interface IFeedFetcher
{
    /// <summary>Fetches and parses an RSS 2.0 or Atom feed. Throws <see cref="FeedFetchException"/> with a user-safe message.</summary>
    Task<ParsedFeed> FetchAsync(Uri url, CancellationToken ct);
}

public sealed class FeedFetcher(HttpClient http) : IFeedFetcher
{
    public const long MaxBytes = 5 * 1024 * 1024;
    private const string ContentModule = "http://purl.org/rss/1.0/modules/content/";

    public static bool TryParseUrl(string? value, out Uri url) =>
        Uri.TryCreate(value?.Trim(), UriKind.Absolute, out url!) && url.Scheme is "http" or "https";

    public async Task<ParsedFeed> FetchAsync(Uri url, CancellationToken ct)
    {
        byte[] body;
        try
        {
            using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode)
            {
                throw new FeedFetchException($"The feed server answered HTTP {(int)response.StatusCode}.");
            }

            if (response.Content.Headers.ContentLength > MaxBytes)
            {
                throw new FeedFetchException("The feed is too large.");
            }

            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var buffer = new MemoryStream();
            var chunk = new byte[16 * 1024];
            int read;
            while ((read = await stream.ReadAsync(chunk, ct)) > 0)
            {
                buffer.Write(chunk, 0, read);
                if (buffer.Length > MaxBytes)
                {
                    throw new FeedFetchException("The feed is too large.");
                }
            }
            body = buffer.ToArray();
        }
        catch (HttpRequestException ex)
        {
            throw new FeedFetchException("The feed could not be reached.", ex);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new FeedFetchException("The feed server took too long to respond.", ex);
        }

        return Parse(body);
    }

    internal static ParsedFeed Parse(byte[] body)
    {
        try
        {
            using var reader = XmlReader.Create(new MemoryStream(body), new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
            });
            var (feed, isRss) = Load(reader);
            var items = feed.Items.Select(i => new FeedItemInfo(
                i.PublishDate != default ? i.PublishDate.UtcDateTime
                    : i.LastUpdatedTime != default ? i.LastUpdatedTime.UtcDateTime : null,
                HasFullContent(i, isRss))).ToList();
            return new ParsedFeed(feed.Title?.Text?.Trim() ?? string.Empty, items);
        }
        catch (Exception ex) when (ex is XmlException or InvalidOperationException or ArgumentException)
        {
            throw new FeedFetchException("That address doesn't return a valid RSS or Atom feed.", ex);
        }
    }

    /// <summary>
    /// RSS's <c>&lt;description&gt;</c> is surfaced as <c>Content</c> by the RSS formatter but is only a summary,
    /// so the format matters when judging whether an item carries full content.
    /// </summary>
    private static (SyndicationFeed Feed, bool IsRss) Load(XmlReader reader)
    {
        var rss = new Rss20FeedFormatter();
        if (rss.CanRead(reader))
        {
            rss.ReadFrom(reader);
            return (rss.Feed, true);
        }

        var atom = new Atom10FeedFormatter();
        if (atom.CanRead(reader))
        {
            atom.ReadFrom(reader);
            return (atom.Feed, false);
        }

        throw new InvalidOperationException("Not an RSS 2.0 or Atom 1.0 feed.");
    }

    private static bool HasFullContent(SyndicationItem item, bool isRss)
    {
        if (!isRss && item.Content is TextSyndicationContent { Text.Length: > 0 })
        {
            return true;
        }

        foreach (var ext in item.ElementExtensions)
        {
            if (ext.OuterName == "encoded" && ext.OuterNamespace == ContentModule)
            {
                return !string.IsNullOrWhiteSpace(ext.GetObject<string>());
            }
        }
        return false;
    }
}
