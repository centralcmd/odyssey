using System.Data.Common;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Odyssey.Context;
using Odyssey.Core.Weather;
using Odyssey.Dtos.Journal;
using Xunit;

namespace Odyssey.IntegrationTests;

/// <summary>
/// The two weather purgers delete the same rows (issue #728 §5). <c>Odyssey.Api</c> wires
/// <see cref="TrackedWeatherHistoryPurger"/> under EF InMemory and <c>Testing</c>, and
/// <see cref="RelationalWeatherHistoryPurger"/> everywhere else, so every fast-tier test of a purge proves the tracked
/// one only. Each is tested in its own tier, but nothing else shows they agree. Here both run on MariaDB against
/// identical seeds — a purged point with a row in every weather table and an untouched bystander point — in two
/// databases, and every weather table is compared row by row afterwards, along with the counts each returns.
/// </summary>
[Collection(MariaDbSharedDatabaseCollection.Name)]
public class WeatherPurgerParityTests(MariaDbFixture fixture)
{
    private const string RelationalDatabase = "odyssey_weather_purger_parity_relational";
    private const string TrackedDatabase = "odyssey_weather_purger_parity_tracked";

    private static readonly Guid Target = Guid.Parse("8e0a3f1e-0000-4000-8000-000000000001");
    private static readonly Guid Bystander = Guid.Parse("8e0a3f1e-0000-4000-8000-000000000002");
    private static readonly DateTime Now = new(2026, 11, 20, 12, 0, 0, DateTimeKind.Utc);

    /// <summary>Columns a purge sets to a fresh value by design, so the two runs cannot match on them.</summary>
    private static readonly HashSet<string> Volatile = new(StringComparer.Ordinal)
    {
        "WeatherPointSchedules.Version",
        // Auto-increment: the same rows, but the key depends on the insert batching, not the purge.
        "WeatherForecastSteps.WeatherForecastStepId",
    };

