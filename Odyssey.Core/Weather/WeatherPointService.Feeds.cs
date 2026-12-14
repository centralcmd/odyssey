using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Odyssey.Context;
using Odyssey.Core.Pagination;
using Odyssey.Dtos;
using Odyssey.Dtos.Weather;

namespace Odyssey.Core.Weather;

public partial class WeatherPointService
{
    /// <summary>
    /// Makes the enabled alert and air-quality feeds due: <c>NextFetchAfterUtc = max(now, ExpiresAtUtc)</c>. It never
    /// bypasses MET's <c>Expires</c>, and a feed in backoff is left alone. Saved without rotating a fence, so it never
    /// discards a fetch in flight. Returns how many were queued.
    /// </summary>
    private async Task<int> QueueFeedsAsync(WeatherPoint point, CancellationToken cancellationToken)
    {
        var kinds = new List<WeatherFeedKind>();
        if (point.AlertsEnabled)
        {
            kinds.Add(WeatherFeedKind.Alerts);
        }

        if (point.AirQualityEnabled)
        {
            kinds.Add(WeatherFeedKind.AirQuality);
        }

        if (kinds.Count == 0)
        {
            return 0;
        }

        var now = Now;
        var schedules = await context.WeatherFeedSchedules
            .Where(s => s.WeatherPointId == point.WeatherPointId && kinds.Contains(s.Kind))
            .ToListAsync(cancellationToken);
        var queued = 0;
        foreach (var kind in kinds)
        {
            var schedule = schedules.FirstOrDefault(s => s.Kind == kind);
            if (schedule is null)
            {
                context.WeatherFeedSchedules.Add(NewFeedSchedule(point.WeatherPointId, kind));
                queued++;
                continue;
            }

            if (schedule.FailureKind is not null && schedule.NextFetchAfterUtc is { } pause && pause > now)
            {
                continue;
            }

            schedule.NextFetchAfterUtc = schedule.ExpiresAtUtc is { } expires && expires > now ? expires : now;
            queued++;
        }

        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            // A fetch claimed the row meanwhile; it is being fetched anyway.
            context.ChangeTracker.Clear();
        }

