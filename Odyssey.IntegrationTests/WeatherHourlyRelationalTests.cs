using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Odyssey.Context;
using Odyssey.Context.Secrets;
using Odyssey.Core;
using Odyssey.Core.Weather;
using Odyssey.Dtos.Journal;
using Odyssey.MigrationService;
using Xunit;

namespace Odyssey.IntegrationTests;

/// <summary>
/// The two raw-SQL pieces of hourly measured weather (issue #724) on a real MariaDB: the persisted Frost pause's
/// monotonic upsert, and the hourly-switch cap gate's row lock, which the fast tiers skip.
/// </summary>
[Collection(MariaDbPrivateDatabaseCollection.Name)]
public class WeatherHourlyRelationalTests(MariaDbFixture fixture)
{
    private const string Database = "odyssey_weather_hourly";
    private const string AdminId = "weather-admin";
    private static readonly DateTime Noon = new(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);

    [SkippableFact]
    public async Task The_pause_upsert_inserts_once_and_never_shortens()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        await MigratedAsync();
        var pause = new WeatherFrostPause(Scopes());

        await pause.RaiseAsync(TimeSpan.FromHours(2), Noon, CancellationToken.None);
        await pause.RaiseAsync(TimeSpan.FromMinutes(5), Noon, CancellationToken.None);
        await Task.WhenAll(
            pause.RaiseAsync(TimeSpan.FromHours(3), Noon, CancellationToken.None),
            pause.RaiseAsync(TimeSpan.FromHours(1), Noon, CancellationToken.None));

        await using var context = NewContext();
        var row = await context.WeatherProviderPauses.AsNoTracking().SingleAsync();
        Assert.Equal((WeatherFrostPause.Provider, Noon.AddHours(3)), (row.Provider, row.PausedUntilUtc));
    }

    [SkippableFact]
    public async Task The_cap_gate_lets_only_one_of_two_concurrent_switch_ons_through()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        await MigratedAsync();
        var first = await PointAsync();
        var second = await PointAsync();

        var results = await Task.WhenAll(TurnOnAsync(first), TurnOnAsync(second));

        Assert.Single(results, r => r is null);
        Assert.Single(results, r => r is DomainUnprocessableException { Errors: { } errors } && errors.ContainsKey("hourlyHistoryEnabled"));
        await using var context = NewContext();
        Assert.Equal(1, await context.WeatherPoints.CountAsync(p => p.HourlyHistoryEnabled));
        Assert.Equal(WeatherCapGates.HourlyHistory, (await context.WeatherCapGates.AsNoTracking().SingleAsync()).Name);
    }

    [SkippableFact]
    public async Task A_held_gate_turns_into_a_503_after_the_bounded_wait()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        await MigratedAsync();
        var point = await PointAsync();

        await using var holder = NewContext();
        await using var transaction = await holder.Database.BeginTransactionAsync();
        await WeatherCapGates.EnterAsync(holder, WeatherCapGates.HourlyHistory, CancellationToken.None);

        var ex = await TurnOnAsync(point);

        Assert.IsType<WeatherCapGateBusyException>(ex);
        Assert.Equal((503, 2), (((WeatherCapGateBusyException)ex!).StatusCode, ex.RetryAfterSeconds!.Value));
    }

    private async Task<DomainException?> TurnOnAsync(Guid pointId)
    {
        await using var context = NewContext();
        var service = Service(context);
        var current = (await service.GetAsync(pointId, CancellationToken.None))!;
        try
        {
            await service.UpdateAsync(pointId, new UpdateWeatherPoint
            {
                Name = current.Name,
                Latitude = current.Site.Latitude,
                Longitude = current.Site.Longitude,
                AltitudeMeters = current.Site.AltitudeMeters,
                TimeZoneId = current.Site.TimeZoneId,
                ForecastEnabled = current.ForecastEnabled,
                HistoryEnabled = current.HistoryEnabled,
                IsTracked = current.IsTracked,
                SettingsVersion = current.SettingsVersion,
                HourlyHistoryEnabled = true,
            }, AdminId, CancellationToken.None);
            return null;
        }
        catch (DomainException ex)
        {
            return ex;
        }
    }

    private static WeatherPointService Service(OdysseyContext context)
    {
        var time = new FakeTimeProvider(Noon);
        var fetch = new WeatherFetchService(context, new NoForecasts(), new NoObservations(), new Settings(), new NoSecrets(), time);
        return new WeatherPointService(context, fetch, new Settings(), new RelationalWeatherHistoryPurger(context), time);
    }

    private async Task<Guid> PointAsync()
    {
        await using var context = NewContext();
        var point = await Service(context).CreateAsync(new NewWeatherPoint
        {
            Name = "Hourly " + Guid.NewGuid().ToString("N")[..6],
            Latitude = 59.91273m,
            Longitude = 10.75027m,
            TimeZoneId = "Europe/Oslo",
            ForecastEnabled = false,
            HistoryEnabled = true,
            IsTracked = false,
        }, AdminId, CancellationToken.None);
        return point.WeatherPointId;
    }

    private IServiceScopeFactory Scopes() =>
        new ServiceCollection().AddScoped(_ => NewContext()).BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();

    private async Task MigratedAsync()
    {
        await fixture.CreateMigratedDatabaseAsync(Database);
        await using var context = NewContext();
        await AttributionUsers.EnsureAsync(context, AdminId);
    }

    private OdysseyContext NewContext() => new(new DbContextOptionsBuilder<OdysseyContext>()
        .UseMySql(fixture.ConnectionStringFor(Database), ServerVersion.AutoDetect(fixture.OdysseyConnectionString))
        .Options);

    /// <summary>A cap of one, so the second of two switch-ons is over it.</summary>
    private sealed class Settings : IWeatherSettingsLookup
    {
        public Task<WeatherSettings> GetAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new WeatherSettings("ops@example.org", 60, 1, null, false));
    }

    private sealed class NoSecrets : ISecretSettingsReader
    {
        public Task<SecretResult> GetAsync(string key, CancellationToken cancellationToken = default) => Task.FromResult(SecretResult.NotSet);
    }

    private sealed class NoForecasts : IWeatherForecastSource
    {
        public Task<ForecastFetchResult> FetchAsync(
            WeatherSiteQuery site, string contact, string? ifModifiedSince, TimeSpan budget, CancellationToken cancellationToken) =>
            Task.FromResult(new ForecastFetchResult(WeatherFetchOutcome.NotModified));
    }

    private sealed class NoObservations : IWeatherObservationSource
    {
        public Task<StationLookupResult> FindStationAsync(WeatherSiteQuery site, WeatherMeasureGroup group, string contact, string clientId, CancellationToken cancellationToken) =>
            Task.FromResult(new StationLookupResult(true, null));

        public Task<ObservationFetchResult> FetchDailyAsync(
            IReadOnlyCollection<string> stationIds, IReadOnlyCollection<string> elements, DateOnly from, DateOnly to, string contact, string clientId, CancellationToken cancellationToken) =>
            Task.FromResult(new ObservationFetchResult(true, []));

        public Task<StationDescribeResult> DescribeStationsAsync(
            IReadOnlyCollection<string> stationIds, string contact, string clientId, CancellationToken cancellationToken) =>
            Task.FromResult(new StationDescribeResult(true, []));
    }
}
