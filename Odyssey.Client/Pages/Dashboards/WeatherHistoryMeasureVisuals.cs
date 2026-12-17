using System.Globalization;
using Odyssey.Client.Components;
using Odyssey.Dtos.Weather;

namespace Odyssey.Client.Pages.Dashboards;

/// <summary>Which store a weather-history measure comes from (issue #710 §7.5), for the ⓘ's source lines.</summary>
public enum WeatherHistoryStore
{
    Observed,
    Sun,
    Moon,
    AirQuality,
}

/// <summary>
/// One axis of the weather-history card: a unit the chart can draw alone, its tick and value formats, and the table's
/// view of it (the unit in the column header, the number alone in the cell) — DS Dashboard.jsx WXH_GROUPS / WXH_TABLE.
/// </summary>
public sealed record WeatherHistoryGroup(
    string Key,
    string AxisUnit,
    Func<decimal, string> Axis,
    Func<decimal, string> Format,
    string? TableUnit,
    Func<decimal, string> TableFormat);

/// <summary>
/// One measure of the card: the server's measure (<see cref="WeatherHistoryMeasures"/>, by index), its label, axis
/// group, store, the station group an observed measure needs, how a coarser period folds its days (the ⓘ's words), and
/// its value in a period. Clock times and daylight come as minutes and are drawn in hours, so the axis ticks fall on
/// whole hours.
/// </summary>
public sealed record WeatherHistoryMeasure(
    int Index,
    string Label,
    WeatherHistoryGroup Group,
    WeatherHistoryStore Store,
    WeatherMeasureGroup? Station,
    string? Rule,
    Func<WeatherHistoryPeriod, decimal?> Value,
    string? HourLabel = null)
{
    /// <summary>
    /// The series key: the response field, so a kept pick names the server's own declaration — or, for a measure the
    /// card composes from several fields (<see cref="WeatherHistoryMeasureVisuals.TemperatureRangeKey"/>), its own key.
    /// </summary>
    public string Key => OwnKey ?? WeatherHistoryMeasures.All[Index].Field;

    /// <summary>The key of a measure composed on the client; null names the server field at <see cref="Index"/>.</summary>
    public string? OwnKey { get; init; }

    /// <summary>The bottom of a banded measure's range in a period (the low); null for a plain line.</summary>
    public Func<WeatherHistoryPeriod, decimal?>? Low { get; init; }

    /// <summary>The top of a banded measure's range (the high).</summary>
    public Func<WeatherHistoryPeriod, decimal?>? High { get; init; }

    /// <summary>Drawn as a band from <see cref="Low"/> to <see cref="High"/> with the value as the line through it.</summary>
    public bool Banded => Low is not null && High is not null;

    /// <summary>The label at a resolution: at Hourly a measured mean is the hour's own value (issue #724), so it drops "Mean".</summary>
    public string LabelAt(bool hourly) => hourly && HourLabel is { } hour ? hour : Label;
}

/// <summary>The weather-history card's measures and their formats (DS Dashboard.jsx WXH_MEASURES; docs/components-weather.md).</summary>
public static class WeatherHistoryMeasureVisuals
{
    private static string One(decimal v) => v.ToString("0.0", CultureInfo.InvariantCulture);

    private static string Whole(decimal v) => Math.Round(v, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture);

    private static string Tick(decimal v, string format) => v.ToString(format, CultureInfo.InvariantCulture);

    /// <summary>
    /// A clock time given in hours from the stored day's local midnight: "07:42". The server never wraps a time that
    /// falls outside the day (a midsummer sunset after 24:00), so it is written as its clock time with a +1 d / −1 d mark.
    /// </summary>
    public static string Clock(decimal hours)
    {
        var minutes = (int)Math.Round(hours * 60, MidpointRounding.AwayFromZero);
        var days = (int)Math.Floor(minutes / 1440d);
        var inDay = minutes - days * 1440;
        var text = $"{inDay / 60:00}:{inDay % 60:00}";
        return days > 0 ? $"{text} +{days} d" : days < 0 ? $"{text} −{-days} d" : text;
    }

    /// <summary>A length of time given in hours: "7 h 12 min".</summary>
    public static string Duration(decimal hours)
    {
        var minutes = (int)Math.Round(hours * 60, MidpointRounding.AwayFromZero);
        return $"{minutes / 60} h {minutes % 60:00} min";
    }

