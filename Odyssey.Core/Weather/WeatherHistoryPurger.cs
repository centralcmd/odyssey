using Microsoft.EntityFrameworkCore;
using Odyssey.Context;
using Odyssey.Dtos.Journal;

namespace Odyssey.Core.Weather;

/// <summary>What one purge removed. The feed counts (issue #696) are zero for a history-only purge, which leaves the feed tables alone.</summary>
public sealed record WeatherPurgeCounts(
    int Steps, int Runs, int Observations, int Days, int Sites, int Alerts = 0, int AstronomyDays = 0, int AirQualitySteps = 0, int ObservationHours = 0);

/// <summary>
/// The deletion half of the weather purge (issue #348 §5.10, N2, amendment 1), behind an interface so the
/// fast test tiers run the controller's whole success path with a tracked implementation while production
/// deletes in bulk.
///
/// <para>
/// <b>Feeds</b> (issue #696 §3): a full purge first removes the alerts (their references first) in batches of
/// 1 000, then the astronomy days and the air-quality steps in batches of 10 000; the feed schedules and archive months
/// cascade with the point. A history-only purge leaves every feed table untouched.
/// </para>
///
/// <para>
/// <b>Order.</b> In batches of 10 000, one transaction each: steps, runs, observations, days, then the
/// <b>non-current</b> sites. Then one final transaction: the schedule row, the remaining current site and the
/// <see cref="WeatherPoint"/> itself (issue #387: the sites, schedule and stations cascade with the point, and
/// the point has no key back to its site, so the order only keeps the counts honest). No place references a point
/// (issue #665): places pick their nearest point at read time. The point stays fenced
/// by <c>PurgeStartedAt</c> until that final transaction commits, so an interruption anywhere leaves a state a
/// repeated purge completes.
/// </para>
/// </summary>
public interface IWeatherHistoryPurger
{
    Task<WeatherPurgeCounts> PurgeAsync(Guid pointId, WeatherPurgeMode mode, CancellationToken cancellationToken);
}

/// <summary>
/// Production: <c>ExecuteDeleteAsync</c>, justified by volume — a point-year is ≈ 0.8 M step rows, which a
/// tracked <c>RemoveRange</c> would materialize. Relational-only; covered by <c>Odyssey.IntegrationTests</c>.
/// </summary>
public sealed class RelationalWeatherHistoryPurger(OdysseyContext context) : IWeatherHistoryPurger
{
    public const int BatchSize = 10_000;

    /// <summary>Alerts carry up to 4 000-character texts, so they go in smaller batches.</summary>
    public const int AlertBatchSize = 1_000;

