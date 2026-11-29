using Odyssey.Core.Internet.News.Extraction;
using Odyssey.Core.Internet.News.Html;
using Odyssey.Dtos;
using Xunit;

namespace Odyssey.Core.Tests.Internet.Extraction;

/// <summary>
/// The main-content extractor (issue #605 §3 component 5, §7.7): the container it picks over page chrome, the dropped
/// raw-text content, the page language and title, the images inside the container, and the refusals before and after
/// AngleSharp.
/// </summary>
public sealed class NewsArticleExtractorTests
{
    private static readonly Uri PageUrl = new("https://news.example.com/2026/11/story.html");

    private static readonly string Paragraph1 =
        "The council met on Tuesday evening to discuss the new harbour plan, which has divided residents, shop owners and the ferry operator for more than a year.";

    private static readonly string Paragraph2 =
        "After four hours of debate, the members voted to send the plan back for another round of hearings, with a final decision expected early next spring.";

    private static string Page(string body, string lang = "nb-NO", string title = "Harbour plan sent back") => $$"""
        <!DOCTYPE html>
        <html lang="{{lang}}"><head><meta charset="utf-8"><title>{{title}}</title>
        <style>body { font-family: serif; } .STYLETEXT { }</style>
        <script>window.SCRIPTTEXT = "<p>not text</p>";</script></head>
        <body>{{body}}</body></html>
        """;

    private static string Chrome(string article) => $"""
        <header><a href="/">News front page</a> — Site header with a long strapline that should never be in the copy.</header>
        <nav><ul><li><a href="/politics">Politics section, local and national, every story we publish</a></li>
        <li><a href="/sport">Sport section, every match report, every transfer rumour, every result</a></li></ul></nav>
        {article}
        <aside><p>Sidebar: read our other stories about the harbour, the ferry, the council and the weather this week.</p>
        <img src="/img/sidebar.jpg" alt="Sidebar"></aside>
        <footer><p>Copyright Example News, all rights reserved, reproduction of this content is prohibited.</p></footer>
        """;

    [Fact]
    public void The_article_element_wins_over_navigation_sidebars_and_footers()
    {
        var html = Page(Chrome($"""
            <article><h1>Harbour plan sent back</h1>
            <p>{Paragraph1}</p>
            <figure><img src="/img/harbour.jpg" alt=" The  harbour " width="640" height="480"><figcaption>The harbour.</figcaption></figure>
            <p>{Paragraph2}</p>
            <script>document.write("INLINESCRIPT")</script><noscript>NOSCRIPTTEXT</noscript>
            </article>
            """));

        var page = NewsArticleExtractor.Extract(html, PageUrl);

        Assert.Equal(NewsPageRefusal.None, page.Refusal);
        Assert.Contains(Paragraph1, page.Text);
        Assert.Contains(Paragraph2, page.Text);
        Assert.True(page.Text.IndexOf(Paragraph1, StringComparison.Ordinal) < page.Text.IndexOf(Paragraph2, StringComparison.Ordinal));
        foreach (var unwanted in new[] { "Site header", "Politics section", "Sidebar", "Copyright", "SCRIPTTEXT", "STYLETEXT", "INLINESCRIPT", "NOSCRIPTTEXT", "not text" })
        {
            Assert.DoesNotContain(unwanted, page.Text);
        }

        var image = Assert.Single(page.Images);
        Assert.Equal("https://news.example.com/img/harbour.jpg", image.SourceUrl);
        Assert.Equal("The harbour", image.AltText);
        Assert.Equal((640, 480), (image.Width, image.Height));
        Assert.Equal("nb-NO", page.Language);
        Assert.Equal("Harbour plan sent back", page.Title);
    }

    [Fact]
    public void Without_an_article_element_the_best_scored_block_wins_and_hinted_chrome_is_removed()
    {
        var html = Page($"""
            <div id="page">
              <div class="sidebar-widget"><p>{Paragraph2} Sidebar copy repeated, a long one, with commas, many, many commas.</p></div>
              <div class="story-body">
                <p>{Paragraph1}</p>
                <p>{Paragraph2}</p>
                <img src="https://cdn.example.net/photo.png">
                <div class="share-buttons"><p>Share this story on every network you know, please, now, today, always.</p></div>
              </div>
              <div class="links"><p><a href="/a">A long list of links to other stories that is mostly anchor text only</a></p></div>
            </div>
            """);

        var page = NewsArticleExtractor.Extract(html, PageUrl);

        Assert.Equal(NewsPageRefusal.None, page.Refusal);
        Assert.Contains(Paragraph1, page.Text);
        Assert.DoesNotContain("Sidebar copy", page.Text);
        Assert.DoesNotContain("Share this story", page.Text);
        Assert.DoesNotContain("A long list of links", page.Text);
        Assert.Equal("https://cdn.example.net/photo.png", Assert.Single(page.Images).SourceUrl);
    }

