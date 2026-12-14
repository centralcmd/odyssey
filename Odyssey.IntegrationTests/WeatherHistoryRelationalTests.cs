// EF1002 flags interpolation into ExecuteSqlRawAsync. Every value interpolated below is a constant, a date this
// test formats itself or a Guid it generated — there is no external input.
#pragma warning disable EF1002

using System.Data.Common;
using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Time.Testing;
using Odyssey.Context;
using Odyssey.Context.Secrets;
using Odyssey.Core.Weather;
using Odyssey.Dtos.Weather;
using Odyssey.Testing;
using Xunit;
using Xunit.Abstractions;

namespace Odyssey.IntegrationTests;

/// <summary>
/// The relational half of <c>GET /api/weather/history</c> (issue #710 §12): the whole calendar on MariaDB's date
/// types (AC 8), exactly one value query per store whatever the range or resolution (AC 14), cancellation, the
/// picker's per-point "today" predicate, and the volume budgets (AC 18, perf tier). None of it is observable on the
/// EF InMemory provider, which runs no SQL and never invokes an interceptor.
/// </summary>
[Collection(MariaDbPrivateDatabaseCollection.Name)]
public class WeatherHistoryRelationalTests(MariaDbFixture fixture, ITestOutputHelper output)
{
    private const string Database = "odyssey_weather_history";
    private const string AdminId = "weather-history-admin";
    private const string UserId = "weather-history-reader";