    [SkippableTheory]
    [InlineData(WeatherPurgeMode.Full)]
    [InlineData(WeatherPurgeMode.HistoryOnly)]
    public async Task Both_purgers_leave_the_same_rows_in_every_weather_table(WeatherPurgeMode mode)
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);

        var (relationalCounts, relational) = await PurgeAsync(RelationalDatabase, mode, c => new RelationalWeatherHistoryPurger(c));
        var (trackedCounts, tracked) = await PurgeAsync(TrackedDatabase, mode, c => new TrackedWeatherHistoryPurger(c));

        Assert.Equal(relationalCounts, trackedCounts);
        Assert.Equal(relational.Keys.Order(StringComparer.Ordinal), tracked.Keys.Order(StringComparer.Ordinal));
        foreach (var table in relational.Keys)
        {
            Assert.True(relational[table].SequenceEqual(tracked[table]),
                $"{table} differs after a {mode} purge.\nRelational:\n{string.Join("\n", relational[table])}\nTracked:\n{string.Join("\n", tracked[table])}");
        }

        // The seed really did reach the tables the purge touches, and the bystander kept all of its rows.
        Assert.True(relationalCounts.Observations > 0 && relationalCounts.Days > 0);
        // Both modes delete the target's hours, its hourly match and its hourly coverage (the history-only purge by
        // hand: the point stays, so nothing cascades); the bystander keeps its own.
        Assert.Equal(6, relationalCounts.ObservationHours);
        foreach (var table in new[] { "WeatherObservationHours", "WeatherHourlyStations", "WeatherHourlyStationCandidates", "WeatherObservationHourCoverages" })
        {
            Assert.DoesNotContain(relational[table], row => row.Contains($"WeatherPointId={Target}", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(relational[table], row => row.Contains($"WeatherPointId={Bystander}", StringComparison.OrdinalIgnoreCase));
        }

        if (mode == WeatherPurgeMode.Full)
        {
            Assert.True(relationalCounts is { Steps: > 0, Runs: > 0, Sites: > 1, Alerts: > 0, AstronomyDays: > 0, AirQualitySteps: > 0 });
            Assert.DoesNotContain(relational["WeatherPoints"], row => row.Contains(Target.ToString(), StringComparison.OrdinalIgnoreCase));
        }
        else
        {
            Assert.True(relational["WeatherAlerts"].Count(row => row.Contains($"WeatherPointId={Target}", StringComparison.OrdinalIgnoreCase)) == 4,
                "A history-only purge leaves the feed tables alone.");
        }

        Assert.Contains(relational["WeatherPoints"], row => row.Contains(Bystander.ToString(), StringComparison.OrdinalIgnoreCase));
    }

    private async Task<(WeatherPurgeCounts Counts, Dictionary<string, List<string>> Tables)> PurgeAsync(
        string database, WeatherPurgeMode mode, Func<OdysseyContext, IWeatherHistoryPurger> purger)
    {
        await fixture.CreateMigratedDatabaseAsync(database);
        await using (var seed = NewContext(database))
        {
            Seed(seed, Target, "Purged", mode);
            Seed(seed, Bystander, "Bystander", purgeMode: null);
            await seed.SaveChangesAsync();
        }

        WeatherPurgeCounts counts;
        await using (var context = NewContext(database))
        {
            counts = await purger(context).PurgeAsync(Target, mode, CancellationToken.None);
        }

        await using var verify = NewContext(database);
        return (counts, await SnapshotAsync(verify));
    }

    /// <summary>Every <c>Weather*</c> table in the model, each row rendered as its sorted non-volatile columns.</summary>
    private static async Task<Dictionary<string, List<string>>> SnapshotAsync(OdysseyContext context)
    {
        var tables = context.Model.GetEntityTypes()
            .Select(type => type.GetTableName())
            .OfType<string>()
            .Where(name => name.StartsWith("Weather", StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();

        var connection = context.Database.GetDbConnection();
        await connection.OpenAsync();
        var snapshot = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var table in tables)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = $"SELECT * FROM `{table}`";
            await using var reader = await command.ExecuteReaderAsync();
            var rows = new List<string>();
            while (await reader.ReadAsync())
            {
                rows.Add(Render(table, reader));
            }

            rows.Sort(StringComparer.Ordinal);
            snapshot[table] = rows;
        }

        return snapshot;
    }

    private static string Render(string table, DbDataReader reader) =>
        string.Join("|", Enumerable.Range(0, reader.FieldCount)
            .Where(i => !Volatile.Contains($"{table}.{reader.GetName(i)}"))
            .Select(i => $"{reader.GetName(i)}={(reader.IsDBNull(i) ? "null" : Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture))}"));

    /// <summary>
    /// A point with a row in every table either purger touches: two sites (one not current), the schedule and the
    /// stations, two forecast runs with steps, observations, measured-only, forecast-only and mixed days, coverage and
    /// a window, and every feed (schedules, an archive month, alerts with a reference, astronomy and air quality).
    /// </summary>
    private static void Seed(OdysseyContext context, Guid id, string name, WeatherPurgeMode? purgeMode)
    {
        // Every key and token is derived from the point, so the two databases hold byte-identical seeds.
        var sequence = 0;
        Guid NextId() => DerivedId(id, ++sequence);

        context.WeatherPoints.Add(new WeatherPoint
        {
            WeatherPointId = id,
            Name = name,
            ForecastEnabled = true,
            HistoryEnabled = true,
            IsTracked = true,
            EnabledAt = Now,
            CurrentSiteVersion = 2,
            PurgeStartedAt = purgeMode is null ? null : Now,
            PurgeMode = purgeMode,
            StationResolvedAtUtc = Now,
            AlertsEnabled = true,
            SunEnabled = true,
            MoonEnabled = true,
            AirQualityEnabled = true,
            HourlyHistoryEnabled = true,
            HourlyHistoryEnabledAt = Now,
            SettingsVersion = NextId(),
            CreatedAt = Now,
            UpdatedAt = Now,
        });
        foreach (var version in new[] { 1, 2 })
        {
            context.WeatherPointSites.Add(new WeatherPointSite
            {
                WeatherPointId = id,
                SiteVersion = version,
                Latitude = 60.39m + version,
                Longitude = 5.32m,
                TimeZoneId = "Europe/Oslo",
                AppliedAt = Now.AddDays(version - 3),
            });
        }

        context.WeatherPointSchedules.Add(new WeatherPointSchedule
        {
            WeatherPointId = id,
            Version = NextId(),
            LastForecastSuccessUtc = Now,
            NextObservationFetchAfterUtc = Now.AddHours(1),
            LastObservationSuccessUtc = Now,
            ObservationsCheckedThroughDate = new DateOnly(2026, 11, 19),
            ObservationFailureKind = WeatherFetchFailureKind.Timeout,
            ObservationConsecutiveFailures = 2,
            LeaseUntilUtc = Now.AddMinutes(5),
        });
        foreach (var group in WeatherStationGroups.All)
        {
            context.WeatherStations.Add(new WeatherStation { WeatherPointId = id, Group = group, StationId = "SN50540", ResolvedAtUtc = Now });
        }

        foreach (var run in Enumerable.Range(0, 2))
        {
            var runId = NextId();
            var updated = Now.AddHours(-run);
            context.WeatherForecastRuns.Add(new WeatherForecastRun
            {
                WeatherForecastRunId = runId,
                WeatherPointId = id,
                SiteVersion = 2,
                Provider = WeatherProvider.MetNorway,
                ProviderUpdatedAt = updated,
                FetchedAtUtc = updated,
                Latitude = 62.39m,
                Longitude = 5.32m,
            });
            foreach (var hour in Enumerable.Range(0, 3))
            {
                context.WeatherForecastSteps.Add(new WeatherForecastStep
                {
                    WeatherForecastRunId = runId,
                    WeatherPointId = id,
                    SiteVersion = 2,
                    RunProviderUpdatedAt = updated,
                    RunFetchedAtUtc = updated,
                    TimeUtc = Now.AddHours(hour),
                    PeriodHours = 1,
                    AirTemperatureC = 4.5m + hour,
                });
            }
        }

        foreach (var day in Enumerable.Range(10, 3))
        {
            context.WeatherObservations.Add(new WeatherObservation
            {
                WeatherObservationId = NextId(),
                WeatherPointId = id,
                SiteVersion = 2,
                Provider = WeatherProvider.MetNorway,
                TemperatureStationId = "SN50540",
                LocalDate = new DateOnly(2026, 11, day),
                MeanTempC = day / 2m,
                FetchedAtUtc = Now,
            });
        }

        // Measured only (deleted by a history purge), forecast only (kept), and both (loses its measured half).
        context.WeatherDays.Add(Day(id, new DateOnly(2026, 11, 10), forecast: false, observed: true));
        context.WeatherDays.Add(Day(id, new DateOnly(2026, 11, 21), forecast: true, observed: false));
        context.WeatherDays.Add(Day(id, new DateOnly(2026, 11, 19), forecast: true, observed: true));

        context.WeatherObservationCoverages.Add(new WeatherObservationCoverage
        {
            WeatherPointId = id,
            SiteVersion = 1,
            FromDate = new DateOnly(2026, 1, 1),
            ToDate = new DateOnly(2026, 1, 31),
        });
        context.WeatherPointHistoryWindows.Add(new WeatherPointHistoryWindow
        {
            WeatherPointHistoryWindowId = NextId(),
            WeatherPointId = id,
            FromDate = new DateOnly(2026, 1, 1),
        });

        foreach (var kind in Enum.GetValues<WeatherFeedKind>())
        {
            context.WeatherFeedSchedules.Add(new WeatherFeedSchedule { WeatherPointId = id, Kind = kind, Version = NextId(), LastSuccessUtc = Now });
        }

        context.WeatherAlertArchiveMonths.Add(new WeatherAlertArchiveMonth { WeatherPointId = id, SiteVersion = 2, Period = new DateOnly(2026, 10, 1), FetchedAtUtc = Now });
        var alerts = Enumerable.Range(0, 4).Select(i => Alert(id, NextId(), $"{name}-alert-{i}")).ToList();
        context.WeatherAlerts.AddRange(alerts);
        context.WeatherAlertReferences.Add(new WeatherAlertReference
        {
            WeatherAlertId = alerts[1].WeatherAlertId,
            ReferencedProviderAlertId = alerts[0].ProviderAlertId,
        });

        foreach (var day in Enumerable.Range(18, 3))
        {
            context.WeatherAstronomyDays.Add(new WeatherAstronomyDay
            {
                WeatherPointId = id,
                LocalDate = new DateOnly(2026, 11, day),
                SunSiteVersion = 2,
                SunriseUtc = new DateTime(2026, 11, day, 7, 30, 0, DateTimeKind.Utc),
                SunFetchedAtUtc = Now,
            });
            context.WeatherAirQualitySteps.Add(new WeatherAirQualityStep
            {
                WeatherPointId = id,
                SiteVersion = 2,
                TimeUtc = new DateTime(2026, 11, day, 12, 0, 0, DateTimeKind.Utc),
                ReferenceTimeUtc = Now,
                Aqi = 1.5m,
            });
        }

        // Hourly measured weather (issue #724): hours on both sites, the match, its candidates and the coverage.
        foreach (var hour in Enumerable.Range(0, 3))
        {
            foreach (var version in new[] { 1, 2 })
            {
                context.WeatherObservationHours.Add(new WeatherObservationHour
                {
                    WeatherPointId = id,
                    HourUtc = new DateTime(2026, 11, 18, 6 + hour, 0, 0, DateTimeKind.Utc),
                    SiteVersion = version,
                    AirTemperatureC = 1.5m + hour,
                    TemperatureStationId = "SN50540",
                    FetchedAtUtc = Now,
                });
            }
        }

        foreach (var group in new[] { WeatherMeasureGroup.Temperature, WeatherMeasureGroup.Precipitation, WeatherMeasureGroup.Wind })
        {
            context.WeatherHourlyStations.Add(new WeatherHourlyStation
            {
                WeatherPointId = id,
                Group = group,
                StationId = "SN50540",
                SameAsDaily = true,
                ResolvedAtUtc = Now,
            });
            context.WeatherHourlyStationCandidates.Add(new WeatherHourlyStationCandidate
            {
                WeatherPointId = id,
                Group = group,
                StationId = "SN50541",
                DistanceKm = 2.5m,
            });
        }

        context.WeatherObservationHourCoverages.Add(new WeatherObservationHourCoverage
        {
            WeatherPointId = id,
            SiteVersion = 2,
            FromDate = new DateOnly(2026, 11, 1),
            ToDate = new DateOnly(2026, 11, 7),
        });
    }

    private static WeatherDay Day(Guid id, DateOnly date, bool forecast, bool observed) => new()
    {
        WeatherPointId = id,
        LocalDate = date,
        ForecastCoverageHours = forecast ? 24 : null,
        ForecastMaxTempC = forecast ? 6m : null,
        ForecastSiteVersion = forecast ? 2 : null,
        ObservedMaxTempC = observed ? 5m : null,
        ObservedFetchedAtUtc = observed ? Now : null,
        ObservedSiteVersion = observed ? 2 : null,
        ObservedTemperatureStationId = observed ? "SN50540" : null,
        UpdatedAtUtc = Now,
    };

    private static WeatherAlert Alert(Guid id, Guid alertId, string providerId) => new()
    {
        WeatherAlertId = alertId,
        WeatherPointId = id,
        SiteVersion = 2,
        ProviderAlertId = providerId,
        MessageType = WeatherAlertMessageType.Alert,
        Event = "gale",
        EventName = "Gale",
        AwarenessLevel = 2,
        AwarenessType = 1,
        Title = "Gale warning",
        Area = "Coast",
        StartsAtUtc = Now,
        EndsAtUtc = Now.AddHours(6),
        Language = "en",
        Source = WeatherAlertSource.Recent,
        FirstSeenUtc = Now,
        LastSeenUtc = Now,
    };

    /// <summary>The point's id with bytes 10–13 replaced by <paramref name="n"/>: unique per point and per row, identical per run.</summary>
    private static Guid DerivedId(Guid point, int n)
    {
        var bytes = point.ToByteArray();
        BitConverter.GetBytes(n).CopyTo(bytes, 10);
        return new Guid(bytes);
    }

    private OdysseyContext NewContext(string database) => new(new DbContextOptionsBuilder<OdysseyContext>()
        .UseMySql(fixture.ConnectionStringFor(database), ServerVersion.AutoDetect(fixture.OdysseyConnectionString))
        .Options);
}
