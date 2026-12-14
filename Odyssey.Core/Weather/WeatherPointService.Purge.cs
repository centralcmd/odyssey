using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Odyssey.Context;
using Odyssey.Core.Journal;
using Odyssey.Core.Pagination;
using Odyssey.Dtos;
using Odyssey.Dtos.Weather;

namespace Odyssey.Core.Weather;

public partial class WeatherPointService
{
    // ── Purge (endpoints 7–8) ─────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Endpoint 7: deletes the point's measured data only, turning historical data off in the fence's own save. Resumable: an interrupted
    /// history purge is completed by a repeat; an interrupted <b>full</b> delete is refused here
    /// (<c>purge-in-progress</c>) — endpoint 8 completes it. False when the point is unknown.
    /// </summary>
    public Task<bool> PurgeHistoryAsync(Guid pointId, string userId, CancellationToken cancellationToken) =>
        PurgeAsync(pointId, WeatherPurgeMode.HistoryOnly, userId, cancellationToken);

    /// <summary>
    /// Endpoint 8: deletes the point and every row keyed on it, unless it is the household default. A forecast or
    /// history still on is turned off in the fence's own save. Completes any interrupted purge (a full
    /// delete is a superset). False when the point is unknown.
    /// </summary>
    public Task<bool> DeleteAsync(Guid pointId, string userId, CancellationToken cancellationToken) =>
        PurgeAsync(pointId, WeatherPurgeMode.Full, userId, cancellationToken);

    private async Task<bool> PurgeAsync(Guid pointId, WeatherPurgeMode mode, string userId, CancellationToken cancellationToken)
    {
        var point = await context.WeatherPoints.FirstOrDefaultAsync(p => p.WeatherPointId == pointId, cancellationToken);
        if (point is null)
        {
            return false;
        }

        if (point.PurgeStartedAt is null)
        {
            if (mode == WeatherPurgeMode.Full && (await settings.GetAsync(cancellationToken)).HouseholdDefaultPointId == pointId)
            {
                throw new WeatherConflictException(WeatherConflictException.HouseholdDefault,
                    "This is the household's default weather point. Choose another default first.");
            }

            var schedule = await context.WeatherPointSchedules.FirstAsync(s => s.WeatherPointId == pointId, cancellationToken);
            var feedSchedules = await context.WeatherFeedSchedules.Where(s => s.WeatherPointId == pointId).ToListAsync(cancellationToken);
            var now = Now;
            if (schedule.LeaseUntilUtc is { } lease && lease > now)
            {
                throw FetchConflict("A forecast fetch is running for this point right now. Try again in a minute.");
            }

            if (feedSchedules.Any(s => s.LeaseUntilUtc is { } feedLease && feedLease > now))
            {
                throw FetchConflict("A weather feed fetch is running for this point right now. Try again in a minute.");
            }

            // Every feed fence rotates with the forecast's (issue #696 §3 Fences).
            foreach (var feedSchedule in feedSchedules)
            {
                feedSchedule.Version = Guid.NewGuid();
                feedSchedule.LeaseUntilUtc = null;
            }

            // Step 1: fence. From here no fetch can claim the point, a fenced ingest discards, and every write but a
            // repeat of a purge returns 409. A concurrent DELETE loses on a token and gets a 409.
            // Each delete turns off what it removes in the same save as the fence, so it is one step for the Admin:
            // a history purge turns historical data off, a full delete both halves.
            point.HistoryEnabled = false;
            if (mode == WeatherPurgeMode.Full)
            {
                point.ForecastEnabled = false;
            }

            point.PurgeStartedAt = now;
            point.PurgeMode = mode;
            point.SettingsVersion = Guid.NewGuid();
            schedule.LeaseUntilUtc = DateTime.MaxValue;
            schedule.Version = Guid.NewGuid();
            try
            {
                await context.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateConcurrencyException)
            {
                context.ChangeTracker.Clear();
                throw FetchConflict("This weather point is changing right now. Try again in a minute.");
            }

            logger.LogWarning("Weather purge ({Mode}) of point {WeatherPointId} started by {ActorUserId}.", mode, pointId, userId);
        }
        else
        {
            // An interrupted full delete has already removed data the point's forecast needed; only another full
            // delete may finish it (issue #387 §5 endpoint 7, AC 11a).
            if (mode == WeatherPurgeMode.HistoryOnly && point.PurgeMode != WeatherPurgeMode.HistoryOnly)
            {
                throw new WeatherConflictException(WeatherConflictException.PurgeInProgress,
                    "This weather point is being deleted. Finish deleting it instead.");
            }

            if (mode == WeatherPurgeMode.Full && point.PurgeMode != WeatherPurgeMode.Full)
            {
                point.PurgeMode = WeatherPurgeMode.Full;
                try
                {
                    await context.SaveChangesAsync(cancellationToken);
                }
                catch (DbUpdateConcurrencyException)
                {
                    context.ChangeTracker.Clear();
                    throw FetchConflict("This weather point is changing right now. Try again in a minute.");
                }
            }

            logger.LogWarning("Weather purge ({Mode}) of point {WeatherPointId} resumed by {ActorUserId}.", mode, pointId, userId);
        }

        context.ChangeTracker.Clear();
        var counts = await purger.PurgeAsync(pointId, mode, cancellationToken);
        logger.LogWarning(
            "Weather purge ({Mode}) of point {WeatherPointId} completed by {ActorUserId}: {Steps} steps, {Runs} runs, {Observations} observations, {Days} days, {Sites} sites, {Alerts} alerts, {AstronomyDays} astronomy days, {AirQualitySteps} air-quality steps.",
            mode, pointId, userId, counts.Steps, counts.Runs, counts.Observations, counts.Days, counts.Sites,
            counts.Alerts, counts.AstronomyDays, counts.AirQualitySteps);
        if (mode == WeatherPurgeMode.Full)
        {
            logger.LogInformation(
                "Weather point {WeatherPointId} deleted by {ActorUserId}.", pointId, userId);
        }

        return true;
    }
}
