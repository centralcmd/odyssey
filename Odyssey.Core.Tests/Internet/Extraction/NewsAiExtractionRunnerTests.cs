using System.Net;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Odyssey.Context;
using Odyssey.Context.Secrets;
using Odyssey.Core.Ai;
using Odyssey.Core.Internet.News.Extraction;
using Odyssey.Dtos.Application;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Internet;
using Odyssey.Testing.News;
using Xunit;
using static Odyssey.Testing.News.NewsFeedFixtures;

namespace Odyssey.Core.Tests.Internet.Extraction;

/// <summary>
/// One AI extraction end to end on EF InMemory (issue #605 Phase 2, §3 steps 4 and 7, AC 26–29): the request through
/// <see cref="NewsAiExtractionService"/>, the claim, the page fetch from the fake publisher, then every pre-send re-check,
/// the stamp (day count, transfer row, <c>TransferStartedAtUtc</c>), the send to a stub provider and the copy. Nothing is
/// sent when a re-check refuses; a stamped row is never sent again.
/// </summary>
public sealed class NewsAiExtractionRunnerTests : IAsyncLifetime
{
    private const string FeedUrl = "https://news.example.com/rss";
    private const string Link = "https://news.example.com/a-1";
    private const string UserId = "ai-requester";

    private static readonly InMemoryDatabaseRoot DatabaseRoot = new();

    private static readonly AiProcessorSettings Snapshot = new(
        "Anthropic", "United States", "Consent · GDPR Art. 6(1)(a)", "https://www.anthropic.com/legal/privacy", "claude-sonnet-5",
        "https://api.anthropic.com", 8096, IsDegraded: false, ReadFailed: false);

    private static readonly string[] Paragraphs =
    [
        "The council met on Tuesday evening to discuss the new harbour plan, which has divided residents, shop owners and the ferry operator for more than a year.",
        "After four hours of debate, the members voted to send the plan back for another round of hearings, with a final decision expected early next spring.",
        "The ferry operator said it would study the decision carefully, while residents' groups welcomed more time to put their case to the planning committee.",
    ];

    private readonly string databaseName = $"news-ai-extraction-{Guid.NewGuid():N}";
    private readonly DirectoryInfo volume = Directory.CreateTempSubdirectory("odyssey-news-ai-extraction-");
    private readonly Guid owner = Guid.NewGuid();
    private readonly StubProvider provider = new();
    private readonly FakeProcessorSettings processor = new() { Value = Snapshot };
    private readonly FakeAiSettings aiSettings = new();
    private readonly KeyReader keys = new();
    private NewsJobHarness news = null!;
    private Guid articleId;