    public async Task<WeatherPurgeCounts> PurgeAsync(Guid pointId, WeatherPurgeMode mode, CancellationToken cancellationToken)
    {
        if (mode == WeatherPurgeMode.HistoryOnly)
        {
            return await PurgeHistoryAsync(pointId, cancellationToken);
        }

        var (alerts, astronomyDays, airQualitySteps) = await DeleteFeedsAsync(pointId, cancellationToken);

        // Steps go run by run, in id batches of at most BatchSize, so every statement is bounded however
        // large one run is; the run's own steps are found through its indexed (RunId, TimeUtc) key. The
        // runs themselves follow.
        var steps = 0;
        var runs = 0;
        while (true)
        {
            var runIds = await context.WeatherForecastRuns.AsNoTracking()
                .Where(r => r.WeatherPointId == pointId)
                .OrderBy(r => r.WeatherForecastRunId)
                .Select(r => r.WeatherForecastRunId)
                .Take(100)
                .ToListAsync(cancellationToken);
            if (runIds.Count == 0)
            {
                break;
            }

            foreach (var runId in runIds)
            {
                while (true)
                {
                    var stepIds = await context.WeatherForecastSteps.AsNoTracking()
                        .Where(s => s.WeatherForecastRunId == runId)
                        .OrderBy(s => s.WeatherForecastStepId)
                        .Select(s => s.WeatherForecastStepId)
                        .Take(BatchSize)
                        .ToListAsync(cancellationToken);
                    if (stepIds.Count == 0)
                    {
                        break;
                    }

                    steps += await context.WeatherForecastSteps
                        .Where(s => stepIds.Contains(s.WeatherForecastStepId))
                        .ExecuteDeleteAsync(cancellationToken);
                }
            }

            runs += await context.WeatherForecastRuns.Where(r => runIds.Contains(r.WeatherForecastRunId)).ExecuteDeleteAsync(cancellationToken);
        }

        var observations = await DeleteObservationsAsync(pointId, cancellationToken);
        var hours = await DeleteObservationHoursAsync(pointId, cancellationToken);

        var days = await context.WeatherDays.Where(d => d.WeatherPointId == pointId).ExecuteDeleteAsync(cancellationToken);

        var current = await context.WeatherPoints.AsNoTracking()
            .Where(w => w.WeatherPointId == pointId).Select(w => (int?)w.CurrentSiteVersion).FirstOrDefaultAsync(cancellationToken);
        var sites = await context.WeatherPointSites
            .Where(s => s.WeatherPointId == pointId && (current == null || s.SiteVersion != current))
            .ExecuteDeleteAsync(cancellationToken);

        // The final transaction: schedule, the current site, the point (its stations cascade with it).
        var strategy = context.Database.CreateExecutionStrategy();
        sites += await strategy.ExecuteAsync(async () =>
        {
            await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
            await context.WeatherPointSchedules.Where(s => s.WeatherPointId == pointId).ExecuteDeleteAsync(cancellationToken);
            await context.WeatherFeedSchedules.Where(s => s.WeatherPointId == pointId).ExecuteDeleteAsync(cancellationToken);
            await context.WeatherAlertArchiveMonths.Where(m => m.WeatherPointId == pointId).ExecuteDeleteAsync(cancellationToken);
            var remaining = await context.WeatherPointSites.Where(s => s.WeatherPointId == pointId).ExecuteDeleteAsync(cancellationToken);
            await context.WeatherPoints.Where(w => w.WeatherPointId == pointId).ExecuteDeleteAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return remaining;
        });

        return new WeatherPurgeCounts(steps, runs, observations, days, sites, alerts, astronomyDays, airQualitySteps, hours);
    }

    private async Task<(int Alerts, int AstronomyDays, int AirQualitySteps)> DeleteFeedsAsync(Guid pointId, CancellationToken cancellationToken)
    {
        var alerts = 0;
        while (true)
        {
            var ids = await context.WeatherAlerts.AsNoTracking()
                .Where(a => a.WeatherPointId == pointId)
                .OrderBy(a => a.WeatherAlertId)
                .Select(a => a.WeatherAlertId)
                .Take(AlertBatchSize)
                .ToListAsync(cancellationToken);
            if (ids.Count == 0)
            {
                break;
            }

            await context.WeatherAlertReferences.Where(r => ids.Contains(r.WeatherAlertId)).ExecuteDeleteAsync(cancellationToken);
            alerts += await context.WeatherAlerts.Where(a => ids.Contains(a.WeatherAlertId)).ExecuteDeleteAsync(cancellationToken);
        }

        // Keyed on dates and instants, so each batch is "up to the BatchSize-th key": one bounded range delete.
        var astronomyDays = 0;
        while (true)
        {
            var through = await context.WeatherAstronomyDays.AsNoTracking()
                .Where(d => d.WeatherPointId == pointId)
                .OrderBy(d => d.LocalDate)
                .Select(d => d.LocalDate)
                .Skip(BatchSize - 1)
                .Select(d => (DateOnly?)d)
                .FirstOrDefaultAsync(cancellationToken);
            var deleted = await context.WeatherAstronomyDays
                .Where(d => d.WeatherPointId == pointId && (through == null || d.LocalDate <= through))
                .ExecuteDeleteAsync(cancellationToken);
            astronomyDays += deleted;
            if (through is null || deleted == 0)
            {
                break;
            }
        }

        var airQualitySteps = 0;
        while (true)
        {
            var through = await context.WeatherAirQualitySteps.AsNoTracking()
                .Where(s => s.WeatherPointId == pointId)
                .OrderBy(s => s.TimeUtc)
                .Select(s => s.TimeUtc)
                .Skip(BatchSize - 1)
                .Select(t => (DateTime?)t)
                .FirstOrDefaultAsync(cancellationToken);
            var deleted = await context.WeatherAirQualitySteps
                .Where(s => s.WeatherPointId == pointId && (through == null || s.TimeUtc <= through))
                .ExecuteDeleteAsync(cancellationToken);
            airQualitySteps += deleted;
            if (through is null || deleted == 0)
            {
                break;
            }
        }

        return (alerts, astronomyDays, airQualitySteps);
    }

