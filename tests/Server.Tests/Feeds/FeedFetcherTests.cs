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
