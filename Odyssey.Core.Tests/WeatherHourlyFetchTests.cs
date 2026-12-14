using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Odyssey.Dtos.Weather;
using Odyssey.Core.Jobs;
using Odyssey.Context;
using Odyssey.Context.Secrets;
using Odyssey.Core.Weather;
using Odyssey.Dtos.Journal;
using Xunit;

namespace Odyssey.Core.Tests;

/// <summary>
/// The hourly step of the observation fetch (issue #724 §3.1, §8, §9): the two-call station match, the per-point UTC-day
/// budget, the backfill chunk, the size cap, the shared Frost pause, the merge rule, the station-change coverage drop,
/// the switch and its cap, and the purge.
/// </summary>
public class WeatherHourlyFetchTests
{
    // 09:00 UTC is 10:00 in Oslo: the last complete local day is 6 November; the re-check covers 31 Oct – 6 Nov.
    private static readonly DateTimeOffset Morning = new(2026, 11, 7, 9, 0, 0, TimeSpan.Zero);

    private static WeatherHistoryWindowDto W(string from, string? to = null) =>
        new() { From = DateOnly.Parse(from), To = to is null ? null : DateOnly.Parse(to) };

    private static DateTime Utc(string instant) => DateTime.SpecifyKind(DateTime.Parse(instant), DateTimeKind.Utc);

    private sealed class Fixture : IDisposable
    {
        public Fixture(DateTimeOffset? start = null)
        {
            H = new WeatherTestHarness(start ?? Morning);
            H.Secrets.Frost = SecretResult.Found("client-id");
            var services = new ServiceCollection().AddScoped(_ => H.NewContext()).BuildServiceProvider();
            Pause = new WeatherFrostPause(services.GetRequiredService<IServiceScopeFactory>());
        }

        public WeatherTestHarness H { get; }

        public StubHourlySource Source { get; } = new();

        public WeatherFrostPause Pause { get; }

        public WeatherHourlyFetchService Service() =>
            new(H.NewContext(), Source, H.Settings, H.Secrets, Pause, H.Time, NullLogger<WeatherHourlyFetchService>.Instance);

        public Task<bool> RunAsync(Guid pointId) => Service().FetchHourlyAsync(pointId, CancellationToken.None);

        public Task<WeatherPointSchedule> ScheduleAsync() => H.NewContext().WeatherPointSchedules.AsNoTracking().SingleAsync();

        public async Task<List<(DateOnly From, DateOnly To)>> CoverageAsync() =>
            (await H.NewContext().WeatherObservationHourCoverages.AsNoTracking().OrderBy(c => c.FromDate).ToListAsync())
            .Select(c => (c.FromDate, c.ToDate)).ToList();

        public async Task<Guid> CreateAsync(bool hourly = true, params WeatherHistoryWindowDto[] windows)
        {
            var point = await H.Admin().CreateAsync(new NewWeatherPoint
            {
                Name = "Cabin " + Guid.NewGuid().ToString("N")[..6],
                Latitude = 61.517m,
                Longitude = 10.165m,
                TimeZoneId = "Europe/Oslo",
                ForecastEnabled = false,
                HistoryEnabled = true,
                HourlyHistoryEnabled = hourly,
                IsTracked = false,
                HistoryWindows = windows.Length == 0 ? null : [.. windows],
            }, WeatherTestHarness.AdminId, CancellationToken.None);
            H.Context.ChangeTracker.Clear();
            return point.WeatherPointId;
        }

        /// <summary>All four daily groups resolved to <paramref name="daily"/>, as the daily step leaves them.</summary>
        public async Task ResolveDailyAsync(Guid pointId, string daily = "SN18700")
        {
            await using var context = H.NewContext();
            var resolved = await context.WeatherStations.Where(s => s.WeatherPointId == pointId).Select(s => s.Group).ToListAsync();
            foreach (var group in WeatherStationGroups.All.Except(resolved))
            {
                context.WeatherStations.Add(new WeatherStation
                {
                    WeatherPointId = pointId,
                    Group = group,
                    StationId = daily,
                    Name = "Daily",
                    DistanceKm = 3.0m,
                    ResolvedAtUtc = H.Time.GetUtcNow().UtcDateTime,
                });
            }

            await context.SaveChangesAsync();
        }

