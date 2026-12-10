using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Odyssey.Context;
using Odyssey.Core.Jobs;
using Odyssey.Core.Weather;
using Odyssey.Dtos.Journal;
using Xunit;

namespace Odyssey.Core.Tests;

/// <summary>
/// The MET feeds end to end on the EF InMemory provider (issue #696): the point switches, the job's feed step against a
/// stubbed MET, and the three reads.
/// </summary>
public class WeatherFeedServiceTests
{
    /// <summary>The fixture's identical-window rain group: an Alert and three Updates (issue #696 AC 5).</summary>
    private static readonly string[] RainGroup =
    [
        "2.49.0.1.578.0.20261202112706.038",
        "2.49.0.1.578.0.20261202130415.097",
        "2.49.0.1.578.0.20261202133318.041",
        "2.49.0.1.578.0.20261202144014.066",
    ];

    private static WeatherTestHarness Harness() => new(new DateTimeOffset(2026, 12, 4, 12, 0, 0, TimeSpan.Zero));

    private static async Task<Guid> FeedPointAsync(
        WeatherTestHarness h, bool alerts = false, bool sun = false, bool moon = false, bool airQuality = false,
        bool forecast = false, bool history = false, string name = "Home")
    {
        var point = await h.Admin().CreateAsync(new NewWeatherPoint
        {
            Name = name,
            Latitude = 59.91273m,
            Longitude = 10.75027m,
            AltitudeMeters = 12,
            TimeZoneId = "Europe/Oslo",
            ForecastEnabled = forecast,
            HistoryEnabled = history,
            IsTracked = false,
            AlertsEnabled = alerts,
            SunEnabled = sun,
            MoonEnabled = moon,
            AirQualityEnabled = airQuality,
        }, WeatherTestHarness.AdminId, CancellationToken.None);
        h.Context.ChangeTracker.Clear();
        return point.WeatherPointId;
    }

    private static WeatherScheduleJob Job(WeatherTestHarness h)
    {
        var services = new ServiceCollection()
            .AddScoped(_ => h.NewContext())
            .AddScoped(sp => h.Fetch(sp.GetRequiredService<OdysseyContext>()))
            .AddSingleton<IWeatherSettingsLookup>(h.Settings)
            .AddSingleton<Odyssey.Context.Secrets.ISecretSettingsReader>(h.Secrets)
            .AddSingleton<IWeatherObservationSource>(h.Observations)
            .AddWeatherFeedsFor(h)
            .AddJobRunRecordingWith(h.Time)
            .BuildServiceProvider();
        return new WeatherScheduleJob(services.GetRequiredService<IServiceScopeFactory>(), h.Time, NullLogger<WeatherScheduleJob>.Instance);
    }

    private static void AnswerAlerts(WeatherTestHarness h) =>
        h.FeedHttp.Respond = request => request.RequestUri!.AbsolutePath.EndsWith("/all.json", StringComparison.Ordinal)
            ? StubFeedHandler.Fixture("metalerts-all.json", h.Time.GetUtcNow().AddMinutes(30))
            : null;

    // ── Switches ─────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_switch_turned_on_at_create_creates_its_schedule_and_a_put_without_switches_keeps_them()
    {
        using var h = Harness();
        var id = await FeedPointAsync(h, alerts: true, moon: true);

        var kinds = await h.NewContext().WeatherFeedSchedules.Where(s => s.WeatherPointId == id).Select(s => s.Kind).ToListAsync();
        Assert.Equal([WeatherFeedKind.Alerts, WeatherFeedKind.Moon], kinds.Order());

        var current = (await h.Admin(h.NewContext()).GetAsync(id, CancellationToken.None))!;
        var update = WeatherPointServiceTestExtensions.Update(current, history: true);
        await h.Admin(h.NewContext()).UpdateAsync(id, update, WeatherTestHarness.AdminId, CancellationToken.None);

        var point = await h.NewContext().WeatherPoints.SingleAsync(p => p.WeatherPointId == id);
        Assert.True(point.AlertsEnabled);
        Assert.True(point.MoonEnabled);
        Assert.False(point.SunEnabled);
    }