    public static readonly WeatherHistoryGroup Celsius = new("c", "°C", v => Tick(v, "#,##0.#"), v => $"{One(v)} °C", "°C", One);
    public static readonly WeatherHistoryGroup Millimetres = new("mm", "mm", v => Tick(v, "#,##0.#"), v => $"{One(v)} mm", "mm", One);
    public static readonly WeatherHistoryGroup MetresPerSecond = new("ms", "m/s", v => Tick(v, "#,##0.#"), v => $"{One(v)} m/s", "m/s", One);
    public static readonly WeatherHistoryGroup ClockTime = new("clock", "local time", Clock, Clock, "local time", Clock);
    public static readonly WeatherHistoryGroup Hours = new("hours", "h", v => Tick(v, "#,##0.#"), Duration, null, Duration);
    public static readonly WeatherHistoryGroup Percent = new("pct", "%", v => Tick(v, "#,##0"), v => $"{Whole(v)} %", "%", Whole);
    public static readonly WeatherHistoryGroup AqiIndex = new("aqi", "AQI", v => Tick(v, "#,##0.#"), One, null, One);
    public static readonly WeatherHistoryGroup Concentration = new("ugm3", "µg/m³", v => Tick(v, "#,##0"), v => $"{Whole(v)} µg/m³", "µg/m³", Whole);

    private static decimal? InHours(int? minutes) => minutes is { } m ? m / 60m : null;

    /// <summary>
    /// The key of Temperature range: the mean as the line through a band from the low to the high, as the weather point
    /// page draws it. Composed here from three server fields, so it is the card's own key, not a response field.
    /// </summary>
    public const string TemperatureRangeKey = "temperatureRange";

    /// <summary>Every measure, in the card's fixed order: temperature, precipitation, wind, sun, moon, air quality.</summary>
    public static readonly IReadOnlyList<WeatherHistoryMeasure> All =
    [
        new(WeatherHistoryMeasures.MeanTempC, "Mean temperature", Celsius, WeatherHistoryStore.Observed, WeatherMeasureGroup.Temperature, "mean", p => p.MeanTempC, "Temperature"),
        new(WeatherHistoryMeasures.MaxTempC, "High", Celsius, WeatherHistoryStore.Observed, WeatherMeasureGroup.Temperature, "highest", p => p.MaxTempC),
        new(WeatherHistoryMeasures.MinTempC, "Low", Celsius, WeatherHistoryStore.Observed, WeatherMeasureGroup.Temperature, "lowest", p => p.MinTempC),
        new(WeatherHistoryMeasures.MeanTempC, "Temperature range", Celsius, WeatherHistoryStore.Observed, WeatherMeasureGroup.Temperature, "mean within the lowest and highest", p => p.MeanTempC)
        {
            OwnKey = TemperatureRangeKey,
            Low = p => p.MinTempC,
            High = p => p.MaxTempC,
        },
        new(WeatherHistoryMeasures.PrecipitationMm, "Precipitation", Millimetres, WeatherHistoryStore.Observed, WeatherMeasureGroup.Precipitation, "total", p => p.PrecipitationMm),
        new(WeatherHistoryMeasures.MeanWindSpeedMps, "Mean wind", MetresPerSecond, WeatherHistoryStore.Observed, WeatherMeasureGroup.Wind, "mean", p => p.MeanWindSpeedMps, "Wind"),
        new(WeatherHistoryMeasures.MaxWindGustMps, "Gusts", MetresPerSecond, WeatherHistoryStore.Observed, WeatherMeasureGroup.Wind, "strongest", p => p.MaxWindGustMps),
        new(WeatherHistoryMeasures.SunriseMinutes, "Sunrise", ClockTime, WeatherHistoryStore.Sun, null, "mean time", p => InHours(p.SunriseMinutes)),
        new(WeatherHistoryMeasures.SunsetMinutes, "Sunset", ClockTime, WeatherHistoryStore.Sun, null, "mean time", p => InHours(p.SunsetMinutes)),
        new(WeatherHistoryMeasures.SolarNoonMinutes, "Solar noon", ClockTime, WeatherHistoryStore.Sun, null, "mean time", p => InHours(p.SolarNoonMinutes)),
        new(WeatherHistoryMeasures.DaylightMinutes, "Daylight", Hours, WeatherHistoryStore.Sun, null, "mean", p => InHours(p.DaylightMinutes)),
        new(WeatherHistoryMeasures.MoonriseMinutes, "Moonrise", ClockTime, WeatherHistoryStore.Moon, null, null, p => InHours(p.MoonriseMinutes)),
        new(WeatherHistoryMeasures.MoonsetMinutes, "Moonset", ClockTime, WeatherHistoryStore.Moon, null, null, p => InHours(p.MoonsetMinutes)),
        new(WeatherHistoryMeasures.MoonIlluminationPct, "Moon illumination", Percent, WeatherHistoryStore.Moon, null, "mean", p => p.MoonIlluminationPct),
        new(WeatherHistoryMeasures.Aqi, "Air quality index", AqiIndex, WeatherHistoryStore.AirQuality, null, "mean of daily highs", p => p.Aqi),
        new(WeatherHistoryMeasures.AqiNo2, "AQI · NO₂", AqiIndex, WeatherHistoryStore.AirQuality, null, "mean of daily highs", p => p.AqiNo2),
        new(WeatherHistoryMeasures.AqiPm10, "AQI · PM10", AqiIndex, WeatherHistoryStore.AirQuality, null, "mean of daily highs", p => p.AqiPm10),
        new(WeatherHistoryMeasures.AqiPm25, "AQI · PM2.5", AqiIndex, WeatherHistoryStore.AirQuality, null, "mean of daily highs", p => p.AqiPm25),
        new(WeatherHistoryMeasures.AqiO3, "AQI · O₃", AqiIndex, WeatherHistoryStore.AirQuality, null, "mean of daily highs", p => p.AqiO3),
        new(WeatherHistoryMeasures.No2UgM3, "NO₂", Concentration, WeatherHistoryStore.AirQuality, null, "mean", p => p.No2UgM3),
        new(WeatherHistoryMeasures.Pm10UgM3, "PM10", Concentration, WeatherHistoryStore.AirQuality, null, "mean", p => p.Pm10UgM3),
        new(WeatherHistoryMeasures.Pm25UgM3, "PM2.5", Concentration, WeatherHistoryStore.AirQuality, null, "mean", p => p.Pm25UgM3),
        new(WeatherHistoryMeasures.O3UgM3, "O₃", Concentration, WeatherHistoryStore.AirQuality, null, "mean", p => p.O3UgM3),
    ];

