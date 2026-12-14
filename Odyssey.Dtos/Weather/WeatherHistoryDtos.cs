using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace Odyssey.Dtos.Weather;

// ODY0003: these positional records predate the rule (issue #719); none is form-bound.
#pragma warning disable ODY0003

/// <summary>
/// The period a <c>GET /api/weather/history</c> entry covers (issue #710 §8.1). Not <c>[Flags]</c>: the explicit
/// power-of-two values make every comma combination MVC's enum binding ORs together (<c>Day,Week</c> = 3,
/// <c>Day,Month</c> = 5, …) an undefined value that <c>[EnumDataType]</c> rejects, where consecutive values would let
/// <c>Day,Week</c> bind silently as <c>Month</c>. Serialized by name.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<WeatherHistoryResolution>))]
public enum WeatherHistoryResolution
{
    Day = 1,

    /// <summary>An ISO week, Monday to Sunday.</summary>
    Week = 2,
    Month = 4,
    Year = 8,

    /// <summary>
    /// One UTC hour, shown in the point's local time. The air-quality store and the hourly observation store (issue #724)
    /// hold hours, so only their measures have a value at this resolution (<see cref="WeatherHistoryMeasureRule.HourRule"/>
    /// is non-null); each stored hour is its own period, stamped with <see cref="WeatherHistoryPeriod.At"/>.
    /// </summary>
    Hour = 16,
}

/// <summary>
/// What a history measure is (issue #710 §7.5): measured by Frost, computed by MET's Sunrise API, or MET's
/// air-quality model forecast. A past air-quality hour is the last forecast issued for it, never a measurement.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<WeatherHistoryBasis>))]
public enum WeatherHistoryBasis
{
    Observed = 1,
    Astronomical = 2,
    Forecast = 3,
}

/// <summary>How a history measure folds values (issue #710 §8.4): hours into a day, or days into a period.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<WeatherHistoryAggregate>))]
public enum WeatherHistoryAggregate
{
    Mean = 1,
    Max = 2,
    Min = 3,
    Sum = 4,

    /// <summary>Only at <see cref="WeatherHistoryResolution.Day"/>; <c>null</c> at every other resolution.</summary>
    DayOnly = 5,
}

/// <summary>
/// One measure of the history read (issue #710 §8.4): the response field it fills, its basis, how a store's hours
/// make the hour or day value, how the period's daily values fold, and the decimals the result is rounded to — once,
/// at the end, away from zero. <see cref="HourRule"/> is non-null exactly for the measures that exist at
/// <see cref="WeatherHistoryResolution.Hour"/>: air quality, and the measured temperature, precipitation and wind
/// (issue #724: the hour's own value). The daily observed values never derive from hours.
/// </summary>
public sealed record WeatherHistoryMeasureRule(
    string Field,
    WeatherHistoryBasis Basis,
    WeatherHistoryAggregate? HourRule,
    WeatherHistoryAggregate PeriodRule,
    int Decimals);

/// <summary>
/// The 22 measures of the history read and their rules (issue #710 §8.4), declared once: the server folds by them and
/// the client names them. <see cref="All"/> is indexed by the constants below.
/// </summary>
public static class WeatherHistoryMeasures
{
    public const int MeanTempC = 0;
    public const int MaxTempC = 1;
    public const int MinTempC = 2;
    public const int PrecipitationMm = 3;
    public const int MeanWindSpeedMps = 4;
    public const int MaxWindGustMps = 5;
    public const int SunriseMinutes = 6;
    public const int SunsetMinutes = 7;
    public const int SolarNoonMinutes = 8;
    public const int DaylightMinutes = 9;
    public const int MoonriseMinutes = 10;
    public const int MoonsetMinutes = 11;
    public const int MoonIlluminationPct = 12;
    public const int Aqi = 13;
    public const int AqiNo2 = 14;
    public const int AqiPm10 = 15;
    public const int AqiPm25 = 16;
    public const int AqiO3 = 17;
    public const int No2UgM3 = 18;
    public const int Pm10UgM3 = 19;
    public const int Pm25UgM3 = 20;
    public const int O3UgM3 = 21;

    /// <summary>The first index of each store's block, and the block ends.</summary>
    public const int ObservedFirst = MeanTempC;
    public const int SunFirst = SunriseMinutes;
    public const int MoonFirst = MoonriseMinutes;
    public const int AirQualityFirst = Aqi;
    public const int Count = 22;