    private async Task<WeatherPurgeCounts> PurgeHistoryAsync(Guid pointId, CancellationToken cancellationToken)
    {
        var observations = await DeleteObservationsAsync(pointId, cancellationToken);
        var hours = await DeleteObservationHoursAsync(pointId, cancellationToken);

        // A day with no forecast half was measured only; the rest lose their measured half.
        var days = await context.WeatherDays
            .Where(d => d.WeatherPointId == pointId && d.ForecastCoverageHours == null)
            .ExecuteDeleteAsync(cancellationToken);
        days += await context.WeatherDays
            .Where(d => d.WeatherPointId == pointId && d.ObservedFetchedAtUtc != null)
            .ExecuteUpdateAsync(set => set
                .SetProperty(d => d.ObservedMinTempC, (decimal?)null)
                .SetProperty(d => d.ObservedMaxTempC, (decimal?)null)
                .SetProperty(d => d.ObservedMeanTempC, (decimal?)null)
                .SetProperty(d => d.ObservedMeanWindSpeedMps, (decimal?)null)
                .SetProperty(d => d.ObservedMaxWindGustMps, (decimal?)null)
                .SetProperty(d => d.ObservedMeanCloudCoverPct, (decimal?)null)
                .SetProperty(d => d.ObservedPrecipitationMm, (decimal?)null)
                .SetProperty(d => d.ObservedFetchedAtUtc, (DateTime?)null)
                .SetProperty(d => d.ObservedSiteVersion, (int?)null)
                .SetProperty(d => d.ObservedTemperatureStationId, (string?)null)
                .SetProperty(d => d.ObservedPrecipitationStationId, (string?)null)
                .SetProperty(d => d.ObservedWindStationId, (string?)null)
                .SetProperty(d => d.ObservedCloudStationId, (string?)null), cancellationToken);

        // The final transaction: forget the station and the observation markers, then lift the fence.
        var strategy = context.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
            await context.WeatherPointSchedules.Where(s => s.WeatherPointId == pointId)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(s => s.ObservationsCheckedThroughDate, (DateOnly?)null)
                    .SetProperty(s => s.LastObservationSuccessUtc, (DateTime?)null)
                    .SetProperty(s => s.ObservationFailureKind, (WeatherFetchFailureKind?)null)
                    .SetProperty(s => s.ObservationConsecutiveFailures, 0)
                    .SetProperty(s => s.NextObservationFetchAfterUtc, (DateTime?)null)
                    .SetProperty(s => s.HourlyCheckedAtUtc, (DateTime?)null)
                    .SetProperty(s => s.HourlyChunkDays, WeatherHourlyRules.DefaultChunkDays)
                    .SetProperty(s => s.HourlyChunkCeilingDays, (int?)null)
                    .SetProperty(s => s.HourlyFailureKind, (WeatherFetchFailureKind?)null)
                    .SetProperty(s => s.HourlyConsecutiveFailures, 0)
                    .SetProperty(s => s.NextHourlyFetchAfterUtc, (DateTime?)null)
                    .SetProperty(s => s.LeaseUntilUtc, (DateTime?)null)
                    .SetProperty(s => s.Version, Guid.NewGuid()), cancellationToken);
            await context.WeatherStations.Where(st => st.WeatherPointId == pointId).ExecuteDeleteAsync(cancellationToken);
            // The point stays, so nothing cascades: the hourly match and coverage go by hand (issue #724 §9). The
            // request budget is kept, so a purge cannot reset the day's spend.
            await context.WeatherHourlyStations.Where(st => st.WeatherPointId == pointId).ExecuteDeleteAsync(cancellationToken);
            await context.WeatherHourlyStationCandidates.Where(c => c.WeatherPointId == pointId).ExecuteDeleteAsync(cancellationToken);
            await context.WeatherObservationHourCoverages.Where(c => c.WeatherPointId == pointId).ExecuteDeleteAsync(cancellationToken);
            // What was checked goes with what was measured (issue #436 §3.4); the windows are settings and stay.
            await context.WeatherObservationCoverages.Where(c => c.WeatherPointId == pointId).ExecuteDeleteAsync(cancellationToken);
            await context.WeatherPoints.Where(w => w.WeatherPointId == pointId)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(w => w.StationResolvedAtUtc, (DateTime?)null)
                    .SetProperty(w => w.PurgeStartedAt, (DateTime?)null)
                    .SetProperty(w => w.PurgeMode, (WeatherPurgeMode?)null), cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        });

        return new WeatherPurgeCounts(0, 0, observations, days, 0, ObservationHours: hours);
    }

    /// <summary>Keyed on the hour, so each batch is "up to the BatchSize-th key": one bounded range delete.</summary>
    private async Task<int> DeleteObservationHoursAsync(Guid pointId, CancellationToken cancellationToken)
    {
        var hours = 0;
        while (true)
        {
            var through = await context.WeatherObservationHours.AsNoTracking()
                .Where(h => h.WeatherPointId == pointId)
                .OrderBy(h => h.HourUtc)
                .Select(h => h.HourUtc)
                .Skip(BatchSize - 1)
                .Select(t => (DateTime?)t)
                .FirstOrDefaultAsync(cancellationToken);
            var deleted = await context.WeatherObservationHours
                .Where(h => h.WeatherPointId == pointId && (through == null || h.HourUtc <= through))
                .ExecuteDeleteAsync(cancellationToken);
            hours += deleted;
            if (through is null || deleted == 0)
            {
                break;
            }
        }

        return hours;
    }

    private async Task<int> DeleteObservationsAsync(Guid pointId, CancellationToken cancellationToken)
    {
        var observations = 0;
        while (true)
        {
            var ids = await context.WeatherObservations.AsNoTracking()
                .Where(o => o.WeatherPointId == pointId)
                .OrderBy(o => o.WeatherObservationId)
                .Select(o => o.WeatherObservationId)
                .Take(BatchSize)
                .ToListAsync(cancellationToken);
            if (ids.Count == 0)
            {
                break;
            }

            observations += await context.WeatherObservations.Where(o => ids.Contains(o.WeatherObservationId)).ExecuteDeleteAsync(cancellationToken);
        }

        return observations;
    }
}

