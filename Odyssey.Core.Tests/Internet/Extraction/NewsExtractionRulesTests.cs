using Odyssey.Context;
using Odyssey.Core.Internet.News;
using Odyssey.Core.Internet.News.Extraction;
using Odyssey.Core.Internet.News.Fetching;
using Odyssey.Core.Recipes.Import;
using Odyssey.Dtos.Internet;
using Odyssey.Testing;
using Xunit;

namespace Odyssey.Core.Tests.Internet.Extraction;

/// <summary>
/// The extraction's derived rules and timing (issue #605 §3 <i>Timing</i>, §4.2, §5.2, §9): the fetchable link, the
/// throttle key, auto eligibility, staleness, the summary block, the failure-code mapping and the lease arithmetic.
/// </summary>
[Trait("Category", "SourceLint")]
public sealed class NewsExtractionRulesTests
{
    private static readonly DateTime Now = new(2026, 11, 29, 10, 0, 0, DateTimeKind.Utc);

    private static NewsFeed Feed(NewsExtractionMode mode = NewsExtractionMode.Auto, int threshold = 500) => new()
    {
        NewsFeedId = Guid.NewGuid(),
        Url = "https://news.example.com/rss",
        ExtractionMode = mode,
        ExtractionThresholdChars = threshold,
    };

    private static NewsArticle Article(string? link = "https://news.example.com/a-1", int bodyLength = 100) => new()
    {
        NewsArticleId = Guid.NewGuid(),
        Link = link,
        LinkKeyHash = NewsUrlKey.LinkKey(link) is { } key ? NewsUrlKey.Hash(key) : null,
        ContentHash = [1, 2, 3],
        BodyLength = bodyLength,
    };

    private static NewsArticleExtraction Copy(NewsArticle article) => new()
    {
        NewsArticleExtractionId = Guid.NewGuid(),
        NewsArticleId = article.NewsArticleId,
        Method = NewsExtractionMethod.Standard,
        Status = NewsExtractionStatus.Succeeded,
        RequestedAtUtc = Now,
        CompletedAtUtc = Now,
        CopyExtractedAtUtc = Now,
        CopyTextLength = 900,
        CopySourceContentHash = [.. article.ContentHash],
        CopySourceLinkKeyHash = article.LinkKeyHash is null ? null : [.. article.LinkKeyHash],
    };

    // ── FetchableLink, HostKeyOf ─────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("https://news.example.com/a-1")]
    [InlineData("http://news.example.com/a-1?x=1")]
    public void A_web_link_is_fetchable(string link)
    {
        Assert.Equal(new Uri(link), NewsExtractionRules.FetchableLink(link));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("/relative/path")]
    [InlineData("ftp://news.example.com/a")]
    [InlineData("javascript:alert(1)")]
    [InlineData("mailto:editor@example.com")]
    [InlineData("file:///etc/passwd")]
    public void Anything_else_is_not(string? link)
    {
        Assert.Null(NewsExtractionRules.FetchableLink(link));
    }

    [Fact]
    public void The_host_key_is_the_throttle_key_of_the_canonical_host()
    {
        var link = new Uri("https://News.Example.COM/a-1");

        Assert.Equal(NewsHostThrottleGate.KeyOf("news.example.com"), NewsExtractionRules.HostKeyOf(link));
        Assert.Equal(NewsExtractionRules.HostKeyOf(new Uri("https://news.example.com/other")), NewsExtractionRules.HostKeyOf(link));
        Assert.NotEqual(NewsExtractionRules.HostKeyOf(new Uri("https://cdn.example.com/a-1")), NewsExtractionRules.HostKeyOf(link));
    }

    // ── AutoEligible ─────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Auto_eligible_needs_auto_mode_a_link_a_short_body_and_no_earlier_row()
    {
        var article = Article(bodyLength: 100);

        Assert.True(NewsExtractionRules.AutoEligible(Feed(), article, standard: null));
        Assert.False(NewsExtractionRules.AutoEligible(Feed(NewsExtractionMode.Manual), article, null));
        Assert.False(NewsExtractionRules.AutoEligible(Feed(NewsExtractionMode.Off), article, null));
        Assert.False(NewsExtractionRules.AutoEligible(Feed(), Article(link: null), null));
        Assert.False(NewsExtractionRules.AutoEligible(Feed(), Article(link: "ftp://x.example.com/a"), null));
        Assert.False(NewsExtractionRules.AutoEligible(Feed(threshold: 100), article, null));
        Assert.True(NewsExtractionRules.AutoEligible(Feed(threshold: 101), article, null));
        // Auto runs once: any earlier row, whatever its outcome, ends eligibility.
        var failed = Copy(article);
        failed.Status = NewsExtractionStatus.Failed;
        Assert.False(NewsExtractionRules.AutoEligible(Feed(), article, failed));
    }

