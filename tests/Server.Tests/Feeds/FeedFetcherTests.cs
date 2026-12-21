using System.Text;
using RssToInstapaper.Server.Feeds;

namespace RssToInstapaper.Server.Tests.Feeds;

public sealed class FeedFetcherTests
{
    private static ParsedFeed Parse(string xml) => FeedFetcher.Parse(Encoding.UTF8.GetBytes(xml));

    [Fact]
    public void Parse_Rss_ReadsTitleDatesAndContentEncoded()
    {
        var feed = Parse("""
            <rss version="2.0" xmlns:content="http://purl.org/rss/1.0/modules/content/"><channel><title>Blog</title>
              <item><title>A</title><pubDate>Mon, 02 Nov 2026 10:00:00 GMT</pubDate><content:encoded><![CDATA[<p>Full</p>]]></content:encoded></item>
              <item><title>B</title><description>Just a summary</description></item>
            </channel></rss>
            """);

        feed.Title.Should().Be("Blog");
        feed.Items.Should().HaveCount(2);
        feed.Items[0].PublishedUtc.Should().Be(new DateTime(2026, 11, 2, 10, 0, 0, DateTimeKind.Utc));
        feed.Items[0].HasFullContent.Should().BeTrue();
        feed.Items[1].PublishedUtc.Should().BeNull();
        feed.Items[1].HasFullContent.Should().BeFalse();
    }

    [Fact]
    public void Parse_Atom_ReadsContent()
    {
        var feed = Parse("""
            <feed xmlns="http://www.w3.org/2005/Atom"><title>Atom Blog</title><updated>2026-11-02T10:00:00Z</updated>
              <entry><title>A</title><id>1</id><updated>2026-11-02T10:00:00Z</updated><content type="html">&lt;p&gt;Hi&lt;/p&gt;</content></entry>
            </feed>
            """);

        feed.Title.Should().Be("Atom Blog");
        feed.Items.Should().ContainSingle().Which.HasFullContent.Should().BeTrue();
    }

    [Theory]
    [InlineData("<html><body>not a feed</body></html>")]
    [InlineData("plainly not xml")]
    public void Parse_NonFeed_Throws(string body)
    {
        var act = () => Parse(body);

        act.Should().Throw<FeedFetchException>();
    }

    [Fact]
    public void Parse_DoctypeIsProhibited()
    {
        var act = () => Parse("""<!DOCTYPE rss [<!ENTITY x "y">]><rss version="2.0"><channel><title>&x;</title></channel></rss>""");

        act.Should().Throw<FeedFetchException>();
    }
}

public sealed class FeedFetcherItemTests
{
    [Fact]
    public void Parse_Rss_ExposesIdLinkTitleSummaryAndContentSeparately()
    {
        var feed = FeedFetcher.Parse(System.Text.Encoding.UTF8.GetBytes("""
            <rss version="2.0" xmlns:content="http://purl.org/rss/1.0/modules/content/"><channel><title>Blog</title>
              <item><guid>g-1</guid><link>https://blog.example.com/a</link><title> Post A </title>
                <description>Short summary</description><content:encoded>&lt;p&gt;Full&lt;/p&gt;</content:encoded></item>
              <item><title>No link</title><description>Only a summary</description></item>
            </channel></rss>
            """));

        var first = feed.Items[0];
        first.Id.Should().Be("g-1");
        first.Link.Should().Be("https://blog.example.com/a");
        first.Title.Should().Be("Post A");
        first.Summary.Should().Be("Short summary");
        first.ContentHtml.Should().Be("<p>Full</p>");
        var second = feed.Items[1];
        second.Link.Should().BeNull();
        second.Summary.Should().Be("Only a summary");
        second.ContentHtml.Should().BeNull();
    }

    [Fact]
    public void Parse_Atom_UsesTheAlternateLinkAndSummary()
    {
        var feed = FeedFetcher.Parse(System.Text.Encoding.UTF8.GetBytes("""
            <feed xmlns="http://www.w3.org/2005/Atom"><title>A</title><updated>2026-11-02T10:00:00Z</updated>
              <entry><title>E</title><id>urn:e</id><updated>2026-11-02T10:00:00Z</updated>
                <link rel="alternate" href="https://blog.example.com/e"/><link rel="self" href="https://blog.example.com/e.atom"/>
                <summary>Sum</summary></entry>
            </feed>
            """));

        var item = feed.Items.Single();
        item.Link.Should().Be("https://blog.example.com/e");
        item.Id.Should().Be("urn:e");
        item.Summary.Should().Be("Sum");
        item.ContentHtml.Should().BeNull();
    }

