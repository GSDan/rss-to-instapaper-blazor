using System.Net;
using System.ServiceModel.Syndication;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace RssToInstapaper.Server.Feeds;

/// <summary>One feed entry. <see cref="Summary"/> and <see cref="ContentHtml"/> are raw; <see cref="ContentHtml"/> is null unless the feed carries full content.</summary>
public sealed record FeedItemInfo
{
    public DateTime? PublishedUtc { get; init; }
    public string? Id { get; init; }
    public string? Link { get; init; }
    public string Title { get; init; } = string.Empty;
    public string? Authors { get; init; }
    public string? ImageUrl { get; init; }
    public IReadOnlyList<string> Categories { get; init; } = [];
    public string? Summary { get; init; }
    public string? ContentHtml { get; init; }

    public bool HasFullContent => !string.IsNullOrWhiteSpace(ContentHtml);
}

public sealed record ParsedFeed(string Title, IReadOnlyList<FeedItemInfo> Items, string? ImageUrl = null);

public sealed class FeedFetchException(string message, Exception? inner = null) : Exception(message, inner);

public interface IFeedFetcher
{
    /// <summary>Fetches and parses an RSS 2.0 or Atom feed. Throws <see cref="FeedFetchException"/> with a user-safe message.</summary>
    Task<ParsedFeed> FetchAsync(Uri url, CancellationToken ct);
}

public sealed partial class FeedFetcher(HttpClient http) : IFeedFetcher
{
    public const long MaxBytes = 5 * 1024 * 1024;
    private const string ContentModule = "http://purl.org/rss/1.0/modules/content/";
    private const string DublinCoreModule = "http://purl.org/dc/elements/1.1/";
    private const string MediaRssModule = "http://search.yahoo.com/mrss/";
    private const string ItunesModule = "http://www.itunes.com/dtds/podcast-1.0.dtd";
    private const string AtomNamespace = "http://www.w3.org/2005/Atom";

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
        catch (HttpRequestException ex) when (OutboundNetworkPolicy.IsBlockedException(ex))
        {
            throw new FeedFetchException("The feed address is not allowed.", ex);
        }
        catch (HttpRequestException ex)
        {
            throw new FeedFetchException("The feed could not be reached.", ex);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new FeedFetchException("The feed server took too long to respond.", ex);
        }

