using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Odyssey.Context;
using Odyssey.Core.Jobs;
using Odyssey.Core.Weather;
using Odyssey.Dtos.Weather;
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
        // The job reads the harness clock, but its RequestSpacing delays do not wait in real time (issue #725).
        return new WeatherScheduleJob(
            services.GetRequiredService<IServiceScopeFactory>(), new NoWaitTimeProvider(h.Time), NullLogger<WeatherScheduleJob>.Instance);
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

    [Fact]
    public async Task A_429_pause_ends_at_retry_after_and_the_next_feed_is_sent()
    {
        using var h = Harness();
        h.FeedHttp.Respond = request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/sun", StringComparison.Ordinal))
            {
                return StubFeedHandler.Fixture("sun.json");
            }

            var refused = StubFeedHandler.Status(HttpStatusCode.TooManyRequests);
            refused.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromHours(1));
            return refused;
        };
        await FeedPointAsync(h, alerts: true, sun: true);

        await Job(h).RunOnceAsync(CancellationToken.None);
        Assert.Single(h.FeedHttp.Requests);

        h.Time.Advance(TimeSpan.FromMinutes(59));
        await Job(h).RunOnceAsync(CancellationToken.None);
        Assert.Single(h.FeedHttp.Requests);

        h.Time.Advance(TimeSpan.FromMinutes(2));
        await Job(h).RunOnceAsync(CancellationToken.None);
        Assert.True(h.FeedHttp.Count("/sun") > 0);
        Assert.Equal(1, h.FeedHttp.Count("/all.json"));
    }

    [Fact]
    public async Task A_provider_error_backs_off_and_doubles_on_a_repeat()
    {
        using var h = Harness();
        h.FeedHttp.Respond = _ => StubFeedHandler.Status(HttpStatusCode.ServiceUnavailable);
        var id = await FeedPointAsync(h, alerts: true);

        await Job(h).RunOnceAsync(CancellationToken.None);
        var first = await h.NewContext().WeatherFeedSchedules.SingleAsync(s => s.WeatherPointId == id);
        Assert.Equal(WeatherFetchFailureKind.ProviderError, first.FailureKind);
        Assert.Equal(1, first.ConsecutiveFailures);
        var firstWait = first.NextFetchAfterUtc!.Value - h.Time.GetUtcNow().UtcDateTime;
        Assert.True(firstWait > TimeSpan.Zero);

        h.Time.Advance(firstWait + TimeSpan.FromSeconds(1));
        await Job(h).RunOnceAsync(CancellationToken.None);
        var second = await h.NewContext().WeatherFeedSchedules.SingleAsync(s => s.WeatherPointId == id);
        Assert.Equal(2, second.ConsecutiveFailures);
        Assert.Equal(2 * firstWait, second.NextFetchAfterUtc!.Value - h.Time.GetUtcNow().UtcDateTime);
        Assert.Equal(2, h.FeedHttp.Count("/all.json"));

        h.FeedHttp.Respond = request => StubFeedHandler.Fixture("metalerts-all.json");
        h.Time.Advance(2 * firstWait + TimeSpan.FromSeconds(1));
        await Job(h).RunOnceAsync(CancellationToken.None);
        var recovered = await h.NewContext().WeatherFeedSchedules.SingleAsync(s => s.WeatherPointId == id);
        Assert.Null(recovered.FailureKind);
        Assert.Equal(0, recovered.ConsecutiveFailures);
    }

    [Fact]
    public async Task A_malformed_payload_stores_nothing_and_is_recorded()
    {
        using var h = Harness();
        h.FeedHttp.Respond = _ => StubFeedHandler.Json("{\"type\":\"FeatureCollection\"}");
        var id = await FeedPointAsync(h, alerts: true);

        await Job(h).RunOnceAsync(CancellationToken.None);

        var schedule = await h.NewContext().WeatherFeedSchedules.SingleAsync(s => s.WeatherPointId == id);
        Assert.Equal(WeatherFetchFailureKind.MalformedPayload, schedule.FailureKind);
        Assert.False(await h.NewContext().WeatherAlerts.AnyAsync());
    }

    [Fact]
    public async Task A_later_expires_header_stretches_the_interval()
    {
        using var h = Harness();
        var expires = h.Time.GetUtcNow().AddHours(20);
        h.FeedHttp.Respond = _ => StubFeedHandler.Fixture("metalerts-all.json", expires);
        var id = await FeedPointAsync(h, alerts: true);

        await Job(h).RunOnceAsync(CancellationToken.None);

        var schedule = await h.NewContext().WeatherFeedSchedules.SingleAsync(s => s.WeatherPointId == id);
        Assert.Equal(expires.UtcDateTime, schedule.NextFetchAfterUtc);
        Assert.Equal(expires.UtcDateTime, schedule.ExpiresAtUtc);
    }

    public static TheoryData<string> FeedFencingActions => new() { "switch-off", "purge-start" };

    [Theory]
    [MemberData(nameof(FeedFencingActions))]
    public async Task A_feed_fetch_in_flight_when_the_admin_acts_stores_nothing(string action)
    {
        using var h = Harness();
        var id = await FeedPointAsync(h, alerts: true);
        h.FeedHttp.Respond = _ =>
        {
            // The Admin acts while the request is out, from another request's context.
            var other = h.NewContext();
            if (action == "switch-off")
            {
                var current = h.Admin(other).GetAsync(id, CancellationToken.None).GetAwaiter().GetResult()!;
                var update = WeatherPointServiceTestExtensions.Update(current);
                update.AlertsEnabled = false;
                h.Admin(other).UpdateAsync(id, update, WeatherTestHarness.AdminId, CancellationToken.None).GetAwaiter().GetResult();
            }
            else
            {
                var point = other.WeatherPoints.Single(p => p.WeatherPointId == id);
                var schedule = other.WeatherFeedSchedules.Single(s => s.WeatherPointId == id);
                point.PurgeStartedAt = h.Time.GetUtcNow().UtcDateTime;
                point.PurgeMode = WeatherPurgeMode.Full;
                schedule.Version = Guid.NewGuid();
                other.SaveChanges();
            }

            return StubFeedHandler.Fixture("metalerts-all.json");
        };

        var attempt = await h.Feeds(h.NewContext()).ForwardAsync(id, WeatherFeedKind.Alerts, CancellationToken.None);

        Assert.Equal(FeedAttemptStatus.Discarded, attempt.Status);
        Assert.False(await h.NewContext().WeatherAlerts.AnyAsync());
    }

    [Fact]
    public async Task The_job_resolves_cap_references_and_counts_a_failed_lookup()
    {
        using var h = Harness();
        h.FeedHttp.Respond = request =>
        {
            var uri = request.RequestUri!;
            if (uri.AbsolutePath.EndsWith("/all.json", StringComparison.Ordinal))
            {
                return StubFeedHandler.Fixture("metalerts-all.json", h.Time.GetUtcNow().AddMinutes(30));
            }

            return uri.Query switch
            {
                "?cap=2.49.0.1.578.0.20261202130415.097" => StubFeedHandler.Fixture("cap-1.xml"),
                "?cap=2.49.0.1.578.0.20261208051737.069" => StubFeedHandler.Fixture("cap-3.xml"),
                _ => null,
            };
        };
        var id = await FeedPointAsync(h, alerts: true);

        // Nine Updates are eligible and a tick looks up at most five, so the second tick finishes them.
        await Job(h).RunOnceAsync(CancellationToken.None);
        Assert.Equal(WeatherScheduleJob.CapLookupsPerTick, h.FeedHttp.Count("?cap="));
        h.Time.Advance(TimeSpan.FromMinutes(1));
        await Job(h).RunOnceAsync(CancellationToken.None);
        Assert.Equal(9, h.FeedHttp.Count("?cap="));

        var alerts = await h.NewContext().WeatherAlerts.AsNoTracking().Include(a => a.References)
            .Where(a => a.WeatherPointId == id).ToDictionaryAsync(a => a.ProviderAlertId);
        var rain = alerts["2.49.0.1.578.0.20261202130415.097"];
        Assert.True(rain.ReferencesResolved);
        Assert.Null(rain.CapUrl);
        Assert.Equal(["2.49.0.1.578.0.20261202112706.038"], rain.References.Select(r => r.ReferencedProviderAlertId));
        var snow = alerts["2.49.0.1.578.0.20261208051737.069"];
        Assert.Equal(
            ["2.49.0.1.578.0.20261206112750.080", "2.49.0.1.578.0.20261207112654.030"],
            snow.References.Select(r => r.ReferencedProviderAlertId).Order());

        var unanswered = alerts["2.49.0.1.578.0.20261207112654.030"];
        Assert.False(unanswered.ReferencesResolved);
        Assert.Equal(1, unanswered.CapAttempts);
        Assert.NotNull(unanswered.NextCapAttemptUtc);
        // A first message references nothing, so it is resolved on insert and never looked up.
        Assert.True(alerts["2.49.0.1.578.0.20261206112750.080"].ReferencesResolved);
        Assert.Equal(0, alerts["2.49.0.1.578.0.20261206112750.080"].CapAttempts);

        var range = await h.FeedRead().AlertsAsync(
            new WeatherAlertsQuery { WeatherPointId = id, From = new DateOnly(2026, 12, 7), To = new DateOnly(2026, 12, 8) },
            WeatherTestHarness.AdminId, CancellationToken.None);
        var byId = range.Alerts.ToDictionary(a => a.ProviderAlertId);
        Assert.True(byId["2.49.0.1.578.0.20261207112654.030"].IsSuperseded);
        Assert.False(byId["2.49.0.1.578.0.20261208051737.069"].IsSuperseded);
        // 080 shares 030's window and 030 is still unresolved, so the identical-window group shows only 030.
        Assert.False(byId.ContainsKey("2.49.0.1.578.0.20261206112750.080"));
    }

    [Fact]
    public async Task Air_quality_stores_the_newest_run_and_backfills_older_runs_within_the_day_budget()
    {
        using var h = new WeatherTestHarness(new DateTimeOffset(2026, 12, 10, 13, 0, 0, TimeSpan.Zero));
        h.Settings.Value = h.Settings.Value with { FeedBackfillDailyLimit = 3 };
        h.FeedHttp.Respond = request => request.RequestUri!.AbsolutePath switch
        {
            var path when path.EndsWith("/reftimes", StringComparison.Ordinal) => StubFeedHandler.Fixture("airquality-reftimes.json"),
            var path when path.Contains("airqualityforecast", StringComparison.Ordinal) => StubFeedHandler.Fixture("airquality.json"),
            _ => null,
        };
        var id = await FeedPointAsync(h, airQuality: true);

        await Job(h).RunOnceAsync(CancellationToken.None);

        var read = await h.FeedRead().AirQualityAsync(new WeatherAirQualityQuery { WeatherPointId = id }, WeatherTestHarness.AdminId, CancellationToken.None);
        Assert.Equal(WeatherFeedStatus.Ok, read.Status);
        Assert.Equal("Sentrum 1  - Rode 4", read.AreaName);
        Assert.NotEmpty(read.Steps);
        Assert.All(read.Steps, step => Assert.True(step.TimeUtc >= new DateTime(2026, 12, 10, 13, 0, 0, DateTimeKind.Utc)));
        Assert.Contains(read.Steps, step => step.Aqi is not null && step.Band is not null && step.DominantPollutant is not null);

        // The day budget of 3 is the reftimes list and two older runs, oldest first.
        Assert.Equal(1, h.FeedHttp.Count("/reftimes"));
        Assert.Equal(2, h.FeedHttp.Count("reftime="));
        var schedule = await h.NewContext().WeatherFeedSchedules.SingleAsync(s => s.WeatherPointId == id);
        Assert.Equal(3, schedule.BackfillRequestsUsed);
        Assert.NotNull(schedule.BackfillCursorUtc);
        Assert.Null(schedule.BackfillDoneSiteVersion);
        var row = (await h.Admin(h.NewContext()).GetAsync(id, CancellationToken.None))!.Feeds.Single(f => f.Kind == WeatherFeedKind.AirQuality);
        Assert.Equal(WeatherFeedBackfillState.Paused, row.Backfill.State);

        // The next UTC day refills the budget: the cached list has expired, so it is the list again and two more runs.
        h.Time.Advance(TimeSpan.FromHours(12));
        await Job(h).RunOnceAsync(CancellationToken.None);
        Assert.Equal(2, h.FeedHttp.Count("/reftimes"));
        Assert.Equal(4, h.FeedHttp.Count("reftime="));
    }

    [Fact]
    public async Task The_alert_archive_walks_back_from_the_latest_archived_month()
    {
        using var h = Harness();
        h.Settings.Value = h.Settings.Value with { FeedBackfillDailyLimit = 3 };
        h.FeedHttp.Respond = request =>
        {
            var uri = request.RequestUri!;
            if (uri.AbsolutePath.EndsWith("/all.json", StringComparison.Ordinal))
            {
                return StubFeedHandler.Fixture("metalerts-all.json");
            }

            if (!uri.AbsolutePath.EndsWith("/archive.json", StringComparison.Ordinal))
            {
                return null;
            }

            return uri.Query.Contains("period=2026-04", StringComparison.Ordinal) || uri.Query.Contains("period=2026-03", StringComparison.Ordinal)
                ? StubFeedHandler.Fixture("metalerts-archive-2025.json")
                : StubFeedHandler.Status(HttpStatusCode.BadRequest, File.ReadAllText(
                    Path.Combine(AppContext.BaseDirectory, "Fixtures", "WeatherFeeds", "metalerts-archive-400.txt")));
        };
        var id = await FeedPointAsync(h, alerts: true, history: true);

        await Job(h).RunOnceAsync(CancellationToken.None);

        var archive = h.FeedHttp.Requests.Where(r => r.Contains("/archive.json", StringComparison.Ordinal)).ToList();
        Assert.Equal(3, archive.Count);
        Assert.Contains("period=2026-12", archive[0], StringComparison.Ordinal);
        Assert.Contains("period=2026-04", archive[1], StringComparison.Ordinal);
        Assert.Contains("period=2026-03", archive[2], StringComparison.Ordinal);

        var months = await h.NewContext().WeatherAlertArchiveMonths.AsNoTracking()
            .Where(m => m.WeatherPointId == id && m.FetchedAtUtc != null).Select(m => m.Period).ToListAsync();
        Assert.Equal([new DateOnly(2026, 3, 1), new DateOnly(2026, 4, 1)], months.Order());
        Assert.True(await h.NewContext().WeatherAlerts.AnyAsync(a => a.WeatherPointId == id && a.Source == WeatherAlertSource.Archive));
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
    public async Task A_summer_alert_reads_back_at_the_summer_offset()
    {
        using var h = Harness();
        var id = await FeedPointAsync(h, alerts: true);
        var context = h.NewContext();
        var starts = new DateTime(2026, 7, 10, 10, 0, 0, DateTimeKind.Utc);
        context.WeatherAlerts.Add(new WeatherAlert
        {
            WeatherAlertId = Guid.NewGuid(),
            WeatherPointId = id,
            SiteVersion = 1,
            ProviderAlertId = "2.49.0.1.578.0.20260710080000.001",
            MessageType = WeatherAlertMessageType.Alert,
            Event = "forestFire",
            EventName = "Forest fire",
            AwarenessLevel = 2,
            AwarenessType = 8,
            Title = "Yellow warning for forest fire",
            Area = "Oslo",
            StartsAtUtc = starts,
            EndsAtUtc = starts.AddHours(30),
            Language = "en",
            ReferencesResolved = true,
            Source = WeatherAlertSource.Archive,
            FirstSeenUtc = starts,
            LastSeenUtc = starts,
        });
        await context.SaveChangesAsync();

        var range = await h.FeedRead().AlertsAsync(
            new WeatherAlertsQuery { WeatherPointId = id, From = new DateOnly(2026, 7, 10), To = new DateOnly(2026, 7, 11) },
            WeatherTestHarness.AdminId, CancellationToken.None);

        var alert = Assert.Single(range.Alerts);
        Assert.Equal(TimeSpan.FromHours(2), alert.StartsAt.Offset);
        Assert.Equal(new DateTimeOffset(2026, 7, 10, 12, 0, 0, TimeSpan.FromHours(2)), alert.StartsAt);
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
