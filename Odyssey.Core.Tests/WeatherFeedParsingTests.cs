using System.Text;
using System.Text.Json;
using Odyssey.Context;
using Odyssey.Core.Weather;
using Odyssey.Dtos.Journal;
using Xunit;

namespace Odyssey.Core.Tests;

/// <summary>
/// The MET feed parsers and shared rules (issue #696 §8), over responses captured from MET on 2026-12-10
/// (<c>Fixtures/WeatherFeeds</c>).
/// </summary>
public class WeatherFeedParsingTests
{
    private static string Text(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "WeatherFeeds", name));

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    private static JsonElement Fixture(string name) => Json(Text(name));

    // ── Alerts ───────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Recent_alerts_parse_with_checked_ids_urls_and_windows()
    {
        var payload = MetAlertsSource.ParseAlerts(Fixture("metalerts-all.json"));

        Assert.NotNull(payload);
        Assert.Equal(15, payload.Alerts.Count);
        Assert.Equal(0, payload.Dropped);
        Assert.All(payload.Alerts, a =>
        {
            Assert.True(WeatherAlertRules.IsValidProviderAlertId(a.ProviderAlertId));
            Assert.InRange(a.AwarenessLevel, 1, 4);
            Assert.True(a.EndsAtUtc >= a.StartsAtUtc);
            Assert.Equal(DateTimeKind.Utc, a.StartsAtUtc.Kind);
            Assert.True(a.MoreInfoUrl is null || new Uri(a.MoreInfoUrl).Host is "www.met.no" or "met.no" or "www.yr.no" or "yr.no");
        });
        Assert.All(payload.Alerts.Where(a => a.MessageType == WeatherAlertMessageType.Alert), a => Assert.Null(a.CapUrl));
        Assert.Contains(payload.Alerts, a => a.MessageType == WeatherAlertMessageType.Update && a.CapUrl is not null);
    }

    [Fact]
    public void Archive_alerts_from_2023_carry_a_null_status_and_are_kept()
    {
        var payload = MetAlertsSource.ParseAlerts(Fixture("metalerts-archive-2023.json"));

        Assert.NotNull(payload);
        Assert.Equal(6, payload.Alerts.Count);
        Assert.Equal(6, System.Text.RegularExpressions.Regex.Count(Text("metalerts-archive-2023.json"), "\"status\":\\s*null"));
    }

    [Fact]
    public void An_alert_with_no_status_property_is_kept()
    {
        var json = Text("metalerts-all.json");
        var all = MetAlertsSource.ParseAlerts(Fixture("metalerts-all.json"))!.Alerts.Count;
        var stripped = json.Replace("\"status\":\"Actual\",", string.Empty, StringComparison.Ordinal);
        Assert.DoesNotContain("\"status\"", stripped, StringComparison.Ordinal);

        var payload = MetAlertsSource.ParseAlerts(JsonDocument.Parse(stripped).RootElement);

        Assert.Equal(all, payload!.Alerts.Count);
    }

    [Theory]
    [InlineData("Test")]
    [InlineData("Exercise")]
    public void An_alert_whose_status_is_not_actual_is_not_stored(string status)
    {
        var json = Text("metalerts-all.json");
        var first = json.IndexOf("\"status\":\"Actual\"", StringComparison.Ordinal);
        Assert.True(first >= 0);
        json = json[..first] + $"\"status\":\"{status}\"" + json[(first + "\"status\":\"Actual\"".Length)..];

        var payload = MetAlertsSource.ParseAlerts(Json(json));

        Assert.Equal(14, payload!.Alerts.Count);
    }

    [Fact]
    public void An_archive_month_not_yet_archived_names_the_latest_month()
    {
        var classified = MetAlertsSource.ClassifyArchive(Text("metalerts-archive-400.txt"));

        Assert.NotNull(classified);
        Assert.Equal(new DateOnly(2026, 4, 1), classified.LatestArchivedMonth);
    }

    [Fact]
    public void Cap_references_are_read_from_the_references_element()
    {
        var one = MetAlertsSource.ParseCap(Encoding.UTF8.GetBytes(Text("cap-1.xml")));
        var none = MetAlertsSource.ParseCap(Encoding.UTF8.GetBytes(Text("cap-2.xml")));
        var two = MetAlertsSource.ParseCap(Encoding.UTF8.GetBytes(Text("cap-3.xml")));

        Assert.Equal(["2.49.0.1.578.0.20261202112706.038"], one!.ProviderAlertIds);
        Assert.Empty(none!.ProviderAlertIds);
        Assert.Equal(
            ["2.49.0.1.578.0.20261207112654.030", "2.49.0.1.578.0.20261206112750.080"],
            two!.ProviderAlertIds);
    }

    [Fact]
    public void Cap_with_a_dtd_is_refused()
    {
        const string xml = """
            <?xml version="1.0"?>
            <!DOCTYPE alert [<!ENTITY x SYSTEM "file:///etc/passwd">]>
            <alert xmlns="urn:oasis:names:tc:emergency:cap:1.2"><references>&x;</references></alert>
            """;

        Assert.Null(MetAlertsSource.ParseCap(Encoding.UTF8.GetBytes(xml)));
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("https://evil.example/met.no")]
    [InlineData("http://www.met.no/x")]
    [InlineData("https://met.no.evil.example/x")]
    public void A_more_info_link_off_met_or_yr_is_dropped(string raw) =>
        Assert.Null(WeatherAlertRules.TryNormaliseMoreInfoUrl(raw));

    [Fact]
    public void Sanitise_strips_format_and_control_characters_but_keeps_newlines()
    {
        var cleaned = WeatherAlertRules.Sanitise("Gale‮\u0007 warning\nNext line", 100);

        Assert.Equal("Gale warning\nNext line", cleaned);
    }

    // ── Sun and moon ─────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("sun.json", SunState.Normal)]
    [InlineData("sun-polarday.json", SunState.PolarDay)]
    [InlineData("sun-polarnight.json", SunState.PolarNight)]
    [InlineData("sun-transition.json", SunState.PolarDay)]
    public void Sun_days_parse_to_their_state(string fixture, SunState expected)
    {
        var sun = MetSunSource.Parse(Fixture(fixture));

        Assert.NotNull(sun);
        Assert.Equal(expected, SunRules.State(sun.SunriseUtc, sun.SunsetUtc, sun.SolarNoonElevationDeg, sun.SolarMidnightElevationDeg));
    }

    [Fact]
    public void A_normal_oslo_december_day_has_about_six_hours_of_daylight()
    {
        var sun = MetSunSource.Parse(Fixture("sun.json"))!;
        var start = new DateTime(2026, 12, 9, 23, 0, 0, DateTimeKind.Utc);

        var minutes = SunRules.DayLengthMinutes(SunState.Normal, sun.SunriseUtc, sun.SunsetUtc, start, start.AddDays(1));

        Assert.Equal(new DateTime(2026, 12, 10, 8, 6, 0, DateTimeKind.Utc), sun.SunriseUtc);
        Assert.Equal(366, minutes);
    }

    [Fact]
    public void Moon_days_parse_with_a_phase_in_range()
    {
        var moon = MetMoonSource.Parse(Fixture("moon.json"));

        Assert.NotNull(moon);
        Assert.True(MoonPhaseRules.IsValidPhase(moon.MoonPhaseDeg));
    }

    [Fact]
    public void A_moon_phase_outside_0_to_360_is_malformed()
    {
        var json = System.Text.RegularExpressions.Regex.Replace(
            Text("moon.json"), "\"moonphase\":\\s*[0-9.]+", "\"moonphase\":400");

        Assert.Null(MetMoonSource.Parse(Json(json)));
    }

    [Theory]
    [InlineData(0, MoonPhase.NewMoon)]
    [InlineData(22.4, MoonPhase.NewMoon)]
    [InlineData(22.5, MoonPhase.WaxingCrescent)]
    [InlineData(90, MoonPhase.FirstQuarter)]
    [InlineData(180, MoonPhase.FullMoon)]
    [InlineData(270, MoonPhase.LastQuarter)]
    [InlineData(337.4, MoonPhase.WaningCrescent)]
    [InlineData(337.5, MoonPhase.NewMoon)]
    [InlineData(359.99, MoonPhase.NewMoon)]
    [InlineData(360, MoonPhase.NewMoon)]
    [InlineData(67.4, MoonPhase.WaxingCrescent)]
    [InlineData(67.5, MoonPhase.FirstQuarter)]
    public void Moon_phase_names_follow_45_degree_sectors(double degrees, MoonPhase expected) =>
        Assert.Equal(expected, MoonPhaseRules.Phase((decimal)degrees));

    // ── Air quality ──────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Air_quality_runs_parse_with_their_reference_time_area_and_hourly_steps()
    {
        var run = MetAirQualitySource.Parse(Fixture("airquality.json"));

        Assert.NotNull(run);
        Assert.NotEmpty(run.Steps);
        Assert.False(string.IsNullOrWhiteSpace(run.AreaName));
        Assert.All(run.Steps, s => Assert.Equal(0, s.TimeUtc.Minute));
        Assert.Contains(run.Steps, s => s.Aqi is not null);
        Assert.Equal(DateTimeKind.Utc, run.ReferenceTimeUtc.Kind);
    }

    [Fact]
    public void An_unknown_location_is_outside_coverage() =>
        Assert.Equal(WeatherFetchFailureKind.OutsideCoverage, MetAirQualitySource.Classify(Text("airquality-400.json"))?.Kind);

    [Fact]
    public void Reference_times_parse_newest_first_as_utc()
    {
        var reftimes = MetAirQualitySource.ParseReftimes(Fixture("airquality-reftimes.json"));

        Assert.NotNull(reftimes);
        Assert.Equal(new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc), reftimes.ReferenceTimesUtc.Max());
    }

    [Fact]
    public void The_run_backfill_walks_retained_runs_oldest_first_and_leaves_the_newest_to_the_forward_fetch()
    {
        var t = new DateTime(2026, 12, 10, 0, 0, 0, DateTimeKind.Utc);
        DateTime[] reftimes = [t.AddHours(12), t.AddHours(6), t];

        Assert.Equal(t, WeatherFeedFetchService.NextRun(reftimes, null));
        Assert.Equal(t.AddHours(6), WeatherFeedFetchService.NextRun(reftimes, t));
        Assert.Null(WeatherFeedFetchService.NextRun(reftimes, t.AddHours(6)));
    }

    [Theory]
    [InlineData(1.99, AirQualityBand.Low)]
    [InlineData(2.0, AirQualityBand.Medium)]
    [InlineData(3.0, AirQualityBand.High)]
    [InlineData(4.0, AirQualityBand.VeryHigh)]
    public void Air_quality_bands_follow_met_classes(double aqi, AirQualityBand expected) =>
        Assert.Equal(expected, AirQualityBands.Band((decimal)aqi));

    // ── Read-time alert rules ────────────────────────────────────────────────────────────────────

    private static readonly DateTime Now = new(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Upcoming_covers_the_next_48_hours_and_never_overlaps_active()
    {
        bool Upcoming(double startHours) => WeatherAlertRules.IsUpcoming(
            WeatherAlertMessageType.Alert, false, 2, Now.AddHours(startHours), Now.AddHours(startHours + 6), true, Now);
        bool Active(double startHours) => WeatherAlertRules.IsActive(
            WeatherAlertMessageType.Alert, false, 2, Now.AddHours(startHours), Now.AddHours(startHours + 6), true, Now);

        Assert.True(Upcoming(47));
        Assert.True(Upcoming(48));
        Assert.False(Upcoming(48 + 1.0 / 3600));
        Assert.False(Upcoming(49));
        Assert.True(Active(-1.0 / 60));
        Assert.False(Upcoming(-1.0 / 60));
    }

    [Theory]
    [InlineData(WeatherAlertMessageType.Cancel, false, 2, true)]
    [InlineData(WeatherAlertMessageType.Alert, true, 2, true)]
    [InlineData(WeatherAlertMessageType.Alert, false, 1, true)]
    [InlineData(WeatherAlertMessageType.Alert, false, 2, false)]
    public void Cancelled_superseded_level_one_or_old_site_alerts_are_never_active_or_upcoming(
        WeatherAlertMessageType type, bool superseded, int level, bool currentSite)
    {
        Assert.False(WeatherAlertRules.IsActive(type, superseded, level, Now.AddHours(-1), Now.AddHours(1), currentSite, Now));
        Assert.False(WeatherAlertRules.IsUpcoming(type, superseded, level, Now.AddHours(1), Now.AddHours(5), currentSite, Now));
    }

    private static WeatherAlert Alert(string id, WeatherAlertMessageType type, bool resolved = false, int site = 1, DateTime? lastSeen = null) => new()
    {
        WeatherAlertId = Guid.NewGuid(),
        ProviderAlertId = id,
        SiteVersion = site,
        MessageType = type,
        Event = "gale",
        EventName = "Gale",
        AwarenessLevel = 2,
        AwarenessType = 1,
        Title = "Gale",
        Area = "Sea",
        Language = "en",
        ReferencesResolved = resolved || type == WeatherAlertMessageType.Alert,
        StartsAtUtc = Now,
        EndsAtUtc = Now.AddHours(6),
        LastSeenUtc = lastSeen ?? Now,
    };

    [Fact]
    public void Unresolved_updates_with_an_identical_window_collapse_to_the_newest_id()
    {
        WeatherAlert[] rows =
        [
            Alert("2.49.0.1.578.0.20261210010000.001", WeatherAlertMessageType.Alert),
            Alert("2.49.0.1.578.0.20261210020000.002", WeatherAlertMessageType.Update),
            Alert("2.49.0.1.578.0.20261210040000.004", WeatherAlertMessageType.Update),
            Alert("2.49.0.1.578.0.20261210030000.003", WeatherAlertMessageType.Update),
        ];

        var shown = WeatherFeedReadService.Collapse(rows).ToList();

        Assert.Equal("2.49.0.1.578.0.20261210040000.004", Assert.Single(shown).ProviderAlertId);
    }

    [Fact]
    public void Resolved_alerts_do_not_collapse()
    {
        WeatherAlert[] rows =
        [
            Alert("2.49.0.1.578.0.20261210010000.001", WeatherAlertMessageType.Alert),
            Alert("2.49.0.1.578.0.20261210020000.002", WeatherAlertMessageType.Update, resolved: true),
        ];

        Assert.Equal(2, WeatherFeedReadService.Collapse(rows).Count());
    }

    [Fact]
    public void One_row_per_provider_id_keeps_the_newest_sighting_across_sites()
    {
        WeatherAlert[] rows =
        [
            Alert("2.49.0.1.578.0.20261210010000.001", WeatherAlertMessageType.Alert, site: 1, lastSeen: Now.AddHours(-2)),
            Alert("2.49.0.1.578.0.20261210010000.001", WeatherAlertMessageType.Alert, site: 2, lastSeen: Now),
        ];

        Assert.Equal(2, Assert.Single(WeatherFeedReadService.Newest(rows)).SiteVersion);
    }
}
