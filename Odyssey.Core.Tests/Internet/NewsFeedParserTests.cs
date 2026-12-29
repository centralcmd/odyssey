using System.Text;
using System.Xml.Linq;
using Odyssey.Context;
using Odyssey.Core.Internet.News.Content;
using Odyssey.Core.Internet.News.Fetching;
using Odyssey.Core.Internet.News.Html;
using Odyssey.Core.Internet.News.Parsing;
using Odyssey.Dtos;
using Odyssey.Dtos.Internet;
using Xunit;

namespace Odyssey.Core.Tests.Internet;

/// <summary>
/// The feed parser (issue #470 §8.6, §7.10): the fixture corpus (AC 33), format detection (AC 34), the hardening
/// (AC 17, AC 18), the raw capture (AC 31) and decoding (AC 32).
/// </summary>
public class NewsFeedParserTests
{
    private static readonly Uri FeedUrl = new("https://news.example.com/feed.xml");

    private static NewsParsedFeed Parse(string body, string? charset = null)
    {
        var result = NewsFeedParser.Parse(Encoding.UTF8.GetBytes(body), FeedUrl, charset);
        Assert.Equal(NewsFeedParseOutcome.Ok, result.Outcome);
        return result.Feed!;
    }

    private static NewsFeedParseOutcome Outcome(string body) => NewsFeedParser.Parse(Encoding.UTF8.GetBytes(body), FeedUrl).Outcome;

    // ── AC 33: the fixture corpus ───────────────────────────────────────────────────────────────────────

    private const string Rss20ContentEncoded = """
        <?xml version="1.0" encoding="UTF-8"?>
        <rss version="2.0" xmlns:content="http://purl.org/rss/1.0/modules/content/" xmlns:dc="http://purl.org/dc/elements/1.1/">
          <channel>
            <title>Example News</title>
            <link>https://www.example.com/</link>
            <description>All the news</description>
            <language>en-gb</language>
            <ttl>45</ttl>
            <item>
              <title>First story</title>
              <link>https://www.example.com/1</link>
              <guid isPermaLink="false">story-1</guid>
              <pubDate>Mon, 16 Nov 2026 09:30:00 GMT</pubDate>
              <dc:creator>Ada Writer</dc:creator>
              <description>A short summary.</description>
              <content:encoded><![CDATA[<p>The <b>full</b> body.</p>]]></content:encoded>
            </item>
          </channel>
        </rss>
        """;

    [Fact]
    public void AC33_rss20_with_content_encoded()
    {
        var feed = Parse(Rss20ContentEncoded);

        Assert.Equal(NewsFeedFormat.Rss, feed.Format);
        Assert.Equal("Example News", feed.Title);
        Assert.Equal("https://www.example.com/", feed.SiteUrl);
        Assert.Equal("All the news", feed.Description);
        Assert.Equal("en-gb", feed.Language);
        Assert.Equal(45, feed.TtlMinutes);
        var item = Assert.Single(feed.Items);
        Assert.Equal("story-1", item.Guid);
        Assert.Equal("https://www.example.com/1", item.Link);
        Assert.Equal("First story", item.Title!.Value);
        Assert.Equal("Ada Writer", item.Author);
        Assert.Equal(new DateTimeOffset(2026, 11, 16, 9, 30, 0, TimeSpan.Zero), item.PublishedAt);
        Assert.Equal(new NewsTextField("<p>The <b>full</b> body.</p>", NewsTextKind.Html), item.Content);
        Assert.Equal(new NewsTextField("A short summary.", NewsTextKind.Html), item.Summary);
        Assert.Equal(NewsFeedParser.XmlSourceContentType, item.SourceContentType);
    }

    [Fact]
    public void AC33_rss20_with_every_item_sharing_one_link()
    {
        var items = string.Concat(Enumerable.Range(1, 3).Select(i =>
            $"<item><title>Item {i}</title><link>https://example.com/live</link><guid>live-{i}</guid></item>"));
        var feed = Parse($"<rss version=\"2.0\"><channel><title>Live</title>{items}</channel></rss>");

        Assert.Equal(3, feed.Items.Count);
        Assert.All(feed.Items, i => Assert.Equal("https://example.com/live", i.Link));
        Assert.Equal(["live-1", "live-2", "live-3"], feed.Items.Select(i => i.Guid));
    }

    [Fact]
    public void AC33_rss091_with_a_netscape_doctype()
    {
        var feed = Parse("""
            <?xml version="1.0" encoding="ISO-8859-1"?>
            <!DOCTYPE rss PUBLIC "-//Netscape Communications//DTD RSS 0.91//EN" "http://my.netscape.com/publish/formats/rss-0.91.dtd">
            <rss version="0.91"><channel><title>Old</title><link>http://old.example/</link>
            <item><title>Legacy &amp; proud</title><link>http://old.example/a</link><description>Text</description></item>
            </channel></rss>
            """);

        Assert.Equal(NewsFeedFormat.Rss, feed.Format);
        var item = Assert.Single(feed.Items);
        Assert.Equal("Legacy & proud", item.Title!.Value);
        Assert.Null(item.Guid);
    }