    public static IReadOnlyList<WeatherHistoryMeasureRule> All { get; } =
    [
        new(nameof(WeatherHistoryPeriod.MeanTempC), WeatherHistoryBasis.Observed, WeatherHistoryAggregate.Mean, WeatherHistoryAggregate.Mean, 1),
        new(nameof(WeatherHistoryPeriod.MaxTempC), WeatherHistoryBasis.Observed, null, WeatherHistoryAggregate.Max, 1),
        new(nameof(WeatherHistoryPeriod.MinTempC), WeatherHistoryBasis.Observed, null, WeatherHistoryAggregate.Min, 1),
        new(nameof(WeatherHistoryPeriod.PrecipitationMm), WeatherHistoryBasis.Observed, WeatherHistoryAggregate.Sum, WeatherHistoryAggregate.Sum, 1),
        new(nameof(WeatherHistoryPeriod.MeanWindSpeedMps), WeatherHistoryBasis.Observed, WeatherHistoryAggregate.Mean, WeatherHistoryAggregate.Mean, 1),
        new(nameof(WeatherHistoryPeriod.MaxWindGustMps), WeatherHistoryBasis.Observed, WeatherHistoryAggregate.Max, WeatherHistoryAggregate.Max, 1),
        new(nameof(WeatherHistoryPeriod.SunriseMinutes), WeatherHistoryBasis.Astronomical, null, WeatherHistoryAggregate.Mean, 0),
        new(nameof(WeatherHistoryPeriod.SunsetMinutes), WeatherHistoryBasis.Astronomical, null, WeatherHistoryAggregate.Mean, 0),
        new(nameof(WeatherHistoryPeriod.SolarNoonMinutes), WeatherHistoryBasis.Astronomical, null, WeatherHistoryAggregate.Mean, 0),
        new(nameof(WeatherHistoryPeriod.DaylightMinutes), WeatherHistoryBasis.Astronomical, null, WeatherHistoryAggregate.Mean, 0),
        new(nameof(WeatherHistoryPeriod.MoonriseMinutes), WeatherHistoryBasis.Astronomical, null, WeatherHistoryAggregate.DayOnly, 0),
        new(nameof(WeatherHistoryPeriod.MoonsetMinutes), WeatherHistoryBasis.Astronomical, null, WeatherHistoryAggregate.DayOnly, 0),
        new(nameof(WeatherHistoryPeriod.MoonIlluminationPct), WeatherHistoryBasis.Astronomical, null, WeatherHistoryAggregate.Mean, 1),
        new(nameof(WeatherHistoryPeriod.Aqi), WeatherHistoryBasis.Forecast, WeatherHistoryAggregate.Max, WeatherHistoryAggregate.Mean, 2),
        new(nameof(WeatherHistoryPeriod.AqiNo2), WeatherHistoryBasis.Forecast, WeatherHistoryAggregate.Max, WeatherHistoryAggregate.Mean, 2),
        new(nameof(WeatherHistoryPeriod.AqiPm10), WeatherHistoryBasis.Forecast, WeatherHistoryAggregate.Max, WeatherHistoryAggregate.Mean, 2),
        new(nameof(WeatherHistoryPeriod.AqiPm25), WeatherHistoryBasis.Forecast, WeatherHistoryAggregate.Max, WeatherHistoryAggregate.Mean, 2),
        new(nameof(WeatherHistoryPeriod.AqiO3), WeatherHistoryBasis.Forecast, WeatherHistoryAggregate.Max, WeatherHistoryAggregate.Mean, 2),
        new(nameof(WeatherHistoryPeriod.No2UgM3), WeatherHistoryBasis.Forecast, WeatherHistoryAggregate.Mean, WeatherHistoryAggregate.Mean, 1),
        new(nameof(WeatherHistoryPeriod.Pm10UgM3), WeatherHistoryBasis.Forecast, WeatherHistoryAggregate.Mean, WeatherHistoryAggregate.Mean, 1),
        new(nameof(WeatherHistoryPeriod.Pm25UgM3), WeatherHistoryBasis.Forecast, WeatherHistoryAggregate.Mean, WeatherHistoryAggregate.Mean, 1),
        new(nameof(WeatherHistoryPeriod.O3UgM3), WeatherHistoryBasis.Forecast, WeatherHistoryAggregate.Mean, WeatherHistoryAggregate.Mean, 1),
    ];
}