        var feedOrigin = new Uri(url.GetLeftPart(UriPartial.Authority));
        return Parse(body, feedOrigin);
    }

    internal static ParsedFeed Parse(byte[] body, Uri? feedOrigin = null)
    {
        try
        {
            using var reader = XmlReader.Create(new MemoryStream(body), new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
            });
            var (feed, isRss) = Load(reader);
            var items = feed.Items.Select(i => ToItem(i, isRss, feedOrigin)).ToList();
            return new ParsedFeed(feed.Title?.Text?.Trim() ?? string.Empty, items, ExtractFeedImage(feed, feedOrigin));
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

    private static FeedItemInfo ToItem(SyndicationItem item, bool isRss, Uri? feedOrigin)
    {
        var contentText = (item.Content as TextSyndicationContent)?.Text;
        var link = item.Links
            .Where(l => l.RelationshipType is null or "alternate")
            .Select(l => l.Uri)
            .FirstOrDefault(u => u is { IsAbsoluteUri: true, Scheme: "http" or "https" });
        var summary = isRss ? item.Summary?.Text ?? contentText : item.Summary?.Text; // RSS puts <description> in either, depending on <content:encoded>
        var contentHtml = NullIfBlank(isRss ? ContentEncoded(item) : contentText ?? ContentEncoded(item));

        return new FeedItemInfo
        {
            PublishedUtc = item.PublishDate != default ? item.PublishDate.UtcDateTime
                : item.LastUpdatedTime != default ? item.LastUpdatedTime.UtcDateTime : null,
            Id = string.IsNullOrWhiteSpace(item.Id) ? null : item.Id.Trim(),
            Link = link?.AbsoluteUri,
            Title = item.Title?.Text?.Trim() ?? string.Empty,
            Authors = ExtractAuthors(item),
            ImageUrl = ExtractItemImage(item, link, feedOrigin, contentHtml, summary),
            Categories = ExtractCategories(item),
            Summary = summary,
            ContentHtml = contentHtml,
        };
    }

    private static string? ExtractFeedImage(SyndicationFeed feed, Uri? feedOrigin)
    {
        if (feed.ImageUrl is { } imageUrl && ResolveHttpUrl(imageUrl.OriginalString, null, feedOrigin) is { } direct)
        {
            return direct;
        }

        foreach (var ext in feed.ElementExtensions)
        {
            if (ext.OuterName == "image" && ext.OuterNamespace == ItunesModule)
            {
                var el = ext.GetObject<XElement>();
                if (ResolveHttpUrl(el.Attribute("href")?.Value, null, feedOrigin) is { } itunes)
                {
                    return itunes;
                }
            }
            if (ext.OuterName == "icon" && ext.OuterNamespace == AtomNamespace)
            {
                if (ResolveHttpUrl(ext.GetObject<string>(), null, feedOrigin) is { } icon)
                {
                    return icon;
                }
            }
        }

        return null;
    }

    private static string? ExtractItemImage(SyndicationItem item, Uri? itemLink, Uri? feedOrigin, string? contentHtml, string? summary)
    {
        // 1. Explicit article-level image/thumbnail tags: Media RSS, iTunes, <image>, and image enclosures.
        foreach (var ext in item.ElementExtensions)
        {
            if (TryExtractExtensionImage(ext, itemLink, feedOrigin) is { } extImage)
            {
                return extImage;
            }
        }

        foreach (var link in item.Links)
        {
            if (string.Equals(link.RelationshipType, "enclosure", StringComparison.OrdinalIgnoreCase)
                && link.MediaType is { } mediaType
                && mediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase)
                && link.Uri is { } uri
                && ResolveHttpUrl(uri.OriginalString, itemLink, feedOrigin) is { } enclosure)
            {
                return enclosure;
            }
        }

        // 2. Fallback: first <img> in the article's HTML content (then HTML summary).
        return FirstHtmlImageUrl(contentHtml, itemLink, feedOrigin)
            ?? FirstHtmlImageUrl(summary, itemLink, feedOrigin);
    }

    private static string? TryExtractExtensionImage(SyndicationElementExtension ext, Uri? itemLink, Uri? feedOrigin)
    {
        if (ext.OuterNamespace == MediaRssModule)
        {
            var el = ext.GetObject<XElement>();
            return ext.OuterName switch
            {
                "thumbnail" => ResolveHttpUrl(el.Attribute("url")?.Value, itemLink, feedOrigin),
                "content" => TryExtractMediaContentImage(el, itemLink, feedOrigin),
                "group" => TryExtractMediaGroupImage(el, itemLink, feedOrigin),
                _ => null,
            };
        }

        if (ext.OuterName == "image" && ext.OuterNamespace == ItunesModule)
        {
            return ResolveHttpUrl(ext.GetObject<XElement>().Attribute("href")?.Value, itemLink, feedOrigin);
        }

        if (ext.OuterName == "image" && (string.IsNullOrEmpty(ext.OuterNamespace) || ext.OuterNamespace == AtomNamespace))
        {
            var el = ext.GetObject<XElement>();
            var candidate = el.Attribute("href")?.Value
                ?? el.Attribute("url")?.Value
                ?? el.Elements().FirstOrDefault(c => c.Name.LocalName == "url")?.Value
                ?? (!el.HasElements ? el.Value : null);
            return ResolveHttpUrl(candidate, itemLink, feedOrigin);
        }

        return null;
    }

    private static string? TryExtractMediaContentImage(XElement el, Uri? itemLink, Uri? feedOrigin)
    {
        var medium = el.Attribute("medium")?.Value;
        var type = el.Attribute("type")?.Value;
        var isImage = string.Equals(medium, "image", StringComparison.OrdinalIgnoreCase)
            || (type is not null && type.StartsWith("image/", StringComparison.OrdinalIgnoreCase));

        if (!isImage)
        {
            return null;
        }

        return ResolveHttpUrl(el.Attribute("url")?.Value, itemLink, feedOrigin);
    }

    private static string? TryExtractMediaGroupImage(XElement group, Uri? itemLink, Uri? feedOrigin)
    {
        foreach (var child in group.Elements())
        {
            if (child.Name.NamespaceName != MediaRssModule)
            {
                continue;
            }
            if (child.Name.LocalName == "thumbnail" && ResolveHttpUrl(child.Attribute("url")?.Value, itemLink, feedOrigin) is { } thumb)
            {
                return thumb;
            }
            if (child.Name.LocalName == "content" && TryExtractMediaContentImage(child, itemLink, feedOrigin) is { } mediaImg)
            {
                return mediaImg;
            }
        }
        return null;
    }

    internal static string? FirstHtmlImageUrl(string? html, Uri? itemLink, Uri? feedOrigin)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return null;
        }

        foreach (Match img in ImgTagRegex().Matches(html))
        {
            var src = SrcAttributeRegex().Match(img.Value);
            if (src.Success)
            {
                var decoded = WebUtility.HtmlDecode(src.Groups["v"].Value);
                if (ResolveHttpUrl(decoded, itemLink, feedOrigin) is { } url)
                {
                    return url;
                }
            }
        }

        return null;
    }

    internal static string? ResolveHttpUrl(string? raw, Uri? itemLink, Uri? feedOrigin)
    {
        var trimmed = raw?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }

        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var absolute))
        {
            return absolute.Scheme is "http" or "https" ? absolute.AbsoluteUri : null;
        }

        var baseUri = itemLink ?? feedOrigin;
        if (baseUri is not null && Uri.TryCreate(baseUri, trimmed, out var resolved) && resolved.Scheme is "http" or "https")
        {
            return resolved.AbsoluteUri;
        }

        return null;
    }

    /// <summary>
    /// Extracts the display name from RFC 2822 RSS author formats such as
    /// <c>evan@pcgamer.com (Evan Lahti)</c> or <c>Evan Lahti &lt;evan@pcgamer.com&gt;</c>.
    /// </summary>
    internal static string? NormalizeAuthor(string? raw)
    {
        var trimmed = raw?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }

        if (EmailWithParenNameRegex().Match(trimmed) is { Success: true } paren)
        {
            var name = paren.Groups["name"].Value.Trim();
            if (name.Length > 0)
            {
                return name;
            }
        }

        if (NameWithAngleEmailRegex().Match(trimmed) is { Success: true } angle)
        {
            var name = angle.Groups["name"].Value.Trim();
            if (name.Length > 0)
            {
                return name;
            }
        }

        return trimmed;
    }

    [GeneratedRegex(@"^\S+@\S+\s*\((?<name>[^()]+)\)$")]
    private static partial Regex EmailWithParenNameRegex();

    [GeneratedRegex("""^(?:"(?<name>[^"]+)"|(?<name>[^<]+?))\s*<\S+@\S+>$""")]
    private static partial Regex NameWithAngleEmailRegex();

    [GeneratedRegex(@"<img\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex ImgTagRegex();

    [GeneratedRegex("""\bsrc\s*=\s*(?:"(?<v>[^"]*)"|'(?<v>[^']*)'|(?<v>[^\s"'=<>`]+))""", RegexOptions.IgnoreCase)]
    private static partial Regex SrcAttributeRegex();

    private static List<string> ExtractCategories(SyndicationItem item)
    {
        var categories = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var category in item.Categories)
        {
            var raw = !string.IsNullOrWhiteSpace(category.Label) ? category.Label : category.Name;
            var trimmed = raw?.Trim();
            if (!string.IsNullOrEmpty(trimmed) && seen.Add(trimmed))
            {
                categories.Add(trimmed);
            }
        }

        return categories;
    }

    private static string? ExtractAuthors(SyndicationItem item)
    {
        var authors = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string? raw)
        {
            var normalized = NormalizeAuthor(raw);
            if (!string.IsNullOrEmpty(normalized) && seen.Add(normalized))
            {
                authors.Add(normalized);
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
