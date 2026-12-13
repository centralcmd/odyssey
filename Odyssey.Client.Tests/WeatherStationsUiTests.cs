using Bunit;
using Odyssey.Client.Components;
using Odyssey.Client.Pages.Weather;
using Odyssey.Dtos.Weather;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// The weather point's stations (issue #659 §3.2, §4, §8): the one station formatter, the map's station pins it
/// builds, and the Stations list under the map. The history's Measured at line is in
/// <see cref="WeatherHistorySectionTests"/>; the map's handling of the pins in <see cref="LocationMapTests"/>.
/// </summary>
[Trait("Category", "SourceLint")]
public class WeatherStationsUiTests
{
    private static WeatherPointStation Station(
        WeatherMeasureGroup group,
        string? id = "SN18700",
        string? name = "Oslo - Blindern",
        decimal? lat = 59.9423m,
        decimal? lng = 10.72m,
        string? municipality = "Oslo",
        int? km = 3,
        int? height = 94) => new()
        {
            Group = group,
            StationId = id,
            Name = name,
            Latitude = lat,
            Longitude = lng,
            Municipality = municipality,
            DistanceKm = km,
            AltitudeMeters = height,
            MaxDistanceKm = 25,
        };

    // ── The formatter ───────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("Oslo\u202E - Blindern", "Oslo - Blindern")]
    [InlineData("  Oslo\u2028 - Blindern\r\n ", "Oslo - Blindern")]
    [InlineData("\u200B\u200F", null)]
    [InlineData("   ", null)]
    [InlineData(null, null)]
    public void Clean_strips_control_format_and_separator_characters(string? raw, string? expected)
    {
        Assert.Equal(expected, WeatherStationFormat.Clean(raw));
    }

    [Fact]
    public void A_station_without_a_name_is_named_by_its_id()
    {
        Assert.Equal("MET Norway station SN18700", WeatherStationFormat.Name(null, "SN18700"));
        Assert.Equal("MET Norway station SN18700", WeatherStationFormat.Name("\u202E ", "SN18700"));
        Assert.Equal("Oslo - Blindern", WeatherStationFormat.Name("Oslo - Blindern", "SN18700"));
    }

    [Fact]
    public void A_station_serving_two_groups_is_one_pin_naming_both()
    {
        var markers = WeatherStationFormat.Markers(
            [Station(WeatherMeasureGroup.Wind), Station(WeatherMeasureGroup.Temperature), Station(WeatherMeasureGroup.Precipitation, "SN18950", "Oslo - Hovin", 59.92m, 10.80m, km: 2, height: null, municipality: null)],
            "Cabin point");

        Assert.Equal(["SN18700", "SN18950"], markers.Select(m => m.Id));
        var blindern = markers[0];
        Assert.Equal("Oslo - Blindern station pin, measures temperature and wind", blindern.PinName);
        Assert.Equal("Oslo - Blindern", blindern.Heading);
        Assert.Equal(
            ["Measures temperature and wind", "Oslo municipality", "3 km from Cabin point", "94 m above sea level", "MET Norway station SN18700"],
            blindern.Lines);
        // An unknown municipality and height are left out, not shown as blanks.
        Assert.Equal(["Measures precipitation", "2 km from Cabin point", "MET Norway station SN18950"], markers[1].Lines);
    }

    [Fact]
    public void A_cloud_station_is_pinned_and_named_last_in_group_order()
    {
        var markers = WeatherStationFormat.Markers(
            [Station(WeatherMeasureGroup.Cloud), Station(WeatherMeasureGroup.Temperature)], "Cabin point");

        Assert.Equal("Oslo - Blindern station pin, measures temperature and cloud cover", Assert.Single(markers).PinName);
    }

    [Fact]
    public void Four_groups_with_four_stations_give_four_pins_and_the_map_keeps_them_all()
    {
        var markers = WeatherStationFormat.Markers(
            [
                Station(WeatherMeasureGroup.Temperature, "SN1", lat: 59.90m, lng: 10.70m),
                Station(WeatherMeasureGroup.Precipitation, "SN2", lat: 59.91m, lng: 10.71m),
                Station(WeatherMeasureGroup.Wind, "SN3", lat: 59.92m, lng: 10.72m),
                Station(WeatherMeasureGroup.Cloud, "SN4", lat: 59.93m, lng: 10.73m),
            ],
            "Cabin point");

        Assert.Equal(["SN1", "SN2", "SN3", "SN4"], markers.Select(m => m.Id));
        Assert.Equal(4, OdsLocationMap.ValidMarkers(markers, 59.92m, 10.72m).Count);
    }

    [Fact]
    public void Three_groups_join_with_commas_and_a_final_and()
    {
        Assert.Equal(
            "temperature, precipitation and wind",
            WeatherStationFormat.Measures([WeatherMeasureGroup.Temperature, WeatherMeasureGroup.Precipitation, WeatherMeasureGroup.Wind]));
    }