    [Fact]
    public void AC33_atom_with_xml_base_resolves_relative_links_and_content()
    {
        var feed = Parse("""
            <feed xmlns="http://www.w3.org/2005/Atom" xml:base="https://blog.example.org/" xml:lang="nb">
              <title type="html">Blog &amp;lt;3</title>
              <link rel="alternate" href="/"/>
              <author><name>Feed Author</name></author>
              <entry xml:base="posts/">
                <id>tag:blog.example.org,2026:1</id>
                <title type="text">Hello</title>
                <link href="hello.html"/>
                <link rel="enclosure" type="image/png" href="hello.png"/>
                <updated>2026-11-01T10:00:00+01:00</updated>
                <summary>Short</summary>
                <content type="xhtml"><div xmlns="http://www.w3.org/1999/xhtml"><p>Body <a href="more.html">more</a></p></div></content>
              </entry>
            </feed>
            """);

        Assert.Equal(NewsFeedFormat.Atom, feed.Format);
        Assert.Equal("Blog <3", feed.Title);
        Assert.Equal("https://blog.example.org/", feed.SiteUrl);
        Assert.Equal("nb", feed.Language);
        var entry = Assert.Single(feed.Items);
        Assert.Equal("https://blog.example.org/posts/hello.html", entry.Link);
        Assert.Equal("Feed Author", entry.Author);
        Assert.Equal(new DateTimeOffset(2026, 11, 1, 9, 0, 0, TimeSpan.Zero), entry.PublishedAt!.Value.ToUniversalTime());
        Assert.Equal(NewsTextKind.Html, entry.Content!.Kind);
        Assert.Contains("<p", entry.Content.Value, StringComparison.Ordinal);
        Assert.Equal(new Uri("https://blog.example.org/posts/"), entry.BaseUrl);
        var image = Assert.Single(entry.Images);
        Assert.Equal(NewsArticleImageOrigin.Enclosure, image.Origin);
        Assert.Equal("https://blog.example.org/posts/hello.png", image.SourceUrl);
    }

    [Fact]
    public void AC33_AC16_a_malformed_pubDate_costs_the_item_its_date_not_its_place()
    {
        var feed = Parse("<rss version=\"2.0\"><channel><item><title>A</title><pubDate>sometime last week</pubDate></item>"
            + "<item><title>B</title><pubDate>32 Foo 2026 25:61:00 XYZ</pubDate></item></channel></rss>");

        Assert.Equal(2, feed.Items.Count);
        Assert.All(feed.Items, i => Assert.Null(i.PublishedAt));
    }

    [Fact]
    public void AC33_media_content_and_thumbnail_and_enclosures_in_section_6_2_order()
    {
        var feed = Parse("""
            <rss version="2.0" xmlns:media="http://search.yahoo.com/mrss/"><channel><item>
              <title>Pictures</title><link>https://pics.example/1</link>
              <media:thumbnail url="https://pics.example/thumb.jpg" width="120" height="90"/>
              <media:content url="https://pics.example/full.jpg" medium="image" width="1200" height="900"><media:description>A view</media:description></media:content>
              <media:content url="https://pics.example/clip.mp4" medium="video"/>
              <enclosure url="https://pics.example/enc.jpg" type="image/jpeg" length="1"/>
              <enclosure url="https://pics.example/episode.mp3" type="audio/mpeg" length="1"/>
              <media:group><media:content url="https://pics.example/grouped.png" type="image/png"/></media:group>
            </item></channel></rss>
            """);

        var images = Assert.Single(feed.Items).Images;
        Assert.Equal(
            [
                (NewsArticleImageOrigin.Enclosure, "https://pics.example/enc.jpg"),
                (NewsArticleImageOrigin.MediaContent, "https://pics.example/full.jpg"),
                (NewsArticleImageOrigin.MediaContent, "https://pics.example/grouped.png"),
                (NewsArticleImageOrigin.MediaThumbnail, "https://pics.example/thumb.jpg"),
            ],
            images.Select(i => (i.Origin, i.SourceUrl)));
        Assert.Equal("A view", images[1].AltText);
        Assert.Equal((1200, 900), (images[1].Width!.Value, images[1].Height!.Value));
    }

    [Fact]
    public void AC33_html_entities_including_nbsp_parse_through_the_prepass()
    {
        var feed = Parse("<rss version=\"2.0\"><channel><title>A&nbsp;B &mdash; C &copy; &bogus; &amp; &#169; &#x2014;</title>"
            + "<item><title>Caf&eacute; &hellip;</title><description>x &nbsp; y</description></item></channel></rss>");

        // A no-break space is whitespace to the one-line rule, so the title shows a plain space.
        Assert.Equal("A B \u2014 C \u00a9 &bogus; & \u00a9 \u2014", feed.Title);
        Assert.Equal("Café …", feed.Items[0].Title!.Value);
    }

    [Fact]
    public void AC33_a_feed_with_no_guids()
    {
        var feed = Parse("<rss version=\"2.0\"><channel><item><title>A</title><link>https://x.example/a</link></item>"
            + "<item><title>B</title><description>only text</description></item></channel></rss>");

        Assert.All(feed.Items, i => Assert.Null(i.Guid));
        Assert.Equal(2, feed.Items.Count);
    }

