// EF1002 flags interpolation into raw SQL. Every value interpolated below is a Guid or a constant this test generated
// itself — there is no external input.
#pragma warning disable EF1002

using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Odyssey.Context;
using Odyssey.Context.Migrations;
using Odyssey.Context.Secrets;
using Odyssey.Core.Weather;
using Odyssey.Dtos.Journal;
using Odyssey.MigrationService;
using Xunit;

namespace Odyssey.IntegrationTests;

/// <summary>
/// The station catalogue of issue #657 on real MariaDB: the two migrations on the shapes the demo seed never produces
/// (AC 17), the writer's duplicate-key path (AC 3), the CHECK constraints (AC 18), the relational purge (AC 15, 16) and
/// the fill's placeholder statement. None of it is observable on the EF InMemory provider.
/// </summary>
/// <remarks>The migration test is a data migration's seam test: remove it in the first PR after the release containing
/// the migration reaches production (see the README).</remarks>
[Collection(MariaDbPrivateDatabaseCollection.Name)]
public class WeatherStationCatalogueRelationalTests(MariaDbFixture fixture)
{
    private const string Database = "odyssey_weather_stations";
    private const string AdminId = "weather-admin";
    private const string Before = "AddNewsFeedCustomImages";

    private static readonly DateTime Noon = new(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);

    [SkippableFact]
    public async Task The_migrations_attribute_each_measured_day_and_place_every_valid_station()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        await MigratedAsync();
        var pointId = await PointAsync();
        var t1 = Noon.AddDays(-2);
        var t2 = Noon.AddDays(-1);
        var d1 = new DateOnly(2026, 12, 1);
        var d2 = new DateOnly(2026, 12, 2);
        var d3 = new DateOnly(2026, 12, 3);
        var d4 = new DateOnly(2026, 12, 4);
        var d5 = new DateOnly(2026, 12, 5);
        await using (var seed = NewContext())
        {
            seed.WeatherPointSites.Add(new WeatherPointSite
            {
                WeatherPointId = pointId,
                SiteVersion = 2,
                Latitude = 60.5m,
                Longitude = 11m,
                TimeZoneId = "Europe/Oslo",
                AppliedAt = t1,
            });
            seed.WeatherStations.AddRange(
                Station(pointId, WeatherMeasureGroup.Temperature, "SN5"),
                Station(pointId, WeatherMeasureGroup.Precipitation, "SN1,SN2"),
                Station(pointId, WeatherMeasureGroup.Wind, "ABC"));
            seed.WeatherObservations.AddRange(
                // d1: two fetches; the day names the newer one's stations.
                Observation(Id(1), pointId, d1, 1, t1, "SN1", "SN2", null),
                Observation(Id(2), pointId, d1, 1, t2, "SN3", "SN2", null),
                // d2: two rows with the same fetch time; the lowest id wins, deterministically.
                Observation(Id(4), pointId, d2, 1, t1, "SN6", null, null),
                Observation(Id(3), pointId, d2, 1, t1, "SN7", null, null),
                // d3: the same date at two sites; the day's own site version decides.
                Observation(Id(5), pointId, d3, 1, t1, "SN1", null, null),
                Observation(Id(6), pointId, d3, 2, t1, "SN4", null, "sn123"));
            seed.WeatherDays.AddRange(
                Day(pointId, d1, 1, t2),
                Day(pointId, d2, 1, t1),
                Day(pointId, d3, 2, t1),
                // d4: measured, but no observation matches its fetch time.
                Day(pointId, d4, 1, t2),
                // d5: forecast only.
                new WeatherDay { WeatherPointId = pointId, LocalDate = d5, ForecastCoverageHours = 24, ForecastMaxTempC = 2, UpdatedAtUtc = Noon });
            await seed.SaveChangesAsync();
        }

        await using (var context = NewContext())
        {
            await MigrationSeam.MigrateToAsync(context, Before);
            Assert.False(await MigrationSeam.HasRunAsync(context, CoupledMigrationNames.BackfillWeatherObservationStations));
            Assert.False(await MigrationSeam.TableExistsAsync(context, "WeatherObservationStations"));

            await MigrationRunner.MigrateAsync(context, CancellationToken.None);
            Assert.True(await MigrationSeam.HasRunAsync(context, CoupledMigrationNames.BackfillWeatherObservationStations));
        }