    [Fact]
    public void Parse_Rss_ReadsMultipleAuthorTagsAndDcCreators()
    {
        var feed = FeedFetcher.Parse(System.Text.Encoding.UTF8.GetBytes("""
            <rss version="2.0" xmlns:dc="http://purl.org/dc/elements/1.1/"><channel><title>Remap Radio articles feed</title>
              <item>
                <title>Memory-Holed</title>
                <link>https://remapradio.com/articles/memory-holed</link>
                <author>Patrick Klepek</author>
                <author>Rob Zacny</author>
              </item>
              <item>
                <title>Creator post</title>
                <dc:creator>Janet Garcia</dc:creator>
                <author>Janet Garcia</author>
                <dc:creator>Chia</dc:creator>
              </item>
              <item>
                <title>Anonymous post</title>
              </item>
            </channel></rss>
            """));

        feed.Items[0].Authors.Should().Be("Patrick Klepek, Rob Zacny");
        feed.Items[1].Authors.Should().Be("Janet Garcia, Chia");
        feed.Items[2].Authors.Should().BeNull();
    }

    [Fact]
    public void Parse_Rss_ExtractsDisplayNameFromEmailAuthors_AndDeduplicatesWithDcCreator()
    {
        var feed = FeedFetcher.Parse(System.Text.Encoding.UTF8.GetBytes("""
            <rss version="2.0" xmlns:dc="http://purl.org/dc/elements/1.1/"><channel><title>PCGamer latest</title>
              <item>
                <title>Article 1</title>
                <author>evan@pcgamer.com (Evan Lahti)</author>
                <dc:creator>Evan Lahti</dc:creator>
              </item>
              <item>
                <title>Article 2</title>
                <author>ted.litchfield@futurenet.com (Ted Litchfield)</author>
                <author>"Jody Macgregor" &lt;jody@pcgamer.com&gt;</author>
                <author>Rick Lane &lt;rick@pcgamer.com&gt;</author>
              </item>
              <item>
                <title>Article 3</title>
                <author>Patrick Klepek (Senior Reporter)</author>
                <author>editor@example.com</author>
              </item>
            </channel></rss>
            """));

        feed.Items[0].Authors.Should().Be("Evan Lahti");
        feed.Items[1].Authors.Should().Be("Ted Litchfield, Jody Macgregor, Rick Lane");
        feed.Items[2].Authors.Should().Be("Patrick Klepek (Senior Reporter), editor@example.com");
    }

    [Fact]
    public void Parse_Atom_ReadsMultipleAuthorNames()
    {
        var feed = FeedFetcher.Parse(System.Text.Encoding.UTF8.GetBytes("""
            <feed xmlns="http://www.w3.org/2005/Atom"><title>Atom Feed</title><updated>2026-11-02T10:00:00Z</updated>
              <entry><title>E</title><id>urn:e</id><updated>2026-11-02T10:00:00Z</updated>
                <author><name>Patrick Klepek</name><email>patrick@example.com</email></author>
                <author><name>Rob Zacny</name></author>
              </entry>
            </feed>
            """));

        feed.Items.Single().Authors.Should().Be("Patrick Klepek, Rob Zacny");
    }

