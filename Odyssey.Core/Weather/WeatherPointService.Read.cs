using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Odyssey.Context;
using Odyssey.Core.Pagination;
using Odyssey.Dtos;
using Odyssey.Dtos.Weather;

namespace Odyssey.Core.Weather;

public partial class WeatherPointService
{
    // ── Read (endpoints 1–3) ──────────────────────────────────────────────────────────────────────

    /// <remarks>The controller refuses the retired <c>sortBy=LinkedLocationCount</c> (issue #665 §5.5) before this is called.</remarks>
    public async Task<PagedResult<ExistingWeatherPoint>> ListAsync(
        WeatherPointsQueryParams query, CancellationToken cancellationToken)
    {
        var q = context.WeatherPoints.AsNoTracking();
        if (ListQuery.NormalizeSearch(query.Search) is { } term)
        {
            var pattern = ListQuery.ContainsPattern(term);
            q = q.Where(point => EF.Functions.Like(point.Name, pattern));
        }

        var ascending = ListQuery.Ascending(query.SortDir, naturalDefaultAscending: query.SortBy is null or WeatherPointSortBy.Name);
        IOrderedQueryable<WeatherPoint> sorted = query.SortBy switch
        {
            WeatherPointSortBy.EnabledAt => ascending ? q.OrderBy(p => p.EnabledAt) : q.OrderByDescending(p => p.EnabledAt),
            _ => ascending ? q.OrderBy(p => p.Name) : q.OrderByDescending(p => p.Name),
        };
        q = sorted.ThenBy(p => p.WeatherPointId);

        var page = await q.ToPagedResultAsync(query.Offset, query.Limit, cancellationToken);
        var items = await ToDtosAsync(page.Items, cancellationToken);
        return new PagedResult<ExistingWeatherPoint>
        {
            Items = items,
            Offset = page.Offset,
            Limit = page.Limit,
            TotalCount = page.TotalCount,
        };
    }

    public async Task<ExistingWeatherPoint?> GetAsync(Guid pointId, CancellationToken cancellationToken)
    {
        var point = await context.WeatherPoints.AsNoTracking().FirstOrDefaultAsync(p => p.WeatherPointId == pointId, cancellationToken);
        if (point is null)
        {
            return null;
        }

        var dto = (await ToDtosAsync([point], cancellationToken))[0];
        return dto with { HistoryWindows = await DescribeWindowsAsync(point, cancellationToken) };
    }

    /// <summary>The most places <see cref="NearbyLocationsAsync"/> returns (issue #665 §5.4); the response names it.</summary>
    public const int NearbyLocationsLimit = 200;

    private static readonly double KmPerDegreeFloor = Math.Floor(WeatherDistance.EarthRadiusKmValue * Math.PI / 180.0);

    /// <summary>
    /// The places this point serves (issue #665 §5.4): every place with coordinates whose nearest forecast or history
    /// point within the cutoff is this one, nearest first, then by name and id, capped at
    /// <see cref="NearbyLocationsLimit"/> after ordering. Only places inside a bounding box around the point's current
    /// site are ranked. Null when the point is unknown. A point being purged serves nothing.
    /// </summary>
    public async Task<WeatherPointNearbyLocations?> NearbyLocationsAsync(Guid pointId, CancellationToken cancellationToken)
    {
        var point = await context.WeatherPoints.AsNoTracking()
            .Where(p => p.WeatherPointId == pointId)
            .Select(p => new { p.CurrentSiteVersion, p.PurgeStartedAt })
            .FirstOrDefaultAsync(cancellationToken);
        if (point is null)
        {
            return null;
        }

        var cutoff = (await settings.GetAsync(cancellationToken)).NearestMaxDistanceKm;
        var empty = new WeatherPointNearbyLocations { Limit = NearbyLocationsLimit, MaxDistanceKm = cutoff };
        var site = await CurrentSiteAsync(pointId, point.CurrentSiteVersion, cancellationToken);
        if (site is null || point.PurgeStartedAt is not null)
        {
            return empty;
        }

        var places = await PlacesNearAsync(site.Latitude, site.Longitude, cutoff, cancellationToken);
        if (places.Count == 0)
        {
            return empty;
        }

        var candidates = await NearestWeatherPoint.LoadCandidatesAsync(context, cancellationToken);
        var served = new List<(WeatherPointNearbyLocation Item, int Metres)>();
        foreach (var place in places)
        {
            var match = NearestWeatherPoint.Match(place.Latitude!.Value, place.Longitude!.Value, candidates, cutoff);
            var forecast = match.Forecast?.Point.WeatherPointId == pointId;
            var history = match.History?.Point.WeatherPointId == pointId;
            if (!forecast && !history)
            {
                continue;
            }

            var hit = forecast ? match.Forecast! : match.History!;
            served.Add((new WeatherPointNearbyLocation
            {
                LocationId = place.LocationId,
                Name = place.Name,
                Archived = place.Archived is not null,
                DistanceKm = hit.Km,
                ServesForecast = forecast,
                ServesHistory = history,
            }, hit.Metres));
        }

        var ordered = served
            .OrderBy(l => l.Metres)
            .ThenBy(l => l.Item.Name, StringComparer.Ordinal)
            .ThenBy(l => l.Item.LocationId.ToString("D"), StringComparer.Ordinal)
            .Select(l => l.Item)
            .ToList();
        return empty with
        {
            Items = ordered.Take(NearbyLocationsLimit).ToList(),
            Truncated = ordered.Count > NearbyLocationsLimit,
        };
    }

