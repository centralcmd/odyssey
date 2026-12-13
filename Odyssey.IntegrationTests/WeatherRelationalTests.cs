// EF1002 flags interpolation into ExecuteSqlRawAsync. Every value interpolated below is a constant or a Guid
// this test generated itself — there is no external input.
#pragma warning disable EF1002

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Odyssey.Context;
using Odyssey.Context.Secrets;
using Odyssey.Core.Weather;
using Odyssey.Dtos.Weather;
using Odyssey.Dtos.Locations;
using Xunit;

namespace Odyssey.IntegrationTests;

/// <summary>
/// The relational half of issue #348 (AC 43, 44 and the N2 purge) and of the weather points of issue #387
/// (AC 11, 21, 22, 25): the point keys and their on-delete behaviour, the bulk purge in batches and its
/// resumption, the link races, and write fencing on the real concurrency token. None of it is observable on the
/// EF InMemory provider, which enforces no key and cannot run <c>ExecuteDelete</c>.
/// </summary>
[Collection(MariaDbPrivateDatabaseCollection.Name)]
public class WeatherRelationalTests(MariaDbFixture fixture)
{
    private const string Database = "odyssey_weather";
    private const string AdminId = "weather-admin";

    private static readonly DateTime Noon = new(2026, 10, 23, 12, 0, 0, DateTimeKind.Utc);

    [SkippableFact]
    public async Task With_the_forecast_on_a_history_purge_removes_only_the_measured_data()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        await MigratedAsync();
        var pointId = await EnabledPointAsync();
        await SeedHistoryAsync(pointId, steps: 50);
        await using (var context = NewContext())
        {
            // A measured-only day goes entirely; the forecast's day loses only its measured half.
            await context.Database.ExecuteSqlRawAsync($"""
                INSERT INTO `WeatherDays` (`WeatherPointId`, `LocalDate`, `ObservedMeanTempC`, `ObservedFetchedAtUtc`, `UpdatedAtUtc`)
                VALUES ('{pointId}', '2026-10-22', 6.8, '2026-10-23 08:02:00', '2026-10-23 08:02:00')
                """);
            await context.Database.ExecuteSqlRawAsync(
                $"UPDATE `WeatherDays` SET `ObservedMeanTempC` = 4.1, `ObservedFetchedAtUtc` = '2026-10-23 08:02:00' WHERE `WeatherPointId` = '{pointId}' AND `LocalDate` = '2026-10-23'");
            await context.Database.ExecuteSqlRawAsync(
                $"UPDATE `WeatherPoints` SET `StationResolvedAtUtc` = '2026-10-23 08:00:00' WHERE `WeatherPointId` = '{pointId}'");
            await context.Database.ExecuteSqlRawAsync($"""
                INSERT INTO `WeatherStations` (`WeatherPointId`, `Group`, `StationId`, `Name`, `DistanceKm`, `ResolvedAtUtc`)
                VALUES ('{pointId}', 0, 'SN18700', 'OSLO - BLINDERN', 3.2, '2026-10-23 08:00:00'),
                       ('{pointId}', 1, NULL, NULL, NULL, '2026-10-23 08:00:00')
                """);
            await context.Database.ExecuteSqlRawAsync(
                $"UPDATE `WeatherPointSchedules` SET `ObservationsCheckedThroughDate` = '2026-10-22', `LastObservationSuccessUtc` = '2026-10-23 08:02:00' WHERE `WeatherPointId` = '{pointId}'");
            await SetAsync(context, pointId, forecast: true, history: false);
        }

        await using (var context = NewContext())
        {
            Assert.True(await Admin(context).PurgeHistoryAsync(pointId, AdminId, CancellationToken.None));
        }