    [Fact]
    public void AC33_rss10_rdf_with_dc_and_sy()
    {
        var feed = Parse("""
            <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#" xmlns="http://purl.org/rss/1.0/"
                     xmlns:dc="http://purl.org/dc/elements/1.1/" xmlns:sy="http://purl.org/rss/1.0/modules/syndication/">
              <channel rdf:about="https://rdf.example/">
                <title>RDF Feed</title><link>https://rdf.example/</link><description>d</description>
                <dc:language>de</dc:language>
                <sy:updatePeriod>hourly</sy:updatePeriod><sy:updateFrequency>2</sy:updateFrequency>
                <items><rdf:Seq><rdf:li rdf:resource="file:///etc/passwd"/></rdf:Seq></items>
              </channel>
              <item rdf:about="https://rdf.example/1">
                <title>One</title><link>https://rdf.example/1</link><description>First</description>
                <dc:creator>Dee</dc:creator><dc:date>2026-10-01T12:00:00Z</dc:date>
              </item>
            </rdf:RDF>
            """);

        Assert.Equal(NewsFeedFormat.RssRdf, feed.Format);
        Assert.Equal("RDF Feed", feed.Title);
        Assert.Equal("de", feed.Language);
        Assert.Equal(30, feed.TtlMinutes);
        var item = Assert.Single(feed.Items);
        Assert.Equal("https://rdf.example/1", item.Guid);
        Assert.Equal("Dee", item.Author);
        Assert.Equal(new DateTimeOffset(2026, 10, 1, 12, 0, 0, TimeSpan.Zero), item.PublishedAt);
    }

    [Fact]
    public void AC33_rss090()
    {
        var feed = Parse("""
            <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#" xmlns="http://my.netscape.com/rdf/simple/0.9/">
              <channel><title>Ninety</title><link>http://ninety.example/</link></channel>
              <item><title>Old item</title><link>http://ninety.example/a</link></item>
            </rdf:RDF>
            """);

        Assert.Equal(NewsFeedFormat.RssRdf, feed.Format);
        Assert.Equal("Old item", Assert.Single(feed.Items).Title!.Value);
    }

    [Fact]
    public void AC33_json_feed_10()
    {
        var feed = Parse("""
            {"version":"https://jsonfeed.org/version/1","title":"JSON One","home_page_url":"https://json.example/",
             "author":{"name":"Feed Author"},
             "items":[{"id":"a1","url":"https://json.example/a1","title":"A1","content_html":"<p>Hi</p>","summary":"S",
                       "image":"/img.png","date_published":"2026-11-10T08:00:00Z","date_modified":"2026-11-11T08:00:00Z"}]}
            """);

        Assert.Equal(NewsFeedFormat.JsonFeed, feed.Format);
        var item = Assert.Single(feed.Items);
        Assert.Equal("a1", item.Guid);
        Assert.Equal("Feed Author", item.Author);
        Assert.Equal(new NewsTextField("<p>Hi</p>", NewsTextKind.Html), item.Content);
        Assert.Equal(new NewsTextField("S", NewsTextKind.Text), item.Summary);
        Assert.Equal(new DateTimeOffset(2026, 11, 11, 8, 0, 0, TimeSpan.Zero), item.UpdatedAt);
        Assert.Equal("https://json.example/img.png", Assert.Single(item.Images).SourceUrl);
        Assert.Equal(NewsFeedParser.JsonSourceContentType, item.SourceContentType);
    }

    [Fact]
    public void AC33_json_feed_11_with_authors_and_attachments()
    {
        var feed = Parse("""
            {"version":"https://jsonfeed.org/version/1.1","title":"JSON 1.1","language":"en","home_page_url":"https://j.example/",
             "items":[{"id":"x","external_url":"https://elsewhere.example/x","authors":[{"name":"First"},{"name":"Second"}],
                       "content_text":"Plain","attachments":[{"url":"https://j.example/a.webp","mime_type":"image/webp"},
                                                             {"url":"https://j.example/a.mp3","mime_type":"audio/mpeg"}]}]}
            """);

        var item = Assert.Single(feed.Items);
        Assert.Equal("en", feed.Language);
        Assert.Equal("First", item.Author);
        Assert.Equal("https://elsewhere.example/x", item.Link);
        var image = Assert.Single(item.Images);
        Assert.Equal(NewsArticleImageOrigin.JsonAttachment, image.Origin);
    }

    [Fact]
    public void AC33_a_numeric_json_id_becomes_a_string()
    {
        var feed = Parse("""{"version":"https://jsonfeed.org/version/1.1","items":[{"id":12345,"title":"n"},{"id":1.5},{"id":true}]}""");
        Assert.Equal(["12345", "1.5", null], feed.Items.Select(i => i.Guid));
    }

    [Fact]
    public void AC33_json_content_text_only_is_a_plain_text_body()
    {
        var feed = Parse("""{"version":"https://jsonfeed.org/version/1","items":[{"id":"t","content_text":"Line one\nLine <b>two</b>"}]}""");
        Assert.Equal(new NewsTextField("Line one\nLine <b>two</b>", NewsTextKind.Text), Assert.Single(feed.Items).Content);
    }

