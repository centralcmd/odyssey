using Microsoft.EntityFrameworkCore;
using Odyssey.Context;
using Odyssey.Dtos.Journal;

namespace Odyssey.Core.Weather;

/// <summary>
/// A point's <see cref="WeatherHistoryBounds"/>: the measured range, the stations and whether observations can be
/// fetched at all. Shared by the daily read and the history read (issue #710 §3), so the two blocks stay the same
/// field for field.
/// </summary>
internal sealed class WeatherHistoryBoundsReader(OdysseyContext context, WeatherFetchService fetch)
{
    public async Task<WeatherHistoryBounds> ReadAsync(Guid pointId, CancellationToken cancellationToken)
    {
        var measured = await context.WeatherDays.AsNoTracking()
            .Where(d => d.WeatherPointId == pointId && d.ObservedFetchedAtUtc != null)
            .GroupBy(d => d.WeatherPointId)
            .Select(g => new { From = g.Min(d => d.LocalDate), Through = g.Max(d => d.LocalDate) })
            .FirstOrDefaultAsync(cancellationToken);
        // "No station" is a lookup's answer, never the absence of one: an unresolved position is not reported
        // as having no station just because nothing has asked Frost yet.
        var resolvedAt = await context.WeatherPoints.AsNoTracking()
            .Where(w => w.WeatherPointId == pointId).Select(w => w.StationResolvedAtUtc).FirstOrDefaultAsync(cancellationToken);
        var stations = await context.WeatherStations.AsNoTracking().Where(st => st.WeatherPointId == pointId).ToListAsync(cancellationToken);
        return new WeatherHistoryBounds
        {
            MeasuredFrom = measured?.From,
            MeasuredThrough = measured?.Through,
            HasObservationStation = WeatherStationGroups.HasAny(resolvedAt, stations),
            Stations = WeatherStationGroups.Refs(stations),
            ObservationsConfigured = await fetch.ObservationsConfiguredAsync(cancellationToken),
        };
    }
}
