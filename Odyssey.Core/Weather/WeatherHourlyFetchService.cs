using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Odyssey.Dtos.Weather;
using Odyssey.Context;
using Odyssey.Context.Secrets;
using Odyssey.Core.SystemSettings;
using Odyssey.Dtos.Application;
using Odyssey.Dtos.Journal;

namespace Odyssey.Core.Weather;

/// <summary>
/// Which points the hourly step serves (issue #724 §3 item 4): the effective points (hourly switch and history on, not
/// purging) in the order <c>HourlyHistoryEnabledAt</c>, then id, cut at <c>WeatherMaxTrackedPoints</c>. The cut is
/// enforced at fetch time too, so even a missed race on the switch fetches for no more than the cap.
/// </summary>
public static class WeatherHourlyQueue
{
    public static IQueryable<WeatherPoint> Effective(IQueryable<WeatherPoint> points) =>
        points.Where(p => p.HourlyHistoryEnabled && p.HistoryEnabled && p.PurgeStartedAt == null)
            .OrderBy(p => p.HourlyHistoryEnabledAt)
            .ThenBy(p => p.WeatherPointId);

    public static async Task<IReadOnlyList<Guid>> ServedAsync(OdysseyContext context, int maxTrackedPoints, CancellationToken cancellationToken) =>
        await Effective(context.WeatherPoints.AsNoTracking())
            .Select(p => p.WeatherPointId)
            .Take(maxTrackedPoints)
            .ToListAsync(cancellationToken);
}

