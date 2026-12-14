using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Odyssey.Dtos.Weather;
using Odyssey.Context;
using Odyssey.Context.Secrets;
using Odyssey.Core;
using Odyssey.Core.Weather;
using Odyssey.Dtos.Journal;
using Odyssey.MigrationService;
using Xunit;

namespace Odyssey.IntegrationTests;

/// <summary>
/// Hourly measured weather (issue #724) on a real MariaDB: the persisted Frost pause's monotonic upsert, the
/// hourly-switch cap gate's row lock, the new tables' CHECK constraints and keys, and a re-fetched hour updating its
/// row — none of which the EF InMemory tiers enforce.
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

    // ── Schema: CHECK constraints, keys and delete rules ──────────────────────────────────────────

    public static TheoryData<string, string> Violations => new()
    {
        { "temperature above 60", "CK_WeatherObservationHours_Temperature" },
        { "temperature below -90", "CK_WeatherObservationHours_Temperature" },
        { "negative precipitation", "CK_WeatherObservationHours_Precipitation" },
        { "precipitation above 500", "CK_WeatherObservationHours_Precipitation" },
        { "wind above 120", "CK_WeatherObservationHours_WindSpeed" },
        { "negative gust", "CK_WeatherObservationHours_Gust" },
        { "half past the hour", "CK_WeatherObservationHours_OnTheHour" },
        { "coverage ending before it starts", "CK_WeatherObservationHourCoverages_Order" },
        { "unknown hourly station group", "CK_WeatherHourlyStations_GroupKnown" },
        { "unknown candidate group", "CK_WeatherHourlyStationCandidates_GroupKnown" },
    };

    [SkippableTheory]
    [MemberData(nameof(Violations))]
    public async Task Each_check_constraint_refuses_its_row(string violation, string constraint)
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        await MigratedAsync();
        var point = await PointAsync();

        await using var context = NewContext();
        var hour = new WeatherObservationHour { WeatherPointId = point, HourUtc = Noon.AddDays(-2), SiteVersion = 1, FetchedAtUtc = Noon };
        switch (violation)
        {
            case "temperature above 60":
                hour.AirTemperatureC = 60.1m;
                context.Add(hour);
                break;
            case "temperature below -90":
                hour.AirTemperatureC = -90.1m;
                context.Add(hour);
                break;
            case "negative precipitation":
                hour.PrecipitationMm = -0.1m;
                context.Add(hour);
                break;
            case "precipitation above 500":
                hour.PrecipitationMm = 500.1m;
                context.Add(hour);
                break;
            case "wind above 120":
                hour.WindSpeedMps = 120.1m;
                context.Add(hour);
                break;
            case "negative gust":
                hour.MaxWindGustMps = -0.1m;
                context.Add(hour);
                break;
            case "half past the hour":
                hour.HourUtc = hour.HourUtc.AddMinutes(30);
                hour.AirTemperatureC = 1;
                context.Add(hour);
                break;
            case "coverage ending before it starts":
                context.Add(new WeatherObservationHourCoverage { WeatherPointId = point, SiteVersion = 1, FromDate = new DateOnly(2026, 12, 2), ToDate = new DateOnly(2026, 12, 1) });
                break;
            case "unknown hourly station group":
                context.Add(new WeatherHourlyStation { WeatherPointId = point, Group = WeatherMeasureGroup.Cloud, ResolvedAtUtc = Noon });
                break;
            default:
                context.Add(new WeatherHourlyStationCandidate { WeatherPointId = point, Group = WeatherMeasureGroup.Cloud, StationId = "SN18700", DistanceKm = 1 });
                break;
        }

        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());
        Assert.Contains(constraint, ex.InnerException!.Message, StringComparison.Ordinal);
    }

    [SkippableFact]
    public async Task The_range_limits_themselves_are_stored()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        await MigratedAsync();
        var point = await PointAsync();

        await using (var context = NewContext())
        {
            context.AddRange(
                Hour(point, Noon.AddDays(-2), temperature: -90m, precipitation: 0m, wind: 0m, gust: 0m),
                Hour(point, Noon.AddDays(-2).AddHours(1), temperature: 60m, precipitation: 500m, wind: 120m, gust: 120m));
            await context.SaveChangesAsync();
        }

        await using var read = NewContext();
        Assert.Equal(2, await read.WeatherObservationHours.CountAsync(h => h.WeatherPointId == point));
    }

    [SkippableFact]
    public async Task One_row_per_point_hour_and_site()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        await MigratedAsync();
        var point = await PointAsync();

        await using (var context = NewContext())
        {
            context.Add(Hour(point, Noon.AddDays(-2), temperature: 1m));
            await context.SaveChangesAsync();
        }

        await using var again = NewContext();
        again.Add(Hour(point, Noon.AddDays(-2), temperature: 2m));
        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => again.SaveChangesAsync());
        Assert.True(DbErrors.IsDuplicateKey(ex));

        // Another site's row for the same instant is its own row.
        await using var other = NewContext();
        var hour = Hour(point, Noon.AddDays(-2), temperature: 3m);
        hour.SiteVersion = 2;
        other.Add(hour);
        await other.SaveChangesAsync();
    }

    [SkippableFact]
    public async Task A_stored_hour_restricts_the_point_delete_and_the_match_and_coverage_cascade()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        await MigratedAsync();
        var point = await PointAsync();
        await using (var context = NewContext())
        {
            context.Add(Hour(point, Noon.AddDays(-2), temperature: 1m));
            context.Add(new WeatherHourlyStation { WeatherPointId = point, Group = WeatherMeasureGroup.Temperature, StationId = "SN18700", ResolvedAtUtc = Noon });
            context.Add(new WeatherHourlyStationCandidate { WeatherPointId = point, Group = WeatherMeasureGroup.Temperature, StationId = "SN18700", DistanceKm = 1 });
            context.Add(new WeatherObservationHourCoverage { WeatherPointId = point, SiteVersion = 1, FromDate = new DateOnly(2026, 11, 1), ToDate = new DateOnly(2026, 11, 7) });
            await context.SaveChangesAsync();
        }

        await using (var context = NewContext())
        {
            await Assert.ThrowsAsync<MySqlConnector.MySqlException>(() => context.Database.ExecuteSqlInterpolatedAsync(
                $"DELETE FROM `WeatherPoints` WHERE `WeatherPointId` = {point}"));
        }

        await using (var context = NewContext())
        {
            await context.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM `WeatherObservationHours` WHERE `WeatherPointId` = {point}");
            await context.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM `WeatherPoints` WHERE `WeatherPointId` = {point}");
        }

        await using var read = NewContext();
        Assert.False(await read.WeatherHourlyStations.AnyAsync(s => s.WeatherPointId == point));
        Assert.False(await read.WeatherHourlyStationCandidates.AnyAsync(s => s.WeatherPointId == point));
        Assert.False(await read.WeatherObservationHourCoverages.AnyAsync(s => s.WeatherPointId == point));
    }

    private static WeatherObservationHour Hour(
        Guid point, DateTime hourUtc, decimal? temperature = null, decimal? precipitation = null, decimal? wind = null, decimal? gust = null) => new()
        {
            WeatherPointId = point,
            HourUtc = hourUtc,
            SiteVersion = 1,
            AirTemperatureC = temperature,
            PrecipitationMm = precipitation,
            WindSpeedMps = wind,
            MaxWindGustMps = gust,
            TemperatureStationId = temperature is null ? null : "SN18700",
            FetchedAtUtc = Noon,
        };

    // ── A re-fetched hour updates its row ─────────────────────────────────────────────────────────

    [SkippableFact]
    public async Task A_refetched_hour_updates_its_row_instead_of_adding_one()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        await MigratedAsync();
        var point = await PointAsync(hourly: true);
        await using (var context = NewContext())
        {
            foreach (var group in WeatherStationGroups.All)
            {
                context.Add(new WeatherStation { WeatherPointId = point, Group = group, StationId = "SN18700", ResolvedAtUtc = Noon });
            }

            foreach (var group in FrostHourlySource.Groups)
            {
                context.Add(new WeatherHourlyStation { WeatherPointId = point, Group = group, StationId = "SN18700", SameAsDaily = true, ResolvedAtUtc = Noon });
            }

            await context.SaveChangesAsync();
        }

        // Inside the re-check window (the last seven complete local days before 5 Dec).
        var hourUtc = new DateTime(2026, 12, 3, 10, 0, 0, DateTimeKind.Utc);
        var source = new OneHourSource { Hour = new ObservationHourData("SN18700", hourUtc, 1.0m, null, null, null) };
        var time = new FakeTimeProvider(Noon);
        Assert.True(await HourlyService(time, source).FetchHourlyAsync(point, CancellationToken.None));

        source.Hour = source.Hour with { AirTemperatureC = 2.0m };
        time.Advance(TimeSpan.FromHours(WeatherHourlyRules.RecheckIntervalHours + 1));
        Assert.True(await HourlyService(time, source).FetchHourlyAsync(point, CancellationToken.None));

        Assert.Equal(2, source.Fetches);
        await using var read = NewContext();
        var row = await read.WeatherObservationHours.AsNoTracking().SingleAsync(h => h.WeatherPointId == point);
        Assert.Equal((hourUtc, 2.0m), (row.HourUtc, row.AirTemperatureC!.Value));
    }

    private WeatherHourlyFetchService HourlyService(FakeTimeProvider time, IWeatherHourlySource source) =>
        new(NewContext(), source, new Settings(), new FrostSecrets(), new WeatherFrostPause(Scopes()), time,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<WeatherHourlyFetchService>.Instance);

    private sealed class FrostSecrets : ISecretSettingsReader
    {
        public Task<SecretResult> GetAsync(string key, CancellationToken cancellationToken = default) => Task.FromResult(SecretResult.Found("client-id"));
    }

    /// <summary>Every fetch answers the same one hour; no lookup is expected (the match is stored).</summary>
    private sealed class OneHourSource : IWeatherHourlySource
    {
        public required ObservationHourData Hour { get; set; }

        public int Fetches { get; private set; }

        public Task<HourlyCandidatesResult> FindCandidatesAsync(
            WeatherSiteQuery site, WeatherMeasureGroup group, string contact, string clientId, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The match is stored.");

        public Task<HourlyAvailabilityResult> FindHourlyStationsAsync(
            IReadOnlyCollection<string> stationIds, WeatherMeasureGroup group, string contact, string clientId, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The match is stored.");

        public Task<HourlyFetchResult> FetchHourlyAsync(
            IReadOnlyDictionary<string, IReadOnlySet<WeatherMeasureGroup>> stationGroups, DateTime fromUtc, DateTime toUtc,
            string contact, string clientId, CancellationToken cancellationToken)
        {
            Fetches++;
            return Task.FromResult(new HourlyFetchResult(true, Hour.HourUtc >= fromUtc && Hour.HourUtc < toUtc ? [Hour] : []));
        }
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

    private async Task<Guid> PointAsync(bool hourly = false)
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
            HourlyHistoryEnabled = hourly,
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
