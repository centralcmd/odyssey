using Bunit;
using Odyssey.Client.Components;
using Odyssey.Client.Pages.Weather;
using Odyssey.Dtos.Weather;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// The weather point's stations (issue #659 §3.2, §4, §8): the one station formatter, the map's station pins it
/// builds, and the Stations section after the map. The history's Measured at line is in
/// <see cref="WeatherHistorySectionTests"/>; the map's handling of the pins in <see cref="LocationMapTests"/>.
/// </summary>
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

    // ── The Stations section ────────────────────────────────────────────────────────────────────

    [Fact]
    public void The_section_is_one_tile_per_group_in_group_order()
    {
        using var ctx = new BunitContext();

        var section = ctx.Render<WeatherPointStationsSection>(p => p
            .Add(c => c.Stations,
            [
                Station(WeatherMeasureGroup.Wind, id: null, name: null, km: null),
                Station(WeatherMeasureGroup.Temperature),
                Station(WeatherMeasureGroup.Precipitation, "SN18950", "Oslo - Hovin", lat: null, municipality: null, km: 2, height: null),
                Station(WeatherMeasureGroup.Cloud),
            ]));

        Assert.Contains("Stations", section.Find(".wx-section").TextContent);
        var tiles = section.FindAll(".wx-station-tiles .odc-infotile");
        Assert.Equal(["Temperature", "Precipitation", "Wind", "Cloud cover"], tiles.Select(t => t.QuerySelector(".odc-infotile-k")!.TextContent.Trim()));
        Assert.Equal("Oslo - Blindern", tiles[0].QuerySelector(".odc-infotile-v bdi")!.TextContent);
        Assert.Equal("3 km away · Oslo municipality · 94 m above sea level", tiles[0].QuerySelector(".odc-infotile-foot")!.TextContent.Trim());
        // No position: listed, and said not to be on the map.
        Assert.Equal("2 km away · not on the map yet", tiles[1].QuerySelector(".odc-infotile-foot")!.TextContent.Trim());
        // A group with no station reads so, muted, with the reach searched.
        Assert.Equal("No station", tiles[2].QuerySelector(".odc-infotile-v")!.TextContent.Trim());
        Assert.Equal("none within 25 km", tiles[2].QuerySelector(".odc-infotile-foot")!.TextContent.Trim());
        Assert.Contains("tone-muted", tiles[2].ClassName);
        // The meta counts distinct stations: Blindern measures temperature and cloud.
        Assert.Contains("2 stations", section.Markup);
    }

    [Fact]
    public void A_markup_station_name_is_text()
    {
        using var ctx = new BunitContext();

        var section = ctx.Render<WeatherPointStationsSection>(p => p
            .Add(c => c.Stations, [Station(WeatherMeasureGroup.Temperature, name: "<img src=x onerror=alert(1)>")]));

        Assert.Empty(section.FindAll("img"));
        Assert.Equal("<img src=x onerror=alert(1)>", section.Find(".odc-infotile-v bdi").TextContent);
        Assert.Contains("1 station", section.Markup);
    }

    [Fact]
    public void With_no_group_looked_up_the_section_is_omitted()
    {
        using var ctx = new BunitContext();

        var section = ctx.Render<WeatherPointStationsSection>(p => p.Add(c => c.Stations, []));

        Assert.Equal("", section.Markup.Trim());
    }

    [Fact]
    public void The_caption_joins_what_is_known_and_is_null_with_nothing()
    {
        Assert.Equal("3 km away · Oslo municipality · 94 m above sea level", WeatherStationFormat.TileCaption(Station(WeatherMeasureGroup.Wind)));
        Assert.Null(WeatherStationFormat.TileCaption(Station(WeatherMeasureGroup.Wind, municipality: null, km: null, height: null)));
    }
}
