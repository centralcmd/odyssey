using System.Globalization;
using Odyssey.Client.Components;
using Odyssey.Dtos.Weather;

namespace Odyssey.Client.Pages.Weather;

/// <summary>
/// The ONE formatter for weather-station text (issue #659 §4; design system · Weather.jsx <c>WX_STATION_FMT</c>): the
/// map pin's name, its popup heading and lines, the Stations tiles and the history's <i>Measured at</i> line. It
/// returns lists of lines (the Stations tile's caption excepted, one line by design). Every station-supplied string passes <see cref="Clean"/> first
/// — the server strips the same characters, and the client does not rely on it — and is rendered as text only.
/// </summary>
internal static class WeatherStationFormat
{
    /// <summary>A Stations tile's marker for a station the map cannot place yet.</summary>
    public const string NotOnMap = "not on the map yet";

    /// <summary>A station-supplied string without control, format, line or paragraph separator characters, trimmed; null when nothing is left.</summary>
    public static string? Clean(string? text)
    {
        if (text is null)
        {
            return null;
        }

        var kept = new System.Text.StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) is not (UnicodeCategory.Control or UnicodeCategory.Format
                or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator))
            {
                kept.Append(c);
            }
        }

        var cleaned = kept.ToString().Trim();
        return cleaned.Length > 0 ? cleaned : null;
    }

    /// <summary>The station's display name, or "MET Norway station SN…" when the catalogue has none.</summary>
    public static string Name(string? name, string? stationId) =>
        Clean(name) ?? $"MET Norway station {Clean(stationId)}";

    /// <summary>Both coordinates present and in range — the only stations that get a pin (§8.1).</summary>
    public static bool HasPosition(decimal? latitude, decimal? longitude) =>
        latitude is { } lat && longitude is { } lng && OdsLocationMap.AreUsable(lat, lng);

    /// <summary>One current station and the measure groups it serves, in group order.</summary>
    public sealed record DistinctStation(WeatherPointStation Station, IReadOnlyList<WeatherMeasureGroup> Groups);

    private static readonly WeatherMeasureGroup[] GroupOrder =
        [WeatherMeasureGroup.Temperature, WeatherMeasureGroup.Precipitation, WeatherMeasureGroup.Wind, WeatherMeasureGroup.Cloud];

    /// <summary>One entry per DISTINCT station id, in group order — a station serving two groups is one entry.</summary>
    public static IReadOnlyList<DistinctStation> Distinct(IReadOnlyList<WeatherPointStation>? stations)
    {
        var distinct = new List<(WeatherPointStation Station, List<WeatherMeasureGroup> Groups)>();
        foreach (var group in GroupOrder)
        {
            foreach (var station in (stations ?? []).Where(s => s.Group == group && s.StationId is not null))
            {
                var hit = distinct.FindIndex(d => d.Station.StationId == station.StationId);
                if (hit >= 0)
                {
                    distinct[hit].Groups.Add(group);
                }
                else
                {
                    distinct.Add((station, [group]));
                }
            }
        }

        return [.. distinct.Select(d => new DistinctStation(d.Station, d.Groups))];
    }

    /// <summary>"temperature and precipitation".</summary>
    public static string Measures(IReadOnlyList<WeatherMeasureGroup> groups)
    {
        var words = groups.Select(g => WeatherMeasures.GroupLabel(g).ToLowerInvariant()).ToList();
        return words.Count < 2 ? string.Concat(words) : $"{string.Join(", ", words[..^1])} and {words[^1]}";
    }

    /// <summary>"Oslo - Blindern station pin, measures temperature and precipitation" — sanitized strings only, for an aria-label.</summary>
    public static string PinName(DistinctStation station) =>
        $"{Name(station.Station.Name, station.Station.StationId)} station pin, measures {Measures(station.Groups)}";

    /// <summary>The popup's lines under its heading, in order; an unknown municipality or height is left out.</summary>
    public static IReadOnlyList<string> PopupLines(DistinctStation station, string pointName)
    {
        var s = station.Station;
        var lines = new List<string> { $"Measures {Measures(station.Groups)}" };
        if (Clean(s.Municipality) is { } municipality)
        {
            lines.Add($"{municipality} municipality");
        }

        if (s.DistanceKm is { } km)
        {
            lines.Add($"{Capitalise(WeatherVisuals.Km(km))} from {pointName}");
        }

        if (s.AltitudeMeters is { } height)
        {
            lines.Add($"{height} m above sea level");
        }

        lines.Add($"MET Norway station {Clean(s.StationId)}");
        return lines;
    }

    /// <summary>The point map's secondary pins: one per distinct station with a usable position.</summary>
    public static IReadOnlyList<OdsMapMarker> Markers(IReadOnlyList<WeatherPointStation>? stations, string pointName) =>
        [.. Distinct(stations)
            .Where(d => HasPosition(d.Station.Latitude, d.Station.Longitude))
            .Select(d => new OdsMapMarker(
                d.Station.StationId!,
                d.Station.Latitude!.Value,
                d.Station.Longitude!.Value,
                PinName(d),
                Name(d.Station.Name, d.Station.StationId),
                PopupLines(d, pointName)))];

    /// <summary>The map's words for station pins: "Re-centre on point and stations".</summary>
    public static readonly OdsMapMarkerNoun Noun = new("station", "stations", "point");

    /// <summary>
    /// A Stations tile's caption, each part with its unit in words: <i>3 km away · Oslo municipality · 94 m above sea
    /// level</i>, plus <i>not on the map yet</i> for a station the catalogue has not positioned. Null when there is
    /// nothing to say, so the tile renders no foot.
    /// </summary>
    public static string? TileCaption(WeatherPointStation s)
    {
        var parts = new List<string>();
        if (s.DistanceKm is { } km)
        {
            parts.Add($"{WeatherVisuals.Km(km)} away");
        }

        if (Clean(s.Municipality) is { } municipality)
        {
            parts.Add($"{municipality} municipality");
        }

        if (s.AltitudeMeters is { } height)
        {
            parts.Add($"{height} m above sea level");
        }

        if (!HasPosition(s.Latitude, s.Longitude))
        {
            parts.Add(NotOnMap);
        }

        return parts.Count > 0 ? string.Join(" · ", parts) : null;
    }

    /// <summary>The history's line for one day and one plotted group (§3.3); <see cref="None"/> when the group had no station that day.</summary>
    public sealed record DayLine(bool None, string Text);

    /// <summary>The per-day lookups, built once per daily response.</summary>
    public sealed class DayStations(IReadOnlyList<WeatherObservedDayStations>? days, IReadOnlyList<WeatherHistoryStation>? stations)
    {
        private readonly Dictionary<DateOnly, WeatherObservedDayStations> byDate =
            (days ?? []).GroupBy(d => d.Date).ToDictionary(g => g.Key, g => g.First());

        private readonly Dictionary<(string, int), WeatherHistoryStation> byKey =
            (stations ?? []).GroupBy(s => (s.StationId, s.SiteVersion)).ToDictionary(g => g.Key, g => g.First());

        /// <summary>
        /// Null when the response names no station for the day (an old backend, or a day missing from the list): no
        /// line at all. Otherwise "Measured at {Station}, {n} km" or "No {group} station that day".
        /// </summary>
        public DayLine? For(DateOnly date, WeatherMeasureGroup group)
        {
            if (!byDate.TryGetValue(date, out var entry))
            {
                return null;
            }

            var id = group switch
            {
                WeatherMeasureGroup.Temperature => entry.TemperatureStationId,
                WeatherMeasureGroup.Precipitation => entry.PrecipitationStationId,
                WeatherMeasureGroup.Wind => entry.WindStationId,
                _ => entry.CloudStationId,
            };
            if (id is null)
            {
                return new DayLine(true, $"No {WeatherMeasures.GroupLabel(group).ToLowerInvariant()} station that day");
            }

            var station = byKey.GetValueOrDefault((id, entry.SiteVersion));
            var name = Name(station?.Name, id);
            return new DayLine(false, station?.DistanceKm is { } km ? $"Measured at {name}, {WeatherVisuals.Km(km)}" : $"Measured at {name}");
        }
    }

    private static string Capitalise(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];
}