    // ── IsStale, Block, Summary ──────────────────────────────────────────────────────────────────────

    [Fact]
    public void A_copy_is_stale_when_the_content_hash_or_the_link_key_changed()
    {
        var article = Article();
        var copy = Copy(article);
        Assert.False(NewsExtractionRules.IsStale(copy, article));

        article.ContentHash = [9, 9, 9];
        Assert.True(NewsExtractionRules.IsStale(copy, article));

        article.ContentHash = [1, 2, 3];
        article.LinkKeyHash = NewsUrlKey.Hash(NewsUrlKey.LinkKey("https://news.example.com/moved")!);
        Assert.True(NewsExtractionRules.IsStale(copy, article));

        article.LinkKeyHash = null;
        Assert.True(NewsExtractionRules.IsStale(copy, article));
    }

    [Fact]
    public void A_null_link_key_on_both_sides_is_the_same_and_a_row_without_a_copy_is_never_stale()
    {
        var article = Article(link: null);
        var copy = Copy(article);
        Assert.False(NewsExtractionRules.IsStale(copy, article));

        copy.CopyExtractedAtUtc = null;
        article.ContentHash = [7];
        Assert.False(NewsExtractionRules.IsStale(copy, article));
    }

    [Fact]
    public void The_block_reports_mode_link_eligibility_and_each_method()
    {
        var article = Article();
        var standard = Copy(article);
        standard.FailureCode = null;
        article.ContentHash = [4, 5, 6];

        var block = NewsExtractionRules.Block(Feed(NewsExtractionMode.Manual), article, standard, ai: null);

        Assert.Equal(NewsExtractionMode.Manual, block.FeedMode);
        Assert.True(block.HasLink);
        Assert.False(block.AutoEligible);
        Assert.Null(block.Ai);
        var summary = Assert.IsType<NewsArticleExtractionSummary>(block.Standard);
        Assert.Equal(NewsExtractionMethod.Standard, summary.Method);
        Assert.Equal(NewsExtractionStatus.Succeeded, summary.Status);
        Assert.True(summary.HasCopy);
        Assert.Equal(900, summary.CopyTextLength);
        Assert.True(summary.CopyIsStale);

        Assert.True(NewsExtractionRules.Block(Feed(), Article(), null, null).AutoEligible);
        Assert.False(NewsExtractionRules.Block(Feed(), Article(link: null), null, null).HasLink);
    }

    // ── FailureCodeOf ────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(NewsFeedErrorKind.Network, null, NewsExtractionFailureCodes.Network)]
    [InlineData(NewsFeedErrorKind.Timeout, null, NewsExtractionFailureCodes.Timeout)]
    [InlineData(NewsFeedErrorKind.Tls, null, NewsExtractionFailureCodes.Tls)]
    [InlineData(NewsFeedErrorKind.HttpStatus, 500, NewsExtractionFailureCodes.HttpStatus)]
    [InlineData(NewsFeedErrorKind.Gone, 410, NewsExtractionFailureCodes.Gone)]
    [InlineData(NewsFeedErrorKind.BlockedAddress, null, NewsExtractionFailureCodes.BlockedAddress)]
    [InlineData(NewsFeedErrorKind.BlockedAddress, 200, NewsExtractionFailureCodes.BlockedAddress)]
    [InlineData(NewsFeedErrorKind.BlockedAddress, 302, NewsExtractionFailureCodes.TooManyRedirects)]
    [InlineData(NewsFeedErrorKind.TooManyRedirects, 301, NewsExtractionFailureCodes.TooManyRedirects)]
    [InlineData(NewsFeedErrorKind.TooLarge, null, NewsExtractionFailureCodes.TooLarge)]
    [InlineData(NewsFeedErrorKind.Unsupported, null, NewsExtractionFailureCodes.UnsupportedEncoding)]
    [InlineData(NewsFeedErrorKind.NotAFeed, 200, NewsExtractionFailureCodes.NotHtml)]
    [InlineData(NewsFeedErrorKind.ParseError, null, NewsExtractionFailureCodes.UnsupportedEncoding)]
    [InlineData(NewsFeedErrorKind.Quarantined, null, NewsExtractionFailureCodes.Network)]
    [InlineData(NewsFeedErrorKind.None, null, NewsExtractionFailureCodes.Network)]
    [InlineData(NewsFeedErrorKind.Unknown, null, NewsExtractionFailureCodes.Network)]
    public void Each_fetch_error_maps_to_its_curated_code(NewsFeedErrorKind kind, int? status, string expected)
    {
        var result = new NewsHttpResult { Outcome = NewsHttpOutcome.Failed, ErrorKind = kind, HttpStatus = status };

        Assert.Equal(expected, NewsExtractionRules.FailureCodeOf(result));
    }