    [Fact]
    public async Task Turning_a_feed_on_beyond_the_cap_is_a_422_naming_the_switch()
    {
        using var h = Harness();
        h.Settings.Value = h.Settings.Value with { MaxTrackedPoints = 1 };
        await FeedPointAsync(h, alerts: true, name: "First");
        var second = await FeedPointAsync(h, name: "Second");

        var current = (await h.Admin(h.NewContext()).GetAsync(second, CancellationToken.None))!;
        var update = WeatherPointServiceTestExtensions.Update(current);
        update.AlertsEnabled = true;
        var refused = await Assert.ThrowsAsync<DomainUnprocessableException>(() =>
            h.Admin(h.NewContext()).UpdateAsync(second, update, WeatherTestHarness.AdminId, CancellationToken.None));

        Assert.True(refused.Errors!.ContainsKey("alertsEnabled"));
    }

    [Fact]
    public async Task Switching_a_feed_off_keeps_its_data_and_rotates_its_fence()
    {
        using var h = Harness();
        AnswerAlerts(h);
        var id = await FeedPointAsync(h, alerts: true);
        await Job(h).RunOnceAsync(CancellationToken.None);
        var before = await h.NewContext().WeatherFeedSchedules.SingleAsync(s => s.WeatherPointId == id);

        var current = (await h.Admin(h.NewContext()).GetAsync(id, CancellationToken.None))!;
        var update = WeatherPointServiceTestExtensions.Update(current);
        update.AlertsEnabled = false;
        await h.Admin(h.NewContext()).UpdateAsync(id, update, WeatherTestHarness.AdminId, CancellationToken.None);

        var after = await h.NewContext().WeatherFeedSchedules.SingleAsync(s => s.WeatherPointId == id);
        Assert.NotEqual(before.Version, after.Version);
        Assert.Equal(15, await h.NewContext().WeatherAlerts.CountAsync(a => a.WeatherPointId == id));

        var sent = h.FeedHttp.Requests.Count;
        h.Time.Advance(TimeSpan.FromDays(1));
        await Job(h).RunOnceAsync(CancellationToken.None);
        Assert.Equal(sent, h.FeedHttp.Requests.Count);

        var range = await h.FeedRead().AlertsAsync(
            new WeatherAlertsQuery { WeatherPointId = id, From = new DateOnly(2026, 11, 1), To = new DateOnly(2026, 12, 31) },
            WeatherTestHarness.AdminId, CancellationToken.None);
        Assert.Equal(WeatherFeedStatus.Ok, range.Status);
        Assert.False(range.FeedEnabled);
        Assert.NotEmpty(range.Alerts);
    }

    // ── The job ──────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_forward_alert_fetch_stores_the_response_and_waits_out_the_interval()
    {
        using var h = Harness();
        AnswerAlerts(h);
        var id = await FeedPointAsync(h, alerts: true);

        await Job(h).RunOnceAsync(CancellationToken.None);
        Assert.Equal(1, h.FeedHttp.Count("/all.json"));
        Assert.Equal(15, await h.NewContext().WeatherAlerts.CountAsync(a => a.WeatherPointId == id));

        h.Time.Advance(TimeSpan.FromMinutes(719));
        await Job(h).RunOnceAsync(CancellationToken.None);
        Assert.Equal(1, h.FeedHttp.Count("/all.json"));

        h.Time.Advance(TimeSpan.FromMinutes(2));
        await Job(h).RunOnceAsync(CancellationToken.None);
        Assert.Equal(2, h.FeedHttp.Count("/all.json"));
        Assert.Equal(15, await h.NewContext().WeatherAlerts.CountAsync(a => a.WeatherPointId == id));
    }