    [Fact]
    public void A_station_without_a_usable_position_gets_no_pin()
    {
        var markers = WeatherStationFormat.Markers(
            [
                Station(WeatherMeasureGroup.Temperature, lat: null),
                Station(WeatherMeasureGroup.Precipitation, "SN2", lng: null),
                Station(WeatherMeasureGroup.Wind, "SN3", lat: 91m),
            ],
            "Cabin point");

        Assert.Empty(markers);
        Assert.Empty(WeatherStationFormat.Markers(null, "Cabin point"));
        Assert.Empty(WeatherStationFormat.Markers([Station(WeatherMeasureGroup.Wind, id: null)], "Cabin point"));
    }

    [Fact]
    public void The_pin_texts_are_sanitized()
    {
        var marker = Assert.Single(WeatherStationFormat.Markers(
            [Station(WeatherMeasureGroup.Temperature, name: "Evil\u202E<b>x</b>", municipality: "Ås\u0007")], "Cabin point"));

        Assert.Equal("Evil<b>x</b>", marker.Heading);
        Assert.StartsWith("Evil<b>x</b> station pin", marker.PinName);
        Assert.Contains("Ås municipality", marker.Lines);
    }

    [Fact]
    public void The_noun_reads_point_and_stations()
    {
        Assert.Equal(new OdsMapMarkerNoun("station", "stations", "point"), WeatherStationFormat.Noun);
    }

    // ── The Stations list ───────────────────────────────────────────────────────────────────────

    [Fact]
    public void The_list_is_a_heading_and_a_description_list_in_group_order()
    {
        using var ctx = new BunitContext();

        var list = ctx.Render<WeatherStationList>(p => p
            .Add(c => c.PointName, "Cabin point")
            .Add(c => c.Stations,
            [
                Station(WeatherMeasureGroup.Wind, id: null, name: null, km: null),
                Station(WeatherMeasureGroup.Temperature),
                Station(WeatherMeasureGroup.Precipitation, "SN18950", "Oslo - Hovin", lat: null, municipality: null, km: 2, height: null),
            ]));

        Assert.Equal("Stations", list.Find("h4.wx-stations-h").TextContent);
        Assert.Equal(["Temperature", "Precipitation", "Wind"], list.FindAll("dl.wx-stations-dl > div.wx-stations-row > dt").Select(d => d.TextContent));
        var dds = list.FindAll("dd");
        Assert.Equal(
            ["Oslo - Blindern", "Oslo municipality", "3 km from Cabin point", "94 m above sea level"],
            dds[0].QuerySelectorAll("bdi").Select(b => b.TextContent));
        // The dots are for the eye; a screen reader hears commas.
        Assert.All(dds[0].QuerySelectorAll(".wx-stations-sep"), sep => Assert.Equal("true", sep.GetAttribute("aria-hidden")));
        Assert.Equal(3, dds[0].QuerySelectorAll(".sr-only").Length);
        // No position: listed, and said not to be on the map.
        var hovin = dds[1].QuerySelectorAll("bdi");
        Assert.Equal(["Oslo - Hovin", "2 km from Cabin point", "not on the map yet"], hovin.Select(b => b.TextContent));
        Assert.Contains("wx-muted", hovin[^1].ClassName);
        Assert.Equal("No station within 25 km", dds[2].TextContent.Trim());
    }

    [Fact]
    public void A_markup_station_name_is_text()
    {
        using var ctx = new BunitContext();

        var list = ctx.Render<WeatherStationList>(p => p
            .Add(c => c.PointName, "Cabin point")
            .Add(c => c.Stations, [Station(WeatherMeasureGroup.Temperature, name: "<img src=x onerror=alert(1)>")]));

        Assert.Empty(list.FindAll("img"));
        Assert.Equal("<img src=x onerror=alert(1)>", list.Find("dd bdi").TextContent);
    }

    [Fact]
    public void With_no_group_looked_up_the_block_is_omitted()
    {
        using var ctx = new BunitContext();

        var list = ctx.Render<WeatherStationList>(p => p.Add(c => c.PointName, "Cabin point").Add(c => c.Stations, []));

        Assert.Equal("", list.Markup.Trim());
    }

    /// <summary>Issue #659 §5: below 360 px the list stacks, the value under its group.</summary>
    [Fact]
    public void The_list_stacks_below_360_px()
    {
        var css = File.ReadAllText(Path.Combine(ClientSource.Root, "wwwroot", "css", "weather.css"));

        Assert.Matches(@"@media \(max-width: 359\.98px\) \{\s*\.wx-stations-dl \{ grid-template-columns: 1fr;", css);
    }
}
