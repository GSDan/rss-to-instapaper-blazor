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
}
