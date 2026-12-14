using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Odyssey.Context;
using Odyssey.Context.Secrets;
using Odyssey.Core.Weather;
using Odyssey.Dtos.Weather;
using LocationEntity = Odyssey.Context.Location;

namespace Odyssey.Core.Tests;

/// <summary>A weather point a test created, and the place of the same name linked to it.</summary>
internal sealed record TestPoint(Guid Id, Guid LocationId, string Name);

/// <summary>The former enable/configure call in its point shape: a <c>PUT</c> that keeps the name and position.</summary>
internal static class WeatherPointServiceTestExtensions
{
    public static async Task<WeatherPointUpdateResult?> SetAsync(
        this WeatherPointService service, Guid pointId, bool forecast, bool history, bool tracked,
        decimal? latitude = null, decimal? longitude = null, string? zone = null)
    {
        var current = await service.GetAsync(pointId, CancellationToken.None);
        if (current is null)
        {
            return null;
        }

        return await service.UpdateAsync(pointId, Update(current, forecast, history, tracked, latitude, longitude, zone),
            WeatherTestHarness.AdminId, CancellationToken.None);
    }

    public static UpdateWeatherPoint Update(
        ExistingWeatherPoint current, bool? forecast = null, bool? history = null, bool? tracked = null,
        decimal? latitude = null, decimal? longitude = null, string? zone = null) => new()
        {
            Name = current.Name,
            Latitude = latitude ?? current.Site.Latitude,
            Longitude = longitude ?? current.Site.Longitude,
            AltitudeMeters = current.Site.AltitudeMeters,
            TimeZoneId = zone ?? current.Site.TimeZoneId,
            ForecastEnabled = forecast ?? current.ForecastEnabled,
            HistoryEnabled = history ?? current.HistoryEnabled,
            IsTracked = tracked ?? current.IsTracked,
            SettingsVersion = current.SettingsVersion,
        };
}

/// <summary>A clock the weather tests move by hand.</summary>
internal sealed class ManualTime(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;

    public override DateTimeOffset GetUtcNow() => Now;

    public void Advance(TimeSpan by) => Now += by;
}

internal sealed class FakeWeatherSettings : IWeatherSettingsLookup
{
    public WeatherSettings Value { get; set; } = new("ops@example.org", 60, 5, null, false);

    public Task<WeatherSettings> GetAsync(CancellationToken cancellationToken = default) => Task.FromResult(Value);
}

internal sealed class FakeSecrets : ISecretSettingsReader
{
    public SecretResult Frost { get; set; } = SecretResult.NotSet;

    public Task<SecretResult> GetAsync(string key, CancellationToken cancellationToken = default) => Task.FromResult(Frost);
}

/// <summary>A forecast source answering from a delegate; counts calls and records the site it was sent.</summary>
internal sealed class StubForecastSource : IWeatherForecastSource
{
    public Func<WeatherSiteQuery, Task<ForecastFetchResult>> Respond { get; set; } =
        _ => Task.FromResult(new ForecastFetchResult(WeatherFetchOutcome.NotModified));

    public int Calls { get; private set; }

    public WeatherSiteQuery? LastSite { get; private set; }

    public async Task<ForecastFetchResult> FetchAsync(
        WeatherSiteQuery site, string contact, string? ifModifiedSince, TimeSpan budget, CancellationToken cancellationToken)
    {
        Calls++;
        LastSite = site;
        return await Respond(site);
    }
}

internal sealed class StubObservationSource : IWeatherObservationSource
{
    /// <summary>The station every group finds unless <see cref="Stations"/> says otherwise; null finds none.</summary>
    public string? StationId { get; set; } = "SN18700";

    /// <summary>Per-group answers, overriding <see cref="StationId"/> (a null value finds none).</summary>
    public Dictionary<WeatherMeasureGroup, string?> Stations { get; } = [];

    public Func<DateOnly, DateOnly, ObservationFetchResult> Daily { get; set; } = (_, _) => new ObservationFetchResult(true, []);

    public int StationCalls { get; private set; }

    public List<WeatherMeasureGroup> LookedUp { get; } = [];

    public List<(DateOnly From, DateOnly To)> DailyCalls { get; } = [];

    public List<IReadOnlyCollection<string>> DailyStations { get; } = [];

    /// <summary>When set, answers every lookup in place of <see cref="StationId"/> and <see cref="Stations"/>.</summary>
    public Func<WeatherMeasureGroup, StationLookupResult>? Lookup { get; set; }

    /// <summary>Runs while a station lookup is "out" — how a test fences a lookup off mid-call.</summary>
    public Func<Task>? DuringLookup { get; set; }

    public async Task<StationLookupResult> FindStationAsync(
        WeatherSiteQuery site, WeatherMeasureGroup group, string contact, string clientId, CancellationToken cancellationToken)
    {
        StationCalls++;
        LookedUp.Add(group);
        if (DuringLookup is { } during)
        {
            await during();
        }

        if (Lookup is { } lookup)
        {
            return lookup(group);
        }

        var id = Stations.TryGetValue(group, out var station) ? station : StationId;
        return new StationLookupResult(true, id is null ? null : Describe(id, new FoundStation(id, $"STATION {id}", 4.2, 90)));
    }

