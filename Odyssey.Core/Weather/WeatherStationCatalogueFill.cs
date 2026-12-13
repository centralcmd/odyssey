using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Odyssey.Context;
using Odyssey.Dtos.Journal;

namespace Odyssey.Core.Weather;

/// <summary>
/// The global catalogue-fill step (issue #657 §3 step 2), run by <see cref="WeatherScheduleJob"/> once per tick after
/// the forecast and observation passes, outside any per-point claim: it describes catalogue rows Frost has not
/// described yet, at most <see cref="BatchSize"/> in one by-id request. It never touches a point's schedule, so its
/// failures cannot hold up any point's forecast or observations (S#2); it backs off on its own instead. One instance
/// lives as long as its job, so the backoff is per process, like <see cref="WeatherScheduleJob.RequestSpacing"/>.
/// </summary>
public sealed class WeatherStationCatalogueFill(TimeProvider time, ILogger logger)
{
    /// <summary>The most ids one by-id request asks for.</summary>
    public const int BatchSize = 50;

    /// <summary>An id Frost did not describe is not asked about again for this long.</summary>
    public static readonly TimeSpan UnknownRetry = TimeSpan.FromDays(7);

    private static readonly TimeSpan FirstBackoff = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromHours(1);

    private TimeSpan? backoff;

    /// <summary>When the next fill may send a request; null when nothing holds it back.</summary>
    public DateTime? NotBeforeUtc { get; private set; }

    /// <summary>
    /// One fill: the placeholders for stations the catalogue lacks, then the description of up to
    /// <see cref="BatchSize"/> undescribed rows. Returns whether a request was sent and whether it failed.
    /// </summary>
    public async Task<(bool Sent, WeatherFetchFailureKind? Failure)> RunAsync(
        OdysseyContext context, IWeatherObservationSource source, string contact, string clientId, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;
        if (NotBeforeUtc is { } notBefore && now < notBefore)
        {
            return (false, null);
        }

        await AddPlaceholdersAsync(context, cancellationToken);

        var retryBefore = now - UnknownRetry;
        var due = (await context.WeatherObservationStations.AsNoTracking()
                .Where(s => s.FetchedAtUtc == null && (s.LastFailedAtUtc == null || s.LastFailedAtUtc < retryBefore))
                .OrderBy(s => s.StationId)
                .Select(s => s.StationId)
                .Take(BatchSize)
                .ToListAsync(cancellationToken))
            .Where(WeatherRules.IsStationId)
            .ToList();
        if (due.Count == 0)
        {
            return (false, null);
        }

        var result = await source.DescribeStationsAsync(due, contact, clientId, cancellationToken);
        now = time.GetUtcNow().UtcDateTime;
        if (!result.Succeeded)
        {
            // Nothing is stamped: a network error, timeout, 429 or 5xx says nothing about the ids.
            var wait = BackOff(now, result.RetryAfter);
            logger.LogWarning("Weather station catalogue fill failed ({FailureKind}); next try after {Wait}.", result.FailureKind, wait);
            return (true, result.FailureKind ?? WeatherFetchFailureKind.ProviderError);
        }

        try
        {
            await StoreAsync(context, due, result, now, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A store that fails after Frost answered backs off too, or a lasting database fault would re-send the
            // same by-id request every tick (PR #660 review).
            BackOff(now, null);
            throw;
        }

        backoff = null;
        NotBeforeUtc = null;
        logger.LogDebug("Weather station catalogue fill: {Asked} asked, {Described} described.", due.Count, result.Stations.Count);
        return (true, null);
    }

    /// <summary>Doubles the backoff (1 min up to 1 h), or takes a longer Retry-After; returns the wait.</summary>
    private TimeSpan BackOff(DateTime now, TimeSpan? retryAfter)
    {
        backoff = backoff is { } last ? Min(last * 2, MaxBackoff) : FirstBackoff;
        var wait = retryAfter is { } r && r > backoff ? r : backoff.Value;
        NotBeforeUtc = now + wait;
        return wait;
    }

    private static async Task StoreAsync(
        OdysseyContext context, List<string> due, StationDescribeResult result, DateTime now, CancellationToken cancellationToken)
    {
        var described = result.Stations.Where(s => due.Contains(s.StationId, StringComparer.Ordinal))
            .ToDictionary(s => s.StationId, StringComparer.Ordinal);
        var rows = await context.WeatherObservationStations
            .Where(s => due.Contains(s.StationId))
            .ToListAsync(cancellationToken);
        foreach (var row in rows)
        {
            if (described.TryGetValue(row.StationId, out var station))
            {
                WeatherStationCatalogue.Describe(row, station, now);
            }
            else
            {
                // Asked and not answered — a 404/412 answers none: held out for a week, earlier metadata kept.
                row.LastFailedAtUtc = now;
            }
        }

        await context.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// A placeholder for every valid station id a point uses that the catalogue lacks — a station chosen between the
    /// migration and this worker, or one whose lookup-time catalogue write failed (issue #657, A#N4). One static
    /// statement on MariaDB; the InMemory provider, which has no SQL, does the same in LINQ.
    /// </summary>
    internal static async Task AddPlaceholdersAsync(OdysseyContext context, CancellationToken cancellationToken)
    {
        if (context.Database.IsRelational())
        {
            // The pattern travels as a parameter (its braces would read as format items in raw SQL); BINARY makes the
            // match case-sensitive like WeatherRules.IsStationId, which the default collation is not (A#N3).
            await context.Database.ExecuteSqlAsync(
                $"""
                INSERT IGNORE INTO `WeatherObservationStations` (`StationId`)
                SELECT DISTINCT s.`StationId` FROM (
                    SELECT `StationId` FROM `WeatherStations`
                    UNION SELECT `StationId` FROM `WeatherHourlyStations`) s
                WHERE s.`StationId` IS NOT NULL AND s.`StationId` REGEXP BINARY {WeatherRules.StationIdPattern}
                  AND NOT EXISTS (SELECT 1 FROM `WeatherObservationStations` c WHERE c.`StationId` = s.`StationId`)
                """,
                cancellationToken);
            return;
        }

        // The daily stations and, since issue #724, the hourly ones: a station chosen only for its hours is described too.
        var daily = await context.WeatherStations.AsNoTracking()
            .Where(s => s.StationId != null && !context.WeatherObservationStations.Any(c => c.StationId == s.StationId))
            .Select(s => s.StationId!)
            .ToListAsync(cancellationToken);
        var hourly = await context.WeatherHourlyStations.AsNoTracking()
            .Where(s => s.StationId != null && !context.WeatherObservationStations.Any(c => c.StationId == s.StationId))
            .Select(s => s.StationId!)
            .ToListAsync(cancellationToken);
        var missing = daily.Concat(hourly).Distinct(StringComparer.Ordinal).Where(WeatherRules.IsStationId).ToList();
        if (missing.Count == 0)
        {
            return;
        }

        context.WeatherObservationStations.AddRange(missing.Select(id => new WeatherObservationStation { StationId = id }));
        await context.SaveChangesAsync(cancellationToken);
        context.ChangeTracker.Clear();
    }

    private static TimeSpan Min(TimeSpan left, TimeSpan right) => left < right ? left : right;
}