    // ── NewsExtractionTiming ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public void The_standard_lease_is_one_and_a_half_fetch_budgets_plus_two_minutes()
    {
        Assert.Equal(TimeSpan.FromSeconds(20), NewsExtractionTiming.PageFetchBudget);
        Assert.Equal(TimeSpan.FromSeconds(150), NewsExtractionTiming.StandardLease);
        Assert.Equal(NewsExtractionTiming.StandardLease, NewsExtractionTiming.Lease(NewsExtractionMethod.Standard, 120));
        Assert.Equal(NewsExtractionTiming.StandardLease, NewsExtractionTiming.Lease(NewsExtractionMethod.Standard, 9_999));
    }

    [Fact]
    public void The_ai_lease_is_eight_minutes_twenty_at_the_default_and_clamps_the_timeout()
    {
        Assert.Equal(TimeSpan.FromSeconds(500), NewsExtractionTiming.AiLease(120));
        Assert.Equal(NewsExtractionTiming.AiLease(120), NewsExtractionTiming.Lease(NewsExtractionMethod.Ai, 120));
        Assert.Equal(TimeSpan.FromSeconds(240), NewsExtractionTiming.AiTotalRequestTimeout(120));
        Assert.Equal(TimeSpan.FromSeconds(280), NewsExtractionTiming.AiTotalRequestTimeout(1_000));
        Assert.Equal(NewsExtractionTiming.AiLease(NewsExtractionTiming.MaxAiTimeoutSeconds), NewsExtractionTiming.AiLease(1_000));
        Assert.Equal(NewsExtractionTiming.AiLease(140) + TimeSpan.FromMinutes(5), NewsExtractionTiming.StaleAfter);
        Assert.Equal(TimeSpan.FromSeconds(860), NewsExtractionTiming.StaleAfter);
    }

    [Theory]
    [InlineData(30)]
    [InlineData(120)]
    [InlineData(140)]
    public void The_ai_timing_follows_the_recipe_import_formula_without_referencing_it(int timeoutSeconds)
    {
        Assert.Equal(RecipeImportJobTiming.TotalRequestTimeout(timeoutSeconds), NewsExtractionTiming.AiTotalRequestTimeout(timeoutSeconds));
        Assert.Equal(RecipeImportJobTiming.Lease(timeoutSeconds) + NewsExtractionTiming.PageFetchBudget, NewsExtractionTiming.AiLease(timeoutSeconds));
        Assert.Equal(RecipeImportJobTiming.MaxTimeoutSeconds, NewsExtractionTiming.MaxAiTimeoutSeconds);
        Assert.Equal(RecipeImportJobTiming.UnclaimedTimeout, NewsExtractionTiming.UnclaimedTimeout);
        Assert.Equal(RecipeImportJobTiming.ClaimCandidates, NewsExtractionTiming.ClaimCandidates);
        Assert.Equal(RecipeImportJobTiming.Tick, NewsExtractionTiming.Tick);
    }

    [Fact]
    public void The_timing_source_never_names_the_recipe_import()
    {
        var source = SourceTree.ReadAllText("Odyssey.Core", "Internet", "News", "Extraction", "NewsExtractionTiming.cs");

        Assert.DoesNotContain("Odyssey.Core.Recipes", source);
        Assert.DoesNotContain("RecipeImportJobTiming", source);
    }
}
