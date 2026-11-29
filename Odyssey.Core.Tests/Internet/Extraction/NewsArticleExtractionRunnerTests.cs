using System.Net;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Odyssey.Context;
using Odyssey.Core.FileStorage;
using Odyssey.Core.Ai;
using Odyssey.Core.Internet.News.Extraction;
using Odyssey.Core.Internet.News.Fetching;
using Odyssey.Dtos.Internet;
using Odyssey.Testing.News;
using Xunit;
using static Odyssey.Testing.News.NewsFeedFixtures;

namespace Odyssey.Core.Tests.Internet.Extraction;

/// <summary>
/// One extraction end to end on EF InMemory (issue #605 §3 steps 4–10, §9): the feed job ingests a short teaser, a user
/// queues the standard extraction, the queue claims it and the runner fetches the article page from the fake publisher
/// through the egress client. Covers the stored copy (text file, page images, copy stamps, storage counter), the
/// result rule, the copy swap, the content-type gate and sniff, the feed's mode and image setting, and the queue job.
/// </summary>
public sealed class NewsArticleExtractionRunnerTests : IAsyncLifetime
{
    private const string FeedUrl = "https://news.example.com/rss";
    private const string Link = "https://news.example.com/a-1";
    private const string UserId = "user-1";

    private static readonly InMemoryDatabaseRoot DatabaseRoot = new();

    private static readonly string[] Paragraphs =
    [
        "The council met on Tuesday evening to discuss the new harbour plan, which has divided residents, shop owners and the ferry operator for more than a year.",
        "After four hours of debate, the members voted to send the plan back for another round of hearings, with a final decision expected early next spring.",
        "The ferry operator said it would study the decision carefully, while residents' groups welcomed more time to put their case to the planning committee.",
    ];

    private readonly string databaseName = $"news-extraction-{Guid.NewGuid():N}";
    private readonly DirectoryInfo volume = Directory.CreateTempSubdirectory("odyssey-news-extraction-");
    private readonly Guid owner = Guid.NewGuid();
    private NewsJobHarness news = null!;
    private Guid feedId;
    private Guid articleId;