    [Fact]
    public async Task A_tick_sends_at_most_thirty_feed_requests()
    {
        using var h = Harness();
        h.FeedHttp.Respond = request => request.RequestUri!.AbsolutePath switch
        {
            var path when path.EndsWith("/sun", StringComparison.Ordinal) => StubFeedHandler.Fixture("sun.json"),
            var path when path.EndsWith("/moon", StringComparison.Ordinal) => StubFeedHandler.Fixture("moon.json"),
            _ => null,
        };
        await FeedPointAsync(h, sun: true, moon: true, history: true, name: "A");
        await FeedPointAsync(h, sun: true, moon: true, history: true, name: "B");

        await Job(h).RunOnceAsync(CancellationToken.None);

        Assert.Equal(WeatherScheduleJob.FeedRequestsPerTick, h.FeedHttp.Requests.Count);
    }

    [Fact]
    public async Task A_429_pauses_every_feed_request()
    {
        using var h = Harness();
        h.FeedHttp.Respond = _ => StubFeedHandler.Status(HttpStatusCode.TooManyRequests);
        await FeedPointAsync(h, alerts: true, sun: true, moon: true);

        await Job(h).RunOnceAsync(CancellationToken.None);
        Assert.Single(h.FeedHttp.Requests);

        h.Time.Advance(TimeSpan.FromHours(1));
        await Job(h).RunOnceAsync(CancellationToken.None);
        Assert.Single(h.FeedHttp.Requests);
    }

    [Fact]
    public async Task Air_quality_outside_coverage_reads_outside_coverage()
    {
        using var h = Harness();
        h.FeedHttp.Respond = request => request.RequestUri!.AbsolutePath.Contains("airqualityforecast", StringComparison.Ordinal)
            ? StubFeedHandler.Status(HttpStatusCode.BadRequest, File.ReadAllText(
                Path.Combine(AppContext.BaseDirectory, "Fixtures", "WeatherFeeds", "airquality-400.json")))
            : null;
        var id = await FeedPointAsync(h, airQuality: true);

        await Job(h).RunOnceAsync(CancellationToken.None);
        var read = await h.FeedRead().AirQualityAsync(new WeatherAirQualityQuery { WeatherPointId = id }, WeatherTestHarness.AdminId, CancellationToken.None);

        Assert.Equal(WeatherFeedStatus.OutsideCoverage, read.Status);
    }

    // ── Reads ────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_current_read_collapses_an_unresolved_identical_window_group_to_its_newest_message()
    {
        using var h = Harness();
        AnswerAlerts(h);
        var id = await FeedPointAsync(h, alerts: true);
        await Job(h).RunOnceAsync(CancellationToken.None);

        var read = await h.FeedRead().AlertsAsync(new WeatherAlertsQuery { WeatherPointId = id }, WeatherTestHarness.AdminId, CancellationToken.None);

        Assert.Equal(WeatherFeedStatus.Ok, read.Status);
        var group = read.Alerts.Where(a => RainGroup.Contains(a.ProviderAlertId)).ToList();
        Assert.Equal(RainGroup[^1], Assert.Single(group).ProviderAlertId);
        Assert.All(read.Alerts, a => Assert.True(a.IsActive ^ a.IsUpcoming));
        Assert.Equal(TimeSpan.FromHours(1), group[0].StartsAt.Offset);
    }