    // ── AC 34: detection ignores Content-Type ───────────────────────────────────────────────────────────

    [Theory]
    [InlineData("<!DOCTYPE html><html><body>Not a feed</body></html>")]
    [InlineData("<feed xmlns=\"http://purl.org/atom/ns#\"><title>Atom 0.3</title></feed>")]
    [InlineData("<rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\"><x/></rdf:RDF>")]
    [InlineData("{\"version\":\"https://example.com/not-json-feed\",\"items\":[]}")]
    [InlineData("[1,2,3]")]
    [InlineData("plain text")]
    [InlineData("")]
    public void AC34_a_body_that_is_not_a_feed_is_NotAFeed(string body) => Assert.Equal(NewsFeedParseOutcome.NotAFeed, Outcome(body));

    [Fact]
    public void AC34_the_format_comes_from_the_body_whatever_the_charset_parameter_says()
    {
        var feed = Parse(Rss20ContentEncoded, charset: "utf-16");
        Assert.Equal(NewsFeedFormat.Rss, feed.Format);
    }

    [Theory]
    [InlineData("<rss><channel><item><title>unclosed</channel></rss>")]
    [InlineData("<rss><channel><item><title>a</title></item>")]
    [InlineData("{\"version\":\"https://jsonfeed.org/version/1\",\"items\":[")]
    public void Malformed_documents_are_ParseError(string body) => Assert.Equal(NewsFeedParseOutcome.ParseError, Outcome(body));

    // ── AC 17: XXE and billion laughs ───────────────────────────────────────────────────────────────────