    private void UseDatabase(DbContextOptionsBuilder<OdysseyContext> options) =>
        options.UseInMemoryDatabase(databaseName, DatabaseRoot).ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning));

    public async Task InitializeAsync()
    {
        news = await NewsJobHarness.CreateAsync(UseDatabase, volume.FullName, configureServices: services =>
        {
            services.AddSingleton(new AiTransportOptions(120));
            services.AddSingleton<NewsArticleExtractionQueueJob>();
        });
        news.Server.Feed(FeedUrl, Rss(new Item("a-1", "Harbour plan", Link, "<p>Short teaser.</p>", PubDate: "Sun, 25 Oct 2026 07:00:00 GMT")));
        feedId = await news.AddFeedAsync(FeedUrl, downloadImages: true);
        await news.Job.RunOnceAsync(CancellationToken.None);
        articleId = Assert.Single(await news.ArticlesAsync(feedId)).NewsArticleId;
    }

    public async Task DisposeAsync()
    {
        await news.DisposeAsync();
        volume.Delete(recursive: true);
    }

    private static string Page(IEnumerable<string> paragraphs, string images = "", string lang = "en") => $$"""
        <!DOCTYPE html><html lang="{{lang}}"><head><title>Harbour plan</title><script>var tracking = 1;</script></head>
        <body><nav><a href="/">Home</a> <a href="/politics">Politics</a> <a href="/sport">Sport</a></nav>
        <article><h1>Harbour plan sent back</h1>{{string.Concat(paragraphs.Select(p => $"<p>{p}</p>"))}}{{images}}</article>
        <aside><p>Sidebar: more stories about the harbour, the ferry and the council this week, read them all.</p><img src="/side.jpg"></aside>
        <footer>Copyright Example News</footer></body></html>
        """;

    private static string ArticleImages =>
        """<img src="/img/one.jpg" alt="The harbour" width="800" height="600"><img src="https://cdn.example.net/two.png">""";

    private void Serve(string html, string contentType = "text/html; charset=utf-8") =>
        news.Server.Map(Link, _ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Encoding.UTF8.GetBytes(html)) };
            response.Content.Headers.TryAddWithoutValidation("Content-Type", contentType);
            return response;
        });

    private Task SetFeedAsync(Action<NewsFeed> change) =>
        news.WithContextAsync(async c =>
        {
            change(await c.NewsFeeds.SingleAsync(f => f.NewsFeedId == feedId));
            await c.SaveChangesAsync();
        });

    private async Task<Guid> RequestAsync()
    {
        await news.WithContextAsync(c => new NewsArticleExtractionService(c, news.Clock)
            .RequestStandardAsync(articleId, NewsExtractionTrigger.User, UserId, CancellationToken.None));
        return await news.WithContextAsync(c => c.NewsArticleExtractions.AsNoTracking()
            .Where(e => e.NewsArticleId == articleId && e.Method == NewsExtractionMethod.Standard)
            .Select(e => e.NewsArticleExtractionId).SingleAsync());
    }

    /// <summary>Queues, claims and runs one standard extraction, as one worker tick would.</summary>
    private async Task<(Guid Id, NewsExtractionRunResult Result)> ExtractAsync()
    {
        var id = await RequestAsync();
        await using (var scope = news.Scope())
        {
            Assert.Equal(id, await scope.ServiceProvider.GetRequiredService<NewsArticleExtractionQueue>().ClaimNextAsync(owner, CancellationToken.None));
        }

        await using var runScope = news.Scope();
        var result = await runScope.ServiceProvider.GetRequiredService<NewsArticleExtractionRunner>().RunAsync(id, owner, CancellationToken.None);
        news.Advance(TimeSpan.FromSeconds(5));
        return (id, result);
    }

    private Task<NewsArticleExtraction> RowAsync(Guid id) =>
        news.WithContextAsync(c => c.NewsArticleExtractions.AsNoTracking().SingleAsync(e => e.NewsArticleExtractionId == id));

    private Task<NewsArticle> ArticleAsync() =>
        news.WithContextAsync(c => c.NewsArticles.AsNoTracking().SingleAsync(a => a.NewsArticleId == articleId));

    private Task<List<NewsArticleFile>> ExtractedFilesAsync() =>
        news.WithContextAsync(c => c.NewsArticleFiles.AsNoTracking()
            .Where(f => f.NewsArticleId == articleId && f.Kind == NewsArticleFileKind.ExtractedText).ToListAsync());

    private Task<List<NewsArticleImage>> PageImagesAsync() =>
        news.WithContextAsync(c => c.NewsArticleImages.AsNoTracking()
            .Where(i => i.NewsArticleId == articleId && i.Origin == NewsArticleImageOrigin.ExtractedPage).OrderBy(i => i.DisplayOrder).ToListAsync());

    private Task<long> TextBytesAsync() =>
        news.WithContextAsync(c => c.NewsStorageTotals.AsNoTracking().Select(t => t.TextAndSourceBytes).SingleAsync());

    private async Task<string> ReadAsync(NewsArticleFile file)
    {
        var stored = await news.WithContextAsync(c => c.StoredObjects.AsNoTracking().SingleAsync(o => o.Id == file.StoredObjectId));
        return await File.ReadAllTextAsync(Path.Combine(volume.FullName, stored.RelativePath));
    }

    // ── Success ──────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_successful_extraction_stores_the_text_file_the_page_images_and_the_copy_stamps()
    {
        Serve(Page(Paragraphs, ArticleImages));
        var textBytesBefore = await TextBytesAsync();
        var article = await ArticleAsync();

        var (id, result) = await ExtractAsync();

        Assert.Equal(NewsExtractionRunResult.Succeeded, result);
        var row = await RowAsync(id);
        Assert.Equal(NewsExtractionStatus.Succeeded, row.Status);
        Assert.Null(row.FailureCode);
        Assert.Null(row.LeaseOwner);
        Assert.Null(row.LeaseExpiresAtUtc);
        Assert.NotNull(row.CompletedAtUtc);
        Assert.Equal(row.CompletedAtUtc, row.CopyExtractedAtUtc);
        Assert.Equal("news.example.com", row.CopyFetchedHost);
        Assert.Equal("en", row.CopyLanguage);
        Assert.Equal(article.ContentHash, row.CopySourceContentHash);
        Assert.Equal(article.LinkKeyHash, row.CopySourceLinkKeyHash);

        var file = Assert.Single(await ExtractedFilesAsync());
        Assert.Equal(id, file.NewsArticleExtractionId);
        Assert.Equal("text/plain", file.ContentType);
        var text = await ReadAsync(file);
        Assert.Equal(Encoding.UTF8.GetByteCount(text), file.SizeBytes);
        Assert.Equal(text.Length, row.CopyTextLength);
        foreach (var paragraph in Paragraphs)
        {
            Assert.Contains(paragraph, text);
        }

        Assert.DoesNotContain("Sidebar", text);
        Assert.DoesNotContain("Copyright", text);
        Assert.DoesNotContain("tracking", text);

        var images = await PageImagesAsync();
        Assert.Equal(["https://news.example.com/img/one.jpg", "https://cdn.example.net/two.png"], images.Select(i => i.SourceUrl));
        Assert.All(images, i =>
        {
            Assert.Equal(id, i.NewsArticleExtractionId);
            Assert.Equal(NewsArticleImageState.Pending, i.State);
            Assert.Null(i.Position);
            Assert.Null(i.NewsArticleFileId);
        });
        Assert.Equal([0, 1], images.Select(i => i.DisplayOrder));
        Assert.Equal(("The harbour", 800, 600), (images[0].AltText, images[0].Width, images[0].Height));

        Assert.Equal(textBytesBefore + file.SizeBytes, await TextBytesAsync());
        Assert.Equal(1, news.Server.CountFor(Link));
    }

    [Fact]
    public async Task A_second_success_replaces_the_old_copy_its_file_and_its_images()
    {
        Serve(Page(Paragraphs, ArticleImages));
        var (id, _) = await ExtractAsync();
        var oldFile = Assert.Single(await ExtractedFilesAsync());
        var oldImages = (await PageImagesAsync()).Select(i => i.NewsArticleImageId).ToList();
        var textBytesAfterFirst = await TextBytesAsync();

        const string Added = "A late amendment from the opposition, tabled at the very end of the meeting, was rejected by a narrow margin of two votes.";
        Serve(Page([.. Paragraphs, Added], """<img src="/img/three.webp">"""));
        var (secondId, result) = await ExtractAsync();

        Assert.Equal(NewsExtractionRunResult.Succeeded, result);
        Assert.Equal(id, secondId);
        var newFile = Assert.Single(await ExtractedFilesAsync());
        Assert.NotEqual(oldFile.NewsArticleFileId, newFile.NewsArticleFileId);
        Assert.NotEqual(oldFile.StoredObjectId, newFile.StoredObjectId);
        Assert.Contains(Added, await ReadAsync(newFile));

        var released = await news.WithContextAsync(c => c.StoredObjects.AsNoTracking().SingleAsync(o => o.Id == oldFile.StoredObjectId));
        Assert.Equal(StoredObjectState.PendingDelete, released.State);

        var images = await PageImagesAsync();
        Assert.Equal("https://news.example.com/img/three.webp", Assert.Single(images).SourceUrl);
        Assert.DoesNotContain(images, i => oldImages.Contains(i.NewsArticleImageId));

        Assert.Equal(textBytesAfterFirst - oldFile.SizeBytes + newFile.SizeBytes, await TextBytesAsync());
        Assert.Equal((await ReadAsync(newFile)).Length, (await RowAsync(id)).CopyTextLength);
    }

    [Fact]
    public async Task A_feed_that_does_not_download_images_stores_none()
    {
        await SetFeedAsync(f => f.DownloadImages = false);
        Serve(Page(Paragraphs, ArticleImages));

        var (_, result) = await ExtractAsync();

        Assert.Equal(NewsExtractionRunResult.Succeeded, result);
        Assert.Single(await ExtractedFilesAsync());
        Assert.Empty(await PageImagesAsync());
    }

    [Fact]
    public async Task A_charset_named_only_in_a_meta_tag_decodes_the_page()
    {
        var latin1 = Encoding.Latin1;
        var html = Page([.. Paragraphs, "Visitors ate blåbærsyltetøy on the quay while the vote was counted, late into the night, in the cold."])
            .Replace("<head>", "<head><meta charset=\"iso-8859-1\">");
        news.Server.Map(Link, _ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(latin1.GetBytes(html)) };
            response.Content.Headers.TryAddWithoutValidation("Content-Type", "text/html");
            return response;
        });

        var (_, result) = await ExtractAsync();

        Assert.Equal(NewsExtractionRunResult.Succeeded, result);
        Assert.Contains("blåbærsyltetøy", await ReadAsync(Assert.Single(await ExtractedFilesAsync())));
    }

    // ── The result rule (decision 8) ─────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Text_under_two_hundred_characters_is_no_content_and_the_previous_copy_stays()
    {
        Serve(Page(Paragraphs));
        var (id, _) = await ExtractAsync();
        var copy = await RowAsync(id);
        var file = Assert.Single(await ExtractedFilesAsync());

        Serve(Page(["Too short to be an article, really."]));
        var (_, result) = await ExtractAsync();

        Assert.Equal(NewsExtractionRunResult.WithoutCopy, result);
        var row = await RowAsync(id);
        Assert.Equal(NewsExtractionStatus.NoContent, row.Status);
        Assert.Null(row.FailureCode);
        Assert.Equal(copy.CopyExtractedAtUtc, row.CopyExtractedAtUtc);
        Assert.Equal(copy.CopyTextLength, row.CopyTextLength);
        Assert.Equal(file.NewsArticleFileId, Assert.Single(await ExtractedFilesAsync()).NewsArticleFileId);
    }

    [Fact]
    public async Task Text_no_longer_than_the_feed_body_is_shorter_than_feed_and_stores_nothing()
    {
        await news.WithContextAsync(async c =>
        {
            (await c.NewsArticles.SingleAsync(a => a.NewsArticleId == articleId)).BodyLength = 100_000;
            await c.SaveChangesAsync();
        });
        Serve(Page(Paragraphs, ArticleImages));
        var textBytes = await TextBytesAsync();

        var (id, result) = await ExtractAsync();

        Assert.Equal(NewsExtractionRunResult.WithoutCopy, result);
        var row = await RowAsync(id);
        Assert.Equal(NewsExtractionStatus.ShorterThanFeed, row.Status);
        Assert.Null(row.CopyExtractedAtUtc);
        Assert.Empty(await ExtractedFilesAsync());
        Assert.Empty(await PageImagesAsync());
        Assert.Equal(textBytes, await TextBytesAsync());
    }

    [Fact]
    public async Task Text_exactly_as_long_as_the_feed_body_is_shorter_than_feed()
    {
        Serve(Page(Paragraphs));
        var (id, _) = await ExtractAsync();
        var length = (await RowAsync(id)).CopyTextLength!.Value;
        await news.WithContextAsync(async c =>
        {
            (await c.NewsArticles.SingleAsync(a => a.NewsArticleId == articleId)).BodyLength = length;
            await c.SaveChangesAsync();
        });

        var (_, result) = await ExtractAsync();

        Assert.Equal(NewsExtractionRunResult.WithoutCopy, result);
        Assert.Equal(NewsExtractionStatus.ShorterThanFeed, (await RowAsync(id)).Status);
    }

    // ── Failures ─────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("application/pdf")]
    [InlineData("application/json")]
    [InlineData("image/png")]
    public async Task A_response_that_is_not_a_web_page_fails_not_html(string contentType)
    {
        Serve(Page(Paragraphs), contentType);

        var (id, result) = await ExtractAsync();

        Assert.Equal(NewsExtractionRunResult.Failed, result);
        var row = await RowAsync(id);
        Assert.Equal(NewsExtractionStatus.Failed, row.Status);
        Assert.Equal(NewsExtractionFailureCodes.NotHtml, row.FailureCode);
        Assert.Empty(await ExtractedFilesAsync());
    }

    [Fact]
    public async Task An_html_label_on_a_body_that_is_not_markup_fails_not_html()
    {
        Serve("{\"title\": \"Harbour plan\", \"body\": \"" + string.Concat(Paragraphs) + "\"}");

        var (id, _) = await ExtractAsync();

        Assert.Equal(NewsExtractionFailureCodes.NotHtml, (await RowAsync(id)).FailureCode);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, NewsExtractionFailureCodes.HttpStatus)]
    [InlineData(HttpStatusCode.NotFound, NewsExtractionFailureCodes.HttpStatus)]
    [InlineData(HttpStatusCode.Gone, NewsExtractionFailureCodes.Gone)]
    public async Task A_failed_fetch_maps_to_its_code(HttpStatusCode status, string code)
    {
        news.Server.Status(Link, status);

        var (id, result) = await ExtractAsync();

        Assert.Equal(NewsExtractionRunResult.Failed, result);
        Assert.Equal(code, (await RowAsync(id)).FailureCode);
    }

    [Fact]
    public async Task A_feed_switched_off_after_the_request_fails_off_without_a_fetch()
    {
        Serve(Page(Paragraphs));
        var id = await RequestAsync();
        await SetFeedAsync(f => f.ExtractionMode = NewsExtractionMode.Off);
        await using (var scope = news.Scope())
        {
            Assert.Equal(id, await scope.ServiceProvider.GetRequiredService<NewsArticleExtractionQueue>().ClaimNextAsync(owner, CancellationToken.None));
        }

        await using var runScope = news.Scope();
        var result = await runScope.ServiceProvider.GetRequiredService<NewsArticleExtractionRunner>().RunAsync(id, owner, CancellationToken.None);

        Assert.Equal(NewsExtractionRunResult.Failed, result);
        var row = await RowAsync(id);
        Assert.Equal(NewsExtractionStatus.Failed, row.Status);
        Assert.Equal(NewsExtractionFailureCodes.Off, row.FailureCode);
        Assert.Equal(0, news.Server.CountFor(Link));
    }

    [Fact]
    public async Task A_feed_pending_deletion_ends_the_row_interrupted()
    {
        Serve(Page(Paragraphs));
        var id = await RequestAsync();
        await SetFeedAsync(f => f.DeletionRequestedAtUtc = news.Clock.GetUtcNow().UtcDateTime);
        await using (var scope = news.Scope())
        {
            await scope.ServiceProvider.GetRequiredService<NewsArticleExtractionQueue>().ClaimNextAsync(owner, CancellationToken.None);
        }

        await using var runScope = news.Scope();
        Assert.Equal(NewsExtractionRunResult.Failed,
            await runScope.ServiceProvider.GetRequiredService<NewsArticleExtractionRunner>().RunAsync(id, owner, CancellationToken.None));
        Assert.Equal(NewsExtractionFailureCodes.Interrupted, (await RowAsync(id)).FailureCode);
        Assert.Equal(0, news.Server.CountFor(Link));
    }

    [Fact]
    public async Task A_reached_text_quota_fails_quota_reached_and_writes_nothing()
    {
        await news.WithContextAsync(async c =>
        {
            (await c.NewsStorageTotals.SingleAsync()).TextAndSourceBytes = long.MaxValue / 2;
            await c.SaveChangesAsync();
        });
        Serve(Page(Paragraphs));
        var objects = await news.WithContextAsync(c => c.StoredObjects.CountAsync());

        var (id, result) = await ExtractAsync();

        Assert.Equal(NewsExtractionRunResult.Failed, result);
        Assert.Equal(NewsExtractionFailureCodes.QuotaReached, (await RowAsync(id)).FailureCode);
        Assert.Equal(objects, await news.WithContextAsync(c => c.StoredObjects.CountAsync()));
    }

    // ── Deferral and ownership ───────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_busy_host_defers_the_row_without_spending_an_attempt()
    {
        Serve(Page(Paragraphs));
        var id = await RequestAsync();
        await using (var scope = news.Scope())
        {
            Assert.Equal(id, await scope.ServiceProvider.GetRequiredService<NewsArticleExtractionQueue>().ClaimNextAsync(owner, CancellationToken.None));
        }

        await news.WithContextAsync(async c =>
        {
            var key = NewsHostThrottleGate.KeyOf("news.example.com");
            var throttle = await c.NewsHostThrottle.FindAsync([key]);
            throttle!.NextAllowedAtUtc = news.Clock.GetUtcNow().UtcDateTime.AddMinutes(1);
            await c.SaveChangesAsync();
        });

        await using var runScope = news.Scope();
        var result = await runScope.ServiceProvider.GetRequiredService<NewsArticleExtractionRunner>().RunAsync(id, owner, CancellationToken.None);

        Assert.Equal(NewsExtractionRunResult.Deferred, result);
        var row = await RowAsync(id);
        Assert.Equal(NewsExtractionStatus.Queued, row.Status);
        Assert.Equal(0, row.Attempts);
        Assert.Null(row.LeaseOwner);
        Assert.Equal(0, news.Server.CountFor(Link));
    }

    [Fact]
    public async Task A_row_this_worker_does_not_hold_is_skipped()
    {
        Serve(Page(Paragraphs));
        var id = await RequestAsync();
        await using var scope = news.Scope();
        var runner = scope.ServiceProvider.GetRequiredService<NewsArticleExtractionRunner>();

        Assert.Equal(NewsExtractionRunResult.Skipped, await runner.RunAsync(id, owner, CancellationToken.None));
        Assert.Equal(NewsExtractionRunResult.Skipped, await runner.RunAsync(Guid.NewGuid(), owner, CancellationToken.None));
        Assert.Equal(NewsExtractionStatus.Queued, (await RowAsync(id)).Status);

        await using (var claimScope = news.Scope())
        {
            await claimScope.ServiceProvider.GetRequiredService<NewsArticleExtractionQueue>().ClaimNextAsync(owner, CancellationToken.None);
        }

        await using var otherScope = news.Scope();
        Assert.Equal(NewsExtractionRunResult.Skipped,
            await otherScope.ServiceProvider.GetRequiredService<NewsArticleExtractionRunner>().RunAsync(id, Guid.NewGuid(), CancellationToken.None));
        Assert.Equal(0, news.Server.CountFor(Link));
    }

    // ── The queue job ────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_queue_job_claims_runs_and_records_one_extraction_per_tick()
    {
        Serve(Page(Paragraphs, ArticleImages));
        var id = await RequestAsync();
        var job = news.Host.Services.GetRequiredService<NewsArticleExtractionQueueJob>();

        await job.RunOnceAsync(CancellationToken.None);

        Assert.Equal(NewsExtractionStatus.Succeeded, (await RowAsync(id)).Status);
        Assert.Single(await ExtractedFilesAsync());
        var run = await news.WithContextAsync(c => c.JobRuns.OfType<NewsArticleExtractionJobRun>().AsNoTracking().SingleAsync());
        Assert.Equal((1, 0, 0), (run.ExtractionsSucceeded, run.ExtractionsFailed, run.ExtractionsWithoutCopy));

        // An idle tick claims nothing and fetches nothing.
        await job.RunOnceAsync(CancellationToken.None);
        Assert.Equal(1, news.Server.CountFor(Link));
    }

    [Fact]
    public async Task The_queue_job_sweeps_before_it_claims()
    {
        var id = await RequestAsync();
        await news.WithContextAsync(async c =>
        {
            (await c.NewsArticleExtractions.SingleAsync(e => e.NewsArticleExtractionId == id)).RequestedAtUtc =
                news.Clock.GetUtcNow().UtcDateTime - NewsExtractionTiming.UnclaimedTimeout - TimeSpan.FromSeconds(1);
            await c.SaveChangesAsync();
        });
        Serve(Page(Paragraphs));

        await news.Host.Services.GetRequiredService<NewsArticleExtractionQueueJob>().RunOnceAsync(CancellationToken.None);

        Assert.Equal(NewsExtractionFailureCodes.NotStarted, (await RowAsync(id)).FailureCode);
        Assert.Equal(0, news.Server.CountFor(Link));
    }

    // ── The sniff and the meta charset ───────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("<html>", true)]
    [InlineData("  \r\n\t<!DOCTYPE html>", true)]
    [InlineData("﻿<p>x</p>", true)]
    [InlineData("﻿  <p>x</p>", true)]
    [InlineData("{\"a\": 1}", false)]
    [InlineData("%PDF-1.7", false)]
    [InlineData("plain text <p>later</p>", false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    public void The_body_sniff_wants_markup_first(string text, bool expected)
    {
        Assert.Equal(expected, NewsArticleExtractionRunner.LooksLikeHtml(text));
    }

    [Theory]
    [InlineData("<meta charset=\"iso-8859-1\">", "iso-8859-1")]
    [InlineData("<meta charset=windows-1252>", "windows-1252")]
    [InlineData("<meta http-equiv=\"Content-Type\" content=\"text/html; charset=Shift_JIS\">", "Shift_JIS")]
    [InlineData("<META CHARSET='utf-8'>", "utf-8")]
    [InlineData("<meta name=\"x\">", null)]
    [InlineData("<meta charset=\"\">", null)]
    public void The_meta_charset_is_read_from_the_head(string head, string? expected)
    {
        Assert.Equal(expected, NewsArticleExtractionRunner.MetaCharset(Encoding.ASCII.GetBytes($"<html><head>{head}</head><body></body></html>")));
    }

    [Fact]
    public void A_charset_past_the_first_kilobyte_is_not_read()
    {
        var body = Encoding.ASCII.GetBytes("<html><head>" + new string(' ', 1100) + "<meta charset=\"iso-8859-1\"></head></html>");

        Assert.Null(NewsArticleExtractionRunner.MetaCharset(body));
        Assert.Null(NewsArticleExtractionRunner.MetaCharset([]));
    }
}