    /// <summary>One source line per store, as the ⓘ states it; at Hourly measured weather is each stored hour.</summary>
    public static string SourceLine(WeatherHistoryStore store, bool hourly = false) => store switch
    {
        WeatherHistoryStore.Observed when hourly => "Weather: measured by MET Norway (Frost) · each hour, in the point’s local time",
        WeatherHistoryStore.Observed => "Weather: measured by MET Norway (Frost) · UTC days",
        WeatherHistoryStore.Sun => "Sun: MET Norway (Sunrise) · times in the point’s local time",
        WeatherHistoryStore.Moon => "Moon: MET Norway (Sunrise) · times in the point’s local time",
        _ => "Air quality: MET Norway’s air-quality forecast, the last one issued for each hour — not measured",
    };

    /// <summary>Whether a period carries any day (or, at Hourly, hour) of <paramref name="store"/>.</summary>
    public static bool Has(WeatherHistoryPeriod period, WeatherHistoryStore store) => store switch
    {
        WeatherHistoryStore.Observed => period.ObservedDays > 0 || period.ObservedHours > 0,
        WeatherHistoryStore.Sun => period.SunDays > 0,
        WeatherHistoryStore.Moon => period.MoonDays > 0,
        _ => period.AirQualityDays > 0,
    };

    /// <summary>
    /// One series per measure the periods hold a value for, in the fixed order; a period with no value is not drawn,
    /// never read as zero. Moonrise and moonset carry values at Daily only (the server folds them to null above it); at
    /// Hourly the server sends no high or low, so they are not offered, and the measured means take their hour labels.
    /// Temperature range is offered only where some period has a low and a high: without them it would repeat the mean.
    /// </summary>
    public static List<OdsTermHistorySeries> BuildSeries(IReadOnlyList<WeatherHistoryPeriod> periods, bool hourly = false) =>
        All.Select(m =>
            {
                var points = periods
                    .Where(p => m.Value(p) is not null)
                    .Select(p => new OdsStepPoint(p.Start, m.Value(p))
                    {
                        Time = p.At is { } at ? TimeOnly.FromDateTime(at.DateTime) : null,
                        Offset = p.At?.Offset,
                        Low = m.Low?.Invoke(p),
                        High = m.High?.Invoke(p),
                    })
                    .ToList();
                if (m.Banded && !points.Any(p => p is { Low: not null, High: not null }))
                {
                    points = [];
                }
                return new OdsTermHistorySeries
                {
                    Key = m.Key,
                    Label = m.LabelAt(hourly),
                    Value = points.Count > 0 && points[^1].Value is { } last ? m.Group.Format(last) : null,
                    Group = m.Group.Key,
                    Format = m.Group.Format,
                    AxisFormat = m.Group.Axis,
                    Unit = m.Group.TableUnit,
                    TableFormat = m.Group.TableFormat,
                    Points = points,
                };
            })
            .Where(s => s.Points.Count > 0)
            .ToList();

    /// <summary>The measure a series key names; null for a key no measure has (a stale kept pick).</summary>
    public static WeatherHistoryMeasure? ByKey(string key) => All.FirstOrDefault(m => m.Key == key);
}
