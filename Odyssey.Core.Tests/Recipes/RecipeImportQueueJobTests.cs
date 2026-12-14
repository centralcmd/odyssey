using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Odyssey.Context;
using Odyssey.Context.Secrets;
using Odyssey.Core.Ai;
using Odyssey.Core.FileStorage.Files;
using Odyssey.Core.Jobs;
using Odyssey.Core.Recipes.Import;
using Odyssey.Dtos.Application;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Recipes;
using Xunit;

namespace Odyssey.Core.Tests.Recipes;

/// <summary>
/// The recipe-import queue job's sequencing (issue #728 §3): heartbeat → stale sweep → claim → run → burst record, and
/// the empty-queue tick that closes the open burst instead. The parts are tested in <see cref="RecipeImportTests"/>; this
/// drives <see cref="RecipeImportQueueJob.RunOnceAsync"/> over the worker's own service shapes (the recorder a
/// singleton, the queue and runner scoped), with only the provider and the settings lookups stubbed.
/// </summary>
public sealed class RecipeImportQueueJobTests : IAsyncDisposable
{
    private const string Requester = "importer";

    private static readonly AiProcessorSettings Settings = new(
        "Anthropic", "United States", "Consent", "https://example.com/privacy", "claude-sonnet-5", "https://api.anthropic.com",
        4096, IsDegraded: false, ReadFailed: false);

    private readonly FakeTimeProvider time = new(new DateTimeOffset(2026, 11, 25, 12, 0, 0, TimeSpan.Zero));
    private readonly StubProvider provider = new();
    private readonly SwitchableImportSettings importSettings = new();
    private readonly ServiceProvider services;

