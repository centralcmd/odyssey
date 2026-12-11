using Microsoft.EntityFrameworkCore;
using Odyssey.Context;
using Odyssey.Dtos.Journal;

namespace Odyssey.Core.Weather;

/// <summary>
/// Which points a feed serves (issue #696 §3): the switch on, not purging, at most <c>WeatherMaxTrackedPoints</c> per
/// feed in the order <c>EnabledAt</c>, then id. A point beyond the cap reports <c>trackingSuspended</c> for that feed.
/// It does not depend on <c>ForecastEnabled</c> or <c>IsTracked</c>.
/// </summary>
public static class WeatherFeedQueue
{
    /// <summary>The tick's feed order, for forward work and every backfill round.</summary>
    public static readonly IReadOnlyList<WeatherFeedKind> Order =
        [WeatherFeedKind.Alerts, WeatherFeedKind.AirQuality, WeatherFeedKind.Sun, WeatherFeedKind.Moon];

    /// <summary>The order of the Admin row's <c>feeds</c> array.</summary>
    public static readonly IReadOnlyList<WeatherFeedKind> DisplayOrder =
        [WeatherFeedKind.Alerts, WeatherFeedKind.Sun, WeatherFeedKind.Moon, WeatherFeedKind.AirQuality];

    public static IQueryable<WeatherPoint> Enabled(IQueryable<WeatherPoint> points, WeatherFeedKind kind)
    {
        var live = points.Where(p => p.PurgeStartedAt == null);
        var on = kind switch
        {
            WeatherFeedKind.Alerts => live.Where(p => p.AlertsEnabled),
            WeatherFeedKind.Sun => live.Where(p => p.SunEnabled),
            WeatherFeedKind.Moon => live.Where(p => p.MoonEnabled),
            _ => live.Where(p => p.AirQualityEnabled),
        };
        return on.OrderBy(p => p.EnabledAt).ThenBy(p => p.WeatherPointId);
    }

    /// <summary>The served points of each feed, within the cap.</summary>
    public static async Task<IReadOnlyDictionary<WeatherFeedKind, IReadOnlyList<Guid>>> ServedAsync(
        OdysseyContext context, int maxTrackedPoints, CancellationToken cancellationToken)
    {
        var served = new Dictionary<WeatherFeedKind, IReadOnlyList<Guid>>();
        foreach (var kind in Order)
        {
            served[kind] = await Enabled(context.WeatherPoints.AsNoTracking(), kind)
                .Select(p => p.WeatherPointId)
                .Take(maxTrackedPoints)
                .ToListAsync(cancellationToken);
        }

        return served;
    }
}