/// <summary>
/// The hourly step of the observation fetch (issue #724 §3.1): the hourly station match, the re-check of the newest
/// days and the backfill of every history window, newest first. Every call sends at most one Frost request, and every
/// request is claimed against the point's daily budget before it is sent.
/// </summary>
public sealed class WeatherHourlyFetchService(
    OdysseyContext context,
    IWeatherHourlySource source,
    IWeatherSettingsLookup settings,
    ISecretSettingsReader secrets,
    IWeatherFrostPause pause,
    TimeProvider time,
    ILogger<WeatherHourlyFetchService> logger)
{
    private DateTime Now => time.GetUtcNow().UtcDateTime;

    /// <summary>
    /// One hourly call for one point. The caller runs it only when the daily step sent no request in the same call, and
    /// only while no Frost pause holds. Returns whether a request was sent.
    /// </summary>
    public async Task<bool> FetchHourlyAsync(Guid pointId, CancellationToken cancellationToken, WeatherObservationTally? tally = null)
    {
        var configured = await settings.GetAsync(cancellationToken);
        var secret = await secrets.GetAsync(SecretSettingKeys.WeatherFrostClientId, cancellationToken);
        if (configured.Contact is not { } contact || !secret.TryGetValue(out var clientId))
        {
            return false;
        }

        var now = Now;
        if (await WeatherFrostPause.UntilAsync(context, now, cancellationToken) is not null)
        {
            return false;
        }

        var served = await WeatherHourlyQueue.ServedAsync(context, configured.MaxTrackedPoints, cancellationToken);
        if (!served.Contains(pointId))
        {
            return false;
        }

        var weather = await context.WeatherPoints.FirstOrDefaultAsync(w => w.WeatherPointId == pointId, cancellationToken);
        var schedule = await context.WeatherPointSchedules.FirstOrDefaultAsync(s => s.WeatherPointId == pointId, cancellationToken);
        if (weather is null || schedule is null || schedule.NextHourlyFetchAfterUtc > now || schedule.LeaseUntilUtc > now)
        {
            return false;
        }

        // The match prefers each group's daily station, so it waits until all four daily groups have resolved.
        var daily = await context.WeatherStations.AsNoTracking().Where(s => s.WeatherPointId == pointId).ToListAsync(cancellationToken);
        if (daily.Count < WeatherStationGroups.All.Count)
        {
            return false;
        }

        var timeline = new WeatherSiteTimeline(await context.WeatherPointSites.AsNoTracking()
            .Where(s => s.WeatherPointId == pointId)
            .ToListAsync(cancellationToken));
        var site = timeline.Current;

        // The budget counts per UTC day; a new day resets it. Spent, the step waits for the next UTC midnight.
        var utcToday = DateOnly.FromDateTime(now);
        if (schedule.HourlyBudgetDateUtc != utcToday)
        {
            schedule.HourlyBudgetDateUtc = utcToday;
            schedule.HourlyRequestsUsed = 0;
        }

        if (schedule.HourlyRequestsUsed >= configured.HourlyDailyRequestLimit)
        {
            schedule.NextHourlyFetchAfterUtc = utcToday.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
            await IdleSaveAsync(cancellationToken);
            return false;
        }

        var stations = await context.WeatherHourlyStations.Where(s => s.WeatherPointId == pointId).ToListAsync(cancellationToken);
        var query = new WeatherSiteQuery(site.Latitude, site.Longitude, site.AltitudeMeters);
        if (PendingGroup(stations, now) is { } group)
        {
            return await MatchAsync(weather, schedule, site, query, group, daily, stations, contact, clientId, tally, cancellationToken);
        }

        return await FetchAsync(schedule, timeline, site, stations, contact, clientId, tally, cancellationToken);
    }

    /// <summary>The first hourly group with no row, or with an empty row older than the weekly retry.</summary>
    internal static WeatherMeasureGroup? PendingGroup(IReadOnlyCollection<WeatherHourlyStation> stations, DateTime now)
    {
        foreach (var group in FrostHourlySource.Groups)
        {
            var row = stations.FirstOrDefault(s => s.Group == group);
            if (row is null || (row.StationId is null && row.ResolvedAtUtc <= now.AddDays(-WeatherHourlyRules.EmptyLookupRetryDays)))
            {
                return group;
            }
        }

        return null;
    }

    // ── The station match (§3.1 step 3) ───────────────────────────────────────────────────────────

    private async Task<bool> MatchAsync(
        WeatherPoint weather, WeatherPointSchedule schedule, WeatherPointSite site, WeatherSiteQuery query, WeatherMeasureGroup group,
        IReadOnlyList<WeatherStation> daily, List<WeatherHourlyStation> stations, string contact, string clientId,
        WeatherObservationTally? tally, CancellationToken cancellationToken)
    {
        var pointId = weather.WeatherPointId;
        var dailyStation = daily.FirstOrDefault(s => s.Group == group);
        var candidates = await context.WeatherHourlyStationCandidates
            .Where(c => c.WeatherPointId == pointId && c.Group == group)
            .ToListAsync(cancellationToken);
        var now = Now;

        // Counted in the claim's own save, before the request leaves: a fenced-off save after the call keeps the count.
        schedule.HourlyRequestsUsed++;
        if (!await ClaimAsync(schedule, now, cancellationToken))
        {
            return false;
        }

        if (candidates.Count == 0)
        {
            // Call 1: the nearest stations reporting the group's hourly element.
            var found = await source.FindCandidatesAsync(query, group, contact, clientId, cancellationToken);
            now = Now;
            tally?.Attempt();
            if (!found.Succeeded)
            {
                await FailAsync(schedule, found.FailureKind, found.RetryAfter, now, tally, cancellationToken);
                await FencedSaveAsync(schedule, site.SiteVersion, cancellationToken);
                return true;
            }

            var kept = found.Candidates.Select(c => new WeatherHourlyStationCandidate
            {
                WeatherPointId = pointId,
                Group = group,
                StationId = c.Id,
                Name = WeatherStationText.Clean(c.Name, WeatherRules.StationNameMaxLength),
                DistanceKm = Math.Round((decimal)c.DistanceKm, 1),
                AltitudeMeters = c.AltitudeMeters,
            }).ToList();

            // The daily station is always a candidate: it can fall outside the ten nearest.
            if (dailyStation is { StationId: { } dailyId } && WeatherRules.IsStationId(dailyId)
                && kept.All(c => !string.Equals(c.StationId, dailyId, StringComparison.Ordinal)))
            {
                kept.Add(new WeatherHourlyStationCandidate
                {
                    WeatherPointId = pointId,
                    Group = group,
                    StationId = dailyId,
                    Name = dailyStation.Name,
                    DistanceKm = dailyStation.DistanceKm ?? 0,
                    AltitudeMeters = dailyStation.AltitudeMeters,
                });
            }

            if (kept.Count == 0)
            {
                // Nothing in reach: an empty row, looked up again at most once a week.
                Resolve(stations, pointId, group, null, sameAsDaily: false, now);
            }
            else
            {
                context.WeatherHourlyStationCandidates.AddRange(kept);
            }

            Succeed(schedule, now);
            await FencedSaveAsync(schedule, site.SiteVersion, cancellationToken);
            return true;
        }

        // Call 2: which candidates hold a current PT1H series. Ids are re-validated as they are read back.
        var usable = candidates.Where(c => WeatherRules.IsStationId(c.StationId)).ToList();
        var available = await source.FindHourlyStationsAsync(
            usable.Select(c => c.StationId).ToList(), group, contact, clientId, cancellationToken);
        now = Now;
        tally?.Attempt();
        if (!available.Succeeded)
        {
            await FailAsync(schedule, available.FailureKind, available.RetryAfter, now, tally, cancellationToken);
            await FencedSaveAsync(schedule, site.SiteVersion, cancellationToken);
            return true;
        }

        var qualifying = usable.Where(c => available.Stations.Contains(c.StationId)).ToList();
        var chosen = dailyStation?.StationId is { } preferred && qualifying.FirstOrDefault(c => c.StationId == preferred) is { } same
            ? same
            : qualifying.OrderBy(c => c.DistanceKm).ThenBy(c => c.StationId, StringComparer.Ordinal).FirstOrDefault();
        var sameAsDaily = chosen is not null && chosen.StationId == dailyStation?.StationId;

        context.WeatherHourlyStationCandidates.RemoveRange(candidates);
        Resolve(stations, pointId, group, chosen, sameAsDaily, now);
        Succeed(schedule, now);
        await FencedSaveAsync(schedule, site.SiteVersion, cancellationToken);
        return true;
    }

    /// <summary>
    /// Writes a group's hourly station. A match only ever fills a missing or empty row: a station change reaches the
    /// hourly step through the daily one, which drops the row and the coverage together (§9).
    /// </summary>
    private void Resolve(
        List<WeatherHourlyStation> stations, Guid pointId, WeatherMeasureGroup group, WeatherHourlyStationCandidate? chosen,
        bool sameAsDaily, DateTime now)
    {
        var row = stations.FirstOrDefault(s => s.Group == group);
        if (row is null)
        {
            row = new WeatherHourlyStation { WeatherPointId = pointId, Group = group };
            context.WeatherHourlyStations.Add(row);
            stations.Add(row);
        }

        row.StationId = chosen?.StationId;
        row.Name = chosen?.Name;
        row.DistanceKm = chosen?.DistanceKm;
        row.AltitudeMeters = chosen?.AltitudeMeters;
        row.SameAsDaily = sameAsDaily;
        row.ResolvedAtUtc = now;
    }

    // ── The fetch (§3.1 steps 4–7) ────────────────────────────────────────────────────────────────

    private async Task<bool> FetchAsync(
        WeatherPointSchedule schedule, WeatherSiteTimeline timeline, WeatherPointSite site, List<WeatherHourlyStation> stations,
        string contact, string clientId, WeatherObservationTally? tally, CancellationToken cancellationToken)
    {
        var pointId = schedule.WeatherPointId;
        var now = Now;
        var chosen = stations.Where(s => s.StationId is not null).ToDictionary(s => s.Group, s => s.StationId!);
        if (chosen.Count == 0)
        {
            // Every group is empty: wait for the earliest weekly retry.
            schedule.NextHourlyFetchAfterUtc = stations.Min(s => s.ResolvedAtUtc).AddDays(WeatherHourlyRules.EmptyLookupRetryDays);
            await IdleSaveAsync(cancellationToken);
            return false;
        }

        var zone = WeatherSiteTimeline.Zone(site);
        var today = WeatherSiteTimeline.LocalDate(now, site);
        var lastComplete = today.AddDays(-1);
        var firstOwned = site.SiteVersion == 1 ? DateOnly.MinValue : timeline.FirstOwnedDate(site);
        var recheckFrom = Max(firstOwned, lastComplete.AddDays(-(WeatherHourlyRules.RecheckDays - 1)));

        var windows = await context.WeatherPointHistoryWindows.AsNoTracking()
            .Where(w => w.WeatherPointId == pointId)
            .Select(w => new WeatherWindow(w.FromDate, w.ToDate))
            .ToListAsync(cancellationToken);
        var coverage = await context.WeatherObservationHourCoverages
            .Where(c => c.WeatherPointId == pointId && c.SiteVersion == site.SiteVersion)
            .OrderBy(c => c.FromDate)
            .ToListAsync(cancellationToken);

        var recheck = recheckFrom <= lastComplete
            ? WeatherHistoryPlan.ClipToWindows(new WeatherDateRange(recheckFrom, lastComplete), windows)
            : [];
        var recheckDue = recheck.Count > 0
            && (schedule.HourlyCheckedAtUtc is not { } checkedAt || checkedAt <= now.AddHours(-WeatherHourlyRules.RecheckIntervalHours));

        // Coverage never reaches into the newest days: they are only re-checked, so late hours are still picked up.
        var backfillThrough = recheckFrom.AddDays(-1);
        var gaps = WeatherHistoryPlan.Gaps(windows, Ranges(coverage), firstOwned, backfillThrough);
        if (!recheckDue && gaps.Count == 0)
        {
            schedule.NextHourlyFetchAfterUtc = recheck.Count > 0 && schedule.HourlyCheckedAtUtc is { } last
                ? last.AddHours(WeatherHourlyRules.RecheckIntervalHours)
                : now.AddHours(24);
            await IdleSaveAsync(cancellationToken);
            return false;
        }

        // Counted in the claim's own save, before the request leaves (as in the match).
        schedule.HourlyRequestsUsed++;
        if (!await ClaimAsync(schedule, now, cancellationToken))
        {
            return false;
        }

        var chunkDays = Math.Clamp(schedule.HourlyChunkDays, WeatherHourlyRules.MinChunkDays, WeatherHourlyRules.MaxChunkDays);
        var parts = recheckDue ? recheck : WeatherFetchService.BackfillParts(gaps, chunkDays);
        var from = parts[0].From;
        var to = parts[^1].To;
        var fromUtc = WeatherSiteTimeline.StartOfDayUtc(from, zone);
        var toUtc = WeatherSiteTimeline.StartOfDayUtc(to.AddDays(1), zone);

        var stationGroups = chosen
            .GroupBy(c => c.Value, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => (IReadOnlySet<WeatherMeasureGroup>)g.Select(c => c.Key).ToHashSet(), StringComparer.Ordinal);

        var fetched = await source.FetchHourlyAsync(stationGroups, fromUtc, toUtc, contact, clientId, cancellationToken);
        now = Now;
        tally?.Attempt();

        if (!fetched.Succeeded && fetched.FailureKind == WeatherFetchFailureKind.ResponseTooLarge && !recheckDue)
        {
            // The size cap changes the chunk only: no coverage, no backoff. At the floor the date is covered with
            // nothing stored, so the step always reaches an end state.
            var sent = to.DayNumber - from.DayNumber + 1;
            schedule.HourlyChunkCeilingDays = Math.Min(schedule.HourlyChunkCeilingDays ?? int.MaxValue, sent);
            if (sent <= WeatherHourlyRules.MinChunkDays)
            {
                logger.LogWarning(
                    "An hourly Frost answer for point {WeatherPointId} exceeds the size cap at one day; the day is covered with nothing stored.",
                    pointId);
                AddCoverage(coverage, pointId, site.SiteVersion, new WeatherDateRange(from, to));
            }

            schedule.HourlyChunkDays = Math.Max(WeatherHourlyRules.MinChunkDays, Math.Min(chunkDays, sent) / 2);
            schedule.HourlyFailureKind = WeatherFetchFailureKind.ResponseTooLarge;
            schedule.NextHourlyFetchAfterUtc = now;
            await FencedSaveAsync(schedule, site.SiteVersion, cancellationToken);
            return true;
        }

        if (!fetched.Succeeded)
        {
            await FailAsync(schedule, fetched.FailureKind, fetched.RetryAfter, now, tally, cancellationToken);
            await FencedSaveAsync(schedule, site.SiteVersion, cancellationToken);
            return true;
        }

        // Only hours this site owns, inside the asked dates (the hull of several gaps also returns the days between).
        var owned = fetched.Hours
            .Where(h => timeline.SiteForInstant(h.HourUtc).SiteVersion == site.SiteVersion)
            .Where(h => parts.Any(p => p.Contains(WeatherSiteTimeline.LocalDate(h.HourUtc, site))))
            .ToList();
        await UpsertAsync(pointId, site.SiteVersion, chosen, owned, fromUtc, toUtc, now, cancellationToken);

        if (recheckDue)
        {
            schedule.HourlyCheckedAtUtc = now;
        }
        else
        {
            // Coverage advances by the dates asked for, also on an empty answer.
            foreach (var part in parts)
            {
                AddCoverage(coverage, pointId, site.SiteVersion, part);
            }

            var doubled = Math.Min(WeatherHourlyRules.MaxChunkDays, chunkDays * 2);
            if (schedule.HourlyChunkCeilingDays is { } ceiling && doubled >= ceiling)
            {
                doubled = Math.Max(chunkDays, ceiling - 1);
            }

            schedule.HourlyChunkDays = Math.Max(WeatherHourlyRules.MinChunkDays, doubled);
        }

        Succeed(schedule, now);
        var moreBackfill = WeatherHistoryPlan.Gaps(windows, Ranges(coverage), firstOwned, backfillThrough).Count > 0;
        schedule.NextHourlyFetchAfterUtc = moreBackfill ? now : (schedule.HourlyCheckedAtUtc ?? now).AddHours(WeatherHourlyRules.RecheckIntervalHours);
        await FencedSaveAsync(schedule, site.SiteVersion, cancellationToken);
        return true;
    }

    /// <summary>
    /// Merges one answer into the stored hours (§8): load, change in memory, save once with the fence. Each group is
    /// merged on its own: a null never overwrites a value, and a value overwrites only when it comes from the row's own
    /// station (a correction) or the group's current station differs from the row's (a re-fetch after a change).
    /// </summary>
    private async Task UpsertAsync(
        Guid pointId, int siteVersion, IReadOnlyDictionary<WeatherMeasureGroup, string> chosen, IReadOnlyList<ObservationHourData> hours,
        DateTime fromUtc, DateTime toUtc, DateTime now, CancellationToken cancellationToken)
    {
        if (hours.Count == 0)
        {
            return;
        }

        var rows = await context.WeatherObservationHours
            .Where(h => h.WeatherPointId == pointId && h.SiteVersion == siteVersion && h.HourUtc >= fromUtc && h.HourUtc < toUtc)
            .ToDictionaryAsync(h => h.HourUtc, cancellationToken);

        foreach (var hour in hours.GroupBy(h => h.HourUtc))
        {
            var row = rows.GetValueOrDefault(hour.Key);
            var fresh = row is null;
            row ??= new WeatherObservationHour { WeatherPointId = pointId, HourUtc = hour.Key, SiteVersion = siteVersion };

            var changed = false;
            foreach (var group in FrostHourlySource.Groups)
            {
                if (!chosen.TryGetValue(group, out var station) || hour.FirstOrDefault(h => h.StationId == station) is not { } data)
                {
                    continue;
                }

                changed |= Merge(row, group, station, chosen[group], data);
            }

            if (!changed)
            {
                continue;
            }

            row.FetchedAtUtc = now;
            if (fresh)
            {
                if (row.AirTemperatureC is null && row.PrecipitationMm is null && row.WindSpeedMps is null && row.MaxWindGustMps is null)
                {
                    continue;
                }

                context.WeatherObservationHours.Add(row);
                rows[hour.Key] = row;
            }
        }
    }

    /// <summary>One group of one hour, by the §8 rule. Returns whether the row changed.</summary>
    internal static bool Merge(WeatherObservationHour row, WeatherMeasureGroup group, string station, string currentStation, ObservationHourData data)
    {
        var (stored, values) = group switch
        {
            WeatherMeasureGroup.Temperature => (row.TemperatureStationId, new[] { data.AirTemperatureC }),
            WeatherMeasureGroup.Precipitation => (row.PrecipitationStationId, new[] { data.PrecipitationMm }),
            _ => (row.WindStationId, new[] { data.WindSpeedMps, data.MaxWindGustMps }),
        };
        var correction = string.Equals(stored, station, StringComparison.Ordinal);
        var refetch = !string.Equals(stored, currentStation, StringComparison.Ordinal);
        if (values.All(v => v is null) || !(correction || refetch || stored is null))
        {
            return false;
        }

        var changed = !string.Equals(stored, station, StringComparison.Ordinal);
        switch (group)
        {
            case WeatherMeasureGroup.Temperature:
                changed |= Set(row.AirTemperatureC, data.AirTemperatureC, v => row.AirTemperatureC = v);
                row.TemperatureStationId = station;
                break;
            case WeatherMeasureGroup.Precipitation:
                changed |= Set(row.PrecipitationMm, data.PrecipitationMm, v => row.PrecipitationMm = v);
                row.PrecipitationStationId = station;
                break;
            default:
                changed |= Set(row.WindSpeedMps, data.WindSpeedMps, v => row.WindSpeedMps = v);
                changed |= Set(row.MaxWindGustMps, data.MaxWindGustMps, v => row.MaxWindGustMps = v);
                row.WindStationId = station;
                break;
        }

        return changed;
    }

    /// <summary>A null never overwrites a value.</summary>
    private static bool Set(decimal? stored, decimal? value, Action<decimal?> write)
    {
        if (value is null || value == stored)
        {
            return false;
        }

        write(value);
        return true;
    }

    // ── Shared ────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// A rate limit pauses every Frost call instance-wide and adds no hourly backoff; any other failure backs off the
    /// hourly step only, never the daily one.
    /// </summary>
    private async Task FailAsync(
        WeatherPointSchedule schedule, WeatherFetchFailureKind? failure, TimeSpan? retryAfter, DateTime now,
        WeatherObservationTally? tally, CancellationToken cancellationToken)
    {
        var kind = failure ?? WeatherFetchFailureKind.ProviderError;
        tally?.Fail(kind);
        schedule.HourlyFailureKind = kind;
        if (kind == WeatherFetchFailureKind.RateLimited)
        {
            await pause.RaiseAsync(retryAfter, now, cancellationToken);
            return;
        }

        schedule.HourlyConsecutiveFailures++;
        schedule.NextHourlyFetchAfterUtc = now.Add(WeatherFetchService.Backoff(kind, schedule.HourlyConsecutiveFailures, retryAfter));
    }

    private static void Succeed(WeatherPointSchedule schedule, DateTime now)
    {
        schedule.HourlyFailureKind = null;
        schedule.HourlyConsecutiveFailures = 0;
        schedule.NextHourlyFetchAfterUtc = now;
    }

    private void AddCoverage(List<WeatherObservationHourCoverage> rows, Guid pointId, int siteVersion, WeatherDateRange range)
    {
        var from = range.From;
        var to = range.To;
        var absorbed = rows.Where(r => r.FromDate.DayNumber <= to.DayNumber + 1 && r.ToDate.DayNumber + 1 >= from.DayNumber).ToList();
        foreach (var row in absorbed)
        {
            from = row.FromDate < from ? row.FromDate : from;
            to = row.ToDate > to ? row.ToDate : to;
        }

        // A row keeps its key where it can, so no save deletes and inserts one key.
        var keep = absorbed.FirstOrDefault(r => r.FromDate == from);
        foreach (var row in absorbed.Where(r => r != keep))
        {
            context.WeatherObservationHourCoverages.Remove(row);
            rows.Remove(row);
        }

        if (keep is not null)
        {
            keep.ToDate = to;
        }
        else
        {
            var added = new WeatherObservationHourCoverage { WeatherPointId = pointId, SiteVersion = siteVersion, FromDate = from, ToDate = to };
            context.WeatherObservationHourCoverages.Add(added);
            rows.Add(added);
        }

        rows.Sort((a, b) => a.FromDate.CompareTo(b.FromDate));
    }

    private static List<WeatherDateRange> Ranges(IEnumerable<WeatherObservationHourCoverage> rows) =>
        rows.Select(r => new WeatherDateRange(r.FromDate, r.ToDate)).ToList();

    private static DateOnly Max(DateOnly left, DateOnly right) => left > right ? left : right;

    private async Task<bool> ClaimAsync(WeatherPointSchedule schedule, DateTime now, CancellationToken cancellationToken)
    {
        schedule.LeaseUntilUtc = now.Add(WeatherFetchService.LeaseDuration);
        schedule.Version = Guid.NewGuid();
        try
        {
            await context.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            context.ChangeTracker.Clear();
            return false;
        }
    }

    /// <summary>Only the wake-up time or the budget day moved: saved without rotating the fence.</summary>
    private async Task IdleSaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            context.ChangeTracker.Clear();
        }
    }

    /// <summary>
    /// Saves the staged rows and the schedule under the claimed version, after re-checking the fence: history and the
    /// hourly switch still on, no purge, the same site. Returns false — with
    /// nothing stored — when the call was fenced off.
    /// </summary>
    private async Task<bool> FencedSaveAsync(WeatherPointSchedule schedule, int claimedSite, CancellationToken cancellationToken)
    {
        var fence = await context.WeatherPoints.AsNoTracking()
            .Where(w => w.WeatherPointId == schedule.WeatherPointId)
            .Select(w => new { w.HistoryEnabled, w.HourlyHistoryEnabled, w.PurgeStartedAt, w.CurrentSiteVersion })
            .FirstOrDefaultAsync(cancellationToken);
        if (fence is null || !fence.HistoryEnabled || !fence.HourlyHistoryEnabled || fence.PurgeStartedAt is not null
            || fence.CurrentSiteVersion != claimedSite)
        {
            Discard(schedule.WeatherPointId);
            return false;
        }

        schedule.Version = Guid.NewGuid();
        schedule.LeaseUntilUtc = null;
        try
        {
            await context.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            Discard(schedule.WeatherPointId);
            return false;
        }
        catch (DbUpdateException ex) when (DbErrors.IsDuplicateKey(ex))
        {
            Discard(schedule.WeatherPointId);
            return false;
        }
    }

    private void Discard(Guid pointId)
    {
        context.ChangeTracker.Clear();
        logger.LogDebug("Hourly weather fetch for point {WeatherPointId} was fenced off; nothing stored.", pointId);
    }
}