        var expected = new Dictionary<DateOnly, (string?, string?, string?)>
        {
            [d1] = ("SN3", "SN2", null),
            [d2] = ("SN7", null, null),
            [d3] = ("SN4", null, "sn123"),
            [d4] = (null, null, null),
            [d5] = (null, null, null),
        };
        Assert.Equal(expected, await DayStationsAsync(pointId));
        string[] placeholders = ["SN1", "SN2", "SN3", "SN4", "SN5", "SN6", "SN7"];
        Assert.Equal(placeholders, await CatalogueIdsAsync());
        await using (var check = NewContext())
        {
            Assert.All(await check.WeatherObservationStations.ToListAsync(), r => Assert.Equal((null, null, (DateTime?)null), (r.Name, r.Latitude, r.FetchedAtUtc)));
        }

        // A re-run of both statements changes nothing, and never overwrites a day the composer has since written.
        await using (var context = NewContext())
        {
            await context.Database.ExecuteSqlAsync(
                $"UPDATE `WeatherDays` SET `ObservedTemperatureStationId` = {"SN9"} WHERE `WeatherPointId` = {pointId} AND `LocalDate` = {d4}");
            await ExecuteAsync(context, BackfillWeatherObservationStations.PlaceholdersSql);
            await ExecuteAsync(context, BackfillWeatherObservationStations.DayStationsSql);
        }

