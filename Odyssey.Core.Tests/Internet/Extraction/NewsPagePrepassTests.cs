using System.Diagnostics;
using Odyssey.Core.Internet.News.Extraction;
using Xunit;

namespace Odyssey.Core.Tests.Internet.Extraction;

/// <summary>
/// The linear pre-pass (issue #605 §3 step 6): what it drops, what it keeps, the unclosed-element and comment rules, and
/// the deadline contract (<c>null</c>, never a cut page).
/// </summary>
public sealed class NewsPagePrepassTests
{
    private static readonly TimeSpan Generous = TimeSpan.FromSeconds(10);

    private static string? Strip(string html) => NewsPagePrepass.Strip(html, Generous);

    [Fact]
    public void Plain_markup_passes_through_unchanged()
    {
        const string html = "<html><body><p class=\"a\">One &amp; two</p><div>x < y</div></body></html>";
        Assert.Equal(html, Strip(html));
    }

    [Fact]
    public void Comments_are_dropped()
    {
        Assert.Equal("<p>ab</p>", Strip("<p>a<!-- hidden <script>x</script> -->b</p>"));
    }

    [Theory]
    [InlineData("script")]
    [InlineData("style")]
    [InlineData("noscript")]
    [InlineData("template")]
    [InlineData("svg")]
    public void The_dropped_elements_lose_their_tags_and_their_content(string name)
    {
        Assert.Equal("<p>before</p><p>after</p>", Strip($"<p>before</p><{name} data-x=\"1\">if (a < b) {{ '<p>no</p>' }}</{name}><p>after</p>"));
    }

    [Fact]
    public void The_element_names_match_case_insensitively_and_end_tags_may_carry_whitespace()
    {
        Assert.Equal("ab", Strip("a<SCRIPT type=\"text/javascript\">evil()</ScRiPt >b"));
        Assert.Equal("ab", Strip("a<Style>p{}</STYLE>b"));
    }

    [Fact]
    public void A_self_closing_or_attribute_free_start_tag_is_recognised()
    {
        Assert.Equal("ab", Strip("a<script/>x</script>b"));
        Assert.Equal("ab", Strip("a<script\n>x</script>b"));
    }

    [Fact]
    public void A_longer_name_with_the_same_prefix_is_kept()
    {
        Assert.Equal("<scripts>kept</scripts>", Strip("<scripts>kept</scripts>"));
        Assert.Equal("<svgx>kept</svgx>", Strip("<svgx>kept</svgx>"));
    }

    [Fact]
    public void An_end_tag_of_another_element_inside_a_raw_text_element_does_not_end_it()
    {
        Assert.Equal("ab", Strip("a<script>document.write('</div></p>')</script>b"));
    }

    [Fact]
    public void An_unclosed_raw_text_element_drops_to_the_end_of_the_input()
    {
        Assert.Equal("<p>keep</p>", Strip("<p>keep</p><script>never closed <p>lost</p>"));
        Assert.Equal("<p>keep</p>", Strip("<p>keep</p><style>p{} </sty"));
        Assert.Equal("<p>keep</p>", Strip("<p>keep</p><script>x</script"));
    }

    [Fact]
    public void An_unclosed_comment_drops_to_the_end_of_the_input()
    {
        Assert.Equal("<p>keep</p>", Strip("<p>keep</p><!-- never closed <p>lost</p>"));
    }

    [Fact]
    public void A_lone_angle_bracket_at_the_end_is_kept()
    {
        Assert.Equal("a <", Strip("a <"));
        Assert.Equal("<", Strip("<"));
        Assert.Equal(string.Empty, Strip(string.Empty));
    }

    [Fact]
    public void A_passed_deadline_returns_null_rather_than_a_cut_page()
    {
        // The deadline is polled every 1,024 steps; a page with more tags than that cannot finish inside a zero budget.
        var html = string.Concat(Enumerable.Repeat("<b>x</b>", 2_000));

        Assert.Null(NewsPagePrepass.Strip(html, TimeSpan.Zero));
    }

    [Fact]
    public void A_short_page_finishes_before_the_first_deadline_poll()
    {
        Assert.Equal("<p>x</p>", NewsPagePrepass.Strip("<p>x</p>", TimeSpan.Zero));
    }

    [Fact]
    public void Hostile_shapes_stay_linear()
    {
        // An unclosed script full of near-miss end tags, then a page of unclosed tag openers: no backtracking either way.
        var nearMisses = "<script>" + string.Concat(Enumerable.Repeat("</scrip", 300_000));
        var openers = string.Concat(Enumerable.Repeat("<<<<a", 300_000));
        var clock = Stopwatch.StartNew();

        Assert.Equal(string.Empty, Strip(nearMisses));
        Assert.Equal(openers, Strip(openers));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"Took {clock.Elapsed}.");
    }

    [Fact]
    public void A_null_page_is_refused()
    {
        Assert.Throws<ArgumentNullException>(() => NewsPagePrepass.Strip(null!, Generous));
    }

    [Theory]
    [InlineData("<script>a</scriptx>b</script>c", "c")]
    [InlineData("<svg><svgx/>x</svg>y", "y")]
    [InlineData("<style>p{}</style >z", "z")]
    public void Only_a_real_end_tag_closes_a_dropped_element(string html, string expected)
    {
        Assert.Equal(expected, Strip(html));
    }
}