    private void UseDatabase(DbContextOptionsBuilder<OdysseyContext> options) =>
        options.UseInMemoryDatabase(databaseName, DatabaseRoot).ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning));

    public async Task InitializeAsync()
    {
        news = await NewsJobHarness.CreateAsync(UseDatabase, volume.FullName, configureServices: services =>
        {
            services.AddSingleton(new AiTransportOptions(120));
            services.AddSingleton<INewsAiExtractionProvider>(provider);
            services.AddSingleton<IAiProcessorSettingsLookup>(processor);
            services.AddSingleton<INewsAiExtractionSettingsLookup>(aiSettings);
            services.AddSingleton<ISecretSettingsReader>(keys);
            services.AddScoped<NewsAiExtractionStep>();
        });
        news.Server.Feed(FeedUrl, Rss(new Item("a-1", "Harbour plan", Link, "<p>Short teaser.</p>", PubDate: "Sun, 25 Oct 2026 07:00:00 GMT")));
        var feedId = await news.AddFeedAsync(FeedUrl, downloadImages: true);
        await news.Job.RunOnceAsync(CancellationToken.None);
        articleId = Assert.Single(await news.ArticlesAsync(feedId)).NewsArticleId;
        await SeedRequesterAsync();
        Serve(Page());
    }

    public async Task DisposeAsync()
    {
        await news.DisposeAsync();
        volume.Delete(recursive: true);
    }

    private static string Page(string extra = "") => $$"""
        <!DOCTYPE html><html lang="en"><head><title>Harbour plan</title></head>
        <body><nav><a href="/">Home</a></nav>
        <article><h1>Harbour plan sent back</h1>{{string.Concat(Paragraphs.Select(p => $"<p>{p}</p>"))}}{{extra}}<img src="/img/one.jpg" alt="x"></article>
        <footer>Copyright Example News</footer></body></html>
        """;

    private void Serve(string html) =>
        news.Server.Map(Link, _ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Encoding.UTF8.GetBytes(html)) };
            response.Content.Headers.TryAddWithoutValidation("Content-Type", "text/html; charset=utf-8");
            return response;
        });

    private Task SeedRequesterAsync(bool holdsClaim = true, DateTimeOffset? lockoutEnd = null) =>
        news.WithContextAsync(async c =>
        {
            if (await c.Users.FirstOrDefaultAsync(u => u.Id == UserId) is not { } user)
            {
                user = new ApplicationUser { Id = UserId, UserName = "reader" };
                c.Users.Add(user);
            }

            user.LockoutEnd = lockoutEnd;
            c.UserClaims.RemoveRange(await c.UserClaims.Where(x => x.UserId == UserId).ToListAsync());
            if (holdsClaim)
            {
                c.UserClaims.Add(new IdentityUserClaim<string> { UserId = UserId, ClaimType = PermissionClaims.Type, ClaimValue = PermissionClaims.NewsExtractAi });
            }

            await c.SaveChangesAsync();

            // A new account starts administratively disabled on insert; this one is an approved member.
            (await c.Users.SingleAsync(u => u.Id == UserId)).LockoutEnd = lockoutEnd;
            await c.SaveChangesAsync();
        });

    private async Task<Guid> RequestAsync()
    {
        await news.WithContextAsync(c => new NewsAiExtractionService(
                c, new NewsArticleExtractionService(c, news.Clock), processor, aiSettings, keys, news.Clock, NullLogger<NewsAiExtractionService>.Instance)
            .RequestAsync(articleId, consent: true, NewsAiExtractionDisclosure.Compute(Snapshot), UserId, CancellationToken.None));
        return await news.WithContextAsync(c => c.NewsArticleExtractions.AsNoTracking()
            .Where(e => e.NewsArticleId == articleId && e.Method == NewsExtractionMethod.Ai)
            .Select(e => e.NewsArticleExtractionId).SingleAsync());
    }

    private async Task<Guid> ClaimAsync()
    {
        var id = await RequestAsync();
        await using var scope = news.Scope();
        Assert.Equal(id, await scope.ServiceProvider.GetRequiredService<NewsArticleExtractionQueue>().ClaimNextAsync(owner, CancellationToken.None));
        return id;
    }

    private async Task<NewsExtractionRunResult> RunAsync(Guid id)
    {
        await using var scope = news.Scope();
        var result = await scope.ServiceProvider.GetRequiredService<NewsArticleExtractionRunner>().RunAsync(id, owner, CancellationToken.None);
        news.Advance(TimeSpan.FromSeconds(5));
        return result;
    }

    private async Task<(Guid Id, NewsExtractionRunResult Result)> ExtractAsync()
    {
        var id = await ClaimAsync();
        return (id, await RunAsync(id));
    }

    private Task<NewsArticleExtraction> RowAsync(Guid id) =>
        news.WithContextAsync(c => c.NewsArticleExtractions.AsNoTracking().SingleAsync(e => e.NewsArticleExtractionId == id));

    private Task<List<NewsAiExtractionTransfer>> TransfersAsync() =>
        news.WithContextAsync(c => c.NewsAiExtractionTransfers.AsNoTracking().OrderBy(t => t.TransferStartedAtUtc).ToListAsync());

    private Task<int> SentTodayAsync() =>
        news.WithContextAsync(async c => await c.NewsAiExtractionUsage.AsNoTracking().SumAsync(u => (int?)u.SentCount) ?? 0);

    private async Task AssertRefusedAsync(Guid id, NewsExtractionRunResult result, string code)
    {
        Assert.Equal(NewsExtractionRunResult.Failed, result);
        var row = await RowAsync(id);
        Assert.Equal((NewsExtractionStatus.Failed, code), (row.Status, row.FailureCode));
        Assert.Null(row.TransferStartedAtUtc);
        Assert.Empty(provider.Requests);
        Assert.Empty(await TransfersAsync());
        Assert.Equal(0, await SentTodayAsync());
    }

    // ── Success ──────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_send_stores_the_copy_without_images_with_one_transfer_row_and_one_count()
    {
        var (id, result) = await ExtractAsync();

        Assert.Equal(NewsExtractionRunResult.Succeeded, result);
        var row = await RowAsync(id);
        Assert.Equal(NewsExtractionStatus.Succeeded, row.Status);
        Assert.NotNull(row.TransferStartedAtUtc);
        var transfer = Assert.Single(await TransfersAsync());
        Assert.Equal(transfer.NewsAiExtractionTransferId, row.CopyTransferId);
        Assert.Equal((NewsAiTransferOutcome.Succeeded, false, false), (transfer.Outcome, transfer.Retried, transfer.InputCapped));
        Assert.Equal((articleId, UserId, true), (transfer.NewsArticleId, transfer.RequestedByUserId, transfer.ConsentRecorded));
        Assert.Equal(row.TransferStartedAtUtc, transfer.TransferStartedAtUtc);
        Assert.Equal(NewsAiExtractionDisclosure.ConsentText(Snapshot), transfer.ConsentText);
        Assert.Equal(NewsAiExtractionDisclosure.ConsentMethod, transfer.ConsentMethod);
        Assert.Equal(NewsAiExtractionDisclosure.Compute(Snapshot), transfer.DisclosureVersionInForce);
        Assert.Equal((Snapshot.Model, NewsAiExtractionDisclosure.PromptVersion, Snapshot.MaxTokens), (transfer.AnalyzerModel, transfer.PromptVersion, transfer.MaxTokensInForce));
        Assert.Equal(("https://api.anthropic.com", "Anthropic", "United States"), (transfer.AnalyzerBaseUrlOrigin, transfer.ProcessorInForce, transfer.ProcessorRegionInForce));
        Assert.Equal(1, await SentTodayAsync());

        // What was sent: the page's title and text, nothing of the feed, the user or Odyssey.
        var sent = Assert.Single(provider.Requests);
        Assert.Equal("Harbour plan", sent.Title);
        Assert.Contains(Paragraphs[0], sent.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("Copyright", sent.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(FeedUrl, sent.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(UserId, sent.Text, StringComparison.Ordinal);
        Assert.Equal((sent.Title!.Length + sent.Text.Length), transfer.InputChars);

        var file = Assert.Single(await news.WithContextAsync(c => c.NewsArticleFiles.AsNoTracking()
            .Where(f => f.NewsArticleExtractionId == id && f.Kind == NewsArticleFileKind.ExtractedText).ToListAsync()));
        Assert.Equal(id, file.NewsArticleExtractionId);
        Assert.Empty(await news.WithContextAsync(c => c.NewsArticleImages.AsNoTracking().Where(i => i.NewsArticleExtractionId == id).ToListAsync()));

        // The feed text is untouched and no standard row appeared.
        Assert.Null(await news.WithContextAsync(c => c.NewsArticleExtractions.AsNoTracking()
            .FirstOrDefaultAsync(e => e.NewsArticleId == articleId && e.Method == NewsExtractionMethod.Standard)));
    }

    [Fact]
    public async Task A_retried_send_is_recorded_once_with_retried_true()
    {
        provider.Retried = true;

        var (_, result) = await ExtractAsync();

        Assert.Equal(NewsExtractionRunResult.Succeeded, result);
        Assert.True(Assert.Single(await TransfersAsync()).Retried);
        Assert.Equal(1, await SentTodayAsync());
    }

    [Fact]
    public async Task A_provider_error_fails_ai_provider_error_keeps_the_count_and_closes_the_transfer()
    {
        provider.Throw = new NewsAiProviderException(retried: true, new HttpRequestException("503"));

        var (id, result) = await ExtractAsync();

        Assert.Equal(NewsExtractionRunResult.Failed, result);
        Assert.Equal(NewsExtractionFailureCodes.AiProviderError, (await RowAsync(id)).FailureCode);
        var transfer = Assert.Single(await TransfersAsync());
        Assert.Equal((NewsAiTransferOutcome.Failed, true), (transfer.Outcome, transfer.Retried));
        Assert.NotNull(transfer.CompletedAtUtc);
        Assert.Equal(1, await SentTodayAsync());
    }

    [Theory]
    [InlineData(NewsAiPageOutcome.Truncated, NewsExtractionFailureCodes.AiTruncated)]
    [InlineData(NewsAiPageOutcome.Refused, NewsExtractionFailureCodes.AiRefused)]
    [InlineData(NewsAiPageOutcome.Malformed, NewsExtractionFailureCodes.AiMalformed)]
    public async Task An_answer_that_is_not_a_copy_fails_with_its_code_and_stores_nothing(NewsAiPageOutcome outcome, string code)
    {
        provider.Outcome = outcome;

        var (id, result) = await ExtractAsync();

        Assert.Equal(NewsExtractionRunResult.Failed, result);
        var row = await RowAsync(id);
        Assert.Equal((NewsExtractionStatus.Failed, code), (row.Status, row.FailureCode));
        Assert.Null(row.CopyExtractedAtUtc);
        Assert.Equal(NewsAiTransferOutcome.Failed, Assert.Single(await TransfersAsync()).Outcome);
    }

    [Fact]
    public async Task A_credential_lost_after_the_stamp_is_not_sent_and_the_count_is_refunded()
    {
        provider.Throw = new AiCredentialUnavailableException(unreadable: true);

        var (id, result) = await ExtractAsync();

        Assert.Equal(NewsExtractionRunResult.Failed, result);
        Assert.Equal(NewsExtractionFailureCodes.AiUnavailable, (await RowAsync(id)).FailureCode);
        Assert.Equal(NewsAiTransferOutcome.NotSent, Assert.Single(await TransfersAsync()).Outcome);
        Assert.Equal(0, await SentTodayAsync());
    }

    [Fact]
    public async Task A_failed_rerun_keeps_the_copy_and_its_transfer()
    {
        var (id, _) = await ExtractAsync();
        var first = await RowAsync(id);

        provider.Outcome = NewsAiPageOutcome.Refused;
        Assert.Equal(id, await ClaimAsync());
        Assert.Equal(NewsExtractionRunResult.Failed, await RunAsync(id));

        var row = await RowAsync(id);
        Assert.Equal(NewsExtractionFailureCodes.AiRefused, row.FailureCode);
        Assert.Equal((first.CopyExtractedAtUtc, first.CopyTransferId), (row.CopyExtractedAtUtc, row.CopyTransferId));
        var transfers = await TransfersAsync();
        Assert.Equal(2, transfers.Count);
        Assert.Equal(NewsAiTransferOutcome.Succeeded, transfers.Single(t => t.NewsAiExtractionTransferId == first.CopyTransferId).Outcome);
        Assert.Equal(2, await SentTodayAsync());
    }

    // ── Pre-send refusals: nothing is sent ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_switch_off_at_run_refuses_ai_unavailable()
    {
        var id = await ClaimAsync();
        aiSettings.Enabled = false;

        await AssertRefusedAsync(id, await RunAsync(id), NewsExtractionFailureCodes.AiUnavailable);
    }

    [Fact]
    public async Task A_credential_missing_at_run_refuses_ai_unavailable()
    {
        var id = await ClaimAsync();
        keys.State = SecretReadState.Unreadable;

        await AssertRefusedAsync(id, await RunAsync(id), NewsExtractionFailureCodes.AiUnavailable);
    }

    [Fact]
    public async Task A_changed_base_url_origin_refuses_ai_destination_changed()
    {
        var id = await ClaimAsync();
        processor.Value = Snapshot with { BaseUrl = "https://gateway.example.com" };

        await AssertRefusedAsync(id, await RunAsync(id), NewsExtractionFailureCodes.AiDestinationChanged);
    }

    [Theory]
    [InlineData("model")]
    [InlineData("degraded")]
    [InlineData("read-failed")]
    public async Task A_changed_disclosure_or_an_unusable_snapshot_refuses_ai_disclosure_changed(string change)
    {
        var id = await ClaimAsync();
        processor.Value = change switch
        {
            "model" => Snapshot with { Model = "claude-opus-5" },
            "degraded" => Snapshot with { IsDegraded = true },
            _ => Snapshot with { ReadFailed = true },
        };

        await AssertRefusedAsync(id, await RunAsync(id), NewsExtractionFailureCodes.AiDisclosureChanged);
    }

    [Theory]
    [InlineData("claim")]
    [InlineData("disabled")]
    [InlineData("deleted")]
    public async Task A_requester_without_the_claim_disabled_or_gone_refuses_ai_unavailable(string change)
    {
        var id = await ClaimAsync();
        switch (change)
        {
            case "claim":
                await SeedRequesterAsync(holdsClaim: false);
                break;
            case "disabled":
                await SeedRequesterAsync(lockoutEnd: AccountLockout.DisabledLockoutEnd);
                break;
            default:
                await news.WithContextAsync(async c =>
                {
                    (await c.NewsArticleExtractions.SingleAsync(e => e.NewsArticleExtractionId == id)).RequestedByUserId = null;
                    await c.SaveChangesAsync();
                });
                break;
        }

        await AssertRefusedAsync(id, await RunAsync(id), NewsExtractionFailureCodes.AiUnavailable);
        Assert.Equal(0, news.Server.CountFor(Link));
    }

    [Fact]
    public async Task A_transient_lockout_is_not_a_revocation()
    {
        var id = await ClaimAsync();
        await SeedRequesterAsync(lockoutEnd: news.Clock.GetUtcNow().AddMinutes(5));

        Assert.Equal(NewsExtractionRunResult.Succeeded, await RunAsync(id));
    }

    [Fact]
    public async Task The_day_cap_reached_at_send_refuses_ai_daily_cap()
    {
        var id = await ClaimAsync();
        aiSettings.MaxPerDay = 1;
        await news.WithContextAsync(async c =>
        {
            c.NewsAiExtractionUsage.Add(new NewsAiExtractionUsage { UsageDateUtc = news.Clock.GetUtcNow().UtcDateTime.Date, SentCount = 1 });
            await c.SaveChangesAsync();
        });

        var result = await RunAsync(id);

        Assert.Equal(NewsExtractionRunResult.Failed, result);
        Assert.Equal(NewsExtractionFailureCodes.AiDailyCap, (await RowAsync(id)).FailureCode);
        Assert.Empty(provider.Requests);
        Assert.Empty(await TransfersAsync());
        Assert.Equal(1, await SentTodayAsync());
    }

    // ── Never sent twice ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_lease_lost_after_the_transfer_started_fails_interrupted_and_is_never_reclaimed()
    {
        var id = await ClaimAsync();
        var started = news.Clock.GetUtcNow().UtcDateTime;
        await news.WithContextAsync(async c =>
        {
            var row = await c.NewsArticleExtractions.SingleAsync(e => e.NewsArticleExtractionId == id);
            row.TransferStartedAtUtc = started;
            c.NewsAiExtractionTransfers.Add(new NewsAiExtractionTransfer
            {
                NewsAiExtractionTransferId = Guid.NewGuid(),
                NewsArticleId = articleId,
                RequestedByUserId = UserId,
                TransferStartedAtUtc = started,
            });
            await c.SaveChangesAsync();
        });
        news.Advance(NewsExtractionTiming.AiLease(120) + TimeSpan.FromMinutes(1));

        await using (var scope = news.Scope())
        {
            var queue = scope.ServiceProvider.GetRequiredService<NewsArticleExtractionQueue>();
            Assert.Equal(1, await queue.SweepAsync(CancellationToken.None));
            Assert.Null(await queue.ClaimNextAsync(owner, CancellationToken.None));
        }

        var ended = await RowAsync(id);
        Assert.Equal((NewsExtractionStatus.Failed, NewsExtractionFailureCodes.Interrupted, (byte)1), (ended.Status, ended.FailureCode, ended.Attempts));
        var transfer = Assert.Single(await TransfersAsync());
        Assert.Equal(NewsAiTransferOutcome.Interrupted, transfer.Outcome);
        Assert.Empty(provider.Requests);
    }

    [Fact]
    public async Task A_lease_lost_before_any_transfer_is_reclaimed_once_like_standard()
    {
        var id = await ClaimAsync();
        news.Advance(NewsExtractionTiming.AiLease(120) + TimeSpan.FromMinutes(1));

        await using var scope = news.Scope();
        var queue = scope.ServiceProvider.GetRequiredService<NewsArticleExtractionQueue>();
        Assert.Equal(0, await queue.SweepAsync(CancellationToken.None));
        Assert.Equal(NewsExtractionStatus.Queued, (await RowAsync(id)).Status);
    }

    [Fact]
    public async Task A_new_request_clears_the_previous_transfer_stamp_and_restamps_the_disclosure()
    {
        var (id, _) = await ExtractAsync();
        Assert.NotNull((await RowAsync(id)).TransferStartedAtUtc);

        await RequestAsync();

        var row = await RowAsync(id);
        Assert.Equal(NewsExtractionStatus.Queued, row.Status);
        Assert.Null(row.TransferStartedAtUtc);
        Assert.Equal(NewsAiExtractionDisclosure.Compute(Snapshot), row.RequestDisclosureVersion);
        Assert.Equal("https://api.anthropic.com", row.RequestBaseUrlOrigin);
    }

    // ── Fakes ────────────────────────────────────────────────────────────────────────────────────────

    private sealed class StubProvider : INewsAiExtractionProvider
    {
        public List<NewsAiPageRequest> Requests { get; } = [];

        public NewsAiPageOutcome Outcome { get; set; } = NewsAiPageOutcome.Extracted;

        public bool Retried { get; set; }

        public Exception? Throw { get; set; }

        public Task<NewsAiPageResult> ExtractAsync(NewsAiPageRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            if (Throw is not null)
            {
                throw Throw;
            }

            return Task.FromResult(new NewsAiPageResult(
                Outcome, Outcome == NewsAiPageOutcome.Extracted ? string.Join("\n\n", Paragraphs) : null, Retried));
        }
    }

    private sealed class FakeProcessorSettings : IAiProcessorSettingsLookup
    {
        public AiProcessorSettings Value { get; set; } = Snapshot;

        public Task<AiProcessorSettings> GetAsync(CancellationToken cancellationToken = default) => Task.FromResult(Value);

        public Task<AiProcessorSettings> GetUncachedAsync(CancellationToken cancellationToken = default) => Task.FromResult(Value);
    }

    private sealed class FakeAiSettings : INewsAiExtractionSettingsLookup
    {
        public bool Enabled { get; set; } = true;

        public int MaxPerDay { get; set; } = 50;

        public Task<bool> IsEnabledAsync(CancellationToken cancellationToken = default) => Task.FromResult(Enabled);

        public Task<int> GetMaxPerDayAsync(CancellationToken cancellationToken = default) => Task.FromResult(MaxPerDay);
    }

    private sealed class KeyReader : ISecretSettingsReader
    {
        public SecretReadState State { get; set; } = SecretReadState.Found;

        public Task<SecretResult> GetAsync(string key, CancellationToken cancellationToken = default) =>
            Task.FromResult(key != SecretSettingKeys.FileAnalysisApiKey ? SecretResult.NotSet : State switch
            {
                SecretReadState.Found => SecretResult.Found("k"),
                SecretReadState.Unreadable => SecretResult.Unreadable,
                _ => SecretResult.NotSet,
            });
    }
}
