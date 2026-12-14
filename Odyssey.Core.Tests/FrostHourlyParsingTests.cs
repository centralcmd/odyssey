using System.Text.Json;
using Odyssey.Dtos.Weather;
using Odyssey.Core.Weather;
using Odyssey.Dtos.Journal;
using Xunit;

namespace Odyssey.Core.Tests;

/// <summary>
/// The Frost hourly parser and lookup filters (issue #724 §3.2, §7.6, AC 10, 11, 26). The answers are written from
/// Frost's documented schema (<c>swagger.json</c>, <c>concepts2.html</c>): Frost cannot be recorded without a client id.
/// </summary>
public class FrostHourlyParsingTests
{
    private static readonly DateTime From = new(2026, 11, 9, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime To = From.AddHours(3);

    private static readonly IReadOnlyDictionary<string, IReadOnlySet<WeatherMeasureGroup>> AllGroups =
        new Dictionary<string, IReadOnlySet<WeatherMeasureGroup>>
        {
            ["SN18700"] = new HashSet<WeatherMeasureGroup> { WeatherMeasureGroup.Temperature, WeatherMeasureGroup.Precipitation, WeatherMeasureGroup.Wind },
        };

    private static string Obs(string element, double value, string resolution = "PT1H", double? level = null, string offset = "PT0H",
        string performance = "A", string exposure = "1", int quality = 0)
    {
        var levelJson = level is { } l ? $$""","level":{"levelType":"height_above_ground","unit":"m","value":{{l}}}""" : "";
        return $$"""{"elementId":"{{element}}","value":{{value.ToString(System.Globalization.CultureInfo.InvariantCulture)}},"timeResolution":"{{resolution}}","timeOffset":"{{offset}}","performanceCategory":"{{performance}}","exposureCategory":"{{exposure}}","qualityCode":{{quality}}{{levelJson}}}""";
    }

    private static string Item(string source, string time, params string[] observations) =>
        $$"""{"sourceId":"{{source}}","referenceTime":"{{time}}","observations":[{{string.Join(',', observations)}}]}""";

    private static IReadOnlyList<ObservationHourData> Parse(params string[] items) => Parse(AllGroups, items);

    private static IReadOnlyList<ObservationHourData> Parse(
        IReadOnlyDictionary<string, IReadOnlySet<WeatherMeasureGroup>> asked, params string[] items)
    {
        using var document = JsonDocument.Parse($$"""{"data":[{{string.Join(',', items)}}]}""");
        return FrostHourlySource.Parse(document.RootElement, asked, From, To);
    }

    [Fact]
    public void A_value_stamped_at_the_end_of_an_hour_belongs_to_the_hour_that_ends_there()
    {
        var hours = Parse(Item("SN18700:0", "2026-11-09T01:00:00.000Z",
            Obs("air_temperature", 4.2, level: 2),
            Obs("sum(precipitation_amount PT1H)", 0.4),
            Obs("wind_speed", 6.1, level: 10),
            Obs("max(wind_speed_of_gust PT1H)", 11.3, level: 10)));

        var hour = Assert.Single(hours);
        Assert.Equal(From, hour.HourUtc);
        Assert.Equal(DateTimeKind.Utc, hour.HourUtc.Kind);
        Assert.Equal(("SN18700", 4.2m, 0.4m, 6.1m, 11.3m),
            (hour.StationId, hour.AirTemperatureC, hour.PrecipitationMm, hour.WindSpeedMps, hour.MaxWindGustMps));
    }

    [Theory]
    // Each bound is inclusive; one step past it is dropped, and a kept value is rounded to one decimal away from zero.
    [InlineData("air_temperature", -90.0, -90.0)]
    [InlineData("air_temperature", 60.0, 60.0)]
    [InlineData("air_temperature", -90.01, null)]
    [InlineData("air_temperature", 60.01, null)]
    [InlineData("air_temperature", 4.25, 4.3)]
    [InlineData("air_temperature", -4.25, -4.3)]
    [InlineData("sum(precipitation_amount PT1H)", 0.0, 0.0)]
    [InlineData("sum(precipitation_amount PT1H)", 500.0, 500.0)]
    [InlineData("sum(precipitation_amount PT1H)", -0.01, null)]
    [InlineData("sum(precipitation_amount PT1H)", 500.01, null)]
    [InlineData("wind_speed", 0.0, 0.0)]
    [InlineData("wind_speed", 120.0, 120.0)]
    [InlineData("wind_speed", 120.01, null)]
    [InlineData("max(wind_speed_of_gust PT1H)", 120.0, 120.0)]
    [InlineData("max(wind_speed_of_gust PT1H)", -0.01, null)]
    [InlineData("max(wind_speed_of_gust PT1H)", 11.349, 11.3)]
    public void Each_value_keeps_its_inclusive_bounds_and_one_decimal(string element, double sent, double? kept)
    {
        var level = element.Contains("wind", StringComparison.Ordinal) ? 10 : element == "air_temperature" ? 2 : (double?)null;
        // A second, in-range element keeps the hour, so a dropped value shows as null rather than as no row.
        var anchor = element == "air_temperature" ? Obs("wind_speed", 3, level: 10) : Obs("air_temperature", 3, level: 2);
        var hour = Assert.Single(Parse(Item("SN18700:0", "2026-11-09T01:00:00.000Z", Obs(element, sent, level: level), anchor)));

        var value = element switch
        {
            "air_temperature" => hour.AirTemperatureC,
            "sum(precipitation_amount PT1H)" => hour.PrecipitationMm,
            "wind_speed" => hour.WindSpeedMps,
            _ => hour.MaxWindGustMps,
        };
        Assert.Equal(kept is { } k ? (decimal)k : null, value);
    }

    [Fact]
    public void The_extra_hour_completes_the_last_hour_and_nothing_outside_the_range_is_returned()
    {
        // From = 00:00, To = 03:00. A stamp at From ends the previous hour; a stamp at To + 1 h is the extra hour's own.
        var hours = Parse(
            Item("SN18700:0", "2026-11-09T00:00:00Z", Obs("air_temperature", 1, level: 2)),
            Item("SN18700:0", "2026-11-09T03:00:00Z", Obs("air_temperature", 3, level: 2)),
            Item("SN18700:0", "2026-11-09T04:00:00Z", Obs("air_temperature", 4, level: 2)));

        var hour = Assert.Single(hours);
        Assert.Equal(From.AddHours(2), hour.HourUtc);
        Assert.Equal(3m, hour.AirTemperatureC);
    }

    [Fact]
    public void Off_hour_stamps_unknown_stations_and_stations_not_asked_store_nothing()
    {
        var hours = Parse(
            Item("SN18700:0", "2026-11-09T01:30:00Z", Obs("air_temperature", 1, level: 2)),
            Item("SN99999:0", "2026-11-09T01:00:00Z", Obs("air_temperature", 2, level: 2)),
            Item("XX18700:0", "2026-11-09T01:00:00Z", Obs("air_temperature", 3, level: 2)),
            Item("SN18700:0", "not a time", Obs("air_temperature", 4, level: 2)));

        Assert.Empty(hours);
    }

    [Fact]
    public void An_element_of_a_group_the_station_was_not_chosen_for_is_dropped()
    {
        var asked = new Dictionary<string, IReadOnlySet<WeatherMeasureGroup>>
        {
            ["SN18700"] = new HashSet<WeatherMeasureGroup> { WeatherMeasureGroup.Wind },
        };

        var hour = Assert.Single(Parse(asked, Item("SN18700:0", "2026-11-09T01:00:00Z",
            Obs("air_temperature", 4.2, level: 2), Obs("wind_speed", 6.1, level: 10))));

        Assert.Null(hour.AirTemperatureC);
        Assert.Equal(6.1m, hour.WindSpeedMps);
    }

    [Theory]
    [InlineData("air_temperature", 60.1)]
    [InlineData("air_temperature", -90.1)]
    [InlineData("sum(precipitation_amount PT1H)", -0.1)]
    [InlineData("sum(precipitation_amount PT1H)", 500.1)]
    [InlineData("wind_speed", 120.1)]
    [InlineData("max(wind_speed_of_gust PT1H)", -1)]
    public void An_out_of_range_value_is_never_stored(string element, double value)
    {
        Assert.Empty(Parse(Item("SN18700:0", "2026-11-09T01:00:00Z", Obs(element, value))));
    }

    [Fact]
    public void Several_series_for_one_time_pick_the_same_value_whatever_their_order()
    {
        string[] series =
        [
            Obs("air_temperature", 9, level: 10),
            Obs("air_temperature", 8, level: 2, performance: "C"),
            Obs("air_temperature", 7, level: 2, resolution: "PT10M"),
            Obs("air_temperature", 6, level: 2, offset: "PT6H"),
            Obs("air_temperature", 5, level: 2, quality: 2),
            Obs("air_temperature", 4.2, level: 2),
            Obs("air_temperature", 3, level: 2, exposure: "2"),
        ];

        foreach (var order in new[] { series, series.Reverse().ToArray(), series.OrderBy(s => s.Length).ToArray() })
        {
            var hour = Assert.Single(Parse(Item("SN18700:0", "2026-11-09T01:00:00Z", order)));
            Assert.Equal(4.2m, hour.AirTemperatureC);
        }
    }

    [Fact]
    public void The_lowest_sensor_breaks_a_full_tie()
    {
        var a = Item("SN18700:1", "2026-11-09T01:00:00Z", Obs("air_temperature", 5, level: 2));
        var b = Item("SN18700:0", "2026-11-09T01:00:00Z", Obs("air_temperature", 4, level: 2));

        Assert.Equal(4m, Assert.Single(Parse(a, b)).AirTemperatureC);
        Assert.Equal(4m, Assert.Single(Parse(b, a)).AirTemperatureC);
    }

    [Fact]
    public void Two_stations_give_two_rows_for_one_hour()
    {
        var asked = new Dictionary<string, IReadOnlySet<WeatherMeasureGroup>>
        {
            ["SN18700"] = new HashSet<WeatherMeasureGroup> { WeatherMeasureGroup.Temperature },
            ["SN18701"] = new HashSet<WeatherMeasureGroup> { WeatherMeasureGroup.Precipitation },
        };

        var hours = Parse(asked,
            Item("SN18700:0", "2026-11-09T01:00:00Z", Obs("air_temperature", 4, level: 2)),
            Item("SN18701:0", "2026-11-09T01:00:00Z", Obs("sum(precipitation_amount PT1H)", 0.2)));

        Assert.Equal(["SN18700", "SN18701"], hours.Select(h => h.StationId));
        Assert.All(hours, h => Assert.Equal(From, h.HourUtc));
    }

    [Fact]
    public void Candidates_apply_the_daily_rules_and_keep_the_nearest_ten()
    {
        var sources = Enumerable.Range(1, 14).Select(i => $$"""{"id":"SN{{i}}","name":"Station {{i}}","distance":{{i}},"masl":10}""")
            .Append("""{"id":"bad","name":"X","distance":0.5,"masl":10}""")
            .Append("""{"id":"SN500","name":"High","distance":0.2,"masl":900}""");
        using var document = JsonDocument.Parse($$"""{"data":[{{string.Join(',', sources)}}]}""");

        var temperature = FrostHourlySource.Candidates(document.RootElement, WeatherMeasureGroup.Temperature, 20);
        var precipitation = FrostHourlySource.Candidates(document.RootElement, WeatherMeasureGroup.Precipitation, 20);

        // Temperature: the reach is 25 km and the high station fails the height rule; ten kept, nearest first.
        Assert.Equal(Enumerable.Range(1, 10).Select(i => $"SN{i}"), temperature.Select(c => c.Id));
        // Precipitation reaches 15 km and has no height rule.
        Assert.Equal(new[] { "SN500" }.Concat(Enumerable.Range(1, 9).Select(i => $"SN{i}")), precipitation.Select(c => c.Id));
    }

    [Fact]
    public void Only_a_current_hourly_series_of_the_element_qualifies()
    {
        var now = new DateTime(2026, 12, 13, 0, 0, 0, DateTimeKind.Utc);
        using var document = JsonDocument.Parse("""
            {"data":[
              {"sourceId":"SN1:0","elementId":"air_temperature","timeResolution":"PT1H"},
              {"sourceId":"SN2:0","elementId":"air_temperature","timeResolution":"PT1H","validTo":"2026-12-10T00:00:00.000Z"},
              {"sourceId":"SN3:0","elementId":"air_temperature","timeResolution":"PT1H","validTo":"2020-01-01T00:00:00.000Z"},
              {"sourceId":"SN4:0","elementId":"air_temperature","timeResolution":"PT10M"},
              {"sourceId":"SN5:0","elementId":"wind_speed","timeResolution":"PT1H"},
              {"sourceId":"SN6:0","elementId":"air_temperature","timeResolution":"PT1H"}
            ]}
            """);
        var asked = new HashSet<string>(["SN1", "SN2", "SN3", "SN4", "SN5"], StringComparer.Ordinal);

        var found = FrostHourlySource.Available(document.RootElement, asked, "air_temperature", now);

        Assert.Equal(["SN1", "SN2"], found.Order(StringComparer.Ordinal));
    }
}