    [Fact]
    public async Task A_resolved_reference_supersedes_the_alert_it_names()
    {
        using var h = Harness();
        AnswerAlerts(h);
        var id = await FeedPointAsync(h, alerts: true);
        await Job(h).RunOnceAsync(CancellationToken.None);

        var context = h.NewContext();
        var newestId = RainGroup[^1];
        var newest = await context.WeatherAlerts.SingleAsync(a => a.ProviderAlertId == newestId);
        context.WeatherAlertReferences.AddRange(RainGroup[..^1].Select(r => new WeatherAlertReference
        {
            WeatherAlertId = newest.WeatherAlertId,
            ReferencedProviderAlertId = r,
        }));
        foreach (var alert in await context.WeatherAlerts.Where(a => RainGroup.Contains(a.ProviderAlertId)).ToListAsync())
        {
            alert.ReferencesResolved = true;
        }

        await context.SaveChangesAsync();

        var read = await h.FeedRead().AlertsAsync(new WeatherAlertsQuery { WeatherPointId = id }, WeatherTestHarness.AdminId, CancellationToken.None);
        Assert.Equal(RainGroup[^1], Assert.Single(read.Alerts, a => RainGroup.Contains(a.ProviderAlertId)).ProviderAlertId);

        var range = await h.FeedRead().AlertsAsync(
            new WeatherAlertsQuery { WeatherPointId = id, From = new DateOnly(2026, 12, 4), To = new DateOnly(2026, 12, 4) },
            WeatherTestHarness.AdminId, CancellationToken.None);
        Assert.All(range.Alerts.Where(a => RainGroup[..^1].Contains(a.ProviderAlertId)), a => Assert.True(a.IsSuperseded));
    }

    [Fact]
    public async Task A_point_with_forecast_off_is_readable_by_explicit_id()
    {
        using var h = Harness();
        AnswerAlerts(h);
        var id = await FeedPointAsync(h, alerts: true, forecast: false);
        await Job(h).RunOnceAsync(CancellationToken.None);

        var read = await h.FeedRead().AlertsAsync(new WeatherAlertsQuery { WeatherPointId = id }, WeatherTestHarness.AdminId, CancellationToken.None);

        Assert.Equal(WeatherFeedStatus.Ok, read.Status);
        Assert.Equal(WeatherResolvedFrom.Explicit, read.ResolvedFrom);
        Assert.Equal("Europe/Oslo", read.TimeZoneId);
    }

    [Fact]
    public async Task Reads_report_no_place_disabled_and_no_data()
    {
        using var h = Harness();
        var noPlace = await h.FeedRead().AlertsAsync(new WeatherAlertsQuery(), WeatherTestHarness.AdminId, CancellationToken.None);
        Assert.Equal(WeatherFeedStatus.NoPlace, noPlace.Status);

        var off = await FeedPointAsync(h, name: "Off");
        var disabled = await h.FeedRead().AstronomyAsync(new WeatherAstronomyQuery { WeatherPointId = off }, WeatherTestHarness.AdminId, CancellationToken.None);
        Assert.Equal(WeatherFeedStatus.FeedDisabled, disabled.Status);

        var on = await FeedPointAsync(h, sun: true, name: "On");
        var empty = await h.FeedRead().AstronomyAsync(new WeatherAstronomyQuery { WeatherPointId = on }, WeatherTestHarness.AdminId, CancellationToken.None);
        Assert.Equal(WeatherFeedStatus.NoData, empty.Status);
        Assert.Equal(WeatherFeedStatus.NoData, empty.SunStatus);
        Assert.Equal(WeatherFeedStatus.FeedDisabled, empty.MoonStatus);

        await Assert.ThrowsAsync<DomainNotFoundException>(() =>
            h.FeedRead().AlertsAsync(new WeatherAlertsQuery { WeatherPointId = Guid.NewGuid() }, WeatherTestHarness.AdminId, CancellationToken.None));
    }

