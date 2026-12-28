using Odyssey.Core.FileStorage.Files;
using Odyssey.Core.FileStorage;
using Odyssey.Core.Finance;
using Odyssey.Core.Finance.ContractSchedules;
using Odyssey.Core.Finance.ExchangeRateSync;
using Odyssey.Core.Finance.Instruments.Sync;
using Odyssey.Core.Internet.News.Jobs;
using Odyssey.Core.Journal.Originals;
using Odyssey.Core.Journal.Thumbnails;
using Odyssey.Core.Weather;
using Odyssey.Dtos;
using Odyssey.Dtos.Application;
using Odyssey.Dtos.Authorization;

namespace Odyssey.Core.Jobs;

/// <summary>
/// One background job as the run log knows it (issue #409 §3.1). The overview, the stale-run sweep, the manual-run
/// endpoint and its authorization all read this entry, and every value the client needs travels on the overview DTO —
/// nothing here is restated client-side (A10).
/// </summary>
/// <param name="JobType">The job, and the run log's discriminator.</param>
/// <param name="JobClass">The <see cref="IPeriodicJob"/> that runs it; a guard test matches the worker's registrations.</param>
/// <param name="Tick">The job's interval.</param>
/// <param name="Cadence">
/// The expected time between scheduled runs, for a job that has one; <c>null</c> for a work-driven job. The
/// exchange-rate sync's cadence comes from its schedule setting, so it is <see cref="DynamicCadence"/> instead.
/// </param>
/// <param name="DynamicCadence">The cadence is read at runtime (the exchange-rate sync's interval setting).</param>
/// <param name="StaleAfter">How long a <c>Running</c> row may go without activity before the sweep abandons it.</param>
/// <param name="ManualRunClaims">The claims a manual run needs beyond <c>system-settings.update</c> (S1). Never sent.</param>
/// <param name="DetailReadClaim">The claim beyond <c>system-settings.read</c> that reveals the job's own fields (A1/S5).</param>
/// <param name="RunsInBursts">
/// Whether a scheduled run is a burst (consecutive working ticks extend one row, the first idle tick finishes it).
/// <c>false</c> for a job whose scheduled run is one exclusive pass — the exchange-rate sync, file-storage maintenance
/// and the instrument-price sync — which is working for as long as it is open.
/// </param>
/// <param name="ManualRunSupported">
/// Whether the page offers a manual run (issue #444). <c>false</c> for a job that only ever runs work a user consented
/// to: <c>POST …/runs</c> answers <c>409 job-run.manual-run-unsupported</c> before any claim check or insert.
/// </param>
public sealed record JobCatalogueEntry(
    JobType JobType,
    Type JobClass,
    TimeSpan Tick,
    TimeSpan? Cadence,
    bool DynamicCadence,
    TimeSpan StaleAfter,
    IReadOnlyList<string> ManualRunClaims,
    string? DetailReadClaim,
    bool ManualRunSupported = true,
    bool RunsInBursts = true)
{
    /// <summary>
    /// How long after a burst's last work it still reads as working (<see cref="BackgroundJobSummary.IsActive"/>): two
    /// ticks, and never less than a minute, so one slow tick between two working ones does not flicker the chip.
    /// </summary>
    public TimeSpan ActiveWindow => Tick * 2 > TimeSpan.FromMinutes(1) ? Tick * 2 : TimeSpan.FromMinutes(1);

    /// <summary>Every job writes its heartbeat at most this often (§3.3 step 1).</summary>
    public TimeSpan HeartbeatInterval => JobRunRecorder.HeartbeatInterval;

    /// <summary><c>max(3 × heartbeat interval, 300 s)</c> (A3).</summary>
    public int NotTickingAfterSeconds => Math.Max(3 * (int)HeartbeatInterval.TotalSeconds, 300);

    public bool IsWorkDriven => Cadence is null && !DynamicCadence;
}

/// <summary>The code-declared job catalogue (issue #409 §3.1): each recorded job exactly once.</summary>
public static class JobCatalogue
{
    /// <summary>Every claim a manual run needs, before the job's own: the action policy on the endpoint.</summary>
    public const string ManualRunBaseClaim = PermissionClaims.SystemSettingsUpdate;