/// <summary>
/// The fast tiers: tracked <c>RemoveRange</c> in the same order and batches, so <c>Odyssey.Api.Tests</c>
/// runs the purge's whole success path on the EF InMemory provider, where <c>ExecuteDeleteAsync</c> throws.
/// </summary>
public sealed class TrackedWeatherHistoryPurger(OdysseyContext context) : IWeatherHistoryPurger
{
    public async Task<WeatherPurgeCounts> PurgeAsync(Guid pointId, WeatherPurgeMode mode, CancellationToken cancellationToken)
    {
        if (mode == WeatherPurgeMode.HistoryOnly)
        {
            return await PurgeHistoryAsync(pointId, cancellationToken);
        }

        var alertIds = context.WeatherAlerts.Where(a => a.WeatherPointId == pointId).Select(a => a.WeatherAlertId);
        await RemoveInBatchesAsync(context.WeatherAlertReferences.Where(r => alertIds.Contains(r.WeatherAlertId)), cancellationToken);
        var alerts = await RemoveInBatchesAsync(context.WeatherAlerts.Where(a => a.WeatherPointId == pointId), cancellationToken);
        var astronomyDays = await RemoveInBatchesAsync(context.WeatherAstronomyDays.Where(d => d.WeatherPointId == pointId), cancellationToken);
        var airQualitySteps = await RemoveInBatchesAsync(context.WeatherAirQualitySteps.Where(s => s.WeatherPointId == pointId), cancellationToken);
        var steps = await RemoveInBatchesAsync(context.WeatherForecastSteps.Where(s => s.WeatherPointId == pointId), cancellationToken);
        var runs = await RemoveInBatchesAsync(context.WeatherForecastRuns.Where(r => r.WeatherPointId == pointId), cancellationToken);
        var observations = await RemoveInBatchesAsync(context.WeatherObservations.Where(o => o.WeatherPointId == pointId), cancellationToken);
        var hours = await RemoveInBatchesAsync(context.WeatherObservationHours.Where(h => h.WeatherPointId == pointId), cancellationToken);
        var days = await RemoveInBatchesAsync(context.WeatherDays.Where(d => d.WeatherPointId == pointId), cancellationToken);

        var current = await context.WeatherPoints.AsNoTracking()
            .Where(w => w.WeatherPointId == pointId).Select(w => (int?)w.CurrentSiteVersion).FirstOrDefaultAsync(cancellationToken);
        var sites = await RemoveInBatchesAsync(
            context.WeatherPointSites.Where(s => s.WeatherPointId == pointId && (current == null || s.SiteVersion != current)),
            cancellationToken);

        context.WeatherPointSchedules.RemoveRange(
            await context.WeatherPointSchedules.Where(s => s.WeatherPointId == pointId).ToListAsync(cancellationToken));
        context.WeatherFeedSchedules.RemoveRange(
            await context.WeatherFeedSchedules.Where(s => s.WeatherPointId == pointId).ToListAsync(cancellationToken));
        context.WeatherAlertArchiveMonths.RemoveRange(
            await context.WeatherAlertArchiveMonths.Where(m => m.WeatherPointId == pointId).ToListAsync(cancellationToken));
        // The database cascades the stations with the point; the in-memory provider does not for untracked rows,
        // so it is done by hand here.
        context.WeatherStations.RemoveRange(
            await context.WeatherStations.Where(st => st.WeatherPointId == pointId).ToListAsync(cancellationToken));
        // Windows and coverage cascade on MariaDB; the in-memory provider has no cascade.
        context.WeatherPointHistoryWindows.RemoveRange(
            await context.WeatherPointHistoryWindows.Where(w => w.WeatherPointId == pointId).ToListAsync(cancellationToken));
        context.WeatherObservationCoverages.RemoveRange(
            await context.WeatherObservationCoverages.Where(c => c.WeatherPointId == pointId).ToListAsync(cancellationToken));
        RemoveHourlyMatch(await HourlyMatchAsync(pointId, cancellationToken));
        var remaining = await context.WeatherPointSites.Where(s => s.WeatherPointId == pointId).ToListAsync(cancellationToken);
        context.WeatherPointSites.RemoveRange(remaining);
        context.WeatherPoints.RemoveRange(
            await context.WeatherPoints.Where(w => w.WeatherPointId == pointId).ToListAsync(cancellationToken));
        await context.SaveChangesAsync(cancellationToken);
        context.ChangeTracker.Clear();

        return new WeatherPurgeCounts(steps, runs, observations, days, sites + remaining.Count, alerts, astronomyDays, airQualitySteps, hours);
    }