        /// <summary>Every hourly group already matched to <paramref name="station"/>.</summary>
        public async Task MatchHourlyAsync(Guid pointId, string station = "SN18700")
        {
            await using var context = H.NewContext();
            foreach (var group in FrostHourlySource.Groups)
            {
                context.WeatherHourlyStations.Add(new WeatherHourlyStation
                {
                    WeatherPointId = pointId,
                    Group = group,
                    StationId = station,
                    Name = "Hourly",
                    DistanceKm = 3.0m,
                    SameAsDaily = true,
                    ResolvedAtUtc = H.Time.GetUtcNow().UtcDateTime,
                });
            }

            await context.SaveChangesAsync();
        }

        /// <summary>Marks the re-check as just done, so the next call is a backfill.</summary>
        public async Task RecheckedAsync()
        {
            await using var context = H.NewContext();
            (await context.WeatherPointSchedules.SingleAsync()).HourlyCheckedAtUtc = H.Time.GetUtcNow().UtcDateTime;
            await context.SaveChangesAsync();
        }

        /// <summary>The scheduler over the same store, with this fixture's hourly source and pause.</summary>
        public WeatherScheduleJob Job()
        {
            var services = new ServiceCollection()
                .AddScoped(_ => H.NewContext())
                .AddScoped(sp => new WeatherFetchService(
                    sp.GetRequiredService<OdysseyContext>(), H.Forecasts, H.Observations, H.Settings, H.Secrets, H.Time,
                    catalogue: H.Catalogue, pause: Pause))
                .AddScoped(sp => new WeatherHourlyFetchService(
                    sp.GetRequiredService<OdysseyContext>(), Source, H.Settings, H.Secrets, Pause, H.Time,
                    NullLogger<WeatherHourlyFetchService>.Instance))
                .AddSingleton<IWeatherFrostPause>(Pause)
                .AddSingleton<IWeatherSettingsLookup>(H.Settings)
                .AddSingleton<ISecretSettingsReader>(H.Secrets)
                .AddSingleton<IWeatherObservationSource>(H.Observations)
                .AddWeatherFeedsFor(H)
                .AddJobRunRecordingWith(H.Time)
                .BuildServiceProvider();
            return new WeatherScheduleJob(services.GetRequiredService<IServiceScopeFactory>(), H.Time, NullLogger<WeatherScheduleJob>.Instance);
        }

        public void Dispose() => H.Dispose();
    }

    internal sealed class StubHourlySource : IWeatherHourlySource
    {
        public Func<WeatherMeasureGroup, HourlyCandidatesResult> Candidates { get; set; } =
            _ => new HourlyCandidatesResult(true, [new FoundStation("SN18701", "Near", 1.5, 100)]);

        public Func<IReadOnlyCollection<string>, HourlyAvailabilityResult> Available { get; set; } =
            ids => new HourlyAvailabilityResult(true, ids.ToHashSet());

        public Func<IReadOnlyDictionary<string, IReadOnlySet<WeatherMeasureGroup>>, DateTime, DateTime, HourlyFetchResult> Hours { get; set; } =
            (_, _, _) => new HourlyFetchResult(true, []);

        public List<string> Calls { get; } = [];

        public List<(DateTime From, DateTime To)> Fetches { get; } = [];

        public Task<HourlyCandidatesResult> FindCandidatesAsync(
            WeatherSiteQuery site, WeatherMeasureGroup group, string contact, string clientId, CancellationToken cancellationToken)
        {
            Calls.Add("candidates:" + group);
            return Task.FromResult(Candidates(group));
        }

        public Task<HourlyAvailabilityResult> FindHourlyStationsAsync(
            IReadOnlyCollection<string> stationIds, WeatherMeasureGroup group, string contact, string clientId, CancellationToken cancellationToken)
        {
            Calls.Add("available:" + group);
            return Task.FromResult(Available(stationIds));
        }

        public Task<HourlyFetchResult> FetchHourlyAsync(
            IReadOnlyDictionary<string, IReadOnlySet<WeatherMeasureGroup>> stationGroups, DateTime fromUtc, DateTime toUtc,
            string contact, string clientId, CancellationToken cancellationToken)
        {
            Calls.Add("fetch");
            Fetches.Add((fromUtc, toUtc));
            return Task.FromResult(Hours(stationGroups, fromUtc, toUtc));
        }
    }

    // ── The station match ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Nothing_is_sent_until_every_daily_group_has_resolved()
    {
        using var f = new Fixture();
        var id = await f.CreateAsync();

        Assert.False(await f.RunAsync(id));
        Assert.Empty(f.Source.Calls);
    }