    /// <summary>Per-lookup extras: the municipality and position a found station carries (issue #657).</summary>
    public Func<string, FoundStation, FoundStation> Describe { get; set; } =
        (_, station) => station with { Municipality = "OSLO", Latitude = 59.942m, Longitude = 10.72m };

    /// <summary>The by-id catalogue answer; the default describes every asked id.</summary>
    public Func<IReadOnlyCollection<string>, StationDescribeResult> Catalogue { get; set; } = ids =>
        new StationDescribeResult(true, [.. ids.Select(id => new DescribedStation(id, $"STATION {id}", "OSLO", 59.942m, 10.72m, 94))]);

    public List<IReadOnlyCollection<string>> DescribeCalls { get; } = [];

    public Task<StationDescribeResult> DescribeStationsAsync(
        IReadOnlyCollection<string> stationIds, string contact, string clientId, CancellationToken cancellationToken)
    {
        DescribeCalls.Add([.. stationIds]);
        return Task.FromResult(Catalogue(stationIds));
    }

    /// <summary>Runs while a daily request is "out" — how a test acts from another request mid-fetch.</summary>
    public Func<Task>? DuringDaily { get; set; }

    /// <summary>Answers every requested station with the delegate's days, so each group finds its station's values.</summary>
    public async Task<ObservationFetchResult> FetchDailyAsync(
        IReadOnlyCollection<string> stationIds, IReadOnlyCollection<string> elements, DateOnly from, DateOnly to,
        string contact, string clientId, CancellationToken cancellationToken)
    {
        DailyCalls.Add((from, to));
        DailyStations.Add(stationIds);
        if (DuringDaily is { } during)
        {
            await during();
        }

        var result = Daily(from, to);
        return result with
        {
            Days = [.. stationIds.SelectMany(id => result.Days.Select(day => day with { StationId = id }))],
        };
    }
}

/// <summary>
/// MET's feed endpoints (issue #696) as a delegate over the request path and query. Unanswered requests get a 404,
/// so a test that sends nothing it did not expect fails on the count, not on a hang.
/// </summary>
internal sealed class StubFeedHandler : HttpMessageHandler
{
    public Func<HttpRequestMessage, HttpResponseMessage?> Respond { get; set; } = _ => null;

    public List<string> Requests { get; } = [];

    public int Count(string pathPart) => Requests.Count(r => r.Contains(pathPart, StringComparison.Ordinal));

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        lock (Requests)
        {
            Requests.Add(request.RequestUri!.PathAndQuery);
        }

        return Task.FromResult(Respond(request) ?? new HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
    }

    public static HttpResponseMessage Json(string body, DateTimeOffset? expires = null)
    {
        var response = new HttpResponseMessage(System.Net.HttpStatusCode.OK)
        {
            Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
        };
        if (expires is { } e)
        {
            response.Content.Headers.Expires = e;
        }

        return response;
    }

    public static HttpResponseMessage Fixture(string name, DateTimeOffset? expires = null) =>
        Json(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "WeatherFeeds", name)), expires);

    public static HttpResponseMessage Status(System.Net.HttpStatusCode status, string body = "") =>
        new(status) { Content = new StringContent(body) };
}

internal static class WeatherFeedServices
{
    /// <summary>The feed half of a job's service graph, over the harness's stub MET and clock.</summary>
    public static IServiceCollection AddWeatherFeedsFor(this IServiceCollection services, WeatherTestHarness h) =>
        services
            .AddSingleton(h.FeedProvider)
            .AddScoped(sp => h.Feeds(sp.GetRequiredService<OdysseyContext>()));
}

/// <summary>
/// One shared EF InMemory store and the weather services over it. <see cref="NewContext"/> opens another
/// context on the same store, which is how the fencing tests act "from another request" mid-fetch.
/// </summary>
internal sealed class WeatherTestHarness : IDisposable
{
    public const string AdminId = "weather-admin";

    private readonly string name = Guid.NewGuid().ToString();
    // One root for every harness: a root per instance builds a new EF service provider each time.
    private static readonly InMemoryDatabaseRoot root = new();
    private readonly List<OdysseyContext> contexts = [];

    public WeatherTestHarness(DateTimeOffset? now = null)
    {
        Time = new ManualTime(now ?? new DateTimeOffset(2026, 10, 23, 12, 0, 0, TimeSpan.Zero));
        Context = NewContext();
    }

    public ManualTime Time { get; }

    public OdysseyContext Context { get; }

    public FakeWeatherSettings Settings { get; } = new();

    public FakeSecrets Secrets { get; } = new();

    public StubForecastSource Forecasts { get; } = new();

    public StubObservationSource Observations { get; } = new();

    public OdysseyContext NewContext()
    {
        var context = new OdysseyContext(new DbContextOptionsBuilder<OdysseyContext>()
            .UseInMemoryDatabase(name, root)
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options);
        contexts.Add(context);
        return context;
    }