    private async Task<WeatherPurgeCounts> PurgeHistoryAsync(Guid pointId, CancellationToken cancellationToken)
    {
        var observations = await RemoveInBatchesAsync(context.WeatherObservations.Where(o => o.WeatherPointId == pointId), cancellationToken);
        var hours = await RemoveInBatchesAsync(context.WeatherObservationHours.Where(h => h.WeatherPointId == pointId), cancellationToken);
        var days = await RemoveInBatchesAsync(
            context.WeatherDays.Where(d => d.WeatherPointId == pointId && d.ForecastCoverageHours == null), cancellationToken);

        foreach (var day in await context.WeatherDays.Where(d => d.WeatherPointId == pointId && d.ObservedFetchedAtUtc != null).ToListAsync(cancellationToken))
        {
            day.ObservedMinTempC = null;
            day.ObservedMaxTempC = null;
            day.ObservedMeanTempC = null;
            day.ObservedMeanWindSpeedMps = null;
            day.ObservedMaxWindGustMps = null;
            day.ObservedMeanCloudCoverPct = null;
            day.ObservedPrecipitationMm = null;
            day.ObservedFetchedAtUtc = null;
            day.ObservedSiteVersion = null;
            day.ObservedTemperatureStationId = null;
            day.ObservedPrecipitationStationId = null;
            day.ObservedWindStationId = null;
            day.ObservedCloudStationId = null;
            days++;
        }

        var schedule = await context.WeatherPointSchedules.FirstOrDefaultAsync(s => s.WeatherPointId == pointId, cancellationToken);
        if (schedule is not null)
        {
            schedule.ObservationsCheckedThroughDate = null;
            schedule.LastObservationSuccessUtc = null;
            schedule.ObservationFailureKind = null;
            schedule.ObservationConsecutiveFailures = 0;
            schedule.NextObservationFetchAfterUtc = null;
            schedule.HourlyCheckedAtUtc = null;
            schedule.HourlyChunkDays = WeatherHourlyRules.DefaultChunkDays;
            schedule.HourlyChunkCeilingDays = null;
            schedule.HourlyFailureKind = null;
            schedule.HourlyConsecutiveFailures = 0;
            schedule.NextHourlyFetchAfterUtc = null;
            schedule.LeaseUntilUtc = null;
            schedule.Version = Guid.NewGuid();
        }

        var weather = await context.WeatherPoints.FirstOrDefaultAsync(w => w.WeatherPointId == pointId, cancellationToken);
        if (weather is not null)
        {
            weather.StationResolvedAtUtc = null;
            weather.PurgeStartedAt = null;
            weather.PurgeMode = null;
        }

        context.WeatherStations.RemoveRange(
            await context.WeatherStations.Where(st => st.WeatherPointId == pointId).ToListAsync(cancellationToken));
        // What was checked goes with what was measured (issue #436 §3.4); the windows are settings and stay.
        context.WeatherObservationCoverages.RemoveRange(
            await context.WeatherObservationCoverages.Where(c => c.WeatherPointId == pointId).ToListAsync(cancellationToken));
        RemoveHourlyMatch(await HourlyMatchAsync(pointId, cancellationToken));

        await context.SaveChangesAsync(cancellationToken);
        context.ChangeTracker.Clear();
        return new WeatherPurgeCounts(0, 0, observations, days, 0, ObservationHours: hours);
    }