    [Fact]
    public async Task The_match_takes_two_calls_and_prefers_the_daily_station_even_outside_the_nearest()
    {
        using var f = new Fixture();
        var id = await f.CreateAsync();
        await f.ResolveDailyAsync(id, "SN18700");

        Assert.True(await f.RunAsync(id));
        var candidates = await f.H.NewContext().WeatherHourlyStationCandidates.AsNoTracking().ToListAsync();
        Assert.Equal(["SN18700", "SN18701"], candidates.Select(c => c.StationId).Order(StringComparer.Ordinal));

        Assert.True(await f.RunAsync(id));
        var row = await f.H.NewContext().WeatherHourlyStations.AsNoTracking().SingleAsync();
        Assert.Equal(WeatherMeasureGroup.Temperature, row.Group);
        Assert.Equal("SN18700", row.StationId);
        Assert.True(row.SameAsDaily);
        Assert.Empty(await f.H.NewContext().WeatherHourlyStationCandidates.AsNoTracking().ToListAsync());
        Assert.Equal(["candidates:Temperature", "available:Temperature"], f.Source.Calls);
        Assert.Equal(2, (await f.ScheduleAsync()).HourlyRequestsUsed);
    }

    [Fact]
    public async Task Without_an_hourly_daily_station_the_nearest_qualifying_candidate_wins()
    {
        using var f = new Fixture();
        var id = await f.CreateAsync();
        await f.ResolveDailyAsync(id, "SN18700");
        f.Source.Available = _ => new HourlyAvailabilityResult(true, new HashSet<string> { "SN18701" });

        await f.RunAsync(id);
        await f.RunAsync(id);

        var row = await f.H.NewContext().WeatherHourlyStations.AsNoTracking().SingleAsync();
        Assert.Equal("SN18701", row.StationId);
        Assert.False(row.SameAsDaily);
    }

    [Fact]
    public async Task An_empty_match_is_looked_up_again_only_after_a_week()
    {
        using var f = new Fixture();
        var id = await f.CreateAsync();
        await f.ResolveDailyAsync(id);
        f.Source.Available = _ => new HourlyAvailabilityResult(true, new HashSet<string>());
        foreach (var _ in FrostHourlySource.Groups)
        {
            await f.RunAsync(id);
            await f.RunAsync(id);
        }

        Assert.All(await f.H.NewContext().WeatherHourlyStations.AsNoTracking().ToListAsync(), r => Assert.Null(r.StationId));
        f.Source.Calls.Clear();
        Assert.False(await f.RunAsync(id));
        Assert.Empty(f.Source.Calls);

        f.H.Time.Advance(TimeSpan.FromDays(WeatherHourlyRules.EmptyLookupRetryDays));
        Assert.True(await f.RunAsync(id));
        Assert.Equal(["candidates:Temperature"], f.Source.Calls);
    }

    [Fact]
    public async Task A_new_daily_station_clears_that_groups_hourly_match_only()
    {
        using var f = new Fixture();
        var id = await f.CreateAsync();
        await f.MatchHourlyAsync(id, "SN18700");
        f.H.Observations.Stations[WeatherMeasureGroup.Temperature] = "SN99999";

        await f.H.Fetch(f.H.NewContext()).FetchObservationsAsync(id, CancellationToken.None);

        var rows = await f.H.NewContext().WeatherHourlyStations.AsNoTracking().ToListAsync();
        Assert.DoesNotContain(rows, r => r.Group == WeatherMeasureGroup.Temperature);
        Assert.Equal(2, rows.Count);
    }

    [Fact]
    public async Task A_daily_station_change_of_a_matched_group_drops_the_hourly_coverage_and_a_first_lookup_does_not()
    {
        using var f = new Fixture();
        var id = await f.CreateAsync(true, W("2026-10-01", "2026-10-20"));
        await using (var context = f.H.NewContext())
        {
            context.WeatherObservationHourCoverages.Add(new WeatherObservationHourCoverage
            {
                WeatherPointId = id,
                SiteVersion = 1,
                FromDate = new DateOnly(2026, 10, 14),
                ToDate = new DateOnly(2026, 10, 20),
            });
            await context.SaveChangesAsync();
        }

        // First daily lookup of Temperature: no hourly row existed, so the coverage stays.
        await f.H.Fetch(f.H.NewContext()).FetchObservationsAsync(id, CancellationToken.None);
        Assert.Single(await f.CoverageAsync());

        await f.MatchHourlyAsync(id, "SN18700");
        await using (var context = f.H.NewContext())
        {
            context.WeatherStations.Remove(await context.WeatherStations.SingleAsync(s => s.Group == WeatherMeasureGroup.Temperature));
            await context.SaveChangesAsync();
        }

        f.H.Observations.Stations[WeatherMeasureGroup.Temperature] = "SN99999";
        await f.H.Fetch(f.H.NewContext()).FetchObservationsAsync(id, CancellationToken.None);
        Assert.Empty(await f.CoverageAsync());
    }

