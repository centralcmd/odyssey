using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Odyssey.Context;
using Odyssey.Context.Secrets;
using Odyssey.Core.Weather;
using Odyssey.Dtos.Journal;
using Xunit;

namespace Odyssey.Core.Tests;

/// <summary>
/// The station catalogue (issue #657): the lookup's write, the global fill step, the point and daily reads, and
/// the purge. Frost is a stub; the fill runs through the real job so its place in the tick is what is tested.
/// </summary>
public sealed class WeatherStationCatalogueTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 5, 9, 0, 0, TimeSpan.Zero);

    /// <summary>AC 1: the lookup describes the chosen station in the catalogue, then the fenced save writes the station row.</summary>
    [Fact]
    public async Task A_lookup_describes_the_chosen_station_only()
    {
        using var h = new WeatherTestHarness(Start);
        h.Secrets.Frost = SecretResult.Found("client-id");
        var point = await h.EnableAsync();

        await h.Fetch(h.NewContext()).FetchObservationsAsync(point.Id, CancellationToken.None);

        await using var check = h.NewContext();
        var row = Assert.Single(await check.WeatherObservationStations.ToListAsync());
        Assert.Equal(("SN18700", "STATION SN18700", "OSLO", 59.942m, 10.72m, 90), (row.StationId, row.Name, row.Municipality, row.Latitude, row.Longitude, row.AltitudeMeters));
        Assert.Equal(Start.UtcDateTime, row.FetchedAtUtc);
        Assert.Null(row.LastFailedAtUtc);
        Assert.Equal("SN18700", (await check.WeatherStations.SingleAsync()).StationId);
    }

    /// <summary>AC 2: a fenced-off lookup stores no station row, but the catalogue row written before the save stays.</summary>
    [Fact]
    public async Task A_discarded_fenced_save_keeps_the_catalogue_row()
    {
        using var h = new WeatherTestHarness(Start);
        h.Secrets.Frost = SecretResult.Found("client-id");
        var point = await h.EnableAsync();
        h.Observations.DuringLookup = async () =>
        {
            await using var other = h.NewContext();
            (await other.WeatherPoints.SingleAsync()).HistoryEnabled = false;
            await other.SaveChangesAsync();
        };

        await h.Fetch(h.NewContext()).FetchObservationsAsync(point.Id, CancellationToken.None);

        await using var check = h.NewContext();
        Assert.Empty(await check.WeatherStations.ToListAsync());
        Assert.NotNull((await check.WeatherObservationStations.SingleAsync()).FetchedAtUtc);
    }

    /// <summary>AC 2a: a failing catalogue write is passed over; the same call's station row is still saved.</summary>
    [Fact]
    public async Task A_failing_catalogue_write_does_not_stop_the_fenced_save()
    {
        using var h = new WeatherTestHarness(Start);
        h.Secrets.Frost = SecretResult.Found("client-id");
        var point = await h.EnableAsync();
        h.Catalogue = new ThrowingCatalogue();

        await h.Fetch(h.NewContext()).FetchObservationsAsync(point.Id, CancellationToken.None);

        await using var check = h.NewContext();
        Assert.Equal("SN18700", (await check.WeatherStations.SingleAsync()).StationId);
        Assert.Empty(await check.WeatherObservationStations.ToListAsync());

        // The fill places the missing station and describes it on the next tick.
        await Job(h).RunOnceAsync(CancellationToken.None);
        Assert.NotNull((await h.NewContext().WeatherObservationStations.SingleAsync()).FetchedAtUtc);
    }

    /// <summary>
    /// AC 4, 4a: the fill describes a placeholder and a station the catalogue lacks for a point whose history is off,
    /// in one request; it reads no point schedule.
    /// </summary>
    [Fact]
    public async Task The_fill_describes_placeholders_for_a_point_with_history_off()
    {
        using var h = new WeatherTestHarness(Start);
        h.Secrets.Frost = SecretResult.Found("client-id");
        var point = await h.EnableAsync(forecast: false, history: false);
        await using (var seed = h.NewContext())
        {
            seed.WeatherObservationStations.Add(new WeatherObservationStation { StationId = "SN100" });
            seed.WeatherStations.Add(new WeatherStation
            {
                WeatherPointId = point.Id,
                Group = WeatherMeasureGroup.Temperature,
                StationId = "SN200",
                Name = "OLD",
                ResolvedAtUtc = Start.UtcDateTime,
            });
            await seed.SaveChangesAsync();
        }

        var schedule = await ScheduleAsync(h);
        await Job(h).RunOnceAsync(CancellationToken.None);

        var call = Assert.Single(h.Observations.DescribeCalls);
        Assert.Equal(["SN100", "SN200"], call);
        await using var check = h.NewContext();
        var rows = await check.WeatherObservationStations.OrderBy(s => s.StationId).ToListAsync();
        Assert.All(rows, r => Assert.Equal(Start.UtcDateTime, r.FetchedAtUtc));
        Assert.Equal(["SN100", "SN200"], rows.Select(r => r.StationId));
        Assert.Equal(schedule, await ScheduleAsync(h));
        Assert.Equal(0, h.Observations.StationCalls);
    }

    /// <summary>AC 4a: a lookup answer without a position stores a described row with a null position.</summary>
    [Fact]
    public async Task A_lookup_with_no_position_stores_a_described_row_without_one()
    {
        using var h = new WeatherTestHarness(Start);
        h.Secrets.Frost = SecretResult.Found("client-id");
        var point = await h.EnableAsync();
        h.Observations.Describe = (_, station) => station;

        await h.Fetch(h.NewContext()).FetchObservationsAsync(point.Id, CancellationToken.None);

        var row = await h.NewContext().WeatherObservationStations.SingleAsync();
        Assert.NotNull(row.FetchedAtUtc);
        Assert.Equal(("STATION SN18700", (decimal?)null, (decimal?)null), (row.Name, row.Latitude, row.Longitude));
    }

    /// <summary>AC 5: an id the answer lacks is stamped and held out for 7 days, then asked again.</summary>
    [Fact]
    public async Task An_unanswered_id_is_held_out_for_a_week()
    {
        using var h = new WeatherTestHarness(Start);
        h.Secrets.Frost = SecretResult.Found("client-id");
        await SeedPlaceholdersAsync(h, "SN1", "SN2");
        h.Observations.Catalogue = _ => new StationDescribeResult(true, [new DescribedStation("SN1", "ONE", null, 60m, 10m, 1)]);
        var fill = Fill(h);

        await RunFillAsync(h, fill);

        await using (var check = h.NewContext())
        {
            var missing = await check.WeatherObservationStations.SingleAsync(s => s.StationId == "SN2");
            Assert.Equal((null, Start.UtcDateTime), (missing.FetchedAtUtc, missing.LastFailedAtUtc));
        }

        h.Time.Advance(TimeSpan.FromDays(7) - TimeSpan.FromMinutes(1));
        await RunFillAsync(h, fill);
        Assert.Single(h.Observations.DescribeCalls);

        h.Time.Advance(TimeSpan.FromMinutes(2));
        await RunFillAsync(h, fill);
        Assert.Equal(["SN2"], h.Observations.DescribeCalls[^1]);
    }

    /// <summary>AC 6: a 404/412 (an empty success) stamps every asked id, and the next tick asks nothing.</summary>
    [Fact]
    public async Task An_empty_answer_stamps_every_asked_id()
    {
        using var h = new WeatherTestHarness(Start);
        h.Secrets.Frost = SecretResult.Found("client-id");
        await SeedPlaceholdersAsync(h, "SN1", "SN2");
        h.Observations.Catalogue = _ => new StationDescribeResult(true, []);
        var fill = Fill(h);

        await RunFillAsync(h, fill);
        h.Time.Advance(TimeSpan.FromMinutes(1));
        var (sent, _) = await RunFillAsync(h, fill);

        Assert.False(sent);
        Assert.Single(h.Observations.DescribeCalls);
        Assert.All(await h.NewContext().WeatherObservationStations.ToListAsync(), r => Assert.Equal(Start.UtcDateTime, r.LastFailedAtUtc));
    }

    /// <summary>AC 7: a failed request stamps nothing, touches no schedule, and backs off.</summary>
    [Fact]
    public async Task A_failed_request_stamps_nothing_and_backs_off()
    {
        using var h = new WeatherTestHarness(Start);
        h.Secrets.Frost = SecretResult.Found("client-id");
        await h.EnableAsync(forecast: false, history: false);
        await SeedPlaceholdersAsync(h, "SN1");
        h.Observations.Catalogue = _ => new StationDescribeResult(false, [], WeatherFetchFailureKind.ProviderError);
        var schedule = await ScheduleAsync(h);
        var fill = Fill(h);

        var (sent, failure) = await RunFillAsync(h, fill);
        Assert.Equal((true, WeatherFetchFailureKind.ProviderError), (sent, failure));
        var row = await h.NewContext().WeatherObservationStations.SingleAsync();
        Assert.Equal(((DateTime?)null, (DateTime?)null), (row.FetchedAtUtc, row.LastFailedAtUtc));
        Assert.Equal(schedule, await ScheduleAsync(h));

        // Within the first minute's backoff nothing is sent; after it, one more request.
        h.Time.Advance(TimeSpan.FromSeconds(59));
        Assert.False((await RunFillAsync(h, fill)).Sent);
        h.Time.Advance(TimeSpan.FromSeconds(2));
        Assert.True((await RunFillAsync(h, fill)).Sent);
        Assert.Equal(2, h.Observations.DescribeCalls.Count);

        // The second failure doubles the wait; a longer Retry-After wins.
        Assert.Equal(h.Time.GetUtcNow().UtcDateTime.AddMinutes(2), fill.NotBeforeUtc);
        h.Observations.Catalogue = _ => new StationDescribeResult(false, [], WeatherFetchFailureKind.RateLimited, TimeSpan.FromMinutes(30));
        h.Time.Advance(TimeSpan.FromMinutes(3));
        await RunFillAsync(h, fill);
        Assert.Equal(h.Time.GetUtcNow().UtcDateTime.AddMinutes(30), fill.NotBeforeUtc);
    }

    /// <summary>A store that fails after Frost answered backs off like a failed request (PR #660 review): no resend every tick.</summary>
    [Fact]
    public async Task A_failed_store_after_an_answer_backs_off()
    {
        using var h = new WeatherTestHarness(Start);
        await SeedPlaceholdersAsync(h, "SN1");
        var context = h.NewContext();
        h.Observations.Catalogue = _ =>
        {
            // The database goes away between the answer and the save.
            context.Dispose();
            return new StationDescribeResult(true, []);
        };
        var fill = Fill(h);

        await Assert.ThrowsAsync<ObjectDisposedException>(() =>
            fill.RunAsync(context, h.Observations, "ops@example.org", "client-id", CancellationToken.None));

        Assert.Equal(h.Time.GetUtcNow().UtcDateTime.AddMinutes(1), fill.NotBeforeUtc);
        Assert.False((await RunFillAsync(h, fill)).Sent);
        Assert.Single(h.Observations.DescribeCalls);
    }

    /// <summary>AC 19: the fill sends at most one request a tick, of at most 50 ids.</summary>
    [Fact]
    public async Task The_fill_sends_one_request_a_tick_of_at_most_fifty_ids()
    {
        using var h = new WeatherTestHarness(Start);
        h.Secrets.Frost = SecretResult.Found("client-id");
        await SeedPlaceholdersAsync(h, [.. Enumerable.Range(1, 60).Select(i => $"SN{i}")]);
        var job = Job(h);

        await job.RunOnceAsync(CancellationToken.None);
        Assert.Equal(WeatherStationCatalogueFill.BatchSize, Assert.Single(h.Observations.DescribeCalls).Count);

        h.Time.Advance(WeatherScheduleJob.Tick);
        await job.RunOnceAsync(CancellationToken.None);
        Assert.Equal(10, h.Observations.DescribeCalls[^1].Count);

        h.Time.Advance(WeatherScheduleJob.Tick);
        await job.RunOnceAsync(CancellationToken.None);
        Assert.Equal(2, h.Observations.DescribeCalls.Count);
    }

    /// <summary>AC 8: an invalid id in the station table never becomes a catalogue row.</summary>
    [Fact]
    public async Task The_fill_places_no_invalid_id()
    {
        using var h = new WeatherTestHarness(Start);
        var point = await h.EnableAsync(forecast: false, history: false);
        await using (var seed = h.NewContext())
        {
            foreach (var (group, id) in new[] { (WeatherMeasureGroup.Temperature, "SN1,SN2"), (WeatherMeasureGroup.Precipitation, "sn123"), (WeatherMeasureGroup.Wind, "SN7") })
            {
                seed.WeatherStations.Add(new WeatherStation { WeatherPointId = point.Id, Group = group, StationId = id, ResolvedAtUtc = Start.UtcDateTime });
            }

            await seed.SaveChangesAsync();
        }

        await WeatherStationCatalogueFill.AddPlaceholdersAsync(h.NewContext(), CancellationToken.None);

        Assert.Equal(["SN7"], await h.NewContext().WeatherObservationStations.Select(s => s.StationId).ToListAsync());
    }

    /// <summary>AC 10: the point read carries the catalogue's metadata, and nulls for a placeholder.</summary>
    [Fact]
    public async Task The_point_read_carries_station_metadata()
    {
        using var h = new WeatherTestHarness(Start);
        h.Secrets.Frost = SecretResult.Found("client-id");
        var point = await h.EnableAsync();
        h.Observations.Stations[WeatherMeasureGroup.Precipitation] = "SN300";
        h.Observations.Stations[WeatherMeasureGroup.Wind] = null;
        for (var i = 0; i < 3; i++)
        {
            await h.Fetch(h.NewContext()).FetchObservationsAsync(point.Id, CancellationToken.None);
        }

        await using (var reset = h.NewContext())
        {
            var row = await reset.WeatherObservationStations.SingleAsync(s => s.StationId == "SN300");
            reset.WeatherObservationStations.Remove(row);
            reset.WeatherObservationStations.Add(new WeatherObservationStation { StationId = "SN300" });
            await reset.SaveChangesAsync();
        }

        var read = await h.Admin(h.NewContext()).GetAsync(point.Id, CancellationToken.None);

        Assert.Collection(read!.Stations,
            t => Assert.Equal(("SN18700", "Oslo", 59.942m, 10.72m, 90), (t.StationId, t.Municipality, t.Latitude!.Value, t.Longitude!.Value, t.AltitudeMeters!.Value)),
            p => Assert.Equal(("SN300", (string?)null, (decimal?)null, (decimal?)null), (p.StationId, p.Municipality, p.Latitude, p.Longitude)),
            w => Assert.Equal(((string?)null, (decimal?)null), (w.StationId, w.Latitude)));
    }

    /// <summary>AC 11, 13: one entry per measured day, one station entry per (id, site version), each at its own site's distance.</summary>
    [Fact]
    public async Task The_daily_read_attributes_each_measured_day_to_its_site_and_stations()
    {
        using var h = new WeatherTestHarness(Start);
        var point = await h.EnableAsync(forecast: false, history: false);
        var admin = h.Admin(h.NewContext());
        var moved = await admin.SetAsync(point.Id, forecast: false, history: false, tracked: true, latitude: 60.5m, longitude: 11.0m);
        Assert.NotNull(moved);
        var day1 = new DateOnly(2026, 11, 1);
        var day2 = new DateOnly(2026, 11, 2);
        var day3 = new DateOnly(2026, 11, 3);
        await using (var seed = h.NewContext())
        {
            seed.WeatherObservationStations.AddRange(
                new WeatherObservationStation { StationId = "SN1", Name = "OSLO - BLINDERN", Municipality = "OSLO", Latitude = 59.942m, Longitude = 10.72m, AltitudeMeters = 94, FetchedAtUtc = Start.UtcDateTime },
                new WeatherObservationStation { StationId = "SN2", FetchedAtUtc = null },
                new WeatherObservationStation { StationId = "SN3", Name = "HAMAR", Latitude = 60.8m, Longitude = 11.1m, FetchedAtUtc = Start.UtcDateTime });
            seed.WeatherDays.AddRange(
                Measured(point.Id, day1, 1, "SN1", "SN2", null),
                Measured(point.Id, day2, 2, "SN3", "SN3", null),
                new WeatherDay { WeatherPointId = point.Id, LocalDate = day3, ForecastCoverageHours = 24, ForecastMaxTempC = 3, UpdatedAtUtc = Start.UtcDateTime });
            await seed.SaveChangesAsync();
        }

        var daily = await h.Read(h.NewContext()).DailyAsync(
            new WeatherDailyQuery { WeatherPointId = point.Id, From = day1, To = day3 }, "u1", CancellationToken.None);

        Assert.Collection(daily.ObservedDayStations,
            d => Assert.Equal((day1, 1, "SN1", "SN2", (string?)null), (d.Date, d.SiteVersion, d.TemperatureStationId, d.PrecipitationStationId, d.WindStationId)),
            d => Assert.Equal((day2, 2, "SN3", "SN3"), (d.Date, d.SiteVersion, d.TemperatureStationId, d.PrecipitationStationId)));
        await using var sites = h.NewContext();
        var first = await sites.WeatherPointSites.SingleAsync(s => s.SiteVersion == 1);
        Assert.Collection(daily.ObservationStations,
            s =>
            {
                Assert.Equal(("SN1", 1, "Oslo - Blindern", "Oslo", 94), (s.StationId, s.SiteVersion, s.Name, s.Municipality, s.AltitudeMeters!.Value));
                Assert.Equal(WeatherDistance.Km(first.Latitude, first.Longitude, 59.942m, 10.72m), s.DistanceKm);
            },
            s => Assert.Equal(("SN2", 1, (string?)null, (decimal?)null, (int?)null), (s.StationId, s.SiteVersion, s.Name, s.Latitude, s.DistanceKm)),
            s => Assert.Equal(("SN3", 2, WeatherDistance.Km(60.5m, 11.0m, 60.8m, 11.1m)), (s.StationId, s.SiteVersion, s.DistanceKm!.Value)));
    }

    /// <summary>AC 11: no measured day, two empty lists.</summary>
    [Fact]
    public async Task The_daily_read_has_empty_station_lists_without_measured_days()
    {
        using var h = new WeatherTestHarness(Start);
        var point = await h.EnableAsync(forecast: false, history: false);

        var daily = await h.Read(h.NewContext()).DailyAsync(
            new WeatherDailyQuery { WeatherPointId = point.Id, From = new DateOnly(2026, 11, 1), To = new DateOnly(2026, 11, 3) }, "u1", CancellationToken.None);

        Assert.Empty(daily.ObservedDayStations);
        Assert.Empty(daily.ObservationStations);
    }

    /// <summary>The day composer copies the observation's four station ids onto the day.</summary>
    [Fact]
    public async Task A_composed_day_names_its_observation_stations()
    {
        using var h = new WeatherTestHarness(Start);
        h.Secrets.Frost = SecretResult.Found("client-id");
        var point = await h.EnableAsync();
        h.Observations.Stations[WeatherMeasureGroup.Temperature] = "SN10";
        h.Observations.Stations[WeatherMeasureGroup.Precipitation] = "SN20";
        h.Observations.Stations[WeatherMeasureGroup.Wind] = null;
        h.Observations.Stations[WeatherMeasureGroup.Cloud] = "SN40";
        h.Observations.Daily = (_, _) => new ObservationFetchResult(true,
            [new ObservationDayData(new DateOnly(2026, 12, 4), 1m, -2m, 3m, 2m, 8m, 0.4m)]);
        // One call per station lookup, then the fetch itself.
        for (var i = 0; i < WeatherStationGroups.All.Count + 1; i++)
        {
            await h.Fetch(h.NewContext()).FetchObservationsAsync(point.Id, CancellationToken.None);
        }

        var day = await h.NewContext().WeatherDays.SingleAsync(d => d.LocalDate == new DateOnly(2026, 12, 4));
        Assert.Equal(("SN10", "SN20", (string?)null, "SN40"),
            (day.ObservedTemperatureStationId, day.ObservedPrecipitationStationId, day.ObservedWindStationId, day.ObservedCloudStationId));
    }

    /// <summary>
    /// The upgrade path: a point that resolved its three stations before the Cloud group existed looks Cloud up on its
    /// next history tick, and the station it finds clears the current site's coverage so the history is measured again.
    /// </summary>
    [Fact]
    public async Task A_point_resolved_before_cloud_cover_existed_looks_it_up_and_measures_its_history_again()
    {
        using var h = new WeatherTestHarness(Start);
        h.Secrets.Frost = SecretResult.Found("client-id");
        var point = await h.EnableAsync();
        h.Observations.Daily = (_, _) => new ObservationFetchResult(true,
            [new ObservationDayData(new DateOnly(2026, 12, 4), 1m, -2m, 3m, 2m, 8m, 0.4m)]);
        for (var i = 0; i <= WeatherStationGroups.All.Count; i++)
        {
            await h.Fetch(h.NewContext()).FetchObservationsAsync(point.Id, CancellationToken.None);
        }

        // Rewind to the pre-upgrade shape: three resolved groups, no Cloud row, history checked and covered.
        await using (var seed = h.NewContext())
        {
            seed.WeatherStations.Remove(await seed.WeatherStations.SingleAsync(st => st.Group == WeatherMeasureGroup.Cloud));
            await seed.SaveChangesAsync();
        }

        await using (var before = h.NewContext())
        {
            Assert.NotNull((await before.WeatherPointSchedules.SingleAsync()).ObservationsCheckedThroughDate);
            Assert.NotEmpty(await before.WeatherObservationCoverages.Where(c => c.WeatherPointId == point.Id).ToListAsync());
        }

        h.Observations.Stations[WeatherMeasureGroup.Cloud] = "SN-C";
        h.Time.Advance(TimeSpan.FromHours(25));
        await h.Fetch(h.NewContext()).FetchObservationsAsync(point.Id, CancellationToken.None);

        Assert.Equal(WeatherMeasureGroup.Cloud, h.Observations.LookedUp[^1]);
        await using var check = h.NewContext();
        Assert.Equal("SN-C", (await check.WeatherStations.SingleAsync(st => st.Group == WeatherMeasureGroup.Cloud)).StationId);
        Assert.Null((await check.WeatherPointSchedules.SingleAsync()).ObservationsCheckedThroughDate);
        Assert.Empty(await check.WeatherObservationCoverages.Where(c => c.WeatherPointId == point.Id).ToListAsync());
    }

    /// <summary>A changed cloud-cover value is a new observation and reaches the day; the same value again is not.</summary>
    [Fact]
    public async Task A_changed_cloud_cover_is_stored_again_and_an_unchanged_one_is_not()
    {
        using var h = new WeatherTestHarness(Start);
        h.Secrets.Frost = SecretResult.Found("client-id");
        var point = await h.EnableAsync();
        var date = new DateOnly(2026, 12, 4);
        var cloud = 50m;
        h.Observations.Daily = (_, _) => new ObservationFetchResult(true,
            [new ObservationDayData(date, 1m, -2m, 3m, 2m, 8m, 0.4m, cloud)]);
        for (var i = 0; i <= WeatherStationGroups.All.Count; i++)
        {
            await h.Fetch(h.NewContext()).FetchObservationsAsync(point.Id, CancellationToken.None);
        }

        Assert.Equal(1, await h.NewContext().WeatherObservations.CountAsync());

        async Task RefetchAsync()
        {
            await using (var reset = h.NewContext())
            {
                reset.WeatherObservationCoverages.RemoveRange(await reset.WeatherObservationCoverages.ToListAsync());
                var schedule = await reset.WeatherPointSchedules.SingleAsync();
                schedule.ObservationsCheckedThroughDate = null;
                schedule.NextObservationFetchAfterUtc = null;
                await reset.SaveChangesAsync();
            }

            h.Time.Advance(TimeSpan.FromMinutes(5));
            await h.Fetch(h.NewContext()).FetchObservationsAsync(point.Id, CancellationToken.None);
        }

        cloud = 87.5m;
        await RefetchAsync();
        Assert.Equal(2, await h.NewContext().WeatherObservations.CountAsync());
        Assert.Equal(87.5m, (await h.NewContext().WeatherDays.SingleAsync(d => d.LocalDate == date)).ObservedMeanCloudCoverPct);

        await RefetchAsync();
        Assert.Equal(2, await h.NewContext().WeatherObservations.CountAsync());
    }

    /// <summary>The cloud-cover group is credited like the other three, and its value reaches the daily read.</summary>
    [Fact]
    public async Task A_days_cloud_station_is_named_with_the_others()
    {
        using var h = new WeatherTestHarness(Start);
        var point = await h.EnableAsync(forecast: false, history: false);
        var day = new DateOnly(2026, 11, 1);
        await using (var seed = h.NewContext())
        {
            var row = Measured(point.Id, day, 1, "SN1", "SN1", null);
            row.ObservedCloudStationId = "SN4";
            row.ObservedMeanCloudCoverPct = 62.5m;
            seed.WeatherDays.Add(row);
            await seed.SaveChangesAsync();
        }

        var daily = await h.Read(h.NewContext()).DailyAsync(
            new WeatherDailyQuery { WeatherPointId = point.Id, From = day, To = day }, "u1", CancellationToken.None);

        Assert.Equal("SN4", Assert.Single(daily.ObservedDayStations).CloudStationId);
        // The measured cloud cover reaches the read; without it a dry day would read as "Dry".
        Assert.Equal(62.5m, Assert.Single(daily.Days).Observed!.MeanCloudCoverPct);
        Assert.Equal(["SN1", "SN4"], daily.ObservationStations.Select(s => s.StationId));
    }

    /// <summary>AC 15, 16: a history purge clears every measured column, a delete succeeds, and the catalogue stays.</summary>
    [Fact]
    public async Task A_purge_clears_every_observed_column_and_keeps_the_catalogue()
    {
        using var h = new WeatherTestHarness(Start);
        var point = await h.EnableAsync(forecast: false, history: false);
        var observed = typeof(WeatherDay).GetProperties().Where(p => p.Name.StartsWith("Observed", StringComparison.Ordinal)).ToList();
        Assert.Contains(observed, p => p.Name == nameof(WeatherDay.ObservedWindStationId));
        await using (var seed = h.NewContext())
        {
            var day = Measured(point.Id, new DateOnly(2026, 11, 1), 1, "SN1", "SN1", "SN1");
            day.ForecastCoverageHours = 24;
            day.ObservedMeanWindSpeedMps = 3;
            day.ObservedMaxWindGustMps = 9;
            day.ObservedPrecipitationMm = 1;
            day.ObservedMeanCloudCoverPct = 50;
            day.ObservedCloudStationId = "SN1";
            seed.WeatherDays.Add(day);
            seed.WeatherObservationStations.Add(new WeatherObservationStation { StationId = "SN1", Name = "ONE", FetchedAtUtc = Start.UtcDateTime });
            await seed.SaveChangesAsync();
            Assert.All(observed, p => Assert.NotNull(p.GetValue(day)));
        }

        await new TrackedWeatherHistoryPurger(h.NewContext()).PurgeAsync(point.Id, WeatherPurgeMode.HistoryOnly, CancellationToken.None);

        var kept = await h.NewContext().WeatherDays.SingleAsync();
        Assert.All(observed, p => Assert.Null(p.GetValue(kept)));

        await new TrackedWeatherHistoryPurger(h.NewContext()).PurgeAsync(point.Id, WeatherPurgeMode.Full, CancellationToken.None);
        Assert.Empty(await h.NewContext().WeatherDays.ToListAsync());
        Assert.Equal("ONE", (await h.NewContext().WeatherObservationStations.SingleAsync()).Name);
    }

    /// <summary>The writer adds a row, then updates it in place and clears an earlier failure.</summary>
    [Fact]
    public async Task The_writer_inserts_then_updates_in_place()
    {
        using var h = new WeatherTestHarness(Start);
        await SeedPlaceholdersAsync(h, "SN5");
        await using (var stamp = h.NewContext())
        {
            (await stamp.WeatherObservationStations.SingleAsync()).LastFailedAtUtc = Start.UtcDateTime;
            await stamp.SaveChangesAsync();
        }

        await h.Catalogue.UpsertAsync(new DescribedStation("SN5", "FIVE", "BERGEN", 60.383m, 5.333m, 12), Start.UtcDateTime.AddHours(1), CancellationToken.None);
        await h.Catalogue.UpsertAsync(new DescribedStation("SN6", "SIX", null, null, null, null), Start.UtcDateTime.AddHours(1), CancellationToken.None);

        var rows = await h.NewContext().WeatherObservationStations.OrderBy(s => s.StationId).ToListAsync();
        Assert.Equal(("FIVE", "BERGEN", 60.383m, (DateTime?)null), (rows[0].Name, rows[0].Municipality, rows[0].Latitude!.Value, rows[0].LastFailedAtUtc));
        Assert.Equal(("SIX", (decimal?)null, Start.UtcDateTime.AddHours(1)), (rows[1].Name, rows[1].Latitude, rows[1].FetchedAtUtc!.Value));
    }

    private static WeatherDay Measured(Guid pointId, DateOnly date, int siteVersion, string? temperature, string? precipitation, string? wind) => new()
    {
        WeatherPointId = pointId,
        LocalDate = date,
        ObservedMinTempC = 1,
        ObservedMaxTempC = 5,
        ObservedMeanTempC = 3,
        ObservedFetchedAtUtc = Start.UtcDateTime,
        ObservedSiteVersion = siteVersion,
        ObservedTemperatureStationId = temperature,
        ObservedPrecipitationStationId = precipitation,
        ObservedWindStationId = wind,
        UpdatedAtUtc = Start.UtcDateTime,
    };

    private static async Task SeedPlaceholdersAsync(WeatherTestHarness h, params string[] ids)
    {
        await using var seed = h.NewContext();
        seed.WeatherObservationStations.AddRange(ids.Select(id => new WeatherObservationStation { StationId = id }));
        await seed.SaveChangesAsync();
    }

    private static async Task<string> ScheduleAsync(WeatherTestHarness h)
    {
        await using var context = h.NewContext();
        var rows = await context.WeatherPointSchedules.AsNoTracking().OrderBy(s => s.WeatherPointId).ToListAsync();
        return string.Join("|", rows.Select(s => $"{s.WeatherPointId}:{s.Version}:{s.NextObservationFetchAfterUtc:O}:{s.ObservationFailureKind}:{s.ObservationConsecutiveFailures}"));
    }

    private static WeatherStationCatalogueFill Fill(WeatherTestHarness h) => new(h.Time, NullLogger.Instance);

    private static Task<(bool Sent, WeatherFetchFailureKind? Failure)> RunFillAsync(WeatherTestHarness h, WeatherStationCatalogueFill fill) =>
        fill.RunAsync(h.NewContext(), h.Observations, "ops@example.org", "client-id", CancellationToken.None);

    private static WeatherScheduleJob Job(WeatherTestHarness h)
    {
        var services = new ServiceCollection()
            .AddScoped(_ => h.NewContext())
            .AddScoped(sp => h.Fetch(sp.GetRequiredService<OdysseyContext>()))
            .AddSingleton<IWeatherSettingsLookup>(h.Settings)
            .AddSingleton<ISecretSettingsReader>(h.Secrets)
            .AddSingleton<IWeatherObservationSource>(h.Observations)
            .AddWeatherFeedsFor(h)
            .AddJobRunRecordingWith(h.Time)
            .BuildServiceProvider();
        return new WeatherScheduleJob(services.GetRequiredService<IServiceScopeFactory>(), h.Time, NullLogger<WeatherScheduleJob>.Instance);
    }

    private sealed class ThrowingCatalogue : IWeatherStationCatalogue
    {
        public Task UpsertAsync(DescribedStation station, DateTime nowUtc, CancellationToken cancellationToken) =>
            throw new DbUpdateException("Duplicate entry 'SN18700' for key 'PRIMARY'");
    }
}