    public RecipeImportQueueJobTests()
    {
        var database = $"recipe-import-job-{Guid.NewGuid():N}";
        var collection = new ServiceCollection();
        collection.AddLogging();
        collection.AddDbContext<OdysseyContext>(o => o
            .UseInMemoryDatabase(database)
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)));
        collection.AddSingleton<TimeProvider>(time);
        collection.AddSingleton<JobWorkerIdentity>();
        collection.AddSingleton<JobRunRecorder>();
        collection.AddSingleton(new AiTransportOptions(120));
        collection.AddScoped<RecipeImportQueue>();
        collection.AddScoped<RecipeImportRunner>();
        collection.AddScoped(sp => new StoredFileContentSource(sp.GetRequiredService<OdysseyContext>(), null));
        collection.AddSingleton<IRecipeExtractionProvider>(provider);
        collection.AddSingleton<IAiProcessorSettingsLookup>(new FixedProcessorSettings());
        collection.AddSingleton<IRecipeImportSettingsLookup>(importSettings);
        collection.AddSingleton<ISecretSettingsReader>(new KeyFound());
        collection.AddSingleton<RecipeImportQueueJob>();
        services = collection.BuildServiceProvider();
    }

    public ValueTask DisposeAsync() => services.DisposeAsync();

    private RecipeImportQueueJob Job => services.GetRequiredService<RecipeImportQueueJob>();

    private DateTime Now => time.GetUtcNow().UtcDateTime;

    [Fact]
    public async Task A_tick_sweeps_before_it_claims_then_runs_one_import_and_opens_a_burst()
    {
        await SeedRequesterAsync();
        var stale = await QueueAsync(queuedAt: Now - RecipeImportJobTiming.UnclaimedTimeout - TimeSpan.FromSeconds(1));
        var fresh = await QueueAsync(queuedAt: Now);

        await Job.RunOnceAsync(CancellationToken.None);

        var rows = await WithContextAsync(c => c.RecipeImports.AsNoTracking().ToDictionaryAsync(i => i.RecipeImportId));
        // The sweep ran first: the stale row is failed, never claimed, so the claim took the fresh one.
        Assert.Equal(RecipeImportStatus.Failed, rows[stale].Status);
        Assert.Equal(RecipeImportFailureCodes.NotStarted, rows[stale].FailureCode);
        Assert.Null(rows[stale].TransferStartedAt);
        Assert.Equal(RecipeImportStatus.Completed, rows[fresh].Status);
        Assert.Single(provider.Requests);

        Assert.Single(await WithContextAsync(c => c.JobHeartbeats.AsNoTracking()
            .Where(h => h.JobType == JobType.RecipeImport).ToListAsync()));
        var run = await WithContextAsync(c => c.JobRuns.OfType<RecipeImportJobRun>().AsNoTracking().SingleAsync());
        Assert.Equal((1, 0, 0), (run.ImportsCompleted, run.ImportsFailed, run.ImportsRefused));
        Assert.Equal(JobRunStatus.Running, run.Status);
        Assert.Null(run.FinishedAtUtc);
    }

    [Fact]
    public async Task Consecutive_ticks_with_work_extend_one_burst_and_count_each_result()
    {
        await SeedRequesterAsync();
        await QueueAsync(queuedAt: Now);
        await QueueAsync(queuedAt: Now + TimeSpan.FromSeconds(1));
        await QueueAsync(queuedAt: Now + TimeSpan.FromSeconds(2));
        time.Advance(TimeSpan.FromSeconds(3));

        await Job.RunOnceAsync(CancellationToken.None);
        provider.Throw = new RecipeExtractionException(RecipeExtractionFailure.ProviderError, "down");
        await Job.RunOnceAsync(CancellationToken.None);
        provider.Throw = null;
        importSettings.Enabled = false;
        await Job.RunOnceAsync(CancellationToken.None);

        var run = await WithContextAsync(c => c.JobRuns.OfType<RecipeImportJobRun>().AsNoTracking().SingleAsync());
        Assert.Equal((1, 1, 1), (run.ImportsCompleted, run.ImportsFailed, run.ImportsRefused));
        Assert.True(run.IsOpen);
        // The refusal (switched off) sent nothing: two requests reached the provider, not three.
        Assert.Equal(2, provider.Requests.Count);
    }

    [Fact]
    public async Task An_empty_queue_tick_closes_the_open_burst_and_runs_nothing()
    {
        await SeedRequesterAsync();
        await QueueAsync(queuedAt: Now);
        await Job.RunOnceAsync(CancellationToken.None);
        Assert.True((await WithContextAsync(c => c.JobRuns.OfType<RecipeImportJobRun>().AsNoTracking().SingleAsync())).IsOpen);
        time.Advance(TimeSpan.FromSeconds(10));

        await Job.RunOnceAsync(CancellationToken.None);

        var run = await WithContextAsync(c => c.JobRuns.OfType<RecipeImportJobRun>().AsNoTracking().SingleAsync());
        Assert.False(run.IsOpen);
        Assert.Equal(JobRunStatus.Succeeded, run.Status);
        Assert.Equal(Now, run.FinishedAtUtc);
        Assert.Equal(1, run.ImportsCompleted);
        Assert.Single(provider.Requests);

        // A further idle tick has no burst to close and writes no row.
        await Job.RunOnceAsync(CancellationToken.None);
        Assert.Equal(1, await WithContextAsync(c => c.JobRuns.CountAsync()));
    }

    [Fact]
    public async Task An_idle_first_tick_writes_only_the_heartbeat()
    {
        await Job.RunOnceAsync(CancellationToken.None);

        Assert.Single(await WithContextAsync(c => c.JobHeartbeats.AsNoTracking()
            .Where(h => h.JobType == JobType.RecipeImport).ToListAsync()));
        Assert.Equal(0, await WithContextAsync(c => c.JobRuns.CountAsync()));
        Assert.Empty(provider.Requests);
    }

    // ── Helpers ─────────────────────────────────────────────────────────────────────────────────────────

    private async Task<T> WithContextAsync<T>(Func<OdysseyContext, Task<T>> read)
    {
        await using var scope = services.CreateAsyncScope();
        return await read(scope.ServiceProvider.GetRequiredService<OdysseyContext>());
    }

    private async Task SeedRequesterAsync()
    {
        await using var scope = services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<OdysseyContext>();
        context.Users.Add(new ApplicationUser { Id = Requester, UserName = "cook" });
        foreach (var claim in new[] { PermissionClaims.RecipesImport, PermissionClaims.RecipesCreate, PermissionClaims.FilesRead })
        {
            context.UserClaims.Add(new IdentityUserClaim<string> { UserId = Requester, ClaimType = PermissionClaims.Type, ClaimValue = claim });
        }

        await context.SaveChangesAsync();
        (await context.Users.SingleAsync()).LockoutEnd = null;
        await context.SaveChangesAsync();
    }

    /// <summary>A Queued text import stamped from <see cref="Settings"/>, as <c>RecipeImportService.CreateAsync</c> leaves it.</summary>
    private async Task<Guid> QueueAsync(DateTime queuedAt)
    {
        await using var scope = services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<OdysseyContext>();
        var import = new RecipeImport
        {
            RecipeImportId = Guid.NewGuid(),
            Status = RecipeImportStatus.Queued,
            ClientRequestId = Guid.NewGuid(),
            RequestedByUserId = Requester,
            QueuedAt = queuedAt,
            Generation = 1,
            AnalyzerBaseUrlOrigin = AiDestination.Origin(Settings.BaseUrl),
            MaxTokensInForce = 4096,
            DisclosureVersionInForce = RecipeImportDisclosure.Compute(Settings, sendsTagNames: false),
        };
        import.Sources.Add(new RecipeImportSource { Ordinal = 0, Kind = RecipeImportSourceKind.Text, Text = "Buns" });
        context.RecipeImports.Add(import);
        await context.SaveChangesAsync();
        return import.RecipeImportId;
    }

    private sealed class StubProvider : IRecipeExtractionProvider
    {
        public List<RecipeExtractionRequest> Requests { get; } = [];

        public Exception? Throw { get; set; }

        public Task<RecipeExtractionResult> ExtractAsync(RecipeExtractionRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            if (Throw is not null)
            {
                throw Throw;
            }

            return Task.FromResult(new RecipeExtractionResult(RecipeExtractionOutcome.Extracted,
                [new ExtractedRecipe("Cardamom buns", null, null, null, 12, null, null, null, [], [new ExtractedStep(null, "Bake.")], [], [])]));
        }
    }

    private sealed class FixedProcessorSettings : IAiProcessorSettingsLookup
    {
        public Task<AiProcessorSettings> GetAsync(CancellationToken cancellationToken = default) => Task.FromResult(Settings);

        public Task<AiProcessorSettings> GetUncachedAsync(CancellationToken cancellationToken = default) => Task.FromResult(Settings);
    }

    private sealed class SwitchableImportSettings : IRecipeImportSettingsLookup
    {
        public bool Enabled { get; set; } = true;

        public Task<bool> IsEnabledAsync(CancellationToken cancellationToken = default) => Task.FromResult(Enabled);

        public Task<int> GetRetentionDaysAsync(CancellationToken cancellationToken = default) => Task.FromResult(30);
    }

    private sealed class KeyFound : ISecretSettingsReader
    {
        public Task<SecretResult> GetAsync(string key, CancellationToken cancellationToken = default) =>
            Task.FromResult(key == SecretSettingKeys.FileAnalysisApiKey ? SecretResult.Found("k") : SecretResult.NotSet);
    }
}