    private static readonly DateTimeOffset Now = new(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Created = new(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static readonly WeatherHistoryResolution[] Resolutions =
        [WeatherHistoryResolution.Day, WeatherHistoryResolution.Week, WeatherHistoryResolution.Month, WeatherHistoryResolution.Year];

    [SkippableFact]
    public async Task The_whole_calendar_reads_the_same_as_the_stored_range_at_every_resolution()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        await MigratedAsync();
        var pointId = await PointAsync("Oslo", "Europe/Oslo");
        await SeedAsync(pointId, new DateOnly(2026, 11, 20), days: 20, airQualityDays: 20, moveAt: null);

        foreach (var resolution in Resolutions)
        {
            var all = await HistoryAsync(pointId, DateOnly.MinValue, DateOnly.MaxValue, resolution);
            var stored = await HistoryAsync(pointId, new DateOnly(2026, 11, 20), new DateOnly(2026, 12, 12), resolution);

            Assert.Equal(WeatherStatus.Ok, all.Status);
            Assert.NotEmpty(all.Periods);
            Assert.Equal(Comparable(stored.Periods), Comparable(all.Periods));
            Assert.Contains(all.Periods, p => p.ObservedDays > 0);
            Assert.Contains(all.Periods, p => p.SunDays > 0);
            Assert.Contains(all.Periods, p => p.AirQualityDays > 0);
        }
    }

    [SkippableFact]
    public async Task The_read_runs_exactly_one_value_query_per_store_whatever_the_range_or_resolution()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        await MigratedAsync();
        var pointId = await PointAsync("Count", "Europe/Oslo");
        await SeedAsync(pointId, new DateOnly(2024, 1, 1), days: 1076, airQualityDays: 120, moveAt: new DateTime(2026, 10, 1, 12, 0, 0, DateTimeKind.Utc));

        int? total = null;
        foreach (var (from, to) in new[]
        {
            (new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 12)),
            (new DateOnly(2024, 1, 1), new DateOnly(2026, 12, 12)),
            (DateOnly.MinValue, DateOnly.MaxValue),
        })
        {
            foreach (var resolution in Resolutions)
            {
                var counter = new CommandCounter();
                await using var context = NewContext(counter);
                var read = await Service(context).HistoryAsync(Query(pointId, from, to, resolution), UserId, CancellationToken.None);

                Assert.Equal(WeatherStatus.Ok, read.Status);
                Assert.Equal(1, counter.Observed);
                Assert.Equal(1, counter.Astronomy);
                Assert.Equal(1, counter.AirQuality);
                // Nothing else the read runs depends on the range or the resolution either.
                total ??= counter.Total;
                Assert.Equal(total, counter.Total);
            }
        }
    }

    [SkippableFact]
    public async Task Hour_merges_the_two_hourly_stores_in_one_query_each_and_matches_the_stored_range()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        await MigratedAsync();
        var pointId = await PointAsync("Hourly", "Europe/Oslo");
        await SeedAsync(pointId, new DateOnly(2026, 11, 20), days: 20, airQualityDays: 20, moveAt: new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc));
        // Measured hours for the last 30 days, so some hours have both stores and some (before air quality) only one.
        await SeedObservedHoursAsync(pointId, days: 30);

        var counter = new CommandCounter();
        await using var context = NewContext(counter);
        var all = await Service(context).HistoryAsync(Query(pointId, DateOnly.MinValue, DateOnly.MaxValue, WeatherHistoryResolution.Hour), UserId, CancellationToken.None);
        var stored = await HistoryAsync(pointId, new DateOnly(2026, 11, 1), new DateOnly(2026, 12, 12), WeatherHistoryResolution.Hour);

        Assert.Equal(WeatherStatus.Ok, all.Status);
        Assert.Equal((0, 0, 1, 1), (counter.Observed, counter.Astronomy, counter.AirQuality, counter.Hours));
        Assert.Equal(Comparable(stored.Periods), Comparable(all.Periods));
        Assert.Contains(all.Periods, p => p.ObservedHours == 1 && p.AirQualityHours == 1);
        Assert.Contains(all.Periods, p => p.ObservedHours == 1 && p.AirQualityHours == 0);
        Assert.All(all.Periods, p => Assert.Equal((0, p.ObservedHours), (p.SunDays, p.ObservedDays)));
        Assert.All(all.Periods, p => Assert.Null(p.MinTempC ?? p.MaxTempC));
        Assert.Equal(all.Periods.Count, all.Periods.Select(p => p.At!.Value.UtcDateTime).Distinct().Count());
        Assert.True(all.Periods.Zip(all.Periods.Skip(1)).All(x => x.First.At < x.Second.At));
    }

    [SkippableTheory]
    [InlineData(Store.Observed)]
    [InlineData(Store.Astronomy)]
    [InlineData(Store.AirQuality)]
    public async Task Cancelling_while_a_value_query_starts_cancels_that_query_and_runs_nothing_after_it(Store store)
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        await MigratedAsync();
        var pointId = await PointAsync("Cancel", "Europe/Oslo");
        await SeedAsync(pointId, new DateOnly(2026, 1, 1), days: 300, airQualityDays: 30, moveAt: null);

        // The token is cancelled the moment the chosen store's command is about to run, so only a token that reaches
        // that query (and every await after it) can stop the read there.
        using var cancellation = new CancellationTokenSource();
        var counter = new CommandCounter { CancelOn = (store, cancellation) };
        await using var context = NewContext(counter);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Service(context).HistoryAsync(
            Query(pointId, DateOnly.MinValue, DateOnly.MaxValue, WeatherHistoryResolution.Month), UserId, cancellation.Token));

        Assert.True(cancellation.IsCancellationRequested);
        Assert.False(counter.CancelledCommandCompleted);
        Assert.Equal(counter.TotalAtCancel, counter.Total);
        Assert.Equal(1, counter.Observed);
        Assert.Equal(store >= Store.Astronomy ? 1 : 0, counter.Astronomy);
        Assert.Equal(store == Store.AirQuality ? 1 : 0, counter.AirQuality);
    }

    [SkippableFact]
    public async Task The_picker_bounds_stop_at_each_points_own_local_today()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        await MigratedAsync();
        var oslo = await PointAsync("Oslo", "Europe/Oslo");
        var auckland = await PointAsync("Auckland", "Pacific/Auckland");
        // At 12:00Z on 12 December it is still the 12th in Oslo and already the 13th in Auckland.
        foreach (var id in new[] { oslo, auckland })
        {
            await SeedAstronomyAsync(id, new DateOnly(2026, 12, 10), days: 6);
        }

        await using var context = NewContext();
        var options = await new WeatherReadService(context, Fetch(context, Now), new Settings(), new FakeTimeProvider(Now))
            .OptionsAsync(null, CancellationToken.None);

        var osloOption = Assert.Single(options!.Points, p => p.WeatherPointId == oslo);
        var aucklandOption = Assert.Single(options.Points, p => p.WeatherPointId == auckland);
        Assert.Equal((new DateOnly(2026, 12, 10), new DateOnly(2026, 12, 12)), (osloOption.HistoryFrom, osloOption.HistoryThrough));
        Assert.Equal((new DateOnly(2026, 12, 10), new DateOnly(2026, 12, 13)), (aucklandOption.HistoryFrom, aucklandOption.HistoryThrough));
        Assert.Null(osloOption.MeasuredFrom);
    }

    // ── Perf (AC 18) ─────────────────────────────────────────────────────────────────────────────

    /// <summary>The per-PR sibling of the perf test: two years of every store, read whole at Month and Day.</summary>
    [SkippableFact]
    public async Task Two_years_of_every_store_read_whole_within_a_loose_budget()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        await MigratedAsync();
        var pointId = await PointAsync("Budget", "Europe/Oslo");
        await SeedAsync(pointId, new DateOnly(2024, 12, 12), days: 731, airQualityDays: 365, moveAt: new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc));

        await AssertBudgetAsync(pointId, WeatherHistoryResolution.Month, TimeSpan.FromSeconds(10));
        await AssertBudgetAsync(pointId, WeatherHistoryResolution.Day, TimeSpan.FromSeconds(10));
    }

    [SkippableFact]
    [Trait(PerfTier.TraitName, PerfTier.TraitValue)]
    public async Task Twenty_years_of_history_read_whole_within_the_budget()
    {
        PerfTier.SkipUnlessRequested(fixture.Available, fixture.SkipReason);
        await MigratedAsync();
        var pointId = await PointAsync("Perf", "Europe/Oslo");
        // 20 years of observed and astronomy days, 10 years of hourly air quality across two site versions.
        await SeedAsync(pointId, new DateOnly(2006, 12, 13), days: 7305, airQualityDays: 3652, moveAt: new DateTime(2021, 12, 12, 12, 0, 0, DateTimeKind.Utc));

        await using (var context = NewContext())
        {
            foreach (var table in new[] { "WeatherDays", "WeatherAstronomyDays", "WeatherAirQualitySteps" })
            {
                output.WriteLine($"{table}: {await CountAsync(context, table)} rows");
            }

            // The plans, logged (§10): observed and astronomy range-scan their primary key; air quality is the accepted
            // filesort of the point's rows in range, since its key leads with the site version (§3).
            await ExplainAsync(context, $"SELECT * FROM `WeatherDays` WHERE `WeatherPointId` = '{pointId}' AND `LocalDate` >= '0001-01-01' AND `LocalDate` <= '9999-12-31' AND `ObservedFetchedAtUtc` IS NOT NULL ORDER BY `LocalDate`");
            await ExplainAsync(context, $"SELECT * FROM `WeatherAstronomyDays` WHERE `WeatherPointId` = '{pointId}' AND `LocalDate` >= '0001-01-01' AND `LocalDate` <= '2026-12-12' ORDER BY `LocalDate`");
            await ExplainAsync(context, $"SELECT * FROM `WeatherAirQualitySteps` WHERE `WeatherPointId` = '{pointId}' AND `TimeUtc` >= '0001-01-01' AND `TimeUtc` <= '2026-12-12 12:00:00' ORDER BY `TimeUtc`, `SiteVersion`");
            // The picker's air-quality bounds: a grouped MIN/MAX per (point, site version).
            await ExplainAsync(context, "SELECT `WeatherPointId`, `SiteVersion`, MIN(`TimeUtc`), MAX(`TimeUtc`) FROM `WeatherAirQualitySteps` WHERE `TimeUtc` <= '2026-12-12 12:00:00' GROUP BY `WeatherPointId`, `SiteVersion`");
        }

        // The spec's target is 600 ms for the All-time Month read; the guard is loose so a slow runner does not flake.
        await AssertBudgetAsync(pointId, WeatherHistoryResolution.Month, TimeSpan.FromSeconds(5));
        await AssertBudgetAsync(pointId, WeatherHistoryResolution.Day, TimeSpan.FromSeconds(10));

        var stopwatch = Stopwatch.StartNew();
        await using (var context = NewContext())
        {
            var options = await new WeatherReadService(context, Fetch(context, Now), new Settings(), new FakeTimeProvider(Now))
                .OptionsAsync(null, CancellationToken.None);
            Assert.Contains(options!.Points, p => p.WeatherPointId == pointId && p.MeasuredFrom == new DateOnly(2006, 12, 13));
        }

        output.WriteLine($"options: {stopwatch.ElapsedMilliseconds} ms");
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(5), $"The options read took {stopwatch.Elapsed}.");
    }

    // ── Helpers ──────────────────────────────────────────────────────────────────────────────────

    private async Task AssertBudgetAsync(Guid pointId, WeatherHistoryResolution resolution, TimeSpan budget)
    {
        // A warm-up read first, so the budget measures the query and the fold rather than EF's model and query build.
        await HistoryAsync(pointId, DateOnly.MinValue, DateOnly.MaxValue, resolution);
        var stopwatch = Stopwatch.StartNew();
        var read = await HistoryAsync(pointId, DateOnly.MinValue, DateOnly.MaxValue, resolution);
        stopwatch.Stop();

        output.WriteLine($"{resolution}: {read.Periods.Count} periods in {stopwatch.ElapsedMilliseconds} ms");
        Assert.Equal(WeatherStatus.Ok, read.Status);
        Assert.True(stopwatch.Elapsed < budget, $"The all-time {resolution} read took {stopwatch.Elapsed}.");
    }

    private async Task ExplainAsync(OdysseyContext context, string sql)
    {
        var connection = context.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open)
        {
            await connection.OpenAsync();
        }

        await using var command = connection.CreateCommand();
        command.CommandText = "EXPLAIN " + sql;
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            output.WriteLine($"EXPLAIN {reader["table"]}: type={reader["type"]} key={reader["key"]} rows={reader["rows"]} extra={reader["Extra"]}");
        }
    }

    private static async Task<long> CountAsync(OdysseyContext context, string table) =>
        (await context.Database.SqlQueryRaw<long>($"SELECT COUNT(*) AS `Value` FROM `{table}`").ToListAsync())[0];

    private async Task<WeatherHistoryResponse> HistoryAsync(Guid pointId, DateOnly from, DateOnly to, WeatherHistoryResolution resolution)
    {
        await using var context = NewContext();
        return await Service(context).HistoryAsync(Query(pointId, from, to, resolution), UserId, CancellationToken.None);
    }

    private static WeatherHistoryQuery Query(Guid pointId, DateOnly from, DateOnly to, WeatherHistoryResolution resolution) =>
        new() { WeatherPointId = pointId, From = from, To = to, Resolution = resolution };

    /// <summary>The periods with the request-dependent <c>Partial</c> flag set aside.</summary>
    private static List<WeatherHistoryPeriod> Comparable(IEnumerable<WeatherHistoryPeriod> periods) =>
        periods.Select(p => p with { Partial = false }).ToList();

    private static WeatherHistoryReadService Service(OdysseyContext context) =>
        new(context, Fetch(context, Now), new Settings(), new FakeTimeProvider(Now));

    private static WeatherFetchService Fetch(OdysseyContext context, DateTimeOffset at) =>
        new(context, new NoForecasts(), new NoObservations(), new Settings(), new NoSecrets(), new FakeTimeProvider(at));

    /// <summary>A point created long before any seeded row, so its first site owns every date the tests use.</summary>
    private async Task<Guid> PointAsync(string name, string zone)
    {
        await using var context = NewContext();
        var time = new FakeTimeProvider(Created);
        var service = new WeatherPointService(context, Fetch(context, Created), new Settings(), new RelationalWeatherHistoryPurger(context), time);
        var point = await service.CreateAsync(new NewWeatherPoint
        {
            Name = name + " " + Guid.NewGuid().ToString("N")[..6],
            Latitude = 59.91273m,
            Longitude = 10.75027m,
            AltitudeMeters = 12,
            TimeZoneId = zone,
            ForecastEnabled = true,
            HistoryEnabled = true,
            IsTracked = false,
        }, AdminId, CancellationToken.None);
        return point.WeatherPointId;
    }

    /// <summary>
    /// <paramref name="days"/> measured and astronomy days from <paramref name="first"/>, and hourly air quality for the
    /// last <paramref name="airQualityDays"/> days up to <see cref="Now"/>. With <paramref name="moveAt"/> a second
    /// site applies from then on: the hours before it are stored under version 1 and those after under version 2, with
    /// a two-day overlap under both (forecast runs that straddled the move), so ownership has rows to drop.
    /// </summary>
    private async Task SeedAsync(Guid pointId, DateOnly first, int days, int airQualityDays, DateTime? moveAt)
    {
        await using var context = NewContext();
        var start = first.ToString("yyyy-MM-dd");
        await context.Database.ExecuteSqlRawAsync($"""
            INSERT INTO `WeatherDays` (`WeatherPointId`, `LocalDate`, `ObservedMeanTempC`, `ObservedMaxTempC`, `ObservedMinTempC`,
                `ObservedPrecipitationMm`, `ObservedMeanWindSpeedMps`, `ObservedMaxWindGustMps`, `ObservedFetchedAtUtc`, `ObservedSiteVersion`,
                `ForecastCoverageHours`, `UpdatedAtUtc`)
            SELECT '{pointId}', DATE_ADD('{start}', INTERVAL seq DAY), 5 + MOD(seq, 7), 9 + MOD(seq, 5), CAST(MOD(seq, 3) AS SIGNED) - 2,
                MOD(seq, 4) * 0.5, 3.5, 11.2, '2026-12-12 06:00:00', 1, 0, '2026-12-12 06:00:00'
            FROM seq_0_to_{days - 1}
            WHERE DATE_ADD('{start}', INTERVAL seq DAY) <= '2026-12-12'
            """);
        await SeedAstronomyAsync(pointId, first, days);

        var hours = airQualityDays * 24;
        var aqStart = Now.UtcDateTime.AddHours(-hours + 1).ToString("yyyy-MM-dd HH:mm:ss");
        var sites = moveAt is { } move
            ? new[] { (1, $"< '{move.AddDays(1):yyyy-MM-dd HH:mm:ss}'"), (2, $">= '{move.AddDays(-1):yyyy-MM-dd HH:mm:ss}'") }
            : [(1, "IS NOT NULL")];
        foreach (var (site, window) in sites)
        {
            await context.Database.ExecuteSqlRawAsync($"""
                INSERT INTO `WeatherAirQualitySteps` (`WeatherPointId`, `SiteVersion`, `TimeUtc`, `ReferenceTimeUtc`, `Aqi`, `AqiNo2`, `No2`, `Pm10`, `Pm25`, `O3`)
                SELECT '{pointId}', {site}, t, DATE_SUB(t, INTERVAL 12 HOUR), 1 + MOD(seq, 3) * 0.5, 1.2, 10 + MOD(seq, 20), 8.4, 4.1, 50
                FROM (SELECT seq, DATE_ADD('{aqStart}', INTERVAL seq HOUR) AS t FROM seq_0_to_{hours - 1}) s
                WHERE t {window}
                """);
        }

        if (moveAt is { } at)
        {
            await context.Database.ExecuteSqlRawAsync($"""
                INSERT INTO `WeatherPointSites` (`WeatherPointId`, `SiteVersion`, `Latitude`, `Longitude`, `TimeZoneId`, `AppliedAt`)
                SELECT `WeatherPointId`, 2, 59.95, 10.8, `TimeZoneId`, '{at:yyyy-MM-dd HH:mm:ss}' FROM `WeatherPointSites`
                WHERE `WeatherPointId` = '{pointId}' AND `SiteVersion` = 1
                """);
            await context.Database.ExecuteSqlRawAsync(
                $"UPDATE `WeatherPoints` SET `CurrentSiteVersion` = 2 WHERE `WeatherPointId` = '{pointId}'");
        }
    }

    /// <summary>Measured hours up to now, every hour, owned by the site that owned each instant (site 2 after the move).</summary>
    private async Task SeedObservedHoursAsync(Guid pointId, int days)
    {
        await using var context = NewContext();
        var hours = days * 24;
        var start = Now.UtcDateTime.AddHours(-hours).ToString("yyyy-MM-dd HH:00:00");
        await context.Database.ExecuteSqlRawAsync($"""
            INSERT INTO `WeatherObservationHours` (`WeatherPointId`, `HourUtc`, `SiteVersion`, `TemperatureStationId`, `AirTemperatureC`,
                `PrecipitationMm`, `WindSpeedMps`, `MaxWindGustMps`, `FetchedAtUtc`)
            SELECT '{pointId}', t, COALESCE((SELECT MAX(`SiteVersion`) FROM `WeatherPointSites` WHERE `WeatherPointId` = '{pointId}' AND `AppliedAt` <= t), 1),
                'SN18700', -3 + MOD(seq, 9) * 0.5, NULL, 2.5, NULL, '2026-12-12 06:00:00'
            FROM (SELECT seq, DATE_ADD('{start}', INTERVAL seq HOUR) AS t FROM seq_0_to_{hours - 1}) s
            """);
    }

    /// <summary>Sun and moon for <paramref name="days"/> days from <paramref name="first"/>, all owned by site 1.</summary>
    private async Task SeedAstronomyAsync(Guid pointId, DateOnly first, int days)
    {
        await using var context = NewContext();
        var start = first.ToString("yyyy-MM-dd");
        await context.Database.ExecuteSqlRawAsync($"""
            INSERT INTO `WeatherAstronomyDays` (`WeatherPointId`, `LocalDate`, `SunSiteVersion`, `SunriseUtc`, `SunsetUtc`, `SolarNoonUtc`,
                `SolarNoonElevationDeg`, `SolarMidnightElevationDeg`, `SunFetchedAtUtc`, `MoonSiteVersion`, `MoonriseUtc`, `MoonsetUtc`,
                `MoonPhaseDeg`, `MoonFetchedAtUtc`)
            SELECT '{pointId}', d, 1, TIMESTAMP(d, '07:10:00'), TIMESTAMP(d, '15:20:00'), TIMESTAMP(d, '11:15:00'), 20, -40,
                '2026-12-12 06:00:00', 1, TIMESTAMP(d, '18:00:00'), TIMESTAMP(d, '09:30:00'), MOD(seq * 12, 360), '2026-12-12 06:00:00'
            FROM (SELECT seq, DATE_ADD('{start}', INTERVAL seq DAY) AS d FROM seq_0_to_{days - 1}) s
            """);
    }

    private async Task MigratedAsync()
    {
        await fixture.CreateMigratedDatabaseAsync(Database);
        await using var context = NewContext();
        await AttributionUsers.EnsureAsync(context, AdminId);
    }

    private OdysseyContext NewContext(IInterceptor? interceptor = null)
    {
        var builder = new DbContextOptionsBuilder<OdysseyContext>()
            .UseMySql(fixture.ConnectionStringFor(Database), ServerVersion.AutoDetect(fixture.OdysseyConnectionString));
        if (interceptor is not null)
        {
            builder.AddInterceptors(interceptor);
        }

        return new OdysseyContext(builder.Options);
    }

    /// <summary>
    /// Counts the commands a read sends, and among them the three value queries, told apart by a column only that
    /// store's value query selects (the bounds and picker queries select dates only).
    /// </summary>
    public enum Store
    {
        Observed,
        Astronomy,
        AirQuality,
    }

    private sealed class CommandCounter : DbCommandInterceptor
    {
        /// <summary>When set, cancels the source as that store's value command is about to run.</summary>
        public (Store Store, CancellationTokenSource Source)? CancelOn { get; init; }

        /// <summary>The command count when <see cref="CancelOn"/> fired.</summary>
        public int? TotalAtCancel { get; private set; }

        public int Total { get; private set; }

        /// <summary>Whether the cancelled store's command ran to a reader anyway — i.e. it never saw the token.</summary>
        public bool CancelledCommandCompleted { get; private set; }

        public int Observed { get; private set; }

        public int Astronomy { get; private set; }

        public int AirQuality { get; private set; }

        public int Hours { get; private set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Record(command.CommandText);
            return ValueTask.FromResult(result);
        }

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Record(command.CommandText);
            return result;
        }

        public override ValueTask<DbDataReader> ReaderExecutedAsync(
            DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
        {
            if (CancelOn is { } cancelOn && TotalAtCancel is not null && StoreOf(command.CommandText) == cancelOn.Store)
            {
                CancelledCommandCompleted = true;
            }

            return ValueTask.FromResult(result);
        }

        private static Store? StoreOf(string sql) =>
            sql.Contains("`ObservedMeanWindSpeedMps`", StringComparison.Ordinal) ? Store.Observed
            : sql.Contains("`MoonPhaseDeg`", StringComparison.Ordinal) ? Store.Astronomy
            : sql.Contains("`AqiNo2`", StringComparison.Ordinal) ? Store.AirQuality
            : null;

        private void Record(string sql)
        {
            Total++;
            Store? store = null;
            if (sql.Contains("`ObservedMeanWindSpeedMps`", StringComparison.Ordinal))
            {
                Observed++;
                store = Store.Observed;
            }

            if (sql.Contains("`MoonPhaseDeg`", StringComparison.Ordinal))
            {
                Astronomy++;
                store = Store.Astronomy;
            }

            if (sql.Contains("`AirTemperatureC`", StringComparison.Ordinal))
            {
                Hours++;
            }

            if (sql.Contains("`AqiNo2`", StringComparison.Ordinal))
            {
                AirQuality++;
                store = Store.AirQuality;
            }

            if (CancelOn is { } cancelOn && store == cancelOn.Store && TotalAtCancel is null)
            {
                TotalAtCancel = Total;
                cancelOn.Source.Cancel();
            }
        }
    }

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
            throw new InvalidOperationException("The history read must not fetch.");
    }

    private sealed class NoObservations : IWeatherObservationSource
    {
        public Task<StationLookupResult> FindStationAsync(WeatherSiteQuery site, WeatherMeasureGroup group, string contact, string clientId, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The history read must not fetch.");

        public Task<ObservationFetchResult> FetchDailyAsync(
            IReadOnlyCollection<string> stationIds, IReadOnlyCollection<string> elements, DateOnly from, DateOnly to, string contact, string clientId, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The history read must not fetch.");

        public Task<StationDescribeResult> DescribeStationsAsync(
            IReadOnlyCollection<string> stationIds, string contact, string clientId, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The history read must not fetch.");
    }
}
