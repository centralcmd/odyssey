using Odyssey.Core.FileStorage.Files;
using Odyssey.Core.Journal.Originals;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Odyssey.Context;
using Odyssey.Core.Configuration;
using Odyssey.Core.FileStorage;
using Odyssey.Core.Jobs;
using Odyssey.Core.Journal.Thumbnails;
using Odyssey.Core.Finance;
using Odyssey.Core.Finance.ContractSchedules;
using Odyssey.Core.Finance.ExchangeRateSync;
using Odyssey.Core.Finance.Instruments;
using Odyssey.Core.Internet.News;
using Odyssey.Core.Internet.News.Extraction;
using Odyssey.Core.Recipes.Import;
using Odyssey.Core.SystemSettings;
using Odyssey.Core.Weather;
using Odyssey.Worker.Hosting;
using Odyssey.Worker.Thumbnails;

namespace Odyssey.Worker;

/// <summary>
/// The worker's whole service graph, in one method so the tests build exactly what production runs.
/// </summary>
public static class WorkerHost
{
    public static HostApplicationBuilder AddOdysseyWorker(this HostApplicationBuilder builder)
    {
        var services = builder.Services;

        // Always a real database: a job's coordination (leases, concurrency tokens) lives in the rows it
        // works on, and an in-memory database would be a private, empty copy the API never sees.
        var connectionString = builder.Configuration.GetRequiredConnectionString("OdysseyConnection");
        // No NewsQueryCommandInterceptor here, unlike the API: the worker's news jobs run their news-query-tagged reads
        // without the API's per-statement limit. Kept as it was when the registration was shared (issue #718, DU-7);
        // whether the worker should take the limit too is an open question, not a decision recorded anywhere.
        services.AddOdysseyDbContext(connectionString);

        services.AddMemoryCache();
        services.AddSingleton(TimeProvider.System);
        AddReadOnlyKeyRing(builder);
        services.AddSecretSettingsReading();

        // Jobs. Each is an Odyssey.Core.Jobs.IPeriodicJob, written and tested in Odyssey.Core.
        services.AddWeatherFetching();
        services.AddPeriodicJob<WeatherScheduleJob>();
        services.AddExchangeRateSync();
        services.AddPeriodicJob<ExchangeRateSyncJob>();
        // Instrument prices (issue #446) with the production sources (Tiingo, issue #447). The job sends nothing until an
        // Admin pastes a source's token and enables a binding.
        services.AddProductionInstrumentPriceSources();
        services.AddPeriodicJob<Odyssey.Core.Finance.Instruments.Sync.InstrumentPriceSyncJob>();
        // The file store (issue #346 A3): shared with the API, which serves and writes; here the maintenance job
        // erases released files, sweeps abandoned writes, scrubs and reconciles the disk. The job verifies the volumes
        // before its first pass, so a failing verdict holds it alone.
        services.AddFileStorage();
        services.AddPeriodicJob<FileStorageMaintenanceJob>();
        // Photo thumbnails (issue #362): the job and the Magick.NET decoder run here and nowhere else. A failing
        // self-test or volume holds this job alone (it reports PolicyFailed or StorageUnavailable); the others run on.
        services.AddPhotoThumbnails();
        // Photo originals (issue #428): the content source the thumbnail job reads through, and the writer the demo
        // files use.
        services.AddPhotoOriginals();
        // Files on the store (issue #448): the three file areas, their writer and content source.
        services.AddStoredFiles();
        // The demo files and photos (Development/Testing only, DemoDataGate): written onto the store once the API has
        // initialised the volumes, with the rows that name them. The migrations job seeds the rest of the demo set.
        services.AddSingleton<Odyssey.Worker.DemoData.DemoFileSeeder>();
        services.AddHostedService<Odyssey.Worker.DemoData.DemoFileSeedingService>();
        // News reader (issue #470): the NewsArticles storage feature and the egress client, shared with the API, and the
        // fetch job — purge, fetch, ingest, images and maintenance — which runs here only (§7.9: the API makes no
        // outbound request). Every replica runs it; the per-feed leases and the host throttle rows coordinate them.
        services.AddNewsReader();
        services.AddNewsFeedFetching();
        services.AddPeriodicJob<Odyssey.Core.Internet.News.Jobs.NewsFeedJob>();
        services.AddPeriodicJob<Odyssey.Core.Internet.News.Podcasts.PodcastAudioDownloadJob>();
        services.AddPeriodicJob<Odyssey.Core.Internet.News.Podcasts.PodcastAudioRetentionJob>();
        // Full-article extraction (issue #605 §3): fetches article pages through NewsEgress, like the feed job.
        services.AddPeriodicJob<Odyssey.Core.Internet.News.Extraction.NewsArticleExtractionQueueJob>();
        // Recurrence keys (issue #519 §11): keys every pre-#519 series in the background, one locked series at a time.
        services.AddPeriodicJob<Odyssey.Core.Journal.RecurrenceKeyBackfillJob>();
        services.AddSingleton<IPhotoThumbnailRenderer, MagickThumbnailRenderer>();
        services.AddSingleton<IThumbnailDecoderSelfTest, MagickDecoderSelfTest>();
        services.AddPeriodicJob<PhotoThumbnailJob>();
        // AI file analysis (issue #444): extraction runs here, never in the API. The registration is shared with the
        // API (one redirect, credential and retry posture); the job re-checks each consent before sending, one job per
        // process at a time. This container therefore needs egress to the provider host (docs/deployment.md).
        services.AddFileAnalysis(builder.Configuration);
        services.AddPeriodicJob<FileAnalysisQueueJob>();
        // AI recipe import (issue #602): its own queue and named client beside statement analysis, plus the retention
        // job that purges finished imports' content. Same egress need as file analysis.
        services.AddRecipeImport();
        services.AddPeriodicJob<Odyssey.Core.Recipes.Import.RecipeImportQueueJob>();
        services.AddPeriodicJob<Odyssey.Core.Recipes.Import.RecipeImportRetentionJob>();
        // AI full-article extraction (issue #605 Phase 2): the extraction queue job above sends an AI row's page text
        // through its own named client and circuit breaker. Same egress need as file analysis.
        services.AddNewsAiExtraction();
        // Contracts' scheduled transactions (issue #776): creates the payments of opted-in contracts ahead of time and turns
        // the ones whose date passed Overdue. The API only marks a contract due.
        services.AddScheduledTransactions();
        services.AddPeriodicJob<ScheduledTransactionsJob>();
        // The shared run log's upkeep (issue #409 §3.4, §3.6): the stale-run sweep every 5 minutes, the retention
        // prune once an hour. Infrastructure, not a catalogue job: it records no runs of its own.
        services.AddJobRunRecording();
        services.AddPeriodicJob<JobRunMaintenanceJob>();

        return builder;
    }

    /// <summary>
    /// The API's Data Protection key ring, read-only. A job reads the encrypted secret store (the Frost client
    /// id today), so this container can decrypt every stored credential — the second container that can,
    /// after the API, and a deliberate trade-off recorded in docs/deployment.md. It never writes the ring:
    /// automatic key generation is off, so the API stays the only key writer, and the same application name
    /// is what makes the API's keys the ones this host derives from.
    /// </summary>
    private static void AddReadOnlyKeyRing(HostApplicationBuilder builder)
    {
        var dataProtection = builder.Services.AddDataProtection()
            .SetApplicationName(DataProtectionKeyRing.ApplicationName)
            .DisableAutomaticKeyGeneration();

        var keysPath = builder.Configuration["DataProtection:KeysPath"];
        if (!string.IsNullOrWhiteSpace(keysPath))
        {
            dataProtection.PersistKeysToFileSystem(new DirectoryInfo(keysPath));
        }
    }

}