        expected[d4] = ("SN9", null, null);
        Assert.Equal(expected, await DayStationsAsync(pointId));
        Assert.Equal(placeholders, await CatalogueIdsAsync());
    }

    /// <summary>AC 3: concurrent upserts of one id end in one row, with no exception escaping the writer.</summary>
    [SkippableFact]
    public async Task Concurrent_upserts_of_one_station_end_in_one_row()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        await MigratedAsync();
        var writers = Enumerable.Range(0, 8).Select(_ => new WeatherStationCatalogue(new ServiceCollection()
            .AddScoped(_ => NewContext())
            .BuildServiceProvider()
            .GetRequiredService<IServiceScopeFactory>())).ToList();

        await Task.WhenAll(writers.Select((writer, i) => writer.UpsertAsync(
            new DescribedStation("SN18700", $"OSLO {i}", "OSLO", 59.942m, 10.72m, 94), Noon.AddSeconds(i), CancellationToken.None)));

        await using var check = NewContext();
        var row = await check.WeatherObservationStations.SingleAsync(s => s.StationId == "SN18700");
        Assert.StartsWith("OSLO ", row.Name);
        Assert.Equal((59.942m, 10.72m), (row.Latitude!.Value, row.Longitude!.Value));
    }

    /// <summary>AC 18: the CHECKs refuse an out-of-range latitude, half a position, and a placeholder with metadata.</summary>
    [SkippableTheory]
    [InlineData("INSERT INTO `WeatherObservationStations` (`StationId`, `Latitude`, `Longitude`, `FetchedAtUtc`) VALUES ('SN1', 91, 10, '2026-12-05')")]
    [InlineData("INSERT INTO `WeatherObservationStations` (`StationId`, `Latitude`, `FetchedAtUtc`) VALUES ('SN1', 59.9, '2026-12-05')")]
    [InlineData("INSERT INTO `WeatherObservationStations` (`StationId`, `Longitude`, `Latitude`, `FetchedAtUtc`) VALUES ('SN1', 181, 59.9, '2026-12-05')")]
    [InlineData("INSERT INTO `WeatherObservationStations` (`StationId`, `Name`) VALUES ('SN1', 'OSLO')")]
    public async Task The_checks_refuse_an_impossible_row(string sql)
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        await MigratedAsync();
        await using var context = NewContext();

        await Assert.ThrowsAnyAsync<DbException>(() => ExecuteAsync(context, sql));

        // The same row in a legal shape is accepted, so the refusal came from the CHECK.
        await ExecuteAsync(context, "INSERT INTO `WeatherObservationStations` (`StationId`, `Latitude`, `Longitude`, `FetchedAtUtc`) VALUES ('SN1', 59.9, 10.7, '2026-12-05')");
    }

    /// <summary>The group CHECK admits the Cloud group (3) the cloud-cover migration added, and still refuses a fifth.</summary>
    [SkippableFact]
    public async Task The_group_check_admits_cloud_cover_and_refuses_an_unknown_group()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        await MigratedAsync();
        var pointId = await PointAsync();

        await using (var accepted = NewContext())
        {
            accepted.WeatherStations.Add(Station(pointId, WeatherMeasureGroup.Cloud, "SN4"));
            await accepted.SaveChangesAsync();
        }

        await using var refused = NewContext();
        refused.WeatherStations.Add(Station(pointId, (WeatherMeasureGroup)4, "SN5"));
        var error = await Assert.ThrowsAsync<DbUpdateException>(() => refused.SaveChangesAsync());
        Assert.Contains("CK_WeatherStations_GroupKnown", error.InnerException?.Message, StringComparison.Ordinal);
    }

    /// <summary>AC 15, 16: the batched purge clears every measured column of a kept day; a full purge leaves the catalogue.</summary>
    [SkippableFact]
    public async Task The_relational_purge_clears_every_observed_column_and_keeps_the_catalogue()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        await MigratedAsync();
        var pointId = await PointAsync();
        var observed = typeof(WeatherDay).GetProperties().Where(p => p.Name.StartsWith("Observed", StringComparison.Ordinal)).ToList();
        await using (var seed = NewContext())
        {
            var day = Day(pointId, new DateOnly(2026, 12, 1), 1, Noon);
            day.ForecastCoverageHours = 24;
            day.ObservedMeanWindSpeedMps = 3;
            day.ObservedMaxWindGustMps = 9;
            day.ObservedPrecipitationMm = 1;
            day.ObservedTemperatureStationId = "SN1";
            day.ObservedPrecipitationStationId = "SN1";
            day.ObservedWindStationId = "SN1";
            day.ObservedMeanCloudCoverPct = 50;
            day.ObservedCloudStationId = "SN1";
            Assert.All(observed, p => Assert.NotNull(p.GetValue(day)));
            seed.WeatherDays.Add(day);
            seed.WeatherObservationStations.Add(new WeatherObservationStation { StationId = "SN1", Name = "ONE", FetchedAtUtc = Noon });
            await seed.SaveChangesAsync();
        }

        await using (var context = NewContext())
        {
            await new RelationalWeatherHistoryPurger(context).PurgeAsync(pointId, WeatherPurgeMode.HistoryOnly, CancellationToken.None);
        }

        await using (var check = NewContext())
        {
            var kept = await check.WeatherDays.SingleAsync(d => d.WeatherPointId == pointId);
            Assert.All(observed, p => Assert.Null(p.GetValue(kept)));
        }

        await using (var context = NewContext())
        {
            await new RelationalWeatherHistoryPurger(context).PurgeAsync(pointId, WeatherPurgeMode.Full, CancellationToken.None);
        }

        await using var after = NewContext();
        Assert.False(await after.WeatherPoints.AnyAsync(w => w.WeatherPointId == pointId));
        Assert.Equal("ONE", (await after.WeatherObservationStations.SingleAsync(s => s.StationId == "SN1")).Name);
    }

    /// <summary>The fill's placeholder statement: valid ids only, case-sensitively, and idempotent.</summary>
    [SkippableFact]
    public async Task The_fill_places_only_valid_station_ids()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        await MigratedAsync();
        var pointId = await PointAsync();
        await using (var seed = NewContext())
        {
            seed.WeatherStations.AddRange(
                Station(pointId, WeatherMeasureGroup.Temperature, "SN18700"),
                Station(pointId, WeatherMeasureGroup.Precipitation, "sn18700"),
                Station(pointId, WeatherMeasureGroup.Wind, "SN1&x=1"));
            seed.WeatherObservationStations.Add(new WeatherObservationStation { StationId = "SN5", Name = "FIVE", FetchedAtUtc = Noon });
            await seed.SaveChangesAsync();
        }

        await using (var context = NewContext())
        {
            await WeatherStationCatalogueFill.AddPlaceholdersAsync(context, CancellationToken.None);
            await WeatherStationCatalogueFill.AddPlaceholdersAsync(context, CancellationToken.None);
        }

        Assert.Equal(["SN18700", "SN5"], await CatalogueIdsAsync());
    }

    private static Guid Id(int n) => new($"00000000-0000-0000-0000-{n:D12}");

    private static WeatherStation Station(Guid pointId, WeatherMeasureGroup group, string id) => new()
    {
        WeatherPointId = pointId,
        Group = group,
        StationId = id,
        ResolvedAtUtc = Noon,
    };

    private static WeatherObservation Observation(
        Guid id, Guid pointId, DateOnly date, int siteVersion, DateTime fetched, string? temperature, string? precipitation, string? wind) => new()
        {
            WeatherObservationId = id,
            WeatherPointId = pointId,
            SiteVersion = siteVersion,
            Provider = WeatherProvider.MetNorway,
            LocalDate = date,
            MeanTempC = 1,
            TemperatureStationId = temperature,
            PrecipitationStationId = precipitation,
            WindStationId = wind,
            FetchedAtUtc = fetched,
        };

    private static WeatherDay Day(Guid pointId, DateOnly date, int siteVersion, DateTime fetched) => new()
    {
        WeatherPointId = pointId,
        LocalDate = date,
        ObservedMinTempC = 0,
        ObservedMaxTempC = 2,
        ObservedMeanTempC = 1,
        ObservedFetchedAtUtc = fetched,
        ObservedSiteVersion = siteVersion,
        UpdatedAtUtc = Noon,
    };

    private async Task<Dictionary<DateOnly, (string?, string?, string?)>> DayStationsAsync(Guid pointId)
    {
        await using var context = NewContext();
        return (await context.WeatherDays.AsNoTracking().Where(d => d.WeatherPointId == pointId).ToListAsync())
            .ToDictionary(d => d.LocalDate, d => (d.ObservedTemperatureStationId, d.ObservedPrecipitationStationId, d.ObservedWindStationId));
    }

    private async Task<List<string>> CatalogueIdsAsync()
    {
        await using var context = NewContext();
        return await context.WeatherObservationStations.OrderBy(s => s.StationId).Select(s => s.StationId).ToListAsync();
    }

    /// <summary>Runs a statement as written: no format items, so the pattern's braces reach MariaDB unchanged.</summary>
    private static async Task ExecuteAsync(OdysseyContext context, string sql)
    {
        var connection = context.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open)
        {
            await context.Database.OpenConnectionAsync();
        }

        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private async Task<Guid> PointAsync()
    {
        await using var context = NewContext();
        var time = new FakeTimeProvider(Noon);
        var fetch = new WeatherFetchService(context, new NoForecasts(), new NoObservations(), new Settings(), new NoSecrets(), time);
        var point = await new WeatherPointService(context, fetch, new Settings(), new RelationalWeatherHistoryPurger(context), time)
            .CreateAsync(new NewWeatherPoint
            {
                Name = "Stations " + Guid.NewGuid().ToString("N")[..6],
                Latitude = 59.91273m,
                Longitude = 10.75027m,
                AltitudeMeters = 12,
                TimeZoneId = "Europe/Oslo",
                ForecastEnabled = false,
                HistoryEnabled = false,
                IsTracked = false,
            }, AdminId, CancellationToken.None);
        return point.WeatherPointId;
    }

    private async Task MigratedAsync()
    {
        await fixture.CreateMigratedDatabaseAsync(Database);
        await using var context = NewContext();
        await AttributionUsers.EnsureAsync(context, AdminId);
    }

    private OdysseyContext NewContext() => new(new DbContextOptionsBuilder<OdysseyContext>()
        .UseMySql(fixture.ConnectionStringFor(Database), ServerVersion.AutoDetect(fixture.OdysseyConnectionString))
        .Options);

    private sealed class Settings : IWeatherSettingsLookup
    {
        public Task<WeatherSettings> GetAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new WeatherSettings("ops@example.org", 60, 5, null, false));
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
