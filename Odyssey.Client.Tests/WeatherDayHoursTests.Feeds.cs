using Bunit;
using Odyssey.Client.Pages.Weather;
using Odyssey.Dtos.Weather;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// The day's MET feeds in its hours on the dashboard card (issue #699; design system · Weather.jsx WeatherDayHours):
/// the daylight and moon line, rises and sets in the Time cell, a marker row for one no row holds, and the air-quality
/// columns with one per pollutant.
/// </summary>
public partial class WeatherDayHoursTests
{
    private static DateTimeOffset At(DateOnly date, int hour, int minute) =>
        new(date.ToDateTime(new TimeOnly(hour, minute)), Oslo);

    private IRenderedComponent<WeatherDayHours> FeedPanel(BunitContext ctx, WeatherHourlyResponse response, WeatherAstronomyDayDto? astro,
        IReadOnlyList<WeatherAirQualityStepDto>? air = null) =>
        ctx.Render<WeatherDayHours>(p => p
            .Add(h => h.Date, response.Day!.Date)
            .Add(h => h.Response, response)
            .Add(h => h.Phase, WeatherHoursPhase.Ready)
            .Add(h => h.PointName, "Oslo")
            .Add(h => h.HeadingId, "hours-h")
            .Add(h => h.Astro, astro)
            .Add(h => h.AirQuality, air ?? []));

    [Fact]
    public async Task Rises_and_sets_sit_in_the_time_cell_of_the_row_that_holds_them_and_a_loose_one_keeps_its_own_row()
    {
        var (ctx, _) = Context();
        await using var _ctx = ctx;
        var date = Today.AddDays(1);
        // Rows from 06:00 to 12:00 local, then a gap to 14:00, then 14:00–16:00.
        var steps = Enumerable.Range(6, 6).Select(h => Step(DayStartUtc(date).AddHours(h)))
            .Concat(Enumerable.Range(14, 2).Select(h => Step(DayStartUtc(date).AddHours(h))));
        var astro = new WeatherAstronomyDayDto
        {
            Date = date,
            Sun = new() { State = SunState.Normal, Sunrise = At(date, 8, 18), Sunset = At(date, 12, 40), DayLengthMinutes = 262 },
            Moon = new() { Moonrise = At(date, 8, 45), Moonset = At(date, 3, 10), Phase = MoonPhase.WaxingCrescent, IlluminationPct = 26m },
        };

        var panel = FeedPanel(ctx, Hours(date, steps), astro);

        Assert.Contains("4 h 22 min of daylight · Waxing crescent, 26 % lit", panel.Find(".wx-hours-note").TextContent);
        var row08 = panel.FindAll("tbody tr").Single(r => r.QuerySelector("th > span[aria-hidden]")?.TextContent.Trim() == "08:00");
        var marks = row08.QuerySelectorAll(".wx-hours-ev");
        Assert.Equal(2, marks.Length);
        // The icons are aria-hidden; the mark reads "Sunrise 08:18".
        Assert.Equal("Sunrise ", marks[0].QuerySelector(".sr-only")!.TextContent);
        Assert.StartsWith("08:18", marks[0].QuerySelector("time")!.TextContent);
        Assert.Equal("Moonrise ", marks[1].QuerySelector(".sr-only")!.TextContent);
        // Before the first row and in the gap: a marker row each, in time order, never lost.
        var loose = panel.FindAll("tr.wx-hours-event");
        Assert.Equal(2, loose.Count);
        Assert.Contains("Moonset", loose[0].TextContent);
        Assert.Contains("Sunset", loose[1].TextContent);
        Assert.Equal("5", loose[0].QuerySelector("td")!.GetAttribute("colspan"));
        // No air quality on this day: the five columns are left out.
        Assert.Equal(5, panel.FindAll("thead th").Count);
    }

    [Fact]
    public async Task Air_quality_shows_the_rows_band_and_aqi_then_each_pollutants_own_aqi_bold_where_it_sets_the_level()
    {
        var (ctx, _) = Context();
        await using var _ctx = ctx;
        var start = DayStartUtc(Today).AddHours(12);
        var response = Hours(Today, [Step(start), Step(start.AddHours(1))], isToday: true);
        var air = new List<WeatherAirQualityStepDto>
        {
            new() { TimeUtc = start, Aqi = 1.4m, Band = AirQualityBand.Low, DominantPollutant = AirQualityPollutant.Pm10, AqiNo2 = 0.6m, AqiPm10 = 1.4m, AqiPm25 = 1.1m, Pm10 = 19m },
        };

        var panel = FeedPanel(ctx, response, null, air);

        var heads = panel.FindAll("thead th").Select(h => h.TextContent).ToList();
        Assert.Equal(10, heads.Count);
        Assert.Equal("Air quality", heads[5]);
        Assert.Contains("PM₁₀", heads[7]);
        var cells = panel.FindAll("tbody tr")[0].QuerySelectorAll("td");
        Assert.Equal("Low", cells[4].QuerySelector(".wx-band-low")!.TextContent);
        Assert.Contains("1.4", cells[4].TextContent);
        var pm10 = cells[6];
        Assert.Equal("1.4", pm10.QuerySelector(".wx-aq-v.top")!.TextContent);
        Assert.Equal("0", pm10.QuerySelector(".wx-aq-v")!.GetAttribute("tabindex"));
        Assert.Contains(", 19 µg/m³, sets the level", pm10.TextContent);
        Assert.Contains("none", cells[8].TextContent);
        // An hour without a step reads as none in every air-quality cell.
        Assert.All(panel.FindAll("tbody tr")[1].QuerySelectorAll("td").Skip(4), c => Assert.Contains("none", c.TextContent));
        Assert.Empty(panel.FindAll(".wx-hours-note"));
    }

    [Fact]
    public void The_card_groups_air_quality_by_the_points_own_day_and_keeps_only_today_and_tomorrow()
    {
        var today = new DateOnly(2026, 10, 23);
        WeatherAirQualityStepDto Hour(int day, int hourUtc, AirQualityBand band) =>
            new() { TimeUtc = new DateTime(2026, 10, 23 + day, hourUtc, 0, 0, DateTimeKind.Utc), Aqi = (int)band, Band = band };
        var air = new WeatherAirQualityResponse
        {
            Status = WeatherFeedStatus.Ok,
            TimeZoneId = "Europe/Oslo",
            Steps =
            [
                Hour(-1, 21, AirQualityBand.High),     // 23:00 the day before in Oslo — dropped.
                Hour(-1, 22, AirQualityBand.Low),      // 00:00 today in Oslo.
                Hour(0, 12, AirQualityBand.Medium),
                Hour(1, 21, AirQualityBand.Low),       // 23:00 tomorrow.
                Hour(1, 22, AirQualityBand.VeryHigh),  // 00:00 the day after — dropped.
            ],
        };

        var feeds = WeatherCardDayFeeds.From("days", null, air, today);

        Assert.Equal(2, feeds.AirQualityFor(today).Count);
        Assert.Equal(AirQualityBand.Medium, feeds.TopAirQuality(today)!.Band);
        Assert.Equal(AirQualityBand.Low, feeds.TopAirQuality(today.AddDays(1))!.Band);
        Assert.Empty(feeds.AirQualityFor(today.AddDays(2)));
        Assert.Null(feeds.AstroFor(today));
    }
}
