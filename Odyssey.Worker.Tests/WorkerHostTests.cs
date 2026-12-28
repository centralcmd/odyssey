using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Odyssey.Context.Secrets;
using Odyssey.Core.SystemSettings;
using Odyssey.Core.FileStorage;
using Odyssey.Core.Finance.ExchangeRateSync;
using Odyssey.Core.Weather;
using Odyssey.Testing;
using Odyssey.Worker.Hosting;
using Xunit;

namespace Odyssey.Worker.Tests;

/// <summary>
/// The worker's service graph as production builds it (<see cref="WorkerHost.AddOdysseyWorker"/>): it
/// resolves, it runs the weather job, and its key ring reads the API's keys without ever writing one.
/// Nothing here starts the host, so no test sends a request to MET or opens a database connection.
/// </summary>
[Trait("Category", "SourceLint")]
public sealed class WorkerHostTests : IDisposable
{
    private readonly DirectoryInfo keys = Directory.CreateTempSubdirectory("odyssey-worker-keys-");

    public void Dispose() => keys.Delete(recursive: true);

    private ServiceProvider Build(string? keysPath = null)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = "Production" });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:OdysseyConnection"] = "server=localhost;port=3306;database=odyssey;user=u;password=p;",
            ["DataProtection:KeysPath"] = keysPath ?? keys.FullName,
        });
        builder.AddOdysseyWorker();
        return builder.Services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }

    [Fact]
    public void The_graph_resolves_and_hosts_the_weather_job()
    {
        using var provider = Build();

        Assert.Contains(provider.GetServices<IHostedService>(), service => service is PeriodicJobService<WeatherScheduleJob>);
        using var scope = provider.CreateScope();
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<WeatherFetchService>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<ISecretSettingsReader>());
    }

    [Fact]
    public void The_graph_hosts_the_instrument_price_sync_with_exactly_the_tiingo_source()
    {
        using var provider = Build();

        Assert.Contains(provider.GetServices<IHostedService>(),
            service => service is PeriodicJobService<Odyssey.Core.Finance.Instruments.Sync.InstrumentPriceSyncJob>);
        using var scope = provider.CreateScope();
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<Odyssey.Core.Finance.Instruments.Sync.InstrumentPriceSyncService>());

        // Issue #447: Tiingo is the one production source, registered through the framework's transport.
        var catalogue = provider.GetRequiredService<Odyssey.Core.Finance.Instruments.Sources.InstrumentPriceSourceCatalogue>();
        var source = Assert.Single(catalogue.All);
        Assert.Equal(Odyssey.Core.Finance.Instruments.Sources.Tiingo.TiingoPriceSource.SourceKey, source.Key);
        Assert.IsType<Odyssey.Core.Finance.Instruments.Sources.Tiingo.TiingoPriceSource>(source);
        var client = provider.GetRequiredService<IHttpClientFactory>()
            .CreateClient(Odyssey.Core.Finance.Instruments.Sources.SourceHttpLimits.ClientName(source.Key));
        Assert.Equal(new Uri("https://api.tiingo.com/"), client.BaseAddress);

        // AC 7: the transport follows no redirect and carries no certificate callback that could weaken TLS.
        var handler = provider.GetRequiredService<IHttpMessageHandlerFactory>()
            .CreateHandler(Odyssey.Core.Finance.Instruments.Sources.SourceHttpLimits.ClientName(source.Key));
        while (handler is DelegatingHandler delegating)
        {
            handler = delegating.InnerHandler!;
        }

        var sockets = Assert.IsType<System.Net.Http.SocketsHttpHandler>(handler);
        Assert.False(sockets.AllowAutoRedirect);
        Assert.Null(sockets.SslOptions.RemoteCertificateValidationCallback);
    }

    [Fact]
    public void The_graph_resolves_and_hosts_the_scheduled_transactions_job()
    {
        using var provider = Build();

        Assert.Contains(provider.GetServices<IHostedService>(),
            service => service is PeriodicJobService<Odyssey.Core.Finance.ContractSchedules.ScheduledTransactionsJob>);
        using var scope = provider.CreateScope();
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<Odyssey.Core.Finance.ContractSchedules.ScheduledTransactionGenerator>());
    }

    [Fact]
    public void The_graph_resolves_and_hosts_the_exchange_rate_sync_job()
    {
        using var provider = Build();

        Assert.Contains(provider.GetServices<IHostedService>(), service => service is PeriodicJobService<ExchangeRateSyncJob>);
        using var scope = provider.CreateScope();
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<ExchangeRateSyncService>());
    }

    /// <summary>A3-3: the file store's maintenance job is hosted here, on the shared registration.</summary>
    [Fact]
    public void The_graph_resolves_and_hosts_the_file_storage_maintenance_job()
    {
        using var provider = Build();

        Assert.Contains(provider.GetServices<IHostedService>(), service => service is PeriodicJobService<FileStorageMaintenanceJob>);
        using var scope = provider.CreateScope();
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<FileStorageSweeper>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IObjectStore>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<FileStorageVerifier>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<Microsoft.EntityFrameworkCore.IDbContextFactory<Odyssey.Context.OdysseyContext>>());
    }

    /// <summary>Issue #362: the thumbnail job, the real renderer and self-test, and the thumbnail service resolve here.</summary>
    [Fact]
    public void The_graph_resolves_and_hosts_the_photo_thumbnail_job()
    {
        using var provider = Build();

        Assert.Contains(provider.GetServices<IHostedService>(), service => service is PeriodicJobService<Odyssey.Core.Journal.Thumbnails.PhotoThumbnailJob>);
        Assert.IsType<Odyssey.Worker.Thumbnails.MagickThumbnailRenderer>(provider.GetRequiredService<Odyssey.Core.Journal.Thumbnails.IPhotoThumbnailRenderer>());
        Assert.IsType<Odyssey.Worker.Thumbnails.MagickDecoderSelfTest>(provider.GetRequiredService<Odyssey.Core.Journal.Thumbnails.IThumbnailDecoderSelfTest>());
        using var scope = provider.CreateScope();
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<Odyssey.Core.Journal.Thumbnails.PhotoThumbnailService>());
    }

    /// <summary>
    /// Issue #444: the file-analysis queue runs here — the job, the extraction runner, the provider client behind
    /// the shared <c>AddFileAnalysis</c> registration, and the embedded prompt template.
    /// </summary>
    [Fact]
    public void The_graph_resolves_and_hosts_the_file_analysis_queue()
    {
        using var provider = Build();

        Assert.Contains(provider.GetServices<IHostedService>(), service => service is PeriodicJobService<Core.Finance.FileAnalysisQueueJob>);
        Assert.Equal(Core.Finance.EmbeddedFileAnalysisPromptTemplate.CurrentVersion,
            provider.GetRequiredService<Core.Finance.IFileAnalysisPromptTemplate>().Version);
        using var scope = provider.CreateScope();
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<Core.Finance.FileAnalysisExtractionRunner>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<Core.Finance.FileAnalysisJobQueue>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<Core.Finance.IFileAnalysisProvider>());
    }

    /// <summary>
    /// Issue #444: the API stamps a job and the worker sends it, so both must bind the same
    /// <c>FileAnalysis</c> options from their shipped configuration — a timeout that differed would size the
    /// lease in one process for a budget the other does not use.
    /// </summary>
    [Fact]
    public void The_api_and_the_worker_ship_the_same_file_analysis_options()
    {
        static Dictionary<string, string?> Section(string project)
        {
            var configuration = new ConfigurationBuilder()
                .AddJsonFile(SourceTree.File(project, "appsettings.json"), optional: false)
                .Build();
            return configuration.GetSection("FileAnalysis").AsEnumerable(makePathsRelative: true)
                .Where(pair => pair.Value is not null)
                .ToDictionary(pair => pair.Key, pair => pair.Value);
        }

        var api = Section("Odyssey.Api");
        Assert.NotEmpty(api);
        Assert.Equal(api.OrderBy(p => p.Key), Section("Odyssey.Worker").OrderBy(p => p.Key));
    }

    /// <summary>
    /// Issue #409 AC 22: every periodic job the worker hosts has exactly one run-log catalogue entry, and every entry a
    /// hosted job — except the run log's own upkeep, declared infrastructure. A job added without an entry would run
    /// invisibly; an entry without a job would read NotTicking forever.
    /// </summary>
    [Fact]
    public void Every_hosted_job_has_exactly_one_catalogue_entry_and_every_entry_a_hosted_job()
    {
        using var provider = Build();

        var hosted = provider.GetServices<IHostedService>()
            .Select(service => service.GetType())
            .Where(type => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(PeriodicJobService<>))
            .Select(type => type.GetGenericArguments()[0])
            .ToList();
        var catalogued = Core.Jobs.JobCatalogue.Entries.Select(entry => entry.JobClass).ToList();

        Assert.Equal(hosted.Count, hosted.Distinct().Count());
        Assert.Equal(catalogued.Count, catalogued.Distinct().Count());
        Assert.Equal(
            catalogued.Concat(Core.Jobs.JobCatalogue.Infrastructure).OrderBy(type => type.FullName),
            hosted.OrderBy(type => type.FullName));
        Assert.Contains(typeof(Core.Jobs.JobRunMaintenanceJob), hosted);
        Assert.NotNull(provider.GetRequiredService<Core.Jobs.JobRunRecorder>());
        using var scope = provider.CreateScope();
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<Core.Jobs.JobRunSweeper>());
    }

    /// <summary>
    /// The demo-file seeder is in the production graph — so ValidateOnBuild covers it — and its gate holds there: in
    /// Production it returns at once, before the volume wait (which, with this graph's unreachable database, would
    /// never end) and before touching the store.
    /// </summary>
    [Fact]
    public async Task The_demo_file_seeder_is_hosted_and_does_nothing_in_production()
    {
        using var provider = Build();

        var service = Assert.Single(provider.GetServices<IHostedService>().OfType<Odyssey.Worker.DemoData.DemoFileSeedingService>());
        await service.StartAsync(CancellationToken.None);
        await service.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(service.ExecuteTask.IsCompletedSuccessfully);
        await service.StopAsync(CancellationToken.None);
    }

    /// <summary>
    /// The maintenance job verifies the volumes itself, so a failing verdict holds that job alone; the host verifies
    /// nothing before it runs, so weather and exchange-rate sync keep running (A3.2 as amended).
    /// </summary>
    [Fact]
    public void File_storage_is_verified_by_its_job_not_by_the_host()
    {
        var program = File.ReadAllText(SourceTree.File("Odyssey.Worker", "Program.cs"));
        Assert.DoesNotContain("VerifyFileStorage", program, StringComparison.Ordinal);

        using var provider = Build();
        Assert.NotNull(provider.GetRequiredService<FileStorageWorkerVerification>());
    }

    /// <summary>
    /// The isolation the file store's held job relies on, through the registration production uses: each
    /// <c>AddPeriodicJob</c> is its own hosted service, so a job held inside its run neither delays the host's start
    /// nor stops another job's runs.
    /// </summary>
    [Fact]
    public async Task A_job_held_in_its_run_holds_no_other_job_in_the_host()
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = "Production" });
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddPeriodicJob<HeldJob>();
        builder.Services.AddPeriodicJob<CountingJob>();
        using var host = builder.Build();

        await host.StartAsync().WaitAsync(TimeSpan.FromSeconds(10));
        var held = host.Services.GetRequiredService<HeldJob>();
        var counting = host.Services.GetRequiredService<CountingJob>();
        await held.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await counting.Ran.Task.WaitAsync(TimeSpan.FromSeconds(10));

        await host.StopAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(held.Cancelled);
    }

    private sealed class HeldJob : Core.Jobs.IPeriodicJob
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool Cancelled { get; private set; }

        public string Name => "held";

        public TimeSpan Interval => TimeSpan.FromHours(1);

        public async Task RunOnceAsync(CancellationToken cancellationToken)
        {
            Entered.TrySetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                Cancelled = true;
                throw;
            }
        }
    }

    private sealed class CountingJob : Core.Jobs.IPeriodicJob
    {
        public TaskCompletionSource Ran { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string Name => "counting";

        public TimeSpan Interval => TimeSpan.FromHours(1);

        public Task RunOnceAsync(CancellationToken cancellationToken)
        {
            Ran.TrySetResult();
            return Task.CompletedTask;
        }
    }

    [Fact]
    public void A_missing_connection_string_fails_at_startup()
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = "Production" });
        Assert.ThrowsAny<InvalidOperationException>(() => builder.AddOdysseyWorker());
    }

    [Fact]
    public void The_key_ring_never_generates_a_key()
    {
        using var provider = Build();

        Assert.False(provider.GetRequiredService<IOptions<KeyManagementOptions>>().Value.AutoGenerateKeys);
    }

    /// <summary>
    /// The read-only half of the trade-off in WorkerHost: a secret the API protected is readable here, and
    /// reading it leaves the key directory exactly as the API wrote it.
    /// </summary>
    [Fact]
    public void A_secret_the_api_protected_is_readable_and_nothing_is_written_to_the_ring()
    {
        // The API's configuration (Odyssey.Api/Program.cs): same application name, keys persisted to the volume.
        var api = new ServiceCollection();
        api.AddDataProtection().SetApplicationName(DataProtectionKeyRing.ApplicationName).PersistKeysToFileSystem(keys);
        api.AddSingleton<ISecretProtector, SecretProtector>();
        using var apiProvider = api.BuildServiceProvider();
        var ciphertext = apiProvider.GetRequiredService<ISecretProtector>().Protect("WeatherFrostClientId", "frost-client-id");
        var written = keys.GetFiles().Select(file => (file.Name, file.Length)).ToList();
        Assert.NotEmpty(written);

        using var provider = Build();
        var plaintext = provider.GetRequiredService<ISecretProtector>().Unprotect("WeatherFrostClientId", ciphertext);

        Assert.Equal("frost-client-id", plaintext);
        Assert.Equal(written, keys.GetFiles().Select(file => (file.Name, file.Length)).ToList());
    }

    /// <summary>
    /// Protecting is what makes Data Protection create a key; with none on the volume, the worker must refuse
    /// rather than write one the API never made.
    /// </summary>
    [Fact]
    public void An_empty_key_ring_creates_no_key_even_when_asked_to_protect()
    {
        using var provider = Build();
        var protector = provider.GetRequiredService<ISecretProtector>();

        Assert.Null(protector.Unprotect("WeatherFrostClientId", "not-a-real-payload"));
        Assert.ThrowsAny<Exception>(() => protector.Protect("WeatherFrostClientId", "frost-client-id"));
        Assert.Empty(keys.GetFiles());
    }

    /// <summary>Both hosts name the one shared constant; a literal in either would let the two drift and derive different keys.</summary>
    [Fact]
    public void Both_hosts_name_the_shared_data_protection_application_name()
    {
        foreach (var host in new[] { Path.Combine("Odyssey.Api", "Program.cs"), Path.Combine("Odyssey.Worker", "WorkerHost.cs") })
        {
            var source = File.ReadAllText(SourceTree.File(host));
            Assert.Contains($".SetApplicationName({nameof(DataProtectionKeyRing)}.{nameof(DataProtectionKeyRing.ApplicationName)})", source.Replace("Odyssey.Core.SystemSettings.", ""), StringComparison.Ordinal);
        }
    }
}