    [Fact]
    public void AC17_an_xxe_reference_is_inert_text_and_reads_no_file()
    {
        var secret = Path.Combine(Path.GetTempPath(), $"odyssey-xxe-{Guid.NewGuid():N}.txt");
        File.WriteAllText(secret, "TOP-SECRET-CONTENT");
        try
        {
            var body = $"""
                <?xml version="1.0"?>
                <!DOCTYPE rss [<!ENTITY xxe SYSTEM "file://{secret}"><!ENTITY % remote SYSTEM "http://127.0.0.1:1/x.dtd"> %remote;]>
                <rss version="2.0"><channel><title>&xxe;</title><item><title>t &xxe;</title></item></channel></rss>
                """;
            var feed = Parse(body);

            Assert.DoesNotContain("TOP-SECRET", feed.Title, StringComparison.Ordinal);
            Assert.Equal("&xxe;", feed.Title);
            Assert.Equal("t &xxe;", feed.Items[0].Title!.Value);
            Assert.DoesNotContain("TOP-SECRET", Encoding.UTF8.GetString(feed.Items[0].Source!), StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(secret);
        }
    }

    [Fact]
    public void AC17_billion_laughs_is_never_expanded_and_stays_under_64_MB()
    {
        var entities = new StringBuilder("<!ENTITY lol0 \"lol\">");
        for (var k = 1; k <= 9; k++)
        {
            entities.Append($"<!ENTITY lol{k} \"").Append(string.Concat(Enumerable.Repeat($"&lol{k - 1};", 10))).Append("\">");
        }

        var body = $"<?xml version=\"1.0\"?><!DOCTYPE rss [{entities}]><rss version=\"2.0\"><channel><title>&lol9;</title></channel></rss>";

        var before = GC.GetAllocatedBytesForCurrentThread();
        var feed = Parse(body);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal("&lol9;", feed.Title);
        Assert.True(allocated < 64L * 1024 * 1024, $"Parsing allocated {allocated} bytes.");
    }

    // ── AC 18: XML and JSON nested 100,000 deep ─────────────────────────────────────────────────────────

    [Fact]
    public void AC18_xml_nested_100000_deep_fails_at_the_depth_capped_reader()
    {
        var deep = string.Concat(Enumerable.Repeat("<x>", 100_000)) + string.Concat(Enumerable.Repeat("</x>", 100_000));
        Assert.Equal(NewsFeedParseOutcome.ParseError, Outcome($"<rss version=\"2.0\"><channel><item>{deep}</item></channel></rss>"));
    }

    [Fact]
    public void AC18_xml_inside_the_depth_cap_parses_and_past_it_fails_the_raw_capture_too()
    {
        // The item is at depth 2; its descendants reach depth 64 (allowed) or 65 (refused) inside XElement.ReadFrom.
        static string Item(int extra) => "<item>" + string.Concat(Enumerable.Repeat("<x>", extra)) + string.Concat(Enumerable.Repeat("</x>", extra)) + "</item>";
        Assert.Equal(NewsFeedParseOutcome.Ok, Outcome($"<rss><channel>{Item(DepthCappedXmlReader.MaxDepth - 2)}</channel></rss>"));
        Assert.Equal(NewsFeedParseOutcome.ParseError, Outcome($"<rss><channel>{Item(DepthCappedXmlReader.MaxDepth - 1)}</channel></rss>"));
    }

    [Fact]
    public void AC18_json_nested_100000_deep_fails_at_the_depth_capped_reader()
    {
        var deep = string.Concat(Enumerable.Repeat("[", 100_000)) + string.Concat(Enumerable.Repeat("]", 100_000));
        Assert.Equal(NewsFeedParseOutcome.ParseError, Outcome($"{{\"version\":\"https://jsonfeed.org/version/1\",\"items\":[{{\"id\":\"a\",\"x\":{deep}}}]}}"));
    }

    // ── AC 31: the raw item re-parses on its own ────────────────────────────────────────────────────────

    [Fact]
    public void AC31_a_raw_xml_item_using_root_namespaces_reparses_on_its_own()
    {
        var item = Parse(Rss20ContentEncoded).Items[0];
        var raw = Encoding.UTF8.GetString(item.Source!);

        var reparsed = XElement.Parse(raw);
        Assert.Equal("item", reparsed.Name.LocalName);
        Assert.Equal("Ada Writer", reparsed.Element(XNamespace.Get("http://purl.org/dc/elements/1.1/") + "creator")!.Value);
        Assert.Contains("xmlns:content=\"http://purl.org/rss/1.0/modules/content/\"", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("<?xml", raw, StringComparison.Ordinal);
    }

    [Fact]
    public void A_raw_json_item_is_the_reserialised_object()
    {
        var item = Parse("""{"version":"https://jsonfeed.org/version/1","items":[ { "id" : "a",  "title":"t" } ]}""").Items[0];
        Assert.Equal("""{"id":"a","title":"t"}""", Encoding.UTF8.GetString(item.Source!));
    }

    [Fact]
    public void An_item_over_the_source_cap_keeps_no_source()
    {
        var big = new string('x', NewsFeedParser.MaxSourceBytes);
        var item = Parse($"<rss><channel><item><title>big</title><description>{big}</description></item></channel></rss>").Items[0];

        Assert.True(item.SourceTooLarge);
        Assert.Null(item.Source);
        Assert.Equal(big, item.Summary!.Value);
    }

    // ── Memory bounds: one item, JSON tokens, kept sources ───────────────────────────────────────────────

    /// <summary>Shapes that cost far more memory than bytes, each one item past the cap (by more than the reader's look-ahead) in a body under the feed cap.</summary>
    [Theory]
    [InlineData("<a/>", false)]
    [InlineData("&", true)]
    [InlineData("word ", true)]
    public void An_xml_item_over_the_item_cap_fails_the_feed(string unit, bool inTitle)
    {
        var filler = string.Concat(Enumerable.Repeat(unit, (NewsFeedParser.MaxItemLength + 32_768) / unit.Length));
        var item = inTitle ? $"<title>{filler}</title>" : filler;
        Assert.Equal(NewsFeedParseOutcome.ParseError, Outcome($"<rss><channel><item>{item}</item></channel></rss>"));
    }

    [Fact]
    public void The_item_cap_is_per_item_not_per_feed()
    {
        var body = new string('x', (NewsFeedParser.MaxItemLength / 3) * 2);
        var item = $"<item><description>{body}</description></item>";
        Assert.Equal(3, Parse($"<rss><channel>{item}{item}{item}</channel></rss>").Items.Count);
    }

    [Fact]
    public void A_json_item_over_the_item_cap_or_a_feed_over_the_token_cap_fails()
    {
        var big = new string('x', NewsFeedParser.MaxItemLength);
        Assert.Equal(NewsFeedParseOutcome.ParseError, Outcome($$"""{"version":"https://jsonfeed.org/version/1","items":[{"id":"a","title":"{{big}}"}]}"""));

        var tokens = string.Concat(Enumerable.Repeat("0,", NewsFeedParser.MaxJsonTokens));
        Assert.Equal(NewsFeedParseOutcome.ParseError, Outcome($$"""{"version":"https://jsonfeed.org/version/1","x":[{{tokens}}0],"items":[]}"""));
    }

    /// <summary>Every item's source repeats the root's namespaces, so many small items could keep gigabytes.</summary>
    [Fact]
    public void Sources_past_the_total_are_not_kept()
    {
        var items = string.Concat(Enumerable.Repeat("<item><title>t</title></item>", 250));
        var feed = Parse($"<rss xmlns:a=\"urn:{new string('x', 512 * 1024)}\"><channel>{items}</channel></rss>");

        Assert.Equal(250, feed.Items.Count);
        Assert.InRange(feed.Items.Sum(i => (long)(i.Source?.Length ?? 0)), 1, NewsFeedParser.MaxDerivedLength(0));
        Assert.Contains(feed.Items, i => i.SourceTooLarge);
    }

    /// <summary>461 bytes compressed: the root's namespace is written again on each of the children.</summary>
    [Fact]
    public void Xhtml_that_repeats_a_long_namespace_is_too_large_not_gigabytes()
    {
        var children = string.Concat(Enumerable.Repeat("<a:x/>", 30_000));
        var content = Assert.Single(Parse(AtomXhtml(children, $"xmlns:a=\"urn:{new string('n', 100_000)}\"")).Items).Content!;

        Assert.Equal(NewsHtmlPrescan.MaxFragmentBytes + 1, content.Value.Length);
        Assert.Equal(NewsHtmlRefusal.TooLarge, NewsHtmlPrescan.Check(content.Value));
    }

    [Fact]
    public void Xhtml_kept_across_a_small_feed_is_bounded()
    {
        var children = string.Concat(Enumerable.Repeat("<a:x></a:x>", 1_000));
        var entry = $"<entry><content type=\"xhtml\"><div xmlns=\"http://www.w3.org/1999/xhtml\">{children}</div></content></entry>";
        var feed = Parse($"<feed xmlns=\"http://www.w3.org/2005/Atom\" xmlns:a=\"urn:{new string('n', 1_000)}\">{string.Concat(Enumerable.Repeat(entry, 50))}</feed>");

        Assert.Equal(50, feed.Items.Count);
        Assert.InRange(feed.Items.Sum(i => (long)i.Content!.Value.Length), 1, NewsFeedParser.MaxDerivedLength(0) + (2 * (NewsHtmlPrescan.MaxFragmentBytes + 1)));
        Assert.Equal(NewsHtmlRefusal.None, NewsHtmlPrescan.Check(feed.Items[0].Content!.Value));
        Assert.True(feed.Items[^1].Content!.TooLarge);
        Assert.Equal(NewsBodyOmittedReason.TooLarge, NewsItemNormalizer.Normalize(feed.Items[^1]).BodyOmittedReason);
    }

    [Theory]
    [InlineData("<p title=\"a>b\">x &amp; y</p> tail", "<p title=\"a&gt;b\">x &amp; y</p> tail")]
    [InlineData("", "")]
    public void Xhtml_content_is_the_markup_inside_the_div(string inner, string expected) =>
        Assert.Equal(expected, Assert.Single(Parse(AtomXhtml(inner)).Items).Content!.Value);

    [Fact]
    public void Too_many_distinct_names_fail_the_feed()
    {
        static string Names(int count) => string.Concat(Enumerable.Range(0, count).Select(i => $"<n{i}/>"));
        Assert.Equal(NewsFeedParseOutcome.Ok, Outcome($"<rss><channel>{Names(NewsFeedParser.MaxDistinctNames - 100)}</channel></rss>"));
        Assert.Equal(NewsFeedParseOutcome.ParseError, Outcome($"<rss><channel>{Names(NewsFeedParser.MaxDistinctNames)}</channel></rss>"));
        Assert.Equal(NewsFeedParseOutcome.ParseError, Outcome($"<rss xmlns:a=\"{new string('n', NewsFeedParser.MaxNameCharacters)}\"><channel/></rss>"));
    }

    [Fact]
    public void Too_many_namespaces_in_scope_fail_the_feed()
    {
        static string Declare(int from, int count) => string.Concat(Enumerable.Range(from, count).Select(i => $" xmlns:n{i}=\"urn:x\""));
        const int half = NewsFeedParser.MaxNamespacesInScope / 2;
        static string Feed(int root, string item) => $"<rss{Declare(0, root)}><channel><item>{item}</item></channel></rss>";

        Assert.Equal(NewsFeedParseOutcome.Ok, Outcome(Feed(half, $"<a{Declare(half, half)}/>")));
        Assert.Equal(NewsFeedParseOutcome.ParseError, Outcome(Feed(half, $"<a{Declare(half, half)}><b xmlns:last=\"urn:x\"/></a>")));

        // Siblings are not nested, so their declarations do not add up.
        Assert.Equal(NewsFeedParseOutcome.Ok, Outcome(Feed(0, string.Concat(Enumerable.Repeat($"<a{Declare(0, half)}><b/></a>", 10)))));
    }

    [Fact]
    public void A_json_feed_that_grows_past_the_caps_when_decoded_fails()
    {
        var big = new string('x', NewsFeedParser.MaxItemLength + 1);
        Assert.Equal(NewsFeedParseOutcome.ParseError, Outcome($$"""{"version":"https://jsonfeed.org/version/1","title":"{{big}}","items":[]}"""));

        // Each invalid byte becomes a three-byte character: under the cap as received, over it as UTF-8.
        var invalid = new byte[(int)(NewsBodyReader.MaxFeedBodyBytes / 5 * 2)];
        Array.Fill(invalid, (byte)0xFF);
        invalid[0] = (byte)'{';
        Assert.Equal(NewsFeedParseOutcome.ParseError, NewsFeedParser.Parse(invalid, FeedUrl).Outcome);
    }

    [Fact]
    public void Images_past_the_normalisers_cap_are_not_collected()
    {
        static string Thumbnails(int count) => string.Concat(Enumerable.Range(0, count).Select(i => $"<media:thumbnail url=\"https://a.example/{i}\"/>"));
        var feed = Parse($"<rss xmlns:media=\"http://search.yahoo.com/mrss/\"><channel><item>{Thumbnails(NewsItemNormalizer.MaxImageReferences + 5)}</item></channel></rss>");

        var images = Assert.Single(feed.Items).Images;
        Assert.Equal(NewsItemNormalizer.MaxImageReferences, images.Count);
        Assert.Equal("https://a.example/0", images[0].SourceUrl);
    }

    /// <summary>Quadratic code takes minutes on this; the bound is generous so that only that fails it.</summary>
    [Fact]
    public void Repeated_syndication_fields_parse_in_linear_time_and_the_first_counts()
    {
        var repeated = string.Concat(Enumerable.Repeat("<sy:updateFrequency>7</sy:updateFrequency>", 100_000));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var feed = Parse($"<rss xmlns:sy=\"http://purl.org/rss/1.0/modules/syndication/\"><channel><sy:updateFrequency>2</sy:updateFrequency>{repeated}<sy:updatePeriod>daily</sy:updatePeriod></channel></rss>");

        Assert.Equal(720, feed.TtlMinutes);
        Assert.InRange(watch.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(30));
    }

    /// <summary>None of these may throw: an exception is a crash of the job, not of the feed.</summary>
    [Theory]
    [InlineData("<rss><channel><item><title>a&#x1;b</title></item></channel></rss>", "ab")]
    [InlineData("<feed xmlns=\"http://www.w3.org/2005/Atom\"><entry><title type=\"xhtml\">a&#x1;b</title></entry></feed>", "ab")]
    [InlineData("{\"version\":\"https://jsonfeed.org/version/1.1\",\"items\":[{\"id\":\"1\",\"title\":\"a\\u0001b\"}]}", "ab")]
    [InlineData("{\"version\":\"https://jsonfeed.org/version/1.1\",\"items\":[{\"id\":\"1\",\"title\":\"cut \\ud83d\"}]}", "")]
    public void A_character_xml_or_json_forbids_does_not_lose_the_item(string body, string title) =>
        Assert.Equal(title, NewsItemNormalizer.Normalize(Assert.Single(Parse(body).Items)).Title);

    [Fact]
    public void A_forbidden_character_in_a_podcast_channel_field_does_not_throw()
    {
        var feed = Parse("<rss xmlns:itunes=\"http://www.itunes.com/dtds/podcast-1.0.dtd\"><channel><itunes:author>a&#xFFFE;b</itunes:author></channel></rss>");
        Assert.Equal("ab", Odyssey.Core.Internet.News.Podcasts.PodcastFields.NormalizeFeed(feed.Podcast)!.Author);
    }

    /// <summary>Unescaped, the reader refuses it.</summary>
    [Fact]
    public void A_raw_control_character_fails_the_xml_feed() =>
        Assert.Equal(NewsFeedParseOutcome.ParseError, Outcome("<rss><channel><item><title>a\u0001b</title></item></channel></rss>"));

    [Theory]
    [InlineData("<rss><channel><item><title>&#xD83D;</title></item></channel></rss>")]
    [InlineData("<rss><channel><item><title x=\"&#xD83D;\">a</title></item></channel></rss>")]
    [InlineData("{\"version\":\"https://jsonfeed.org/version/1.1\",\"items\":[{\"id\":\"1\",\"\\ud83d\":\"\\ud83d\"}]}")]
    public void A_lone_surrogate_never_throws(string body)
    {
        foreach (var item in NewsFeedParser.Parse(Encoding.UTF8.GetBytes(body), FeedUrl).Feed?.Items ?? [])
        {
            NewsItemNormalizer.Normalize(item);
        }
    }

    [Theory]
    [InlineData("<feed xmlns=\"http://www.w3.org/2005/Atom\"><author><name>{0}</name></author><entry/></feed>")]
    [InlineData("{{\"version\":\"https://jsonfeed.org/version/1.1\",\"authors\":[{{\"name\":\"{0}\"}}],\"items\":[{{}}]}}")]
    public void A_long_feed_author_is_cut_once_for_every_item(string format)
    {
        var author = Assert.Single(Parse(string.Format(System.Globalization.CultureInfo.InvariantCulture, format, new string('x', 100_000))).Items).Author!;
        Assert.Equal(NewsLimits.MaxAuthorLength, NewsText.CodePointLength(author));
    }

    [Fact]
    public void Whitespace_before_the_xml_declaration_is_skipped() =>
        Assert.Equal("t", Parse("\r\n  <?xml version=\"1.0\"?><rss><channel><title>t</title></channel></rss>").Title);

    private static string AtomXhtml(string inner, string rootAttributes = "") =>
        $"<feed xmlns=\"http://www.w3.org/2005/Atom\" {rootAttributes}><entry><content type=\"xhtml\"><div xmlns=\"http://www.w3.org/1999/xhtml\">{inner}</div></content></entry></feed>";

    // ── AC 32: decoding ─────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void AC32_a_windows_1252_feed_decodes()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var body = Encoding.GetEncoding(1252).GetBytes("<?xml version=\"1.0\" encoding=\"windows-1252\"?><rss><channel><title>Café – €5</title></channel></rss>");

        var feed = NewsFeedParser.Parse(body, FeedUrl).Feed!;
        Assert.Equal("Café – €5", feed.Title);
    }

    [Fact]
    public void Byte_order_marks_decide_the_encoding()
    {
        var utf16 = new UnicodeEncoding(false, true).GetPreamble().Concat(Encoding.Unicode.GetBytes("<rss><channel><title>æøå</title></channel></rss>")).ToArray();
        Assert.Equal("æøå", NewsFeedParser.Parse(utf16, FeedUrl).Feed!.Title);

        var utf8 = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes("{\"version\":\"https://jsonfeed.org/version/1.1\",\"title\":\"bom\"}")).ToArray();
        Assert.Equal("bom", NewsFeedParser.Parse(utf8, FeedUrl).Feed!.Title);
    }