    public WeatherFetchService Fetch(OdysseyContext? context = null) =>
        new(context ?? Context, Forecasts, Observations, Settings, Secrets, Time, catalogue: Catalogue);

    /// <summary>The station catalogue writer, each call on a context of its own over the same store (issue #657).</summary>
    public IWeatherStationCatalogue Catalogue
    {
        get => catalogue ??= new WeatherStationCatalogue(new ServiceCollection()
            .AddScoped(_ => NewContext())
            .BuildServiceProvider()
            .GetRequiredService<IServiceScopeFactory>());
        set => catalogue = value;
    }

    private IWeatherStationCatalogue? catalogue;

    public StubFeedHandler FeedHttp { get; } = new();

    public WeatherFeedProviderState FeedProvider => feedProvider ??= new WeatherFeedProviderState(Time);

    private WeatherFeedProviderState? feedProvider;

    public WeatherFeedFetchService Feeds(OdysseyContext? context = null)
    {
        var http = new HttpClient(FeedHttp, disposeHandler: false) { BaseAddress = new Uri(MetNorwayForecastSource.BaseAddress) };
        return new WeatherFeedFetchService(
            context ?? Context, new MetAlertsSource(http, FeedProvider), new MetSunSource(http), new MetMoonSource(http),
            new MetAirQualitySource(http), Settings, FeedProvider, Time);
    }

    public WeatherFeedReadService FeedRead(OdysseyContext? context = null) => new(context ?? NewContext(), Settings, Time);

    public WeatherReadService Read(OdysseyContext? context = null) =>
        new(context ?? Context, Fetch(context), Settings, Time);

    public WeatherHistoryReadService HistoryRead(OdysseyContext? context = null)
    {
        var c = context ?? NewContext();
        return new(c, Fetch(c), Settings, Time);
    }

    public WeatherBatchReadService Batch(OdysseyContext? context = null) =>
        new(context ?? NewContext(), Settings, Time);

    public WeatherPointService Admin(OdysseyContext? context = null)
    {
        var c = context ?? Context;
        return new WeatherPointService(c, Fetch(c), Settings, new TrackedWeatherHistoryPurger(c), Time, feedProvider: FeedProvider);
    }

    public async Task<LocationEntity> AddLocationAsync(
        string name = "Home", decimal latitude = 59.91273m, decimal longitude = 10.75027m, string zone = "Europe/Oslo",
        bool archived = false)
    {
        var now = Time.GetUtcNow().UtcDateTime;
        var location = new LocationEntity
        {
            LocationId = Guid.NewGuid(),
            Name = name,
            Latitude = latitude,
            Longitude = longitude,
            AltitudeMeters = 12,
            TimeZoneId = zone,
            Archived = archived ? now : null,
            CreatedAt = now,
            UpdatedAt = now,
        };
        Context.Locations.Add(location);
        await Context.SaveChangesAsync();
        Context.ChangeTracker.Clear();
        return location;
    }

    /// <summary>
    /// A weather point created through the Admin service the way production gets one, at the position
    /// <see cref="AddLocationAsync"/> gives a place by default (or at <paramref name="latitude"/>/<paramref name="longitude"/>),
    /// with a place of the same name at the same position — so that place's nearest point is this one (issue #665).
    /// </summary>
    public async Task<TestPoint> EnableAsync(
        string name = "Home", bool tracked = true, string zone = "Europe/Oslo", bool forecast = true, bool history = true,
        decimal latitude = 59.91273m, decimal longitude = 10.75027m)
    {
        var location = await AddLocationAsync(name, latitude, longitude, zone: zone);
        var point = await Admin().CreateAsync(new NewWeatherPoint
        {
            Name = name,
            Latitude = location.Latitude,
            Longitude = location.Longitude,
            AltitudeMeters = location.AltitudeMeters,
            TimeZoneId = zone,
            ForecastEnabled = forecast,
            HistoryEnabled = history,
            IsTracked = tracked,
        }, AdminId, CancellationToken.None);
        Context.ChangeTracker.Clear();
        return new TestPoint(point.WeatherPointId, location.LocationId, name);
    }

    /// <summary>A Locationforecast run: hourly steps from <paramref name="fromUtc"/>, all at one temperature.</summary>
    public static ForecastFetchResult Run(DateTime issuedUtc, DateTime fromUtc, int hours, decimal temperature, string symbol = "cloudy") =>
        new(WeatherFetchOutcome.Ok,
            new ForecastPayload(issuedUtc, Enumerable.Range(0, hours).Select(h => new ForecastStepData(
                fromUtc.AddHours(h), 1, temperature, 70, 50, 1010, 3, 6, 180, 0.5m, symbol, 0.5m, 20, null, null)).ToList()),
            ExpiresUtc: issuedUtc.AddMinutes(30),
            LastModified: "Fri, 23 Oct 2026 11:30:00 GMT");

    public void Dispose()
    {
        foreach (var context in contexts)
        {
            context.Dispose();
        }
    }
}