/// <summary>
/// <c>GET /api/weather/history</c> (issue #710 §8.1). Deliberately no maximum span and no period cap (§7.9), at
/// <see cref="WeatherHistoryResolution.Hour"/> too: the work is bounded by what is stored, not by the range asked for.
/// </summary>
public sealed class WeatherHistoryQuery : IValidatableObject
{
    public Guid? WeatherPointId { get; set; }

    [Required]
    public DateOnly? From { get; set; }

    [Required]
    public DateOnly? To { get; set; }

    [Required]
    [EnumDataType(typeof(WeatherHistoryResolution))]
    public WeatherHistoryResolution? Resolution { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (From is { } from && To is { } to && to < from)
        {
            yield return new ValidationResult("to must not be before from.", [nameof(To)]);
        }
    }
}

/// <summary>
/// One period of the history read (issue #710 §8.5). <see cref="Start"/> and <see cref="End"/> are the calendar
/// period's, clamped at the calendar's ends; <see cref="Partial"/> is true only when the requested range cuts it. A
/// measure with no value on any of the period's days is null, never 0. Clock times are signed minutes from the local
/// midnight that starts the stored day, unwrapped (a sunset after 24:00 is ≥ 1440). At
/// <see cref="WeatherHistoryResolution.Hour"/> a period is one stored hour of either hourly store (air quality, measured hours): <see cref="Start"/> and
/// <see cref="End"/> are its point-local date and <see cref="At"/> its start.
/// </summary>
public sealed record WeatherHistoryPeriod
{
    public DateOnly Start { get; set; }
    public DateOnly End { get; set; }
    public bool Partial { get; set; }

    /// <summary>
    /// Only at <see cref="WeatherHistoryResolution.Hour"/>: the hour's start, in the zone of the site that owns it, with
    /// its offset — so the two 02:00 hours of a daylight-saving fall-back stay distinct. Omitted at every other resolution.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? At { get; set; }

    public int ObservedDays { get; set; }

    /// <summary>At <see cref="WeatherHistoryResolution.Hour"/>: 1 when the hour has a measured value; 0 at every other resolution.</summary>
    public int ObservedHours { get; set; }

    public int SunDays { get; set; }
    public int MoonDays { get; set; }
    public int AirQualityDays { get; set; }
    public int AirQualityHours { get; set; }

    public decimal? MeanTempC { get; set; }
    public decimal? MaxTempC { get; set; }
    public decimal? MinTempC { get; set; }
    public decimal? PrecipitationMm { get; set; }
    public decimal? MeanWindSpeedMps { get; set; }
    public decimal? MaxWindGustMps { get; set; }

    public int? SunriseMinutes { get; set; }
    public int? SunsetMinutes { get; set; }
    public int? SolarNoonMinutes { get; set; }
    public int? DaylightMinutes { get; set; }

    public int? MoonriseMinutes { get; set; }
    public int? MoonsetMinutes { get; set; }
    public decimal? MoonIlluminationPct { get; set; }

    public decimal? Aqi { get; set; }
    public decimal? AqiNo2 { get; set; }
    public decimal? AqiPm10 { get; set; }
    public decimal? AqiPm25 { get; set; }
    public decimal? AqiO3 { get; set; }
    public decimal? No2UgM3 { get; set; }
    public decimal? Pm10UgM3 { get; set; }
    public decimal? Pm25UgM3 { get; set; }
    public decimal? O3UgM3 { get; set; }
}

/// <summary>
/// <c>GET /api/weather/history</c> (issue #710 §5): one weather point's stored history folded into periods.
/// <see cref="Status"/> is <c>Ok</c> (at least one period), <c>NoData</c> or <c>NoPlace</c> — never a fetch status,
/// since this read never fetches.
/// </summary>
public sealed record WeatherHistoryResponse
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WeatherPointRef? Point { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WeatherResolvedFrom? ResolvedFrom { get; set; }

    public WeatherStatus Status { get; set; }
    public WeatherHistoryResolution Resolution { get; set; }
    public DateOnly From { get; set; }
    public DateOnly To { get; set; }

    /// <summary>Always <c>Forecast</c>: the air-quality fields are MET's model forecast, never a measurement (§7.5).</summary>
    public WeatherHistoryBasis AirQualityBasis { get; set; } = WeatherHistoryBasis.Forecast;

    /// <summary>Ascending by start; only periods with a stored day of any store. Empty, never null.</summary>
    public IReadOnlyList<WeatherHistoryPeriod> Periods { get; set; } = [];

    /// <summary>The daily read's block, byte for byte; null with <c>NoPlace</c> or once the point's purge has started.</summary>
    public WeatherHistoryBounds? History { get; set; }
}