    // ── Item limits (§3.4 step 4) ───────────────────────────────────────────────────────────────────────

    [Fact]
    public void At_most_MaxItemsRead_items_are_read_and_the_newest_by_date_up_to_the_setting_are_kept()
    {
        var start = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var count = NewsFeedParser.MaxItemsRead + 100;
        var items = string.Concat(Enumerable.Range(0, count).Select(i =>
            $"<item><guid>g{i}</guid><pubDate>{start.AddHours(i % 2 == 0 ? i : -i):R}</pubDate></item>"));
        var feed = NewsFeedParser.Parse(Encoding.UTF8.GetBytes($"<rss><channel>{items}</channel></rss>"), FeedUrl, null, 200).Feed!;

        Assert.Equal(NewsFeedParser.MaxItemsRead, feed.ItemsRead);
        Assert.True(feed.ItemLimitReached);
        Assert.Equal(200, feed.Items.Count);
        Assert.Equal($"g{NewsFeedParser.MaxItemsRead - 2}", feed.Items[0].Guid);
        Assert.True(feed.Items.Zip(feed.Items.Skip(1)).All(p => p.First.PublishedAt >= p.Second.PublishedAt));
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(3, 3)]
    [InlineData(int.MaxValue, 5)]
    public void The_kept_count_is_clamped_to_at_least_one_and_never_above_the_items_read(int maxItemsKept, int expected)
    {
        var items = string.Concat(Enumerable.Range(0, 5).Select(i => $"<item><guid>g{i}</guid></item>"));
        var feed = NewsFeedParser.Parse(Encoding.UTF8.GetBytes($"<rss><channel>{items}</channel></rss>"), FeedUrl, null, maxItemsKept).Feed!;

        Assert.Equal(expected, feed.Items.Count);
    }