    [Fact]
    public void A_hint_that_names_the_article_or_content_is_not_chrome()
    {
        var html = Page($"""<div class="article-share-wrapper"><p>{Paragraph1}</p><p>{Paragraph2}</p></div>""");

        var page = NewsArticleExtractor.Extract(html, PageUrl);

        Assert.Contains(Paragraph1, page.Text);
    }

    [Fact]
    public void Two_substantial_articles_fall_back_to_scoring()
    {
        var html = Page($"""
            <main><article><p>{Paragraph1}</p><p>{Paragraph1}</p></article><article><p>{Paragraph2}</p><p>{Paragraph2}</p></article></main>
            """);

        var page = NewsArticleExtractor.Extract(html, PageUrl);

        Assert.Equal(NewsPageRefusal.None, page.Refusal);
        Assert.False(string.IsNullOrEmpty(page.Text));
    }

    [Fact]
    public void Images_in_the_container_are_absolute_deduplicated_and_in_document_order()
    {
        var html = Page($"""
            <article><p>{Paragraph1}</p>
            <img src="b.jpg"><img src="/img/a.jpg"><img src="https://news.example.com/2026/11/b.jpg"><img src="javascript:alert(1)">
            <img src="data:image/png;base64,AAAA"><p>{Paragraph2}</p></article>
            """);

        var page = NewsArticleExtractor.Extract(html, PageUrl);

        Assert.Equal(["https://news.example.com/2026/11/b.jpg", "https://news.example.com/img/a.jpg"], page.Images.Select(i => i.SourceUrl));
    }

    [Fact]
    public void A_missing_or_unusable_lang_is_null_and_an_empty_page_yields_empty_text()
    {
        var page = NewsArticleExtractor.Extract("<html lang=\"en us!\"><body></body></html>", PageUrl);

        Assert.Equal(NewsPageRefusal.None, page.Refusal);
        Assert.Null(page.Language);
        Assert.Null(page.Title);
        Assert.Equal(string.Empty, page.Text);
        Assert.Empty(page.Images);
    }

    [Fact]
    public void A_page_over_two_mebibytes_after_the_prepass_is_too_large()
    {
        var html = Page("<article><p>" + new string('a', NewsHtmlPrescan.MaxFragmentBytes + 1) + "</p></article>");

        Assert.Equal(NewsPageRefusal.TooLarge, NewsArticleExtractor.Extract(html, PageUrl).Refusal);
    }

    [Fact]
    public void The_ceiling_is_measured_in_utf8_bytes()
    {
        // Under the cap in UTF-16 chars, over it in UTF-8 bytes (three bytes each).
        var html = Page("<article><p>" + new string('€', (NewsHtmlPrescan.MaxFragmentBytes / 3) + 10) + "</p></article>");

        Assert.True(html.Length < NewsHtmlPrescan.MaxFragmentBytes);
        Assert.Equal(NewsPageRefusal.TooLarge, NewsArticleExtractor.Extract(html, PageUrl).Refusal);
    }

    [Fact]
    public void A_page_that_is_large_only_because_of_scripts_is_measured_after_the_prepass()
    {
        var script = "<script>" + new string('x', 3 * 1024 * 1024) + "</script>";
        var html = Page($"{script}<article><p>{Paragraph1}</p><p>{Paragraph2}</p></article>");

        var page = NewsArticleExtractor.Extract(html, PageUrl);

        Assert.Equal(NewsPageRefusal.None, page.Refusal);
        Assert.Contains(Paragraph1, page.Text);
    }

    [Fact]
    public void Nesting_beyond_the_cap_is_too_complex()
    {
        var depth = NewsLimits.MaxHtmlDepth + 10;
        var html = "<html><body>" + string.Concat(Enumerable.Repeat("<div>", depth)) + Paragraph1
            + string.Concat(Enumerable.Repeat("</div>", depth)) + "</body></html>";

        Assert.Equal(NewsPageRefusal.TooComplex, NewsArticleExtractor.Extract(html, PageUrl).Refusal);
    }

    [Fact]
    public void A_refused_extraction_carries_no_text_images_language_or_title()
    {
        var refused = NewsPageExtraction.Refused(NewsPageRefusal.TooLarge);

        Assert.Equal((string.Empty, 0, null, null), (refused.Text, refused.Images.Count, refused.Language, refused.Title));
    }

    [Fact]
    public void Null_arguments_are_refused()
    {
        Assert.Throws<ArgumentNullException>(() => NewsArticleExtractor.Extract(null!, PageUrl));
        Assert.Throws<ArgumentNullException>(() => NewsArticleExtractor.Extract("<p>x</p>", null!));
    }
}