    [Fact]
    public async Task Sun_and_moon_fetched_forward_read_back_per_day()
    {
        using var h = Harness();
        h.FeedHttp.Respond = request => request.RequestUri!.AbsolutePath switch
        {
            var path when path.EndsWith("/sun", StringComparison.Ordinal) => StubFeedHandler.Fixture("sun.json"),
            var path when path.EndsWith("/moon", StringComparison.Ordinal) => StubFeedHandler.Fixture("moon.json"),
            _ => null,
        };
        var id = await FeedPointAsync(h, sun: true, moon: true);

        await Job(h).RunOnceAsync(CancellationToken.None);
        var read = await h.FeedRead().AstronomyAsync(new WeatherAstronomyQuery { WeatherPointId = id }, WeatherTestHarness.AdminId, CancellationToken.None);

        Assert.Equal(WeatherFeedStatus.Ok, read.Status);
        Assert.Equal(7, read.Days.Count);
        Assert.All(read.Days, d =>
        {
            Assert.NotNull(d.Sun);
            Assert.NotNull(d.Moon);
        });

        await Assert.ThrowsAsync<DomainValidationException>(() => h.FeedRead().AstronomyAsync(
            new WeatherAstronomyQuery { WeatherPointId = id, From = new DateOnly(2026, 12, 20) }, WeatherTestHarness.AdminId, CancellationToken.None));
    }

    // ── Refresh, Admin row and purge ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task Refresh_of_a_point_with_forecast_off_queues_its_alert_feed()
    {
        using var h = Harness();
        AnswerAlerts(h);
        var id = await FeedPointAsync(h, alerts: true);
        await Job(h).RunOnceAsync(CancellationToken.None);
        h.Time.Advance(TimeSpan.FromHours(1));

        var result = await h.Admin(h.NewContext()).RefreshAsync(id, WeatherTestHarness.AdminId, CancellationToken.None);
        Assert.NotNull(result);
        Assert.Equal(1, result.FeedsQueued);
        Assert.False(result.Fetched);

        await Job(h).RunOnceAsync(CancellationToken.None);
        Assert.Equal(2, h.FeedHttp.Count("/all.json"));

        Assert.Null(await h.Admin(h.NewContext()).RefreshAsync(await FeedPointAsync(h, sun: true, name: "Sun only"),
            WeatherTestHarness.AdminId, CancellationToken.None));
    }

    [Fact]
    public async Task The_admin_row_lists_four_feeds_in_display_order()
    {
        using var h = Harness();
        var id = await FeedPointAsync(h, alerts: true, airQuality: true);

        var row = (await h.Admin(h.NewContext()).GetAsync(id, CancellationToken.None))!;

        Assert.Equal(
            [WeatherFeedKind.Alerts, WeatherFeedKind.Sun, WeatherFeedKind.Moon, WeatherFeedKind.AirQuality],
            row.Feeds.Select(f => f.Kind));
        Assert.Equal(WeatherFeedBackfillState.NotApplicable, row.Feeds[0].Backfill.State);
        Assert.False(row.Feeds[1].Enabled);
        Assert.True(row.Feeds[3].Enabled);
    }

    [Fact]
    public async Task A_full_purge_deletes_the_feed_rows_and_a_history_purge_leaves_them()
    {
        using var h = Harness();
        AnswerAlerts(h);
        var id = await FeedPointAsync(h, alerts: true, history: true);
        await Job(h).RunOnceAsync(CancellationToken.None);
        var stored = await h.NewContext().WeatherAlerts.CountAsync(a => a.WeatherPointId == id);
        Assert.True(stored >= 15);

        var historyOnly = await new TrackedWeatherHistoryPurger(h.NewContext()).PurgeAsync(id, WeatherPurgeMode.HistoryOnly, CancellationToken.None);
        Assert.Equal(0, historyOnly.Alerts);
        Assert.Equal(stored, await h.NewContext().WeatherAlerts.CountAsync(a => a.WeatherPointId == id));

        var full = await new TrackedWeatherHistoryPurger(h.NewContext()).PurgeAsync(id, WeatherPurgeMode.Full, CancellationToken.None);
        Assert.Equal(stored, full.Alerts);
        Assert.False(await h.NewContext().WeatherAlerts.AnyAsync(a => a.WeatherPointId == id));
        Assert.False(await h.NewContext().WeatherFeedSchedules.AnyAsync(s => s.WeatherPointId == id));
    }
}
