using System.Globalization;
using System.Text.Json.Serialization;
using Odyssey.Dtos.Locations;

namespace Odyssey.Dtos.Weather;

public sealed record CalendarEventWeatherResponse
{
    public WeatherPointRef? Point { get; set; }
    public WeatherStatus Status { get; set; }

    /// <summary>Where the place came from (issue #380 §5.8); omitted when nothing resolved.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WeatherResolvedFrom? ResolvedFrom { get; set; }
    public bool Stale { get; set; }

    /// <summary>The item's place (the survivor of a merge), whatever the status; omitted when the item has none (issue #665 §5.3).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WeatherPlaceRef? Place { get; set; }

    /// <summary>How the place matched a point; present exactly when <see cref="Place"/> is.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WeatherPlaceMatch? PlaceMatch { get; set; }

    /// <summary>Whole kilometres from the place to the point's current site; only when <see cref="ResolvedFrom"/> is <c>Nearest</c>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? DistanceKm { get; set; }

    /// <summary>The effective cutoff; only when <see cref="PlaceMatch"/> is <c>NoneWithinRange</c>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? MaxDistanceKm { get; set; }
    public bool IsAllDay { get; set; }
    public IReadOnlyList<WeatherStep> Steps { get; set; } = [];
    public IReadOnlyList<WeatherDaySummary> Days { get; set; } = [];
    public WeatherAttribution Attribution { get; set; } = WeatherAttribution.MetNorway;
}

public sealed record JournalEntryWeatherResponse
{
    public WeatherPointRef? Point { get; set; }
    public WeatherStatus Status { get; set; }

    /// <summary>Where the place came from (issue #380 §5.8); omitted when nothing resolved.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WeatherResolvedFrom? ResolvedFrom { get; set; }
    public bool Stale { get; set; }

    /// <summary>The item's place (the survivor of a merge), whatever the status; omitted when the item has none (issue #665 §5.3).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WeatherPlaceRef? Place { get; set; }

    /// <summary>How the place matched a point; present exactly when <see cref="Place"/> is.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WeatherPlaceMatch? PlaceMatch { get; set; }

    /// <summary>Whole kilometres from the place to the point's current site; only when <see cref="ResolvedFrom"/> is <c>Nearest</c>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? DistanceKm { get; set; }

    /// <summary>The effective cutoff; only when <see cref="PlaceMatch"/> is <c>NoneWithinRange</c>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? MaxDistanceKm { get; set; }
    public DateOnly? Date { get; set; }
    public WeatherDaySummary? Day { get; set; }
    public WeatherAttribution Attribution { get; set; } = WeatherAttribution.MetNorway;
}

/// <summary>
/// The <c>ids</c> rule of the two event/entry weather batch reads (issue #430 §8), shared by the API and the API
/// client so both agree on what one id is. 1 to <see cref="WeatherRules.BatchMaxIds"/> ids, each in the <c>D</c>
/// format only — so one GUID has one spelling — de-duplicated on the parsed value, first seen wins. A failure has
/// one key, <c>ids</c>, and one fixed message (<see cref="WeatherRules.BatchIdsMessage"/>) that echoes no value.
/// </summary>
public static class WeatherBatchIds
{
    public static bool TryParse(IReadOnlyCollection<string>? ids, out IReadOnlyList<Guid> parsed)
    {
        parsed = [];
        if (ids is null || ids.Count is 0 or > WeatherRules.BatchMaxIds)
        {
            return false;
        }

        var seen = new HashSet<Guid>();
        var list = new List<Guid>(ids.Count);
        foreach (var raw in ids)
        {
            if (!Guid.TryParseExact(raw, "D", out var id))
            {
                return false;
            }

            if (seen.Add(id))
            {
                list.Add(id);
            }
        }

        parsed = list;
        return true;
    }
}

/// <summary>Which kind of window a calendar event's weather summary describes (issue #430 §5.3).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<WeatherSummaryBasis>))]
public enum WeatherSummaryBasis
{
    Hourly = 1,
    Daily = 2,
}

/// <summary>
/// The compact weather of one calendar event, as an agenda row shows it (issue #430 §5.3). Timed events: the
/// non-overlapping hourly rows over the event's window. All-day events: the event's first day, the measured half
/// when present. Null on the item unless its status is <c>Ok</c>.
/// </summary>
public sealed record WeatherEventSummary
{
    public WeatherSummaryBasis Basis { get; set; }
    public string? SymbolCode { get; set; }
    public decimal? MinTempC { get; set; }
    public decimal? MaxTempC { get; set; }
    public decimal? PrecipitationMm { get; set; }

    /// <summary>The hours the summed precipitation spans; null for an all-day summary.</summary>
    public int? PrecipitationHours { get; set; }
    public DateTime? IssuedAtUtc { get; set; }
    public bool Measured { get; set; }
}

/// <summary>One item of the journal batch: the single read's shape without attribution, keyed by the entry.</summary>
public sealed record JournalEntryWeatherItem
{
    public Guid JournalEntryId { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WeatherPointRef? Point { get; set; }
    public WeatherStatus Status { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WeatherResolvedFrom? ResolvedFrom { get; set; }
    public bool Stale { get; set; }

    /// <summary>The item's place (the survivor of a merge), whatever the status; omitted when the item has none (issue #665 §5.3).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WeatherPlaceRef? Place { get; set; }

    /// <summary>How the place matched a point; present exactly when <see cref="Place"/> is.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WeatherPlaceMatch? PlaceMatch { get; set; }

    /// <summary>Whole kilometres from the place to the point's current site; only when <see cref="ResolvedFrom"/> is <c>Nearest</c>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? DistanceKm { get; set; }

    /// <summary>The effective cutoff; only when <see cref="PlaceMatch"/> is <c>NoneWithinRange</c>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? MaxDistanceKm { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateOnly? Date { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WeatherDaySummary? Day { get; set; }
}

/// <summary><c>GET /api/journal-entries/weather?ids=…</c> (issue #430 §5.2).</summary>
public sealed record JournalEntryWeatherBatch
{
    public IReadOnlyList<JournalEntryWeatherItem> Items { get; set; } = [];
    public WeatherAttribution Attribution { get; set; } = WeatherAttribution.MetNorway;
}

/// <summary>One item of the calendar batch (issue #430 §5.3).</summary>
public sealed record CalendarEventWeatherItem
{
    public Guid CalendarEventId { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WeatherPointRef? Point { get; set; }
    public WeatherStatus Status { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WeatherResolvedFrom? ResolvedFrom { get; set; }
    public bool Stale { get; set; }
    public bool IsAllDay { get; set; }

    /// <summary>The item's place (the survivor of a merge), whatever the status; omitted when the item has none (issue #665 §5.3).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WeatherPlaceRef? Place { get; set; }

    /// <summary>How the place matched a point; present exactly when <see cref="Place"/> is.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WeatherPlaceMatch? PlaceMatch { get; set; }

    /// <summary>Whole kilometres from the place to the point's current site; only when <see cref="ResolvedFrom"/> is <c>Nearest</c>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? DistanceKm { get; set; }

    /// <summary>The effective cutoff; only when <see cref="PlaceMatch"/> is <c>NoneWithinRange</c>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? MaxDistanceKm { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WeatherEventSummary? Summary { get; set; }
}

/// <summary><c>GET /api/calendar-events/weather?ids=…</c> (issue #430 §5.3).</summary>
public sealed record CalendarEventWeatherBatch
{
    public IReadOnlyList<CalendarEventWeatherItem> Items { get; set; } = [];
    public WeatherAttribution Attribution { get; set; } = WeatherAttribution.MetNorway;
}