    [Fact]
    public void By_default_every_item_read_is_kept()
    {
        Assert.Equal(NewsFeedParser.MaxItemsRead, SystemSettingsDefaults.NewsFeedMaxItemsPerFetch);
        Assert.Equal(NewsFeedParser.MaxItemsRead, SystemSettingsBounds.NewsFeedMaxItemsPerFetchMax);
    }

    [Fact]
    public void Undated_items_rank_after_dated_ones_in_document_order()
    {
        var feed = Parse("<rss><channel><item><guid>u1</guid></item><item><guid>d</guid><pubDate>Mon, 02 Nov 2026 00:00:00 GMT</pubDate></item><item><guid>u2</guid></item></channel></rss>");
        Assert.Equal(["d", "u1", "u2"], feed.Items.Select(i => i.Guid));
    }

    // ── Dates ────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("Mon, 16 Nov 2026 09:30:00 GMT", "2026-11-16T09:30:00Z")]
    [InlineData("16 Nov 2026 09:30 +0100", "2026-11-16T08:30:00Z")]
    [InlineData("Monday, 16 November 2026 09:30:00 EST", "2026-11-16T14:30:00Z")]
    [InlineData("Mon, 16 Nov 26 09:30:00 PDT", "2026-11-16T16:30:00Z")]
    [InlineData("Mon, 16 Nov 2026 09:30:00 +01:00", "2026-11-16T08:30:00Z")]
    [InlineData("2026-11-16T09:30:00Z", "2026-11-16T09:30:00Z")]
    [InlineData("2026-11-16T10:30:00.123+01:00", "2026-11-16T09:30:00.123Z")]
    [InlineData("2026-11-16", "2026-11-16T00:00:00Z")]
    public void Dates_parse_tolerantly(string input, string expected) =>
        Assert.Equal(DateTimeOffset.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), NewsDates.Parse(input));

    [Theory]
    [InlineData("yesterday")]
    [InlineData("Mon, 31 Feb 2026 09:30:00 GMT")]
    [InlineData("")]
    [InlineData(null)]
    public void Unparseable_dates_are_null(string? input) => Assert.Null(NewsDates.Parse(input));

    // ── The entity pre-pass ──────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void The_prepass_keeps_xml_entities_and_numeric_references_and_escapes_the_rest()
    {
        Assert.Equal("&amp;&lt;&gt;&quot;&apos;&#169;&#xA9;&#xA0;&amp;nope;&amp; x", NewsEntityPrepass.Apply("&amp;&lt;&gt;&quot;&apos;&#169;&#xA9;&nbsp;&nope;& x"));
    }

    [Fact]
    public void The_prepass_leaves_comments_cdata_pis_and_the_doctype_verbatim()
    {
        const string xml = "<!DOCTYPE x [<!ENTITY a \"&b;\">]><!-- &nbsp; --><![CDATA[&nbsp;]]><?pi &nbsp;?><x a=\"&nbsp;\">&nbsp;</x>";
        Assert.Equal("<!DOCTYPE x [<!ENTITY a \"&b;\">]><!-- &nbsp; --><![CDATA[&nbsp;]]><?pi &nbsp;?><x a=\"&#xA0;\">&#xA0;</x>", NewsEntityPrepass.Apply(xml));
    }
}
