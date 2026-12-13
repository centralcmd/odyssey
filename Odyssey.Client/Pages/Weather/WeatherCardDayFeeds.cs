using Odyssey.Dtos.Journal;

namespace Odyssey.Client.Pages.Weather;

/// <summary>
/// The MET feeds of each day on the dashboard card (issue #699 §3.1; design system · Weather.jsx <c>WeatherWidget</c>
/// <c>dayFeeds</c>): sun and moon per point-local day from one astronomy read, and the hourly air-quality steps of
/// today and tomorrow (MET's horizon) from one air-quality read, grouped by the point's own day. The tiles show a day's
/// sun, moon and highest band (<c>WeatherDayFeeds</c>); the hours panel shows everything for its day. A feed that
/// failed or has nothing for a day simply has no entry: the tile leaves the line out.
/// </summary>
public sealed class WeatherCardDayFeeds
{
    private static readonly IReadOnlyList<WeatherAirQualityStepDto> NoSteps = [];

    /// <summary>A read is still running: each tile draws one skeleton block in place of its feed lines.</summary>
    public bool IsLoading { get; init; }

    /// <summary>The day list's id: a successful Try again on a feed moves focus there.</summary>
    public string? DaysId { get; init; }

    private IReadOnlyDictionary<DateOnly, WeatherAstronomyDayDto> Astro { get; init; } = new Dictionary<DateOnly, WeatherAstronomyDayDto>();

    private IReadOnlyDictionary<DateOnly, IReadOnlyList<WeatherAirQualityStepDto>> AirQuality { get; init; } =
        new Dictionary<DateOnly, IReadOnlyList<WeatherAirQualityStepDto>>();

    public static WeatherCardDayFeeds Loading(string? daysId) => new() { IsLoading = true, DaysId = daysId };

    /// <summary>
    /// From the two reads (either may be null: off, failed, or still loading). Sun and moon are kept only where their
    /// own status is Ok; air-quality steps only for <paramref name="today"/> and the day after, in the point's zone —
    /// a step past tomorrow's local midnight would otherwise give a third day a band from one hour.
    /// </summary>
    public static WeatherCardDayFeeds From(string? daysId, WeatherAstronomyResponse? astronomy, WeatherAirQualityResponse? airQuality, DateOnly today)
    {
        var astro = new Dictionary<DateOnly, WeatherAstronomyDayDto>();
        if (astronomy is { Status: WeatherFeedStatus.Ok })
        {
            var sunOk = astronomy.SunStatus == WeatherFeedStatus.Ok;
            var moonOk = astronomy.MoonStatus == WeatherFeedStatus.Ok;
            foreach (var day in astronomy.Days)
            {
                astro[day.Date] = day with { Sun = sunOk ? day.Sun : null, Moon = moonOk ? day.Moon : null };
            }
        }

        var air = new Dictionary<DateOnly, IReadOnlyList<WeatherAirQualityStepDto>>();
        if (airQuality is { Status: WeatherFeedStatus.Ok })
        {
            var zone = WeatherFeedText.Zone(airQuality.TimeZoneId);
            foreach (var group in airQuality.Steps
                         .Select(s => (Step: s, Date: DateOnly.FromDateTime(WeatherFeedText.InZone(s.TimeUtc, zone).DateTime)))
                         .Where(x => x.Date >= today && x.Date <= today.AddDays(1))
                         .GroupBy(x => x.Date))
            {
                air[group.Key] = [.. group.Select(x => x.Step).OrderBy(s => s.TimeUtc)];
            }
        }

        return new WeatherCardDayFeeds { DaysId = daysId, Astro = astro, AirQuality = air };
    }

    /// <summary>The day's sun and moon, or null when the astronomy read has nothing for it.</summary>
    public WeatherAstronomyDayDto? AstroFor(DateOnly date) => Astro.GetValueOrDefault(date);

    /// <summary>The day's hourly air-quality steps, in time order; empty past tomorrow.</summary>
    public IReadOnlyList<WeatherAirQualityStepDto> AirQualityFor(DateOnly date) => AirQuality.GetValueOrDefault(date) ?? NoSteps;

    /// <summary>The day's highest band (the first such hour on a tie), or null when no step has one.</summary>
    public WeatherAirQualityStepDto? TopAirQuality(DateOnly date) => Top(AirQualityFor(date));

    /// <summary>The step with the highest band among <paramref name="steps"/>; the first wins a tie.</summary>
    internal static WeatherAirQualityStepDto? Top(IEnumerable<WeatherAirQualityStepDto> steps)
    {
        WeatherAirQualityStepDto? top = null;
        foreach (var step in steps)
        {
            if (step.Band is { } band && (top is null || band > top.Band))
            {
                top = step;
            }
        }

        return top;
    }
}