    [Fact]
    public void Parse_Rss_ExtractsExplicitItemImages_FirstImgFallback_AndFeedImage()
    {
        var feed = FeedFetcher.Parse(System.Text.Encoding.UTF8.GetBytes("""
            <rss version="2.0"
                 xmlns:content="http://purl.org/rss/1.0/modules/content/"
                 xmlns:media="http://search.yahoo.com/mrss/"
                 xmlns:itunes="http://www.itunes.com/dtds/podcast-1.0.dtd">
              <channel>
                <title>Remap Radio</title>
                <image><url>https://remapradio.com/logo.png</url><title>Remap Radio</title><link>https://remapradio.com</link></image>
                <item>
                  <title>Media thumbnail wins over inline img</title>
                  <link>https://remapradio.com/posts/1</link>
                  <media:thumbnail url="https://cdn.remapradio.com/thumb.jpg" />
                  <content:encoded><![CDATA[<p><img src="https://cdn.remapradio.com/inline.jpg" /></p>]]></content:encoded>
                </item>
                <item>
                  <title>Media content image</title>
                  <media:content url="https://cdn.remapradio.com/video.mp4" medium="video" type="video/mp4" />
                  <media:content url="https://cdn.remapradio.com/media.png" medium="image" type="image/png" />
                </item>
                <item>
                  <title>iTunes image</title>
                  <itunes:image href="https://cdn.remapradio.com/ep.jpg" />
                </item>
                <item>
                  <title>Enclosure image</title>
                  <enclosure url="https://cdn.remapradio.com/audio.mp3" type="audio/mpeg" length="100" />
                  <enclosure url="https://cdn.remapradio.com/encl.webp" type="image/webp" length="100" />
                </item>
                <item>
                  <title>Explicit image tag</title>
                  <image>https://cdn.remapradio.com/direct.jpg</image>
                </item>
                <item>
                  <title>First img in content skips data URI and resolves relative URL</title>
                  <link>https://remapradio.com/posts/6</link>
                  <content:encoded><![CDATA[<img src="data:image/gif;base64,R0lGODlhAQABAAAAACw=" /><img src="/img/hero.jpg?a=1&amp;b=2" /><img src="https://cdn.remapradio.com/second.jpg" />]]></content:encoded>
                </item>
                <item>
                  <title>No image at all</title>
                  <description>Plain text only</description>
                </item>
              </channel>
            </rss>
            """), new Uri("https://remapradio.com"));

        feed.ImageUrl.Should().Be("https://remapradio.com/logo.png");
        feed.Items[0].ImageUrl.Should().Be("https://cdn.remapradio.com/thumb.jpg");
        feed.Items[1].ImageUrl.Should().Be("https://cdn.remapradio.com/media.png");
        feed.Items[2].ImageUrl.Should().Be("https://cdn.remapradio.com/ep.jpg");
        feed.Items[3].ImageUrl.Should().Be("https://cdn.remapradio.com/encl.webp");
        feed.Items[4].ImageUrl.Should().Be("https://cdn.remapradio.com/direct.jpg");
        feed.Items[5].ImageUrl.Should().Be("https://remapradio.com/img/hero.jpg?a=1&b=2");
        feed.Items[6].ImageUrl.Should().BeNull();
    }

    [Fact]
    public void Parse_Atom_ExtractsLogoAndEntryImageEnclosure()
    {
        var feed = FeedFetcher.Parse(System.Text.Encoding.UTF8.GetBytes("""
            <feed xmlns="http://www.w3.org/2005/Atom">
              <title>Atom Feed</title>
              <logo>https://atom.example.com/logo.png</logo>
              <updated>2026-11-02T10:00:00Z</updated>
              <entry>
                <title>Entry</title><id>urn:1</id><updated>2026-11-02T10:00:00Z</updated>
                <link rel="enclosure" type="image/jpeg" href="https://atom.example.com/pic.jpg" />
              </entry>
            </feed>
            """));

        feed.ImageUrl.Should().Be("https://atom.example.com/logo.png");
        feed.Items.Single().ImageUrl.Should().Be("https://atom.example.com/pic.jpg");
    }

    [Fact]
    public void Parse_RssAndAtom_ExtractTrimmedDeduplicatedCategories()
    {
        var rss = FeedFetcher.Parse(System.Text.Encoding.UTF8.GetBytes("""
            <rss version="2.0"><channel><title>Remap</title>
              <item>
                <title>Memory-Holed</title>
                <category>Feature</category>
                <category> Subscriber Only </category>
                <category>feature</category>
                <category>   </category>
                <category>Letter Series</category>
              </item>
            </channel></rss>
            """));
        var atom = FeedFetcher.Parse(System.Text.Encoding.UTF8.GetBytes("""
            <feed xmlns="http://www.w3.org/2005/Atom"><title>Food</title><updated>2026-11-02T10:00:00Z</updated>
              <entry><title>Soup</title><id>urn:1</id><updated>2026-11-02T10:00:00Z</updated>
                <category term="recipes" label="Recipes" />
                <category term="Dinner" />
              </entry>
            </feed>
            """));

        rss.Items.Single().Categories.Should().Equal("Feature", "Subscriber Only", "Letter Series");
        atom.Items.Single().Categories.Should().Equal("Recipes", "Dinner");
    }
}
