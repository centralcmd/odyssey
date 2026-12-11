using Microsoft.EntityFrameworkCore;
using Odyssey.Context;
using Odyssey.Dtos.Journal;

using PointState = Odyssey.Core.Weather.WeatherFeedFetchService.PointState;

namespace Odyssey.Core.Weather;

/// <summary>
/// What a feed's backfill still has to fetch (issue #696 §4.3): shared by the fetch, which asks for the next item, and
/// the Admin row, which shows how many remain. Reads only.
/// </summary>
internal sealed class WeatherFeedPlanner(OdysseyContext context, WeatherFeedProviderState provider)
{
    /// <summary>The effective backfill range of the current site: the history windows, clipped to its owned dates and yesterday.</summary>
    private async Task<List<WeatherDateRange>> EffectiveRangeAsync(PointState state, DateTime now, CancellationToken cancellationToken)
    {
        var windows = await context.WeatherPointHistoryWindows.AsNoTracking()
            .Where(w => w.WeatherPointId == state.Point.WeatherPointId)
            .Select(w => new WeatherWindow(w.FromDate, w.ToDate))
            .ToListAsync(cancellationToken);
        var firstOwned = state.Site.SiteVersion == 1 ? WeatherRules.HistoryFloor : state.Timeline.FirstOwnedDate(state.Site);
        if (firstOwned < WeatherRules.HistoryFloor)
        {
            firstOwned = WeatherRules.HistoryFloor;
        }

        var yesterday = WeatherSiteTimeline.LocalDate(now, state.Site).AddDays(-1);
        return WeatherHistoryPlan.Effective(windows, firstOwned, yesterday);
    }

    internal sealed record AstronomyPlan(DateOnly? Next, int Remaining);

    /// <summary>
    /// The newest missing past date in the effective range, and how many are missing. The scan reads stored dates in
    /// chunks, newest first, so a nearly finished 1950-wide window costs a few small queries.
    /// </summary>
    internal async Task<AstronomyPlan> AstronomyPlanAsync(PointState state, WeatherFeedKind kind, DateTime now, CancellationToken cancellationToken)
    {
        var ranges = await EffectiveRangeAsync(state, now, cancellationToken);
        var total = ranges.Sum(r => r.To.DayNumber - r.From.DayNumber + 1);
        if (total == 0)
        {
            return new AstronomyPlan(null, 0);
        }

        var pointId = state.Point.WeatherPointId;
        var version = state.Site.SiteVersion;
        var days = context.WeatherAstronomyDays.AsNoTracking().Where(d => d.WeatherPointId == pointId);
        var owned = kind == WeatherFeedKind.Sun
            ? days.Where(d => d.SunFetchedAtUtc != null && d.SunSiteVersion == version)
            : days.Where(d => d.MoonFetchedAtUtc != null && d.MoonSiteVersion == version);
        var from = ranges[0].From;
        var to = ranges[^1].To;
        var storedInRange = await owned.Where(d => d.LocalDate >= from && d.LocalDate <= to).Select(d => d.LocalDate).ToListAsync(cancellationToken);
        var stored = storedInRange.Where(d => ranges.Any(r => d >= r.From && d <= r.To)).ToHashSet();
        var remaining = total - stored.Count;
        if (remaining <= 0)
        {
            return new AstronomyPlan(null, 0);
        }

        foreach (var range in ranges.AsEnumerable().Reverse())
        {
            for (var date = range.To; date >= range.From; date = date.AddDays(-1))
            {
                if (!stored.Contains(date))
                {
                    return new AstronomyPlan(date, remaining);
                }
            }
        }

        return new AstronomyPlan(null, 0);
    }

    internal sealed record ArchivePlan(DateOnly? Next, int Remaining, bool WaitingForProvider);

    /// <summary>
    /// The archive months of the effective range, newest first, from 2019-01 to MET's latest archived month (when
    /// known), less those fetched for the current site and those skipped after repeated failures.
    /// </summary>
    internal async Task<ArchivePlan> ArchivePlanAsync(PointState state, DateTime now, CancellationToken cancellationToken)
    {
        var ranges = await EffectiveRangeAsync(state, now, cancellationToken);
        var months = new SortedSet<DateOnly>();
        foreach (var range in ranges)
        {
            var month = new DateOnly(range.From.Year, range.From.Month, 1);
            var last = new DateOnly(range.To.Year, range.To.Month, 1);
            if (month < WeatherFeedFetchService.ArchiveFloor)
            {
                month = WeatherFeedFetchService.ArchiveFloor;
            }

            for (; month <= last; month = month.AddMonths(1))
            {
                months.Add(month);
            }
        }

        if (months.Count == 0)
        {
            return new ArchivePlan(null, 0, false);
        }

        var pointId = state.Point.WeatherPointId;
        var version = state.Site.SiteVersion;
        var rows = await context.WeatherAlertArchiveMonths.AsNoTracking()
            .Where(m => m.WeatherPointId == pointId && m.SiteVersion == version)
            .Select(m => new { m.Period, m.FetchedAtUtc, m.SkipUntilUtc })
            .ToListAsync(cancellationToken);
        var done = rows.Where(r => r.FetchedAtUtc != null).Select(r => r.Period).ToHashSet();
        var skipped = rows.Where(r => r.FetchedAtUtc == null && r.SkipUntilUtc > now).Select(r => r.Period).ToHashSet();
        var pending = months.Where(m => !done.Contains(m)).ToList();
        var latest = provider.LatestArchivedMonth;
        var askable = pending.Where(m => !skipped.Contains(m) && (latest is null || m <= latest)).ToList();
        var waiting = askable.Count == 0 && pending.Count > 0 && latest is not null && pending.All(m => m > latest);
        return new ArchivePlan(askable.Count == 0 ? null : askable[^1], pending.Count, waiting);
    }

    /// <summary>How many retained runs the air-quality backfill has left for the current site.</summary>
    internal int AirQualityRemaining(WeatherFeedSchedule schedule, int currentSite, DateTime now)
    {
        if (schedule.BackfillDoneSiteVersion == currentSite)
        {
            return 0;
        }

        return provider.Reftimes(now) is { Count: > 1 } reftimes
            ? reftimes.Count(r => r < reftimes.Max() && (schedule.BackfillCursorUtc is null || r > schedule.BackfillCursorUtc))
            : 0;
    }

}