        return queued;
    }

    // ── Shared ────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Tracked points in cap order — the one definition the scheduler and the Admin list share (§3 Tracked cap): of
    /// the tracked, forecast-on, not-purging points ordered by <c>EnabledAt</c>, only the first <i>N</i> refresh.
    /// Linked places never count (AC 8).
    /// </summary>
    public static IQueryable<WeatherPoint> TrackedQueue(OdysseyContext context) =>
        context.WeatherPoints.AsNoTracking()
            .Where(p => p.ForecastEnabled && p.IsTracked && p.PurgeStartedAt == null)
            .OrderBy(p => p.EnabledAt).ThenBy(p => p.WeatherPointId);

    // ── Feeds (issue #696) ────────────────────────────────────────────────────────────────────────

    /// <summary>The four feed switches of one write.</summary>
    private readonly record struct FeedSwitches(bool Alerts, bool Sun, bool Moon, bool AirQuality)
    {
        public static FeedSwitches Of(WeatherPoint point) => new(point.AlertsEnabled, point.SunEnabled, point.MoonEnabled, point.AirQualityEnabled);

        public bool Any => Alerts || Sun || Moon || AirQuality;

        public IEnumerable<WeatherFeedKind> On => WeatherFeedQueue.DisplayOrder.Where(Get);

        public bool Get(WeatherFeedKind kind) => kind switch
        {
            WeatherFeedKind.Alerts => Alerts,
            WeatherFeedKind.Sun => Sun,
            WeatherFeedKind.Moon => Moon,
            _ => AirQuality,
        };

        public void ApplyTo(WeatherPoint point)
        {
            point.AlertsEnabled = Alerts;
            point.SunEnabled = Sun;
            point.MoonEnabled = Moon;
            point.AirQualityEnabled = AirQuality;
        }
    }

    private static WeatherFeedSchedule NewFeedSchedule(Guid pointId, WeatherFeedKind kind) =>
        new() { WeatherPointId = pointId, Kind = kind, Version = Guid.NewGuid() };

    /// <summary>
    /// The feed half of an update's fences (issue #696 §3): a switched feed's schedule rotates (and is created the first
    /// time it turns on); a move, a window edit or a history switch rotates every feed schedule of the point. A move also
    /// resets the forward expiry, both backoffs, the air-quality run backfill and area, so the new site is fetched at once.
    /// </summary>
    private async Task ApplyFeedFencesAsync(
        Guid pointId, IReadOnlyCollection<WeatherFeedKind> switched, IReadOnlyCollection<WeatherFeedKind> turnedOn, bool all, bool moved,
        DateTime now, CancellationToken cancellationToken)
    {
        if (switched.Count == 0 && !all)
        {
            return;
        }

        var schedules = await context.WeatherFeedSchedules.Where(s => s.WeatherPointId == pointId).ToListAsync(cancellationToken);
        foreach (var kind in turnedOn.Where(k => schedules.All(s => s.Kind != k)))
        {
            context.WeatherFeedSchedules.Add(NewFeedSchedule(pointId, kind));
        }

        foreach (var schedule in schedules.Where(s => all || switched.Contains(s.Kind)))
        {
            schedule.Version = Guid.NewGuid();
            schedule.LeaseUntilUtc = null;
            if (turnedOn.Contains(schedule.Kind) && schedule.FailureKind is null && schedule.NextFetchAfterUtc > now)
            {
                schedule.NextFetchAfterUtc = now;
            }

            if (moved)
            {
                schedule.ExpiresAtUtc = null;
                schedule.NextFetchAfterUtc = null;
                schedule.FailureKind = null;
                schedule.ConsecutiveFailures = 0;
                schedule.NextBackfillAfterUtc = null;
                schedule.BackfillFailureKind = null;
                schedule.BackfillConsecutiveFailures = 0;
                schedule.BackfillCursorUtc = null;
                schedule.AreaName = null;
            }
        }
    }

    /// <summary>
    /// At most <c>WeatherMaxTrackedPoints</c> points per feed (issue #696 §3): turning one on beyond it is a <c>422</c>
    /// naming the switch, in the shape of <see cref="EnsureTrackedCapacityAsync"/>.
    /// </summary>
    private async Task EnsureFeedCapacityAsync(WeatherFeedKind kind, Guid? pointId, WeatherSettings configured, CancellationToken cancellationToken)
    {
        var count = await WeatherFeedQueue.Enabled(context.WeatherPoints.AsNoTracking(), kind)
            .CountAsync(p => p.WeatherPointId != pointId, cancellationToken);
        if (count >= configured.MaxTrackedPoints)
        {
            var field = char.ToLowerInvariant(kind.ToString()[0]) + kind.ToString()[1..] + "Enabled";
            throw new DomainUnprocessableException(
                $"{configured.MaxTrackedPoints} of {configured.MaxTrackedPoints} weather points already have this feed on. Turn it off for another point, or raise the limit in System settings.",
                field);
        }
    }

    /// <summary>
    /// At most <c>WeatherMaxTrackedPoints</c> points with hourly history on (issue #724 §5), counted under the cap gate
    /// in the caller's transaction: a <c>422</c> keyed <c>hourlyHistoryEnabled</c>.
    /// </summary>
    private async Task EnsureHourlyCapacityAsync(Guid? pointId, WeatherSettings configured, CancellationToken cancellationToken)
    {
        await WeatherCapGates.EnterAsync(context, WeatherCapGates.HourlyHistory, cancellationToken);
        var count = await WeatherCapGates.CountHourlyAsync(context, pointId, cancellationToken);
        if (count >= configured.MaxTrackedPoints)
        {
            throw new DomainUnprocessableException(
                $"{configured.MaxTrackedPoints} of {configured.MaxTrackedPoints} weather points already keep hourly history. Turn it off for another point, or raise the limit in System settings.",
                HourlyField);
        }
    }

    private const string HourlyField = "hourlyHistoryEnabled";

    private static DomainUnprocessableException HourlyNeedsHistory() =>
        new("Hourly history needs measured history on. Turn measured history on first.", HourlyField);

    /// <summary>Every hourly progress column back to its start; the day's request budget stays.</summary>
    private static void ResetHourly(WeatherPointSchedule schedule)
    {
        schedule.HourlyCheckedAtUtc = null;
        schedule.HourlyChunkDays = WeatherHourlyRules.DefaultChunkDays;
        schedule.HourlyChunkCeilingDays = null;
        schedule.HourlyFailureKind = null;
        schedule.HourlyConsecutiveFailures = 0;
        schedule.NextHourlyFetchAfterUtc = null;
    }

    private async Task EnsureTrackedCapacityAsync(Guid? pointId, WeatherSettings configured, CancellationToken cancellationToken)
    {
        var tracked = await TrackedQueue(context).CountAsync(p => p.WeatherPointId != pointId, cancellationToken);
        if (tracked >= configured.MaxTrackedPoints)
        {
            throw new DomainUnprocessableException(
                $"{configured.MaxTrackedPoints} of {configured.MaxTrackedPoints} scheduled weather points are in use. Turn scheduling off for another point, or raise the limit in System settings.",
                "isTracked");
        }
    }
}
