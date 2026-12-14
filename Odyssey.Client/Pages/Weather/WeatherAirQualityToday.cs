using Odyssey.Dtos.Weather;

namespace Odyssey.Client.Pages.Weather;

/// <summary>
/// Air quality now, and the highest band later in the point's today when it is higher — the Air quality record
/// section's figure (issue #699 §3.4; design system · Weather.jsx <c>wxAqToday</c>). It was the retired Today strip's
/// tile; the dashboard card now shows air quality per day on its tiles.
/// </summary>
public static class WeatherAirQualityToday
{
    /// <summary>Now, and a later step of the same day with a higher band.</summary>
    public sealed record Figure(WeatherAirQualityStepDto Now, WeatherAirQualityStepDto? Later)
    {
        public WeatherAirQualityStepDto Top => Later ?? Now;
    }

    /// <summary>
    /// Now is the step holding the current hour; later is the highest band among the rest of the point's today,
    /// kept only when higher than now. Null when no step holds the current hour or it has no band.
    /// </summary>
    public static Figure? Of(WeatherAirQualityResponse? response, DateTime nowUtc)
    {
        if (response?.Steps is not { Count: > 0 } steps)
        {
            return null;
        }

        var now = steps.FirstOrDefault(s => s.TimeUtc <= nowUtc && nowUtc < s.TimeUtc.AddHours(1));
        if (now?.Band is not { } nowBand)
        {
            return null;
        }

        var zone = WeatherFeedText.Zone(response.TimeZoneId);
        var today = WeatherFeedText.InZone(nowUtc, zone).Date;
        var later = steps
            .Where(s => s.TimeUtc > nowUtc && s.Band is not null && WeatherFeedText.InZone(s.TimeUtc, zone).Date == today)
            .OrderByDescending(s => s.Band)
            .ThenBy(s => s.TimeUtc)
            .FirstOrDefault();
        return new Figure(now, later is not null && later.Band > nowBand ? later : null);
    }
}
