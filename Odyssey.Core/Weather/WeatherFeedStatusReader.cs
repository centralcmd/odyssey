using Microsoft.EntityFrameworkCore;
using Odyssey.Context;
using Odyssey.Dtos.Journal;

namespace Odyssey.Core.Weather;

/// <summary>
/// The Admin row's <c>feeds</c> array (issue #696 §5.4): per feed its switch, whether the cap suspends it, the forward
/// status and the backfill state with what remains. Reads only; it never creates a schedule row.
/// </summary>
internal sealed class WeatherFeedStatusReader(OdysseyContext context, WeatherFeedProviderState provider, TimeProvider time)
{
    public async Task<IReadOnlyDictionary<Guid, IReadOnlyList<WeatherPointFeed>>> FeedsAsync(
        IReadOnlyList<WeatherPoint> points, WeatherSettings configured, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var today = DateOnly.FromDateTime(now);
        var ids = points.Select(p => p.WeatherPointId).ToList();
        var served = await WeatherFeedQueue.ServedAsync(context, configured.MaxTrackedPoints, cancellationToken);
        var schedules = (await context.WeatherFeedSchedules.AsNoTracking()
                .Where(s => ids.Contains(s.WeatherPointId))
                .ToListAsync(cancellationToken))
            .ToDictionary(s => (s.WeatherPointId, s.Kind));
        var planner = new WeatherFeedPlanner(context, provider);
        var limit = configured.FeedBackfillDailyLimit;

        var result = new Dictionary<Guid, IReadOnlyList<WeatherPointFeed>>();
        foreach (var point in points)
        {
            WeatherSiteTimeline? timeline = null;
            var feeds = new List<WeatherPointFeed>(WeatherFeedQueue.DisplayOrder.Count);
            foreach (var kind in WeatherFeedQueue.DisplayOrder)
            {
                var enabled = WeatherFeedFetchService.Enabled(point, kind);
                schedules.TryGetValue((point.WeatherPointId, kind), out var schedule);
                var usedToday = schedule?.BackfillBudgetDateUtc == today ? schedule.BackfillRequestsUsed : 0;
                var backfill = new WeatherPointFeedBackfill
                {
                    RequestsUsedToday = usedToday,
                    FailureKind = schedule?.BackfillFailureKind,
                };

                if (enabled && point.PurgeStartedAt is null && (kind == WeatherFeedKind.AirQuality || point.HistoryEnabled))
                {
                    timeline ??= await new WeatherFetchServiceTimeline(context).LoadAsync(point.WeatherPointId, cancellationToken);
                    var site = timeline.Sites.FirstOrDefault(s => s.SiteVersion == point.CurrentSiteVersion);
                    if (site is not null)
                    {
                        var state = new WeatherFeedFetchService.PointState(
                            point, timeline, site, schedule ?? new WeatherFeedSchedule { WeatherPointId = point.WeatherPointId, Kind = kind });
                        (backfill.Remaining, backfill.State) = await StateAsync(planner, state, kind, now, cancellationToken);
                        if (backfill.Remaining > 0 && backfill.State is WeatherFeedBackfillState.Pending or WeatherFeedBackfillState.InProgress
                            && (limit <= 0 || usedToday >= limit))
                        {
                            backfill.State = WeatherFeedBackfillState.Paused;
                        }
                    }
                }

                feeds.Add(new WeatherPointFeed
                {
                    Kind = kind,
                    Enabled = enabled,
                    TrackingSuspended = enabled && point.PurgeStartedAt is null && !served[kind].Contains(point.WeatherPointId),
                    LastSuccessUtc = Utc(schedule?.LastSuccessUtc),
                    FailureKind = schedule?.FailureKind,
                    Backfill = backfill,
                });
            }

            result[point.WeatherPointId] = feeds;
        }

        return result;
    }

    private async Task<(int Remaining, WeatherFeedBackfillState State)> StateAsync(
        WeatherFeedPlanner planner, WeatherFeedFetchService.PointState state, WeatherFeedKind kind, DateTime now, CancellationToken cancellationToken)
    {
        var schedule = state.Schedule;
        var started = schedule.BackfillBudgetDateUtc is not null;
        switch (kind)
        {
            case WeatherFeedKind.Alerts:
                {
                    var plan = await planner.ArchivePlanAsync(state, now, cancellationToken);
                    return plan.Remaining == 0 ? (0, WeatherFeedBackfillState.Complete)
                        : plan.WaitingForProvider ? (plan.Remaining, WeatherFeedBackfillState.WaitingForProvider)
                        : (plan.Remaining, started ? WeatherFeedBackfillState.InProgress : WeatherFeedBackfillState.Pending);
                }

            case WeatherFeedKind.AirQuality:
                {
                    if (schedule.BackfillDoneSiteVersion == state.Site.SiteVersion)
                    {
                        return (0, WeatherFeedBackfillState.Complete);
                    }

                    var remaining = planner.AirQualityRemaining(schedule, state.Site.SiteVersion, now);
                    return (remaining, started || schedule.BackfillCursorUtc is not null
                        ? WeatherFeedBackfillState.InProgress
                        : WeatherFeedBackfillState.Pending);
                }

            default:
                {
                    var plan = await planner.AstronomyPlanAsync(state, kind, now, cancellationToken);
                    return plan.Remaining == 0
                        ? (0, WeatherFeedBackfillState.Complete)
                        : (plan.Remaining, started ? WeatherFeedBackfillState.InProgress : WeatherFeedBackfillState.Pending);
                }
        }
    }

    private static DateTime? Utc(DateTime? value) => value is { } v ? DateTime.SpecifyKind(v, DateTimeKind.Utc) : null;
}