    /// <summary>
    /// Non-merged places with coordinates inside a box of ±cutoff around a position: ±cutoff/k° of latitude, where k is
    /// the whole kilometres per degree of <see cref="WeatherDistance"/>'s sphere rounded DOWN (so the box is never too
    /// small), and longitude widened by 1/cos of the box's most poleward latitude, split in two where it crosses ±180°.
    /// A pre-filter of places only; the matcher still ranks every candidate point.
    /// </summary>
    private async Task<List<Location>> PlacesNearAsync(decimal latitude, decimal longitude, int cutoffKm, CancellationToken cancellationToken)
    {
        var latDelta = cutoffKm / KmPerDegreeFloor;
        var minLat = (decimal)Math.Max(-90.0, (double)latitude - latDelta);
        var maxLat = (decimal)Math.Min(90.0, (double)latitude + latDelta);
        var polar = Math.Abs((double)latitude) + latDelta >= 89.0;
        var cos = Math.Cos(Math.Min(89.0, Math.Abs((double)latitude) + latDelta) * Math.PI / 180.0);
        var lonDelta = polar ? 180.0 : latDelta / cos;

        var q = context.Locations.AsNoTracking()
            .Where(l => l.MergedIntoLocationId == null && l.Latitude != null && l.Longitude != null && l.TimeZoneId != null
                && l.Latitude >= minLat && l.Latitude <= maxLat);
        if (lonDelta < 180.0)
        {
            var west = (double)longitude - lonDelta;
            var east = (double)longitude + lonDelta;
            if (west < -180.0)
            {
                var wrap = (decimal)(west + 360.0);
                var e = (decimal)east;
                q = q.Where(l => l.Longitude <= e || l.Longitude >= wrap);
            }
            else if (east > 180.0)
            {
                var wrap = (decimal)(east - 360.0);
                var w = (decimal)west;
                q = q.Where(l => l.Longitude >= w || l.Longitude <= wrap);
            }
            else
            {
                var w = (decimal)west;
                var e = (decimal)east;
                q = q.Where(l => l.Longitude >= w && l.Longitude <= e);
            }
        }

        return await q.ToListAsync(cancellationToken);
    }