    // ── The budget ────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_spent_budget_sends_nothing_until_the_next_utc_midnight()
    {
        using var f = new Fixture();
        f.H.Settings.Value = f.H.Settings.Value with { HourlyDailyRequestLimit = 1 };
        var id = await f.CreateAsync();
        await f.ResolveDailyAsync(id);

        Assert.True(await f.RunAsync(id));
        Assert.False(await f.RunAsync(id));
        Assert.Single(f.Source.Calls);
        Assert.Equal(Utc("2026-11-08T00:00:00"), (await f.ScheduleAsync()).NextHourlyFetchAfterUtc);

        f.H.Time.SetUtcNow(new DateTimeOffset(2026, 11, 8, 0, 0, 0, TimeSpan.Zero));
        Assert.True(await f.RunAsync(id));
        Assert.Equal(1, (await f.ScheduleAsync()).HourlyRequestsUsed);
    }

    [Fact]
    public async Task A_request_is_counted_before_it_is_sent_so_a_fenced_off_save_keeps_the_count()
    {
        using var f = new Fixture();
        var id = await f.CreateAsync();
        await f.ResolveDailyAsync(id);
        await f.MatchHourlyAsync(id);

        // The Admin turns hourly history off while the request is out: the save after it is fenced off.
        f.Source.Hours = (_, _, _) =>
        {
            using var context = f.H.NewContext();
            context.WeatherPoints.Single(p => p.WeatherPointId == id).HourlyHistoryEnabled = false;
            context.SaveChanges();
            return new HourlyFetchResult(true, []);
        };

        Assert.True(await f.RunAsync(id));
        Assert.Single(f.Source.Calls);
        Assert.Equal(1, (await f.ScheduleAsync()).HourlyRequestsUsed);
        Assert.Empty(await f.CoverageAsync());
    }

    // ── Re-check and backfill ─────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_recheck_asks_the_newest_seven_complete_local_days_and_stores_no_coverage()
    {
        using var f = new Fixture();
        var id = await f.CreateAsync(true, W("2026-10-01"));
        await f.ResolveDailyAsync(id);
        await f.MatchHourlyAsync(id);

        Assert.True(await f.RunAsync(id));

        // 31 Oct 00:00 Oslo (CET, after the DST end) is 30 Oct 23:00 UTC; 7 Nov 00:00 Oslo is 6 Nov 23:00 UTC.
        Assert.Equal((Utc("2026-10-30T23:00:00"), Utc("2026-11-06T23:00:00")), Assert.Single(f.Source.Fetches));
        Assert.Empty(await f.CoverageAsync());
        Assert.Equal(f.H.Time.GetUtcNow().UtcDateTime, (await f.ScheduleAsync()).HourlyCheckedAtUtc);
    }

    [Fact]
    public async Task The_recheck_across_the_spring_change_asks_a_window_one_hour_short()
    {
        using var f = new Fixture(new DateTimeOffset(2026, 4, 1, 10, 0, 0, TimeSpan.Zero));
        var id = await f.CreateAsync(true, W("2026-03-01"));
        await f.ResolveDailyAsync(id);
        await f.MatchHourlyAsync(id);

        Assert.True(await f.RunAsync(id));

        // 25 Mar 00:00 Oslo (CET) is 24 Mar 23:00 UTC; 1 Apr 00:00 Oslo (CEST) is 31 Mar 22:00 UTC. 29 March has 23 hours.
        var (from, to) = Assert.Single(f.Source.Fetches);
        Assert.Equal((Utc("2026-03-24T23:00:00"), Utc("2026-03-31T22:00:00")), (from, to));
        Assert.Equal(7 * 24 - 1, (to - from).TotalHours);
    }

    [Fact]
    public async Task A_backfilled_autumn_change_stores_all_twenty_five_hours_of_the_day()
    {
        using var f = new Fixture();
        var id = await f.CreateAsync(true, W("2026-10-25", "2026-10-25"));
        await f.ResolveDailyAsync(id);
        await f.MatchHourlyAsync(id);
        await f.RecheckedAsync();
        f.Source.Hours = (_, from, to) => new HourlyFetchResult(true,
            [.. Enumerable.Range(0, (int)(to - from).TotalHours).Select(h => new ObservationHourData("SN18700", from.AddHours(h), 1.0m + h, null, null, null))]);

        Assert.True(await f.RunAsync(id));

        // 25 Oct 00:00 Oslo (CEST) is 24 Oct 22:00 UTC; 26 Oct 00:00 Oslo (CET) is 25 Oct 23:00 UTC.
        Assert.Equal((Utc("2026-10-24T22:00:00"), Utc("2026-10-25T23:00:00")), Assert.Single(f.Source.Fetches));
        await using var context = f.H.NewContext();
        Assert.Equal(25, await context.WeatherObservationHours.CountAsync(h => h.WeatherPointId == id));
        Assert.Equal([(new DateOnly(2026, 10, 25), new DateOnly(2026, 10, 25))], await f.CoverageAsync());
    }