    /// <summary>The claim every endpoint of the page needs: the controller's class-level policy.</summary>
    public const string ReadBaseClaim = PermissionClaims.SystemSettingsRead;

    /// <summary>How long a manual request may wait for a worker before it is given up (generalised from the sync).</summary>
    public static readonly TimeSpan UnclaimedRequestTimeout = ExchangeRateSyncConstants.UnclaimedRequestTimeout;

    /// <summary>The cooldown between two manual runs of one job (generalised from the sync's 60 s).</summary>
    public static readonly TimeSpan ManualRunCooldown = TimeSpan.FromSeconds(ExchangeRateSyncConstants.ManualRunCooldownSeconds);

    public static readonly IReadOnlyList<JobCatalogueEntry> Entries =
    [
        new(JobType.ExchangeRateSync, typeof(ExchangeRateSyncJob), ExchangeRateSyncConstants.SchedulerTick,
            Cadence: null, DynamicCadence: true,
            StaleAfter: TimeSpan.FromMinutes(2 * ExchangeRateSyncConstants.RunTimeoutMinutes),
            ManualRunClaims: [],
            DetailReadClaim: null,
            RunsInBursts: false),

        // The stale window uses the tracked-points cap's ceiling rather than the live setting: the sweep then never
        // needs the settings store, and the window can only be longer than the spec's, never shorter than a live burst.
        new(JobType.Weather, typeof(WeatherScheduleJob), WeatherScheduleJob.Tick,
            Cadence: null, DynamicCadence: false,
            StaleAfter: (SystemSettingsBounds.WeatherMaxTrackedPointsMax * WeatherScheduleJob.RequestSpacing * 2) + TimeSpan.FromMinutes(5),
            ManualRunClaims: [PermissionClaims.WeatherPointsUpdate],
            DetailReadClaim: PermissionClaims.WeatherPointsRead),

        // The manual pass is gated on file-storage.read BY DECISION (A-N4, S-N5): no file-storage write claim exists,
        // the claim is Admin-only, and the pass is identical to a scheduled one. AuthorizationPolicyTests pins it, so
        // adding a write claim later is the trigger to move this gate.
        new(JobType.FileStorageMaintenance, typeof(FileStorageMaintenanceJob), FileStorageMaintenanceJob.Tick,
            Cadence: FileStorageMaintenanceJob.PassInterval, DynamicCadence: false,
            StaleAfter: FileStorageMaintenanceJob.LeaseDuration + TimeSpan.FromMinutes(5),
            ManualRunClaims: [PermissionClaims.FileStorageRead],
            DetailReadClaim: PermissionClaims.FileStorageRead,
            RunsInBursts: false),

        new(JobType.PhotoThumbnails, typeof(PhotoThumbnailJob), PhotoThumbnailTiming.Interval,
            Cadence: null, DynamicCadence: false,
            StaleAfter: PhotoThumbnailTiming.RunBudget + PhotoThumbnailTiming.JobDeadline + TimeSpan.FromMinutes(5),
            ManualRunClaims: [PermissionClaims.PhotosUpdate],
            DetailReadClaim: PermissionClaims.PhotosRead),

        // The file-analysis queue (issue #444). Work-driven, and never run by hand: every job it runs is one a user
        // consented to, so a manual run would have nothing of its own to do. Counts follow file-analysis.read, the
        // claim the analysis log and the job reads already sit behind.
        new(JobType.FileAnalysis, typeof(FileAnalysisQueueJob), FileAnalysisJobTiming.Tick,
            Cadence: null, DynamicCadence: false,
            StaleAfter: FileAnalysisJobTiming.Lease(FileAnalysisJobTiming.MaxTimeoutSeconds) + TimeSpan.FromMinutes(5),
            ManualRunClaims: [PermissionClaims.FileAnalysisCreate],
            DetailReadClaim: PermissionClaims.FileAnalysisRead,
            ManualRunSupported: false),
        // The instrument-price sync (issue #446): the exchange-rate sync's shape — a dynamic cadence from its interval
        // setting, exclusive runs, and a stale window above its 10-minute run cap. Its counters are counts only, so the
        // detail needs nothing beyond system-settings.read; a manual run makes outbound requests only to the sources an
        // Admin bound, so it needs nothing beyond system-settings.update.
        new(JobType.InstrumentPriceSync, typeof(InstrumentPriceSyncJob), InstrumentPriceSyncJob.Tick,
            Cadence: null, DynamicCadence: true,
            StaleAfter: TimeSpan.FromMinutes(2 * InstrumentPriceSyncConstants.RunTimeoutMinutes),
            ManualRunClaims: [],
            DetailReadClaim: null,
            RunsInBursts: false),
        // The news reader (issue #470 §11.1 item 4): work-driven, every replica, coordinated by per-feed leases — the
        // leases are the guard, so a scheduled burst is not exclusive. A manual run only marks eligible feeds due;
        // both it and the card follow news-feeds.update, the claim that manages feeds. The stale window covers a
        // lease (3 min) plus a hung fetch's 90 s deadline with room to spare.
        new(JobType.NewsFeedFetch, typeof(NewsFeedJob), NewsJobTiming.Tick,
            Cadence: null, DynamicCadence: false,
            StaleAfter: NewsJobTiming.StaleAfter,
            ManualRunClaims: [PermissionClaims.NewsFeedsUpdate],
            DetailReadClaim: PermissionClaims.NewsFeedsUpdate),
        // The recurrence key backfill (issue #519 §11): work-driven, idle for good once every pre-#519 series is keyed.
        // Its counts are calendar operations data, so the card follows calendar.read; a manual run only keys what the
        // next tick would, so it needs calendar.update, the claim a series edit (which also keys inline) already needs.
        new(JobType.RecurrenceKeyBackfill, typeof(Odyssey.Core.Journal.RecurrenceKeyBackfillJob), Odyssey.Core.Journal.RecurrenceKeyBackfillJob.Tick,
            Cadence: null, DynamicCadence: false,
            StaleAfter: Odyssey.Core.Journal.RecurrenceKeyBackfillJob.RunBudget + TimeSpan.FromMinutes(5),
            ManualRunClaims: [PermissionClaims.CalendarUpdate],
            DetailReadClaim: PermissionClaims.CalendarRead),
        // Podcast audio downloads (issue #556 §3.6): work-driven, two per process, one per feed and per host across
        // replicas. Only work a user or the feed's auto-download asked for, so there is no manual run; its counts are
        // news operations data and follow news.read. The stale window covers the longest download's total deadline.
        new(JobType.PodcastAudioDownload, typeof(Odyssey.Core.Internet.News.Podcasts.PodcastAudioDownloadJob), Odyssey.Core.Internet.News.Podcasts.PodcastTiming.DownloadTick,
            Cadence: null, DynamicCadence: false,
            StaleAfter: Odyssey.Core.Internet.News.Podcasts.PodcastTiming.DownloadStaleAfter,
            ManualRunClaims: [],
            DetailReadClaim: PermissionClaims.NewsRead,
            ManualRunSupported: false),
        // Podcast audio retention (issue #556 §3.7): a daily pass per process, recorded only when it released audio, so
        // it is work-driven here. A manual run releases only what the next pass would, under the claim that sets the
        // auto-delete rule; its counts follow news.read.
        new(JobType.PodcastAudioRetention, typeof(Odyssey.Core.Internet.News.Podcasts.PodcastAudioRetentionJob), Odyssey.Core.Internet.News.Podcasts.PodcastAudioRetentionJob.Poll,
            Cadence: null, DynamicCadence: false,
            StaleAfter: Odyssey.Core.Internet.News.Podcasts.PodcastTiming.RetentionStaleAfter,
            ManualRunClaims: [PermissionClaims.NewsFeedsUpdate],
            DetailReadClaim: PermissionClaims.NewsRead),
        // AI recipe import (issue #602 §11, R2-N2). The queue only sends what a user consented to, so no manual run; its
        // stale window is above the lease at the largest timeout. Retention may run on demand by a recipes.import holder.
        new(JobType.RecipeImport, typeof(Odyssey.Core.Recipes.Import.RecipeImportQueueJob), Odyssey.Core.Recipes.Import.RecipeImportJobTiming.Tick,
            Cadence: null, DynamicCadence: false,
            StaleAfter: Odyssey.Core.Recipes.Import.RecipeImportJobTiming.Lease(Odyssey.Core.Recipes.Import.RecipeImportJobTiming.MaxTimeoutSeconds) + TimeSpan.FromMinutes(5),
            ManualRunClaims: [PermissionClaims.RecipesImport],
            DetailReadClaim: PermissionClaims.RecipesImport,
            ManualRunSupported: false),
        new(JobType.RecipeImportRetention, typeof(Odyssey.Core.Recipes.Import.RecipeImportRetentionJob), Odyssey.Core.Recipes.Import.RecipeImportJobTiming.RetentionPoll,
            Cadence: null, DynamicCadence: false,
            StaleAfter: TimeSpan.FromHours(3),
            ManualRunClaims: [PermissionClaims.RecipesImport],
            DetailReadClaim: PermissionClaims.RecipesImport),
        // Full-article extraction (issue #605 §3, A#6). Work-driven: it only fetches what a reader asked for, so no manual
        // run; its stale window is above the AI lease at the largest timeout. Its counts are news.read data.
        new(JobType.NewsArticleExtraction, typeof(Odyssey.Core.Internet.News.Extraction.NewsArticleExtractionQueueJob), Odyssey.Core.Internet.News.Extraction.NewsExtractionTiming.Tick,
            Cadence: null, DynamicCadence: false,
            StaleAfter: Odyssey.Core.Internet.News.Extraction.NewsExtractionTiming.StaleAfter,
            ManualRunClaims: [],
            DetailReadClaim: PermissionClaims.NewsRead,
            ManualRunSupported: false),
        // Contracts' scheduled transactions (issue #776). No manual run: an opt-in, a schedule change and a move-back
        // already make the contract due on the next tick. Its counts are contracts.read data.
        new(JobType.ScheduledTransactions, typeof(ScheduledTransactionsJob), ScheduledTransactionsJob.Tick,
            Cadence: null, DynamicCadence: false,
            StaleAfter: ScheduledTransactionsJob.StaleAfter,
            ManualRunClaims: [],
            DetailReadClaim: PermissionClaims.ContractsRead,
            ManualRunSupported: false),
    ];