    private async Task<List<ExistingWeatherPoint>> ToDtosAsync(
        IReadOnlyList<WeatherPoint> points, CancellationToken cancellationToken)
    {
        if (points.Count == 0)
        {
            return [];
        }

        var configured = await settings.GetAsync(cancellationToken);
        var queue = await TrackedQueue(context).Select(p => p.WeatherPointId).ToListAsync(cancellationToken);
        var suspended = queue.Skip(configured.MaxTrackedPoints).ToHashSet();
        var ids = points.Select(p => p.WeatherPointId).ToList();

        // Only each point's current site version: the history of moves is not part of the row.
        var sites = await context.WeatherPointSites.AsNoTracking()
            .Where(s => context.WeatherPoints.Any(p =>
                ids.Contains(p.WeatherPointId) && p.WeatherPointId == s.WeatherPointId && p.CurrentSiteVersion == s.SiteVersion))
            .ToDictionaryAsync(s => s.WeatherPointId, cancellationToken);
        var schedules = await context.WeatherPointSchedules.AsNoTracking().Where(s => ids.Contains(s.WeatherPointId))
            .ToDictionaryAsync(s => s.WeatherPointId, cancellationToken);
        var stations = (await context.WeatherStations.AsNoTracking().Where(st => ids.Contains(st.WeatherPointId)).ToListAsync(cancellationToken))
            .ToLookup(st => st.WeatherPointId);
        // The station catalogue for the page's stations: one query by id set, never one per point (issue #657 §10).
        var stationIds = stations.SelectMany(g => g).Select(st => st.StationId).OfType<string>().Distinct().ToList();
        var catalogue = stationIds.Count == 0
            ? new Dictionary<string, WeatherObservationStation>(StringComparer.Ordinal)
            : await context.WeatherObservationStations.AsNoTracking()
                .Where(c => stationIds.Contains(c.StationId))
                .ToDictionaryAsync(c => c.StationId, StringComparer.Ordinal, cancellationToken);
        // One aggregate read for the page, whatever the window counts (#436 §5.2).
        var windowRows = await context.WeatherPointHistoryWindows.AsNoTracking()
            .Where(w => ids.Contains(w.WeatherPointId))
            .Select(w => new { w.WeatherPointId, w.FromDate, w.ToDate })
            .ToListAsync(cancellationToken);
        var windows = windowRows.ToLookup(w => w.WeatherPointId, w => (w.FromDate, w.ToDate));
        var feeds = await feedStatus.FeedsAsync(points, configured, cancellationToken);
        // Whether any measured hour is stored, so the dialog can say stored hours stay (issue #724): one query per page.
        var withHours = (await context.WeatherObservationHours.AsNoTracking()
            .Where(h => ids.Contains(h.WeatherPointId))
            .Select(h => h.WeatherPointId)
            .Distinct()
            .ToListAsync(cancellationToken)).ToHashSet();

        return points.Select(point =>
        {
            // CurrentSiteVersion has no key; the point and its site are written in one save, so a miss is corruption.
            var site = sites.GetValueOrDefault(point.WeatherPointId)
                ?? throw new InvalidOperationException($"Weather point {point.WeatherPointId} has no current site row.");
            var schedule = schedules.GetValueOrDefault(point.WeatherPointId);
            var isSuspended = suspended.Contains(point.WeatherPointId);
            var pointStations = stations[point.WeatherPointId].ToList();
            return new ExistingWeatherPoint
            {
                WeatherPointId = point.WeatherPointId,
                Name = point.Name,
                SettingsVersion = point.SettingsVersion,
                ForecastEnabled = point.ForecastEnabled,
                HistoryEnabled = point.HistoryEnabled,
                HourlyHistoryEnabled = point.HourlyHistoryEnabled,
                HasObservedHours = withHours.Contains(point.WeatherPointId),
                IsTracked = point.IsTracked,
                TrackingSuspended = isSuspended,
                TrackingSuspendedReason = isSuspended ? WeatherTrackingSuspendedReason.CapReached : null,
                HistoryWindowSummary = WeatherHistoryWindowSummary.From(windows[point.WeatherPointId].ToList()),
                Site = new WeatherPointSiteDto
                {
                    Version = site.SiteVersion,
                    Latitude = site.Latitude,
                    Longitude = site.Longitude,
                    AltitudeMeters = site.AltitudeMeters,
                    TimeZoneId = site.TimeZoneId,
                    AppliedAt = Utc(site.AppliedAt),
                },
                PurgeInProgress = point.PurgeStartedAt is not null,
                IsHouseholdDefault = configured.HouseholdDefaultPointId == point.WeatherPointId,
                // As on the daily response: no station only once every lookup came back empty, never before one ran.
                HasObservationStation = WeatherStationGroups.HasAny(point.StationResolvedAtUtc, pointStations),
                Stations = WeatherStationGroups.PointStations(pointStations, catalogue),
                LastForecastSuccessUtc = Utc(schedule?.LastForecastSuccessUtc),
                ForecastFailureKind = schedule?.ForecastFailureKind,
                LastObservationSuccessUtc = Utc(schedule?.LastObservationSuccessUtc),
                ObservationFailureKind = schedule?.ObservationFailureKind,
                EnabledAt = Utc(point.EnabledAt),
                UpdatedAt = Utc(point.UpdatedAt),
                Feeds = feeds[point.WeatherPointId],
            };
        }).ToList();
    }

    /// <summary>
    /// The single-point read's windows with status and progress, from the same planner the fetcher uses — so a
    /// window can never claim progress the fetcher will not make.
    /// </summary>
    private async Task<IReadOnlyList<ExistingWeatherHistoryWindow>> DescribeWindowsAsync(WeatherPoint point, CancellationToken cancellationToken)
    {
        var windows = await context.WeatherPointHistoryWindows.AsNoTracking()
            .Where(w => w.WeatherPointId == point.WeatherPointId)
            .Select(w => new WeatherWindow(w.FromDate, w.ToDate))
            .ToListAsync(cancellationToken);
        if (windows.Count == 0)
        {
            return [];
        }

        var timeline = await fetch.TimelineAsync(point.WeatherPointId, cancellationToken);
        var site = timeline.Current;
        var coverage = await context.WeatherObservationCoverages.AsNoTracking()
            .Where(c => c.WeatherPointId == point.WeatherPointId && c.SiteVersion == site.SiteVersion)
            .Select(c => new WeatherDateRange(c.FromDate, c.ToDate))
            .ToListAsync(cancellationToken);
        var firstOwned = site.SiteVersion == 1 ? DateOnly.MinValue : timeline.FirstOwnedDate(site);
        return WeatherHistoryPlan.Describe(windows, coverage, firstOwned, WeatherFetchService.LastComplete(site, Now));
    }
}