    [Fact]
    public async Task Backfill_runs_newest_first_doubles_the_chunk_and_stores_only_the_asked_hours()
    {
        using var f = new Fixture();
        var id = await f.CreateAsync(true, W("2026-10-01", "2026-10-20"));
        await f.ResolveDailyAsync(id);
        await f.MatchHourlyAsync(id);
        await f.RecheckedAsync();
        f.Source.Hours = (_, from, to) => new HourlyFetchResult(true,
        [
            new ObservationHourData("SN18700", from, 4.2m, 0.1m, 3, 7),
            new ObservationHourData("SN18700", to, 9, null, null, null),
        ]);

        Assert.True(await f.RunAsync(id));
        // 14–20 Oct local (CEST): 13 Oct 22:00 UTC up to 20 Oct 22:00 UTC.
        Assert.Equal((Utc("2026-10-13T22:00:00"), Utc("2026-10-20T22:00:00")), f.Source.Fetches[^1]);
        Assert.Equal([(new DateOnly(2026, 10, 14), new DateOnly(2026, 10, 20))], await f.CoverageAsync());
        var hour = Assert.Single(await f.H.NewContext().WeatherObservationHours.AsNoTracking().ToListAsync());
        Assert.Equal(Utc("2026-10-13T22:00:00"), hour.HourUtc);
        Assert.Equal(4.2m, hour.AirTemperatureC);
        Assert.Equal("SN18700", hour.TemperatureStationId);
        Assert.Equal(14, (await f.ScheduleAsync()).HourlyChunkDays);

        Assert.True(await f.RunAsync(id));
        Assert.Equal([(new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 20))], await f.CoverageAsync());
        Assert.Equal(f.H.Time.GetUtcNow().UtcDateTime.AddHours(WeatherHourlyRules.RecheckIntervalHours), (await f.ScheduleAsync()).NextHourlyFetchAfterUtc);
    }

    [Fact]
    public async Task An_oversized_answer_halves_the_chunk_remembers_the_ceiling_and_does_not_back_off()
    {
        using var f = new Fixture();
        var id = await f.CreateAsync(true, W("2026-10-01", "2026-10-20"));
        await f.ResolveDailyAsync(id);
        await f.MatchHourlyAsync(id);
        await f.RecheckedAsync();
        f.Source.Hours = (_, _, _) => new HourlyFetchResult(false, [], WeatherFetchFailureKind.ResponseTooLarge);

        Assert.True(await f.RunAsync(id));
        var schedule = await f.ScheduleAsync();
        Assert.Equal(3, schedule.HourlyChunkDays);
        Assert.Equal(7, schedule.HourlyChunkCeilingDays);
        Assert.Equal(0, schedule.HourlyConsecutiveFailures);
        Assert.Equal(f.H.Time.GetUtcNow().UtcDateTime, schedule.NextHourlyFetchAfterUtc);
        Assert.Empty(await f.CoverageAsync());

        // Successes grow the chunk again, but never back to the size that failed.
        f.Source.Hours = (_, _, _) => new HourlyFetchResult(true, []);
        await f.RunAsync(id);
        Assert.Equal(6, (await f.ScheduleAsync()).HourlyChunkDays);
        await f.RunAsync(id);
        Assert.Equal(6, (await f.ScheduleAsync()).HourlyChunkDays);
    }

    [Fact]
    public async Task An_oversized_single_day_is_covered_empty_so_the_backfill_always_ends()
    {
        using var f = new Fixture();
        var id = await f.CreateAsync(true, W("2026-10-20", "2026-10-20"));
        await f.ResolveDailyAsync(id);
        await f.MatchHourlyAsync(id);
        await f.RecheckedAsync();
        f.Source.Hours = (_, _, _) => new HourlyFetchResult(false, [], WeatherFetchFailureKind.ResponseTooLarge);

        await f.RunAsync(id);

        Assert.Equal([(new DateOnly(2026, 10, 20), new DateOnly(2026, 10, 20))], await f.CoverageAsync());
        Assert.Equal(WeatherHourlyRules.MinChunkDays, (await f.ScheduleAsync()).HourlyChunkDays);
    }

    // ── Failures and the shared pause ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_rate_limit_raises_the_shared_pause_and_no_hourly_backoff()
    {
        using var f = new Fixture();
        var id = await f.CreateAsync(true, W("2026-10-01"));
        await f.ResolveDailyAsync(id);
        await f.MatchHourlyAsync(id);
        f.Source.Hours = (_, _, _) => new HourlyFetchResult(false, [], WeatherFetchFailureKind.RateLimited, TimeSpan.FromMinutes(30));

        Assert.True(await f.RunAsync(id));

        var now = f.H.Time.GetUtcNow().UtcDateTime;
        Assert.Equal(now.AddMinutes(30), await WeatherFrostPause.UntilAsync(f.H.NewContext(), now, CancellationToken.None));
        Assert.Equal(0, (await f.ScheduleAsync()).HourlyConsecutiveFailures);
        f.Source.Calls.Clear();
        Assert.False(await f.RunAsync(id));
        Assert.Empty(f.Source.Calls);
    }

    [Fact]
    public async Task A_provider_error_backs_off_the_hourly_step_only()
    {
        using var f = new Fixture();
        var id = await f.CreateAsync(true, W("2026-10-01"));
        await f.ResolveDailyAsync(id);
        await f.MatchHourlyAsync(id);
        f.Source.Hours = (_, _, _) => new HourlyFetchResult(false, [], WeatherFetchFailureKind.ProviderError);

        await f.RunAsync(id);

        var schedule = await f.ScheduleAsync();
        Assert.Equal(1, schedule.HourlyConsecutiveFailures);
        Assert.Equal(WeatherFetchFailureKind.ProviderError, schedule.HourlyFailureKind);
        Assert.True(schedule.NextHourlyFetchAfterUtc > f.H.Time.GetUtcNow().UtcDateTime);
        Assert.Null(schedule.ObservationFailureKind);
    }

    [Fact]
    public void The_pause_clamps_a_missing_or_hostile_retry_after()
    {
        Assert.Equal(WeatherFrostPause.DefaultPause, WeatherFrostPause.Clamp(null));
        Assert.Equal(WeatherFrostPause.DefaultPause, WeatherFrostPause.Clamp(TimeSpan.FromSeconds(-5)));
        Assert.Equal(TimeSpan.FromHours(24), WeatherFrostPause.Clamp(TimeSpan.FromDays(30)));
    }

    [Fact]
    public async Task The_pause_never_shortens()
    {
        using var f = new Fixture();
        var now = f.H.Time.GetUtcNow().UtcDateTime;
        await f.Pause.RaiseAsync(TimeSpan.FromHours(2), now, CancellationToken.None);
        await f.Pause.RaiseAsync(TimeSpan.FromMinutes(1), now, CancellationToken.None);

        Assert.Equal(now.AddHours(2), await WeatherFrostPause.UntilAsync(f.H.NewContext(), now, CancellationToken.None));
    }

    // ── The merge rule (§8) ───────────────────────────────────────────────────────────────────────

    [Fact]
    public void A_null_never_overwrites_and_a_correction_from_the_same_station_does()
    {
        var row = new WeatherObservationHour { AirTemperatureC = 4, TemperatureStationId = "SN1" };

        Assert.False(WeatherHourlyFetchService.Merge(row, WeatherMeasureGroup.Temperature, "SN1", "SN1",
            new ObservationHourData("SN1", default, null, null, null, null)));
        Assert.Equal(4, row.AirTemperatureC);

        Assert.True(WeatherHourlyFetchService.Merge(row, WeatherMeasureGroup.Temperature, "SN1", "SN1",
            new ObservationHourData("SN1", default, 5, null, null, null)));
        Assert.Equal(5, row.AirTemperatureC);
    }

    [Fact]
    public void Another_stations_value_replaces_a_row_only_after_the_group_changed_station()
    {
        var row = new WeatherObservationHour { WindSpeedMps = 3, MaxWindGustMps = 8, WindStationId = "SN1" };

        // SN1 is still current: SN2's answer for the same hour is not this group's.
        Assert.False(WeatherHourlyFetchService.Merge(row, WeatherMeasureGroup.Wind, "SN2", "SN1",
            new ObservationHourData("SN2", default, null, null, 4, 9)));

        // SN2 is the group's station now: the re-fetch replaces the old station's values.
        Assert.True(WeatherHourlyFetchService.Merge(row, WeatherMeasureGroup.Wind, "SN2", "SN2",
            new ObservationHourData("SN2", default, null, null, 4, 9)));
        Assert.Equal((4m, 9m, "SN2"), (row.WindSpeedMps!.Value, row.MaxWindGustMps!.Value, row.WindStationId));
    }

    // ── The switch, its cap and the queue ─────────────────────────────────────────────────────────

    [Fact]
    public async Task Hourly_history_needs_measured_history()
    {
        using var f = new Fixture();
        var ex = await Assert.ThrowsAsync<DomainUnprocessableException>(() => f.H.Admin().CreateAsync(new NewWeatherPoint
        {
            Name = "Cabin",
            Latitude = 61.517m,
            Longitude = 10.165m,
            TimeZoneId = "Europe/Oslo",
            ForecastEnabled = true,
            HistoryEnabled = false,
            HourlyHistoryEnabled = true,
            IsTracked = false,
        }, WeatherTestHarness.AdminId, CancellationToken.None));
        Assert.True(ex.Errors!.ContainsKey("hourlyHistoryEnabled"));
    }

    [Fact]
    public async Task Turning_hourly_on_beyond_the_cap_is_a_422_and_null_keeps_the_stored_value()
    {
        using var f = new Fixture();
        f.H.Settings.Value = f.H.Settings.Value with { MaxTrackedPoints = 1 };
        var first = await f.CreateAsync();
        var second = await f.CreateAsync(hourly: false);

        var admin = f.H.Admin(f.H.NewContext());
        var current = (await admin.GetAsync(second, CancellationToken.None))!;
        Assert.False(current.HourlyHistoryEnabled);
        var update = WeatherPointServiceTestExtensions.Update(current);
        update.HourlyHistoryEnabled = true;
        var ex = await Assert.ThrowsAsync<DomainUnprocessableException>(
            () => admin.UpdateAsync(second, update, WeatherTestHarness.AdminId, CancellationToken.None));
        Assert.True(ex.Errors!.ContainsKey("hourlyHistoryEnabled"));

        admin = f.H.Admin(f.H.NewContext());
        var kept = WeatherPointServiceTestExtensions.Update((await admin.GetAsync(first, CancellationToken.None))!);
        kept.HourlyHistoryEnabled = null;
        await admin.UpdateAsync(first, kept, WeatherTestHarness.AdminId, CancellationToken.None);
        Assert.True((await f.H.Admin(f.H.NewContext()).GetAsync(first, CancellationToken.None))!.HourlyHistoryEnabled);
    }

    [Fact]
    public async Task Turning_history_back_on_under_a_kept_hourly_switch_is_checked_against_the_cap()
    {
        using var f = new Fixture();
        var first = await f.CreateAsync();

        // The first point turns measured history off; its hourly switch stays set but is no longer in effect.
        var admin = f.H.Admin(f.H.NewContext());
        var off = WeatherPointServiceTestExtensions.Update((await admin.GetAsync(first, CancellationToken.None))!);
        off.HistoryEnabled = false;
        off.HourlyHistoryEnabled = null;
        await admin.UpdateAsync(first, off, WeatherTestHarness.AdminId, CancellationToken.None);

        // A second point takes the only place.
        f.H.Settings.Value = f.H.Settings.Value with { MaxTrackedPoints = 1 };
        f.H.Time.Advance(TimeSpan.FromMinutes(1));
        await f.CreateAsync();

        admin = f.H.Admin(f.H.NewContext());
        var back = WeatherPointServiceTestExtensions.Update((await admin.GetAsync(first, CancellationToken.None))!);
        back.HistoryEnabled = true;
        var ex = await Assert.ThrowsAsync<DomainUnprocessableException>(
            () => admin.UpdateAsync(first, back, WeatherTestHarness.AdminId, CancellationToken.None));
        Assert.True(ex.Errors!.ContainsKey("hourlyHistoryEnabled"));
    }

    [Fact]
    public async Task A_point_beyond_the_queue_cut_is_not_served()
    {
        using var f = new Fixture();
        var first = await f.CreateAsync();
        f.H.Time.Advance(TimeSpan.FromMinutes(1));
        var second = await f.CreateAsync();
        f.H.Settings.Value = f.H.Settings.Value with { MaxTrackedPoints = 1 };
        await f.ResolveDailyAsync(second);

        Assert.Equal([first], await WeatherHourlyQueue.ServedAsync(f.H.NewContext(), 1, CancellationToken.None));
        Assert.False(await f.RunAsync(second));
        Assert.Empty(f.Source.Calls);
    }

    // ── The scheduler ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_hourly_step_runs_only_in_a_call_where_the_daily_step_sent_nothing()
    {
        using var f = new Fixture();
        var id = await f.CreateAsync(true, W("2026-10-01"));
        var job = f.Job();

        // The daily step still has its station lookups to send: each tick's call is the daily one's.
        await job.RunOnceAsync(CancellationToken.None);
        Assert.Single(f.H.Observations.LookedUp);
        Assert.Empty(f.Source.Calls);

        await f.ResolveDailyAsync(id);
        await using (var context = f.H.NewContext())
        {
            (await context.WeatherPoints.SingleAsync()).StationResolvedAtUtc = f.H.Time.GetUtcNow().UtcDateTime;
            var schedule = await context.WeatherPointSchedules.SingleAsync();
            schedule.NextObservationFetchAfterUtc = f.H.Time.GetUtcNow().UtcDateTime.AddDays(1);
            await context.SaveChangesAsync();
        }

        f.H.Time.Advance(WeatherScheduleJob.Tick);
        await job.RunOnceAsync(CancellationToken.None);
        Assert.Equal(["candidates:Temperature"], f.Source.Calls);
    }

    [Fact]
    public async Task A_frost_pause_holds_the_whole_observation_pass()
    {
        using var f = new Fixture();
        var id = await f.CreateAsync(true, W("2026-10-01"));
        await f.Pause.RaiseAsync(TimeSpan.FromHours(1), f.H.Time.GetUtcNow().UtcDateTime, CancellationToken.None);

        await f.Job().RunOnceAsync(CancellationToken.None);

        Assert.Empty(f.H.Observations.LookedUp);
        Assert.Empty(f.Source.Calls);
    }

    [Fact]
    public async Task A_daily_rate_limit_raises_the_shared_pause()
    {
        using var f = new Fixture();
        await f.CreateAsync(true, W("2026-10-01"));
        f.H.Observations.Lookup = _ => new StationLookupResult(false, null, WeatherFetchFailureKind.RateLimited, TimeSpan.FromMinutes(20));

        await f.Job().RunOnceAsync(CancellationToken.None);

        var now = f.H.Time.GetUtcNow().UtcDateTime;
        Assert.Equal(now.AddMinutes(20), await WeatherFrostPause.UntilAsync(f.H.NewContext(), now, CancellationToken.None));
    }

    // ── Purge and move ────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_history_only_purge_removes_hours_match_and_coverage_but_keeps_the_budget()
    {
        using var f = new Fixture();
        var id = await f.CreateAsync(true, W("2026-10-01", "2026-10-20"));
        await f.ResolveDailyAsync(id);
        await f.MatchHourlyAsync(id);
        await f.RecheckedAsync();
        f.Source.Hours = (_, from, _) => new HourlyFetchResult(true, [new ObservationHourData("SN18700", from, 4, null, null, null)]);
        await f.RunAsync(id);

        var counts = await new TrackedWeatherHistoryPurger(f.H.NewContext()).PurgeAsync(id, WeatherPurgeMode.HistoryOnly, CancellationToken.None);

        Assert.Equal(1, counts.ObservationHours);
        var context = f.H.NewContext();
        Assert.Empty(await context.WeatherObservationHours.ToListAsync());
        Assert.Empty(await context.WeatherHourlyStations.ToListAsync());
        Assert.Empty(await context.WeatherObservationHourCoverages.ToListAsync());
        var schedule = await f.ScheduleAsync();
        Assert.Equal(WeatherHourlyRules.DefaultChunkDays, schedule.HourlyChunkDays);
        Assert.Null(schedule.HourlyCheckedAtUtc);
        Assert.Equal(1, schedule.HourlyRequestsUsed);
    }

    [Fact]
    public async Task A_move_resets_the_hourly_match_and_progress()
    {
        using var f = new Fixture();
        var id = await f.CreateAsync();
        await f.MatchHourlyAsync(id);
        await f.RecheckedAsync();

        var admin = f.H.Admin(f.H.NewContext());
        var update = WeatherPointServiceTestExtensions.Update((await admin.GetAsync(id, CancellationToken.None))!);
        update.Latitude = 60.39m;
        update.Longitude = 5.32m;
        await admin.UpdateAsync(id, update, WeatherTestHarness.AdminId, CancellationToken.None);

        Assert.Empty(await f.H.NewContext().WeatherHourlyStations.ToListAsync());
        Assert.Null((await f.ScheduleAsync()).HourlyCheckedAtUtc);
    }
}