        await using var verify = NewContext();
        var row = await verify.WeatherPoints.SingleAsync(w => w.WeatherPointId == pointId);
        Assert.True(row.ForecastEnabled);
        Assert.Null(row.PurgeStartedAt);
        Assert.Null(row.PurgeMode);
        Assert.Null(row.StationResolvedAtUtc);
        Assert.Equal(0, await verify.WeatherStations.CountAsync(st => st.WeatherPointId == pointId));
        Assert.Equal(50, await verify.WeatherForecastSteps.CountAsync(s => s.WeatherPointId == pointId));
        Assert.True(await verify.WeatherForecastRuns.AnyAsync(r => r.WeatherPointId == pointId));
        Assert.Equal(2, await verify.WeatherPointSites.CountAsync(s => s.WeatherPointId == pointId));
        Assert.False(await verify.WeatherObservations.AnyAsync(o => o.WeatherPointId == pointId));
        var day = await verify.WeatherDays.SingleAsync(d => d.WeatherPointId == pointId);
        Assert.Equal(new DateOnly(2026, 10, 23), day.LocalDate);
        Assert.Equal(24, day.ForecastCoverageHours);
        Assert.Null(day.ObservedMeanTempC);
        Assert.Null(day.ObservedFetchedAtUtc);
        var schedule = await verify.WeatherPointSchedules.SingleAsync(s => s.WeatherPointId == pointId);
        Assert.Null(schedule.ObservationsCheckedThroughDate);
        Assert.Null(schedule.LastObservationSuccessUtc);
        Assert.Null(schedule.LeaseUntilUtc);
    }

    [SkippableFact]
    public async Task A_point_with_data_cannot_be_deleted_raw_and_its_settings_rows_cascade()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        await MigratedAsync();
        var pointId = await EnabledPointAsync();
        await SeedHistoryAsync(pointId, steps: 5);

        // RESTRICT from the three bulk tables: a raw delete cannot become one unbounded cascade.
        await using (var context = NewContext())
        {
            await Assert.ThrowsAnyAsync<Exception>(() => context.Database.ExecuteSqlRawAsync(
                $"DELETE FROM `WeatherPoints` WHERE `WeatherPointId` = '{pointId}'"));
        }

        await using (var context = NewContext())
        {
            foreach (var table in new[] { "WeatherForecastSteps", "WeatherForecastRuns", "WeatherObservations", "WeatherDays" })
            {
                await context.Database.ExecuteSqlRawAsync($"DELETE FROM `{table}` WHERE `WeatherPointId` = '{pointId}'");
            }

            await context.Database.ExecuteSqlRawAsync(
                $"INSERT INTO `WeatherStations` (`WeatherPointId`, `Group`, `ResolvedAtUtc`) VALUES ('{pointId}', 0, '2026-10-23 08:00:00')");
            await context.Database.ExecuteSqlRawAsync($"DELETE FROM `WeatherPoints` WHERE `WeatherPointId` = '{pointId}'");
        }

        await using var verify = NewContext();
        Assert.False(await verify.WeatherPointSites.AnyAsync(s => s.WeatherPointId == pointId));
        Assert.False(await verify.WeatherPointSchedules.AnyAsync(s => s.WeatherPointId == pointId));
        Assert.False(await verify.WeatherStations.AnyAsync(s => s.WeatherPointId == pointId));
    }

    [SkippableFact]
    public async Task Deleting_a_point_purges_it_in_batches_and_leaves_the_places_near_it()
    {
        // Issue #387 AC 21 on real MariaDB: the purger removes the rows in batches. No place references a point
        // (issue #665), so the places near it stay as they were.
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        await MigratedAsync();
        var pointId = await EnabledPointAsync();
        var keep = await EnabledPointAsync("Cabin");
        var first = await PlaceAsync("First");
        var second = await PlaceAsync("Second");
        await SeedHistoryAsync(pointId, steps: RelationalWeatherHistoryPurger.BatchSize * 2 + 500);
        await SeedHistoryAsync(keep, steps: 10);

        await using (var context = NewContext())
        {
            await SetAsync(context, pointId, forecast: false, history: false);
        }

        await using (var context = NewContext())
        {
            Assert.True(await Admin(context).DeleteAsync(pointId, AdminId, CancellationToken.None));
        }

        await using var verify = NewContext();
        Assert.False(await verify.WeatherPoints.AnyAsync(w => w.WeatherPointId == pointId));
        Assert.False(await verify.WeatherPointSites.AnyAsync(s => s.WeatherPointId == pointId));
        Assert.False(await verify.WeatherPointSchedules.AnyAsync(s => s.WeatherPointId == pointId));
        Assert.False(await verify.WeatherForecastRuns.AnyAsync(r => r.WeatherPointId == pointId));
        Assert.False(await verify.WeatherForecastSteps.AnyAsync(s => s.WeatherPointId == pointId));
        Assert.False(await verify.WeatherObservations.AnyAsync(o => o.WeatherPointId == pointId));
        Assert.False(await verify.WeatherDays.AnyAsync(d => d.WeatherPointId == pointId));
        Assert.Equal(2, await verify.Locations.CountAsync(l => l.LocationId == first || l.LocationId == second));

        Assert.Equal(10, await verify.WeatherForecastSteps.CountAsync(s => s.WeatherPointId == keep));
        Assert.True(await verify.WeatherPoints.AnyAsync(w => w.WeatherPointId == keep));
    }

    [SkippableFact]
    public async Task Feed_rows_block_a_raw_delete_and_the_purger_removes_them()
    {
        // Issue #696: alerts, astronomy days and air-quality steps reference the point with RESTRICT; the batched
        // purger deletes them (references first), and the feed schedules cascade with the point.
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        await MigratedAsync();
        var pointId = await EnabledPointAsync("Feeds");
        var alertId = Guid.NewGuid();
        await using (var context = NewContext())
        {
            await context.Database.ExecuteSqlRawAsync(
                $"UPDATE `WeatherPoints` SET `AlertsEnabled` = 1, `SunEnabled` = 1 WHERE `WeatherPointId` = '{pointId}'");
            await context.Database.ExecuteSqlRawAsync($"""
                INSERT INTO `WeatherFeedSchedules` (`WeatherPointId`, `Kind`, `Version`, `ConsecutiveFailures`, `BackfillConsecutiveFailures`, `BackfillRequestsUsed`)
                VALUES ('{pointId}', 1, '{Guid.NewGuid()}', 0, 0, 0)
                """);
            await context.Database.ExecuteSqlRawAsync($"""
                INSERT INTO `WeatherAlerts` (`WeatherAlertId`, `WeatherPointId`, `SiteVersion`, `ProviderAlertId`, `MessageType`, `Event`,
                  `EventName`, `AwarenessLevel`, `AwarenessType`, `Title`, `Area`, `ReferencesResolved`, `CapAttempts`, `StartsAtUtc`, `EndsAtUtc`,
                  `Language`, `Source`, `FirstSeenUtc`, `LastSeenUtc`)
                VALUES ('{alertId}', '{pointId}', 1, '2.49.0.1.578.0.20261202130415.097', 2, 'rain', 'Rain', 2, 10, 'Rain', 'Troms', 0, 0,
                  '2026-12-04 07:00:00', '2026-12-05 07:00:00', 'en', 1, '2026-12-02 13:05:00', '2026-12-02 13:05:00')
                """);
            await context.Database.ExecuteSqlRawAsync($"""
                INSERT INTO `WeatherAlertReferences` (`WeatherAlertId`, `ReferencedProviderAlertId`)
                VALUES ('{alertId}', '2.49.0.1.578.0.20261202112706.038')
                """);
            await context.Database.ExecuteSqlRawAsync($"""
                INSERT INTO `WeatherAstronomyDays` (`WeatherPointId`, `LocalDate`, `SunSiteVersion`, `SunriseUtc`, `SunsetUtc`, `SunFetchedAtUtc`)
                VALUES ('{pointId}', '2026-12-10', 1, '2026-12-10 08:06:00', '2026-12-10 14:12:00', '2026-12-10 12:00:00')
                """);
            await context.Database.ExecuteSqlRawAsync($"""
                INSERT INTO `WeatherAirQualitySteps` (`WeatherPointId`, `SiteVersion`, `TimeUtc`, `ReferenceTimeUtc`, `Aqi`)
                VALUES ('{pointId}', 1, '2026-12-10 12:00:00', '2026-12-10 06:00:00', 1.43)
                """);
        }

        await using (var context = NewContext())
        {
            await Assert.ThrowsAnyAsync<Exception>(() => context.Database.ExecuteSqlRawAsync(
                $"DELETE FROM `WeatherPoints` WHERE `WeatherPointId` = '{pointId}'"));
        }

        await using (var context = NewContext())
        {
            Assert.True(await Admin(context).DeleteAsync(pointId, AdminId, CancellationToken.None));
        }

        await using var verify = NewContext();
        Assert.False(await verify.WeatherPoints.AnyAsync(w => w.WeatherPointId == pointId));
        Assert.False(await verify.WeatherAlerts.AnyAsync(a => a.WeatherPointId == pointId));
        Assert.False(await verify.WeatherAlertReferences.AnyAsync(r => r.WeatherAlertId == alertId));
        Assert.False(await verify.WeatherAstronomyDays.AnyAsync(d => d.WeatherPointId == pointId));
        Assert.False(await verify.WeatherAirQualitySteps.AnyAsync(s => s.WeatherPointId == pointId));
        Assert.False(await verify.WeatherFeedSchedules.AnyAsync(s => s.WeatherPointId == pointId));
    }

    [SkippableFact]
    public async Task Feed_check_constraints_and_the_alert_key_refuse_bad_rows_on_the_real_engine()
    {
        // Issue #696: the InMemory provider enforces no CHECK, so each feed constraint is proven here with one row that
        // differs from a valid one in a single column.
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        await MigratedAsync();
        var pointId = await EnabledPointAsync("Checks");

        string Schedule(int kind = 1, int failures = 0, int backfillFailures = 0, int used = 0) => $"""
            INSERT INTO `WeatherFeedSchedules` (`WeatherPointId`, `Kind`, `Version`, `ConsecutiveFailures`, `BackfillConsecutiveFailures`, `BackfillRequestsUsed`)
            VALUES ('{pointId}', {kind}, '{Guid.NewGuid()}', {failures}, {backfillFailures}, {used})
            """;
        string Month(string period) => $"""
            INSERT INTO `WeatherAlertArchiveMonths` (`WeatherPointId`, `SiteVersion`, `Period`, `ConsecutiveFailures`)
            VALUES ('{pointId}', 1, '{period}', 0)
            """;
        string Alert(string providerId = "2.49.0.1.578.0.1.1", int messageType = 1, int level = 2, int source = 1, string domain = "NULL",
            string language = "en") => $"""
            INSERT INTO `WeatherAlerts` (`WeatherAlertId`, `WeatherPointId`, `SiteVersion`, `ProviderAlertId`, `MessageType`, `Event`,
              `EventName`, `AwarenessLevel`, `AwarenessType`, `Title`, `Area`, `ReferencesResolved`, `CapAttempts`, `StartsAtUtc`, `EndsAtUtc`,
              `Language`, `Source`, `GeographicDomain`, `FirstSeenUtc`, `LastSeenUtc`)
            VALUES ('{Guid.NewGuid()}', '{pointId}', 1, '{providerId}', {messageType}, 'rain', 'Rain', {level}, 10, 'Rain', 'Troms', 0, 0,
              '2026-12-04 07:00:00', '2026-12-05 07:00:00', '{language}', {source}, {domain}, '2026-12-02 13:05:00', '2026-12-02 13:05:00')
            """;
        string Day(string date, string sunFetched = "'2026-12-10 12:00:00'", string phase = "NULL") => $"""
            INSERT INTO `WeatherAstronomyDays` (`WeatherPointId`, `LocalDate`, `SunSiteVersion`, `SunFetchedAtUtc`, `MoonPhaseDeg`)
            VALUES ('{pointId}', '{date}', 1, {sunFetched}, {phase})
            """;

        var refused = new (string Constraint, string Sql)[]
        {
            ("CK_WeatherFeedSchedules_KindKnown", Schedule(kind: 5)),
            ("CK_WeatherFeedSchedules_CountersNonNegative", Schedule(kind: 2, failures: -1)),
            ("CK_WeatherFeedSchedules_CountersNonNegative", Schedule(kind: 2, backfillFailures: -1)),
            ("CK_WeatherFeedSchedules_CountersNonNegative", Schedule(kind: 2, used: -1)),
            ("CK_WeatherAlertArchiveMonths_FirstOfMonth", Month("2026-11-02")),
            ("CK_WeatherAlerts_MessageTypeKnown", Alert(messageType: 4)),
            ("CK_WeatherAlerts_AwarenessLevel", Alert(level: 0)),
            ("CK_WeatherAlerts_AwarenessLevel", Alert(level: 5)),
            ("CK_WeatherAlerts_SourceKnown", Alert(source: 3)),
            ("CK_WeatherAlerts_DomainKnown", Alert(domain: "3")),
            ("CK_WeatherAlerts_Language", Alert(language: "de")),
            ("CK_WeatherAstronomyDays_HasHalf", Day("2026-12-11", sunFetched: "NULL")),
            ("CK_WeatherAstronomyDays_MoonPhase", Day("2026-12-12", phase: "360")),
            ("CK_WeatherAstronomyDays_MoonPhase", Day("2026-12-13", phase: "-0.01")),
        };

        await using var context = NewContext();
        foreach (var (constraint, sql) in refused)
        {
            var error = await Assert.ThrowsAnyAsync<Exception>(() => context.Database.ExecuteSqlRawAsync(sql));
            Assert.Contains(constraint, error.Message, StringComparison.Ordinal);
        }

        // The valid neighbours of every refused row are accepted, so each refusal is the constraint's alone.
        await context.Database.ExecuteSqlRawAsync(Schedule(kind: 4));
        await context.Database.ExecuteSqlRawAsync(Month("2026-11-01"));
        await context.Database.ExecuteSqlRawAsync(Alert(domain: "2", language: "no"));
        await context.Database.ExecuteSqlRawAsync(Day("2026-12-14", phase: "359.99"));

        // One row per (point, site version, provider id).
        await Assert.ThrowsAnyAsync<Exception>(() => context.Database.ExecuteSqlRawAsync(Alert()));

        // Decimal and time fidelity of the new value columns.
        await context.Database.ExecuteSqlRawAsync($"""
            INSERT INTO `WeatherAirQualitySteps` (`WeatherPointId`, `SiteVersion`, `TimeUtc`, `ReferenceTimeUtc`, `Aqi`)
            VALUES ('{pointId}', 1, '2026-12-10 12:00:00', '2026-12-10 06:00:00', 1.43)
            """);
        var step = await context.WeatherAirQualitySteps.AsNoTracking().SingleAsync(s => s.WeatherPointId == pointId);
        Assert.Equal(1.43m, step.Aqi);
        Assert.Equal(new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc), step.TimeUtc);
        var day = await context.WeatherAstronomyDays.AsNoTracking().SingleAsync(d => d.WeatherPointId == pointId);
        Assert.Equal(359.99m, day.MoonPhaseDeg);
    }

    [SkippableFact]
    public async Task An_interrupted_delete_stays_fenced_and_a_repeat_completes_it()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        await MigratedAsync();
        var pointId = await EnabledPointAsync();
        await SeedHistoryAsync(pointId, steps: 50);

        // The state after step 1 and part of step 2: the fence is up, some rows are gone, the rest remain.
        await using (var context = NewContext())
        {
            await SetAsync(context, pointId, forecast: false, history: false);
            await context.Database.ExecuteSqlRawAsync(
                $"UPDATE `WeatherPoints` SET `PurgeStartedAt` = UTC_TIMESTAMP(), `PurgeMode` = 0 WHERE `WeatherPointId` = '{pointId}'");
            await context.Database.ExecuteSqlRawAsync(
                $"UPDATE `WeatherPointSchedules` SET `LeaseUntilUtc` = '9999-12-31 23:59:59', `Version` = UUID() WHERE `WeatherPointId` = '{pointId}'");
            await context.Database.ExecuteSqlRawAsync(
                $"DELETE FROM `WeatherForecastSteps` WHERE `WeatherPointId` = '{pointId}' LIMIT 20");
        }

        await using (var context = NewContext())
        {
            var row = await Admin(context).GetAsync(pointId, CancellationToken.None);
            Assert.True(row!.PurgeInProgress);
            var refused = await Assert.ThrowsAsync<WeatherConflictException>(() => Admin(context).PurgeHistoryAsync(pointId, AdminId, CancellationToken.None));
            Assert.Equal(WeatherConflictException.PurgeInProgress, refused.Code);
        }

        await using (var context = NewContext())
        {
            // The lease is far future, yet a resumed purge is not refused for it.
            Assert.True(await Admin(context).DeleteAsync(pointId, AdminId, CancellationToken.None));
        }

        await using var verify = NewContext();
        Assert.False(await verify.WeatherPoints.AnyAsync(w => w.WeatherPointId == pointId));
        Assert.False(await verify.WeatherForecastSteps.AnyAsync(s => s.WeatherPointId == pointId));
        Assert.False(await verify.WeatherPointSites.AnyAsync(s => s.WeatherPointId == pointId));
    }

    [SkippableFact]
    public async Task A_fetch_in_flight_when_weather_is_turned_off_stores_nothing()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        await MigratedAsync();
        var pointId = await EnabledPointAsync();

        var source = new Forecasts(async () =>
        {
            await using var other = NewContext();
            await SetAsync(other, pointId, forecast: false, history: false);
        });

        await using (var context = NewContext())
        {
            var attempt = await new WeatherFetchService(context, source, new NoObservations(), new Settings(), new NoSecrets(), new FakeTimeProvider(Noon))
                .FetchForecastAsync(pointId, WeatherFetchMode.Scheduled, CancellationToken.None);
            Assert.Equal(WeatherAttemptStatus.Discarded, attempt.Status);
        }

        await using var verify = NewContext();
        Assert.False(await verify.WeatherForecastRuns.AnyAsync(r => r.WeatherPointId == pointId));
        Assert.False(await verify.WeatherForecastSteps.AnyAsync(s => s.WeatherPointId == pointId));
    }

    [SkippableFact]
    public async Task A_fetch_round_trips_decimal_values_and_utc_times()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        await MigratedAsync();
        var pointId = await EnabledPointAsync();

        await using (var context = NewContext())
        {
            var attempt = await new WeatherFetchService(context, new Forecasts(null), new NoObservations(), new Settings(), new NoSecrets(), new FakeTimeProvider(Noon))
                .FetchForecastAsync(pointId, WeatherFetchMode.Scheduled, CancellationToken.None);
            Assert.Equal(WeatherAttemptStatus.Completed, attempt.Status);
        }

        await using var verify = NewContext();
        var step = await verify.WeatherForecastSteps.OrderBy(s => s.TimeUtc).FirstAsync(s => s.WeatherPointId == pointId);
        Assert.Equal(-7.5m, step.AirTemperatureC);
        Assert.Equal(1013.2m, step.AirPressureHpa);
        Assert.Equal(Noon, step.TimeUtc);
        var day = await verify.WeatherDays.SingleAsync(d => d.WeatherPointId == pointId && d.LocalDate == new DateOnly(2026, 10, 23));
        Assert.Equal(-7.5m, day.ForecastMinTempC);
        Assert.Equal(70.0m, day.ForecastMeanRelativeHumidityPct);
        Assert.Equal(1013.2m, day.ForecastMeanAirPressureHpa);
        Assert.Equal(0.5m, day.ForecastMaxUvIndexClearSky);
        Assert.Equal(180.0m, day.ForecastWindFromDirectionDeg);

        // The widest values each column must hold keep their one decimal on the real engine.
        day.ForecastWindFromDirectionDeg = 359.9m;
        day.ForecastMeanRelativeHumidityPct = 100.0m;
        day.ForecastMeanAirPressureHpa = 1084.8m;
        day.ForecastMaxUvIndexClearSky = 12.7m;
        await verify.SaveChangesAsync();
        await using var reread = NewContext();
        var widest = await reread.WeatherDays.AsNoTracking().SingleAsync(d => d.WeatherPointId == pointId && d.LocalDate == new DateOnly(2026, 10, 23));
        Assert.Equal(359.9m, widest.ForecastWindFromDirectionDeg);
        Assert.Equal(100.0m, widest.ForecastMeanRelativeHumidityPct);
        Assert.Equal(1084.8m, widest.ForecastMeanAirPressureHpa);
        Assert.Equal(12.7m, widest.ForecastMaxUvIndexClearSky);
    }

    // ── Keys (AC 25) ──────────────────────────────────────────────────────────────────────────────

    [SkippableFact]
    public async Task The_point_keys_have_the_specified_on_delete_behaviour()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        await MigratedAsync();
        await using var context = NewContext();

        var expected = new Dictionary<(string Table, string Column), string>
        {
            [("WeatherPointSites", "WeatherPointId")] = "CASCADE",
            [("WeatherPointSchedules", "WeatherPointId")] = "CASCADE",
            [("WeatherStations", "WeatherPointId")] = "CASCADE",
            [("WeatherForecastRuns", "WeatherPointId")] = "RESTRICT",
            [("WeatherObservations", "WeatherPointId")] = "RESTRICT",
            [("WeatherDays", "WeatherPointId")] = "RESTRICT",
            // The MET feeds (issue #696).
            [("WeatherFeedSchedules", "WeatherPointId")] = "CASCADE",
            [("WeatherAlertArchiveMonths", "WeatherPointId")] = "CASCADE",
            [("WeatherAlerts", "WeatherPointId")] = "RESTRICT",
            [("WeatherAstronomyDays", "WeatherPointId")] = "RESTRICT",
            [("WeatherAirQualitySteps", "WeatherPointId")] = "RESTRICT",
        };
        foreach (var ((table, column), rule) in expected)
        {
            Assert.Equal(1, await MigrationSeam.CountAsync(context, $"""
                SELECT COUNT(*) FROM information_schema.REFERENTIAL_CONSTRAINTS r
                JOIN information_schema.KEY_COLUMN_USAGE k
                  ON k.CONSTRAINT_SCHEMA = r.CONSTRAINT_SCHEMA AND k.CONSTRAINT_NAME = r.CONSTRAINT_NAME
                WHERE r.CONSTRAINT_SCHEMA = DATABASE() AND k.TABLE_NAME = '{table}' AND k.COLUMN_NAME = '{column}'
                  AND r.REFERENCED_TABLE_NAME = 'WeatherPoints' AND r.DELETE_RULE = '{rule}'
                """));
        }

        // No place references a point any more (issue #665 §11): the column and its key are gone.
        Assert.Equal(0, await MigrationSeam.CountAsync(context, """
            SELECT COUNT(*) FROM information_schema.COLUMNS
            WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'Locations' AND COLUMN_NAME = 'WeatherPointId'
            """));

        // The largest table gains no key, and the point has none back to its site (a cycle otherwise).
        Assert.Equal(0, await MigrationSeam.CountAsync(context, """
            SELECT COUNT(*) FROM information_schema.REFERENTIAL_CONSTRAINTS
            WHERE CONSTRAINT_SCHEMA = DATABASE() AND TABLE_NAME = 'WeatherForecastSteps' AND REFERENCED_TABLE_NAME <> 'WeatherForecastRuns'
            """));
        Assert.Equal(0, await MigrationSeam.CountAsync(context, """
            SELECT COUNT(*) FROM information_schema.REFERENTIAL_CONSTRAINTS
            WHERE CONSTRAINT_SCHEMA = DATABASE() AND TABLE_NAME = 'WeatherPoints' AND REFERENCED_TABLE_NAME <> 'AspNetUsers'
            """));
        Assert.False(await MigrationSeam.TableExistsAsync(context, "WeatherLocations"));
        Assert.Equal(0, await MigrationSeam.CountAsync(context, """
            SELECT COUNT(*) FROM information_schema.COLUMNS
            WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME LIKE 'Weather%' AND COLUMN_NAME = 'LocationId'
            """));
    }

    [SkippableFact]
    public async Task The_current_site_version_always_names_an_existing_site()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        await MigratedAsync();
        var pointId = await EnabledPointAsync();
        await using (var context = NewContext())
        {
            var current = (await Admin(context).GetAsync(pointId, CancellationToken.None))!;
            var moved = await Admin(context).UpdateAsync(pointId, Update(current, latitude: 60.39299m), AdminId, CancellationToken.None);
            Assert.Equal(2, moved!.Point.Site.Version);
        }

        await using var verify = NewContext();
        Assert.Equal(0, await MigrationSeam.CountAsync(verify, """
            SELECT COUNT(*) FROM `WeatherPoints` p
            WHERE NOT EXISTS (SELECT 1 FROM `WeatherPointSites` s WHERE s.`WeatherPointId` = p.`WeatherPointId` AND s.`SiteVersion` = p.`CurrentSiteVersion`)
            """));
        await Assert.ThrowsAnyAsync<Exception>(() => verify.Database.ExecuteSqlRawAsync(
            $"UPDATE `WeatherPoints` SET `CurrentSiteVersion` = 0 WHERE `WeatherPointId` = '{pointId}'"));
    }

    // ── Helpers ───────────────────────────────────────────────────────────────────────────────────

    private async Task<Guid> EnabledPointAsync(string name = "Home")
    {
        await using var context = NewContext();
        var point = await Admin(context).CreateAsync(new NewWeatherPoint
        {
            Name = name + " " + Guid.NewGuid().ToString("N")[..6],
            Latitude = 59.91273m,
            Longitude = 10.75027m,
            AltitudeMeters = 12,
            TimeZoneId = "Europe/Oslo",
            ForecastEnabled = true,
            HistoryEnabled = true,
            IsTracked = true,
        }, AdminId, CancellationToken.None);
        return point.WeatherPointId;
    }

    private async Task<Guid> PlaceAsync(string name)
    {
        await using var context = NewContext();
        var location = new Location
        {
            LocationId = Guid.NewGuid(),
            Name = name + " " + Guid.NewGuid().ToString("N")[..6],
            Latitude = 59.91273m,
            Longitude = 10.75027m,
            AltitudeMeters = 12,
            TimeZoneId = "Europe/Oslo",
            Source = LocationSource.Manual,
            CreatedAt = Noon,
            UpdatedAt = Noon,
        };
        context.Locations.Add(location);
        await context.SaveChangesAsync();
        return location.LocationId;
    }

    private static async Task SetAsync(OdysseyContext context, Guid pointId, bool forecast, bool history)
    {
        var current = (await Admin(context).GetAsync(pointId, CancellationToken.None))!;
        var request = Update(current);
        request.ForecastEnabled = forecast;
        request.HistoryEnabled = history;
        Assert.NotNull(await Admin(context).UpdateAsync(pointId, request, AdminId, CancellationToken.None));
    }

    private static UpdateWeatherPoint Update(ExistingWeatherPoint current, decimal? latitude = null) => new()
    {
        Name = current.Name,
        Latitude = latitude ?? current.Site.Latitude,
        Longitude = current.Site.Longitude,
        AltitudeMeters = current.Site.AltitudeMeters,
        TimeZoneId = current.Site.TimeZoneId,
        ForecastEnabled = current.ForecastEnabled,
        HistoryEnabled = current.HistoryEnabled,
        IsTracked = current.IsTracked,
        SettingsVersion = current.SettingsVersion,
    };

    /// <summary>One run with <paramref name="steps"/> steps, plus an observation, a day and a second site — written in bulk.</summary>
    private async Task SeedHistoryAsync(Guid locationId, int steps)
    {
        await using var context = NewContext();
        var runId = Guid.NewGuid();
        await context.Database.ExecuteSqlRawAsync($"""
            INSERT INTO `WeatherForecastRuns` (`WeatherForecastRunId`, `WeatherPointId`, `SiteVersion`, `Provider`, `ProviderUpdatedAt`, `FetchedAtUtc`, `Latitude`, `Longitude`)
            VALUES ('{runId}', '{locationId}', 1, 1, '2026-10-23 11:30:00', '2026-10-23 11:31:00', 59.913, 10.750)
            """);
        await context.Database.ExecuteSqlRawAsync($"""
            INSERT INTO `WeatherForecastSteps` (`WeatherForecastRunId`, `WeatherPointId`, `SiteVersion`, `RunProviderUpdatedAt`, `RunFetchedAtUtc`, `TimeUtc`, `PeriodHours`, `AirTemperatureC`)
            SELECT '{runId}', '{locationId}', 1, '2026-10-23 11:30:00', '2026-10-23 11:31:00', DATE_ADD('2026-01-01', INTERVAL seq MINUTE), 1, 5.0
            FROM seq_1_to_{steps}
            """);
        await context.Database.ExecuteSqlRawAsync($"""
            INSERT INTO `WeatherObservations` (`WeatherObservationId`, `WeatherPointId`, `SiteVersion`, `Provider`, `TemperatureStationId`, `LocalDate`, `MeanTempC`, `FetchedAtUtc`)
            VALUES ('{Guid.NewGuid()}', '{locationId}', 1, 1, 'SN18700', '2026-10-22', 6.8, '2026-10-23 08:02:00')
            """);
        await context.Database.ExecuteSqlRawAsync($"""
            INSERT INTO `WeatherDays` (`WeatherPointId`, `LocalDate`, `ForecastCoverageHours`, `UpdatedAtUtc`)
            VALUES ('{locationId}', '2026-10-23', 24, '2026-10-23 11:31:00')
            """);
        await context.Database.ExecuteSqlRawAsync($"""
            INSERT INTO `WeatherPointSites` (`WeatherPointId`, `SiteVersion`, `Latitude`, `Longitude`, `TimeZoneId`, `AppliedAt`)
            VALUES ('{locationId}', 2, 60.393, 5.324, 'Europe/Oslo', '2026-10-23 11:40:00')
            """);
        await context.Database.ExecuteSqlRawAsync(
            $"UPDATE `WeatherPoints` SET `CurrentSiteVersion` = 2 WHERE `WeatherPointId` = '{locationId}'");
    }

    private static WeatherPointService Admin(OdysseyContext context) =>
        new(context, new WeatherFetchService(context, new Forecasts(null), new NoObservations(), new Settings(), new NoSecrets(), new FakeTimeProvider(Noon)),
            new Settings(), new RelationalWeatherHistoryPurger(context), new FakeTimeProvider(Noon));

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

    /// <summary>Answers with a 24-step run; runs <paramref name="duringRequest"/> while the request is "out".</summary>
    private sealed class Forecasts(Func<Task>? duringRequest) : IWeatherForecastSource
    {
        public async Task<ForecastFetchResult> FetchAsync(
            WeatherSiteQuery site, string contact, string? ifModifiedSince, TimeSpan budget, CancellationToken cancellationToken)
        {
            if (duringRequest is not null)
            {
                await duringRequest();
            }

            var steps = Enumerable.Range(0, 24).Select(h => new ForecastStepData(
                Noon.AddHours(h), 1, -7.5m, 70, 50, 1013.2m, 3, 6, 180, 0.5m, "cloudy", 0.2m, 20, null, null)).ToList();
            return new ForecastFetchResult(WeatherFetchOutcome.Ok, new ForecastPayload(Noon.AddMinutes(-30), steps), Noon.AddMinutes(30), "x");
        }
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
