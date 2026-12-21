using System.ServiceModel.Syndication;
using System.Xml;

namespace RssToInstapaper.Server.Feeds;

/// <summary>One feed entry. <see cref="Summary"/> and <see cref="ContentHtml"/> are raw; <see cref="ContentHtml"/> is null unless the feed carries full content.</summary>
public sealed record FeedItemInfo
{
    public DateTime? PublishedUtc { get; init; }
    public string? Id { get; init; }
    public string? Link { get; init; }
    public string Title { get; init; } = string.Empty;
    public string? Authors { get; init; }
    public string? Summary { get; init; }
    public string? ContentHtml { get; init; }

    public bool HasFullContent => !string.IsNullOrWhiteSpace(ContentHtml);
}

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
    private const string DublinCoreModule = "http://purl.org/dc/elements/1.1/";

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
            var items = feed.Items.Select(i => ToItem(i, isRss)).ToList();
            return new ParsedFeed(feed.Title?.Text?.Trim() ?? string.Empty, items);
        }
        catch (Exception ex) when (ex is XmlException or InvalidOperationException or ArgumentException)
        {
            throw new FeedFetchException("That address doesn't return a valid RSS or Atom feed.", ex);
        }
    }

    /// <summary>
    /// RSS's <c>&lt;description&gt;</c> is surfaced as <c>Content</c> by the RSS formatter but is only a summary,
    /// so the format matters when separating the summary from full content.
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

    private static FeedItemInfo ToItem(SyndicationItem item, bool isRss)
    {
        var contentText = (item.Content as TextSyndicationContent)?.Text;
        var link = item.Links
            .Where(l => l.RelationshipType is null or "alternate")
            .Select(l => l.Uri)
            .FirstOrDefault(u => u is { IsAbsoluteUri: true, Scheme: "http" or "https" });

        return new FeedItemInfo
        {
            PublishedUtc = item.PublishDate != default ? item.PublishDate.UtcDateTime
                : item.LastUpdatedTime != default ? item.LastUpdatedTime.UtcDateTime : null,
            Id = string.IsNullOrWhiteSpace(item.Id) ? null : item.Id.Trim(),
            Link = link?.AbsoluteUri,
            Title = item.Title?.Text?.Trim() ?? string.Empty,
            Authors = ExtractAuthors(item),
            Summary = isRss ? item.Summary?.Text ?? contentText : item.Summary?.Text, // RSS puts <description> in either, depending on <content:encoded>
            ContentHtml = NullIfBlank(isRss ? ContentEncoded(item) : contentText ?? ContentEncoded(item)),
        };
    }

    private static string? ExtractAuthors(SyndicationItem item)
    {
        var authors = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string? raw)
        {
            var trimmed = raw?.Trim();
            if (!string.IsNullOrEmpty(trimmed) && seen.Add(trimmed))
            {
                authors.Add(trimmed);
            }
        }

        // Atom populates Name (and optionally Email); RSS 2.0 puts <author> text into Email.
        foreach (var person in item.Authors)
        {
            Add(!string.IsNullOrWhiteSpace(person.Name) ? person.Name : person.Email);
        }

        // Handle additional <author> elements or <dc:creator> elements surfaced as extensions.
        foreach (var ext in item.ElementExtensions)
        {
            var isRssAuthor = ext.OuterName == "author" && string.IsNullOrEmpty(ext.OuterNamespace);
            var isDcCreator = ext.OuterName == "creator" && ext.OuterNamespace == DublinCoreModule;
            if (isRssAuthor || isDcCreator)
            {
                Add(ext.GetObject<string>());
            }
        }

        return authors.Count > 0 ? string.Join(", ", authors) : null;
    }

    private static string? ContentEncoded(SyndicationItem item)
    {
        foreach (var ext in item.ElementExtensions)
        {
            if (ext.OuterName == "encoded" && ext.OuterNamespace == ContentModule)
            {
                return ext.GetObject<string>();
            }
        }
        return null;
    }

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
