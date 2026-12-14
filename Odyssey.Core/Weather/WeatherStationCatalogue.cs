using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Odyssey.Context;
using Odyssey.Core.Journal;
using Odyssey.Dtos.Journal;
using Odyssey.Dtos.Weather;

namespace Odyssey.Core.Weather;

/// <summary>Writes Frost's description of a station into the station catalogue (issue #657 §8).</summary>
public interface IWeatherStationCatalogue
{
    Task UpsertAsync(DescribedStation station, DateTime nowUtc, CancellationToken cancellationToken);
}

/// <summary>
/// The catalogue writer. Every call runs on its OWN short-lived <see cref="OdysseyContext"/> (a new DI scope), never
/// on a fetch call's context: that context's tracker holds the claimed schedule, the point and its station rows, and a
/// catalogue <c>1062</c> must not clear them (issue #657, A#N1). It saves on its own, outside every point fence — the
/// row is public, point-independent data, so a kept row whose fetch was later discarded is harmless (A#1).
/// </summary>
public sealed class WeatherStationCatalogue(IServiceScopeFactory scopes) : IWeatherStationCatalogue
{
    public async Task UpsertAsync(DescribedStation station, DateTime nowUtc, CancellationToken cancellationToken)
    {
        if (!WeatherRules.IsStationId(station.StationId))
        {
            return;
        }

        await using var scope = scopes.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<OdysseyContext>();
        await Apply(context, station, nowUtc, cancellationToken);
        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (DbErrors.IsDuplicateKey(ex))
        {
            // Another writer inserted the same station first: re-read it and apply the same values once more.
            // Last write wins — this is public data, and both writers describe it from Frost.
            context.ChangeTracker.Clear();
            await Apply(context, station, nowUtc, cancellationToken);
            await context.SaveChangesAsync(cancellationToken);
        }
    }

    /// <summary>Stages <paramref name="station"/>'s description on <paramref name="context"/>: an insert or an update.</summary>
    internal static async Task Apply(OdysseyContext context, DescribedStation station, DateTime nowUtc, CancellationToken cancellationToken)
    {
        var row = await context.WeatherObservationStations.FirstOrDefaultAsync(s => s.StationId == station.StationId, cancellationToken);
        if (row is null)
        {
            row = new WeatherObservationStation { StationId = station.StationId };
            context.WeatherObservationStations.Add(row);
        }

        Describe(row, station, nowUtc);
    }

    /// <summary>Every metadata column to what Frost returned, described now, any recent failure forgotten.</summary>
    internal static void Describe(WeatherObservationStation row, DescribedStation station, DateTime nowUtc)
    {
        var positioned = station.Latitude is not null && station.Longitude is not null;
        row.Name = station.Name;
        row.Municipality = station.Municipality;
        row.Latitude = positioned ? station.Latitude : null;
        row.Longitude = positioned ? station.Longitude : null;
        row.AltitudeMeters = station.AltitudeMeters;
        row.FetchedAtUtc = nowUtc;
        row.LastFailedAtUtc = null;
    }
}