    /// <summary>Periodic jobs that keep the run log itself; they record no runs and have no entry.</summary>
    public static readonly IReadOnlyList<Type> Infrastructure = [typeof(JobRunMaintenanceJob)];

    private static readonly Dictionary<JobType, JobCatalogueEntry> ByType = Entries.ToDictionary(entry => entry.JobType);

    public static JobCatalogueEntry Get(JobType jobType) => ByType[jobType];

    /// <summary>
    /// Resolves a route segment to a job: a member NAME (any case) of a catalogued job, never a number and never the
    /// <c>Unknown</c> sentinel — anything else is an unknown job, which the endpoint answers <c>404</c> (A14).
    /// <see cref="Enum.TryParse{TEnum}(string?, bool, out TEnum)"/> also accepts a comma-composed list and ORs the
    /// members (<c>ExchangeRateSync,Weather</c> is <c>3</c>, another job), so the parsed value must round-trip to the
    /// exact name that was sent.
    /// </summary>
    public static bool TryResolve(string? value, out JobCatalogueEntry entry)
    {
        entry = null!;
        if (string.IsNullOrEmpty(value) || !char.IsLetter(value[0])
            || !Enum.TryParse<JobType>(value, ignoreCase: true, out var jobType)
            || !string.Equals(jobType.ToString(), value, StringComparison.OrdinalIgnoreCase)
            || !ByType.TryGetValue(jobType, out var found))
        {
            return false;
        }

        entry = found;
        return true;
    }
}