    private async Task<(List<WeatherHourlyStation>, List<WeatherHourlyStationCandidate>, List<WeatherObservationHourCoverage>)> HourlyMatchAsync(
        Guid pointId, CancellationToken cancellationToken) =>
        (await context.WeatherHourlyStations.Where(s => s.WeatherPointId == pointId).ToListAsync(cancellationToken),
            await context.WeatherHourlyStationCandidates.Where(c => c.WeatherPointId == pointId).ToListAsync(cancellationToken),
            await context.WeatherObservationHourCoverages.Where(c => c.WeatherPointId == pointId).ToListAsync(cancellationToken));

    private void RemoveHourlyMatch(
        (List<WeatherHourlyStation> Stations, List<WeatherHourlyStationCandidate> Candidates, List<WeatherObservationHourCoverage> Coverage) match)
    {
        context.WeatherHourlyStations.RemoveRange(match.Stations);
        context.WeatherHourlyStationCandidates.RemoveRange(match.Candidates);
        context.WeatherObservationHourCoverages.RemoveRange(match.Coverage);
    }

    private async Task<int> RemoveInBatchesAsync<T>(IQueryable<T> rows, CancellationToken cancellationToken)
        where T : class
    {
        var total = 0;
        while (true)
        {
            var batch = await rows.Take(RelationalWeatherHistoryPurger.BatchSize).ToListAsync(cancellationToken);
            if (batch.Count == 0)
            {
                return total;
            }

            context.RemoveRange(batch);
            await context.SaveChangesAsync(cancellationToken);
            context.ChangeTracker.Clear();
            total += batch.Count;
        }
    }
}
