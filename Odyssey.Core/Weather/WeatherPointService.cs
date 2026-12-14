using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Odyssey.Context;
using Odyssey.Core.Pagination;
using Odyssey.Dtos;
using Odyssey.Dtos.Weather;

namespace Odyssey.Core.Weather;

/// <summary>
/// The Admin side of weather points (issue #387 §5 endpoints 1–8): the list, one point, the places it serves,
/// create, update (and move), an on-demand refresh, the history purge and the full delete. A point has no key to a
/// place: it reads <c>Locations</c> only to copy a reviewed position on create and to list the places it serves
/// (issue #665 §5.4), and never writes one.
/// </summary>
/// <remarks>
/// Audit lines carry ids, counts and the names of what changed — never a point name, place name or coordinate
/// (§7.7, AC 27). Create, update, move and refresh log at Information; a purge at Warning, at start and completion.
/// </remarks>
public sealed partial class WeatherPointService
{
    private const string NameField = "name";

    private readonly OdysseyContext context;
    private readonly WeatherFetchService fetch;
    private readonly IWeatherSettingsLookup settings;
    private readonly IWeatherHistoryPurger purger;
    private readonly WeatherFeedStatusReader feedStatus;
    private readonly TimeProvider time;
    private readonly ILogger<WeatherPointService> logger;

    public WeatherPointService(
        OdysseyContext context,
        WeatherFetchService fetch,
        IWeatherSettingsLookup settings,
        IWeatherHistoryPurger purger,
        TimeProvider? time = null,
        ILogger<WeatherPointService>? logger = null,
        WeatherFeedProviderState? feedProvider = null)
    {
        this.context = context;
        this.fetch = fetch;
        this.settings = settings;
        this.purger = purger;
        this.time = time ?? TimeProvider.System;
        this.logger = logger ?? NullLogger<WeatherPointService>.Instance;
        feedStatus = new WeatherFeedStatusReader(context, feedProvider ?? new WeatherFeedProviderState(this.time), this.time);
    }

    private DateTime Now => time.GetUtcNow().UtcDateTime;

    // ── Create (endpoint 4) ───────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Creates a point from explicit coordinates or from a reviewed place's position. The place's values are
    /// <b>copied</b>; no link is created. The caller has already been checked for <c>locations.read</c> when
    /// <see cref="NewWeatherPoint.FromLocationId"/> is set.
    /// </summary>
    public async Task<ExistingWeatherPoint> CreateAsync(
        NewWeatherPoint request, string userId, CancellationToken cancellationToken)
    {
        var forecast = request.ForecastEnabled!.Value;
        var history = request.HistoryEnabled!.Value;
        var tracked = request.IsTracked!.Value;
        var feeds = new FeedSwitches(
            request.AlertsEnabled ?? false, request.SunEnabled ?? false, request.MoonEnabled ?? false, request.AirQualityEnabled ?? false);
        string name;
        decimal latitude;
        decimal longitude;
        int? altitude;
        string zone;

        if (request.FromLocationId is { } locationId)
        {
            var location = await context.Locations.AsNoTracking().FirstOrDefaultAsync(l => l.LocationId == locationId, cancellationToken)
                ?? throw new DomainUnprocessableException("That place does not exist.", "fromLocationId");
            if (WeatherCoordinates.Position(location) is not { } position)
            {
                throw new DomainUnprocessableException(
                    "That place has no map coordinates or time zone to copy. Add them first, or enter coordinates.", "fromLocationId");
            }

            // Compared against, and copied from, this one row read — so what is sent to MET is exactly what the
            // Admin reviewed (architect finding 8).
            if (!string.Equals(WeatherCoordinates.FingerprintOrNull(location), request.ExpectedLocationFingerprint, StringComparison.Ordinal))
            {
                throw new WeatherConflictException(WeatherConflictException.LocationChanged,
                    "The place's position changed while you were reviewing it. Check it again, then retry.");
            }

            name = CleanName(request.Name) ?? location.Name;
            latitude = position.Latitude;
            longitude = position.Longitude;
            altitude = location.AltitudeMeters;
            zone = position.TimeZoneId;
        }
        else
        {
            name = CleanName(request.Name) ?? throw new DomainValidationException("Give the weather point a name.", code: null, field: NameField);
            latitude = request.Latitude!.Value;
            longitude = request.Longitude!.Value;
            altitude = request.AltitudeMeters;
            zone = RequireZone(request.TimeZoneId);
        }

        await EnsureNameAvailableAsync(name, null, cancellationToken);
        var configured = await settings.GetAsync(cancellationToken);
        if (forecast && tracked)
        {
            await EnsureTrackedCapacityAsync(null, configured, cancellationToken);
        }

        foreach (var kind in feeds.On)
        {
            await EnsureFeedCapacityAsync(kind, null, configured, cancellationToken);
        }

        var hourly = request.HourlyHistoryEnabled ?? false;
        if (hourly && !history)
        {
            throw HourlyNeedsHistory();
        }

        var now = Now;
        var point = new WeatherPoint
        {
            WeatherPointId = Guid.NewGuid(),
            Name = name,
            ForecastEnabled = forecast,
            HistoryEnabled = history,
            IsTracked = tracked,
            AlertsEnabled = feeds.Alerts,
            SunEnabled = feeds.Sun,
            MoonEnabled = feeds.Moon,
            AirQualityEnabled = feeds.AirQuality,
            HourlyHistoryEnabled = hourly,
            HourlyHistoryEnabledAt = hourly ? now : null,
            EnabledAt = now,
            CurrentSiteVersion = 1,
            SettingsVersion = Guid.NewGuid(),
            CreatedByUserId = userId,
            UpdatedByUserId = userId,
            CreatedAt = now,
            UpdatedAt = now,
        };

        // The windows are stored whatever HistoryEnabled says, so turning history on later behaves as today (#436 §5.3).
        var windows = request.HistoryWindows is { } sent ? Desired(sent) : [DefaultWindow(now)];
        async Task<bool> AddAsync()
        {
            // The point and its current site go in one save: the invariant the missing key cannot hold.
            context.WeatherPoints.Add(point);
            context.WeatherPointSites.Add(NewSite(point.WeatherPointId, 1, latitude, longitude, altitude, zone, now, userId));
            context.WeatherPointSchedules.Add(new WeatherPointSchedule { WeatherPointId = point.WeatherPointId, Version = Guid.NewGuid() });
            // A feed's schedule is created the first time its switch turns on, in the same save (issue #696 AC 1).
            foreach (var kind in feeds.On)
            {
                context.WeatherFeedSchedules.Add(NewFeedSchedule(point.WeatherPointId, kind));
            }

            context.WeatherPointHistoryWindows.AddRange(windows.Select(w => NewWindow(point.WeatherPointId, w)));
            await SaveNamedAsync(cancellationToken);
            return true;
        }

        if (hourly)
        {
            // The cap is counted under the gate, in the transaction that writes the switch (issue #724 §5).
            await InTransactionAsync(async () =>
            {
                await EnsureHourlyCapacityAsync(null, configured, cancellationToken);
                return await AddAsync();
            }, cancellationToken);
        }
        else
        {
            await AddAsync();
        }

        // Counts only: a window's dates are travel dates (#436 §7.6).
        logger.LogInformation(
            "Weather point {WeatherPointId} created by {ActorUserId}; copied from location {SourceLocationId}; {WindowCount} history window(s).",
            point.WeatherPointId, userId, request.FromLocationId is Guid source ? source : null, windows.Count);
        return (await GetAsync(point.WeatherPointId, cancellationToken))!;
    }

    // ── Update and move (endpoint 5) ──────────────────────────────────────────────────────────────

    /// <summary>
    /// Replaces a point's settings and, when the rounded position, altitude or time zone changed, starts a new site
    /// version (the former <c>apply-location</c> semantics). Null when the point is unknown — not an upsert.
    /// </summary>
    public async Task<WeatherPointUpdateResult?> UpdateAsync(
        Guid pointId, UpdateWeatherPoint request, string userId, CancellationToken cancellationToken)
    {
        var forecast = request.ForecastEnabled!.Value;
        var history = request.HistoryEnabled!.Value;
        var tracked = request.IsTracked!.Value;
        var name = CleanName(request.Name) ?? throw new DomainValidationException("Give the weather point a name.", code: null, field: NameField);
        var zone = RequireZone(request.TimeZoneId);
        var changes = new List<string>();
        var moved = false;
        var fromVersion = 0;
        var windowCountBefore = 0;
        var windowCountAfter = 0;

        var found = await FencedAsync(() => InTransactionAsync(async () =>
        {
            changes.Clear();
            moved = false;
            var point = await context.WeatherPoints.FirstOrDefaultAsync(p => p.WeatherPointId == pointId, cancellationToken);
            if (point is null)
            {
                return false;
            }

            if (point.SettingsVersion != request.SettingsVersion)
            {
                throw StaleConflict();
            }

            if (point.PurgeStartedAt is not null)
            {
                throw PurgeConflict();
            }

            if (!string.Equals(point.Name, name, StringComparison.Ordinal))
            {
                await EnsureNameAvailableAsync(name, pointId, cancellationToken);
                changes.Add(nameof(WeatherPoint.Name));
                point.Name = name;
            }

            var configured = await settings.GetAsync(cancellationToken);

            // The household default is the dashboard's fallback point, so its forecast must stay on; its history
            // is its own and may be turned off.
            if (!forecast && point.ForecastEnabled && configured.HouseholdDefaultPointId == pointId)
            {
                throw new WeatherConflictException(WeatherConflictException.HouseholdDefault,
                    "This is the household's default weather point. Choose another default first.");
            }

            if (forecast && tracked && !(point.ForecastEnabled && point.IsTracked))
            {
                await EnsureTrackedCapacityAsync(pointId, configured, cancellationToken);
            }

            // The feed switches (issue #696): null keeps the stored value, a deliberate exception to this PUT's
            // full-replacement contract so an older client keeps working.
            var feeds = new FeedSwitches(
                request.AlertsEnabled ?? point.AlertsEnabled,
                request.SunEnabled ?? point.SunEnabled,
                request.MoonEnabled ?? point.MoonEnabled,
                request.AirQualityEnabled ?? point.AirQualityEnabled);
            var storedFeeds = FeedSwitches.Of(point);
            var feedsTurnedOn = feeds.On.Except(storedFeeds.On).ToList();
            var feedsSwitched = WeatherFeedQueue.DisplayOrder.Where(k => feeds.Get(k) != storedFeeds.Get(k)).ToList();
            foreach (var kind in feedsTurnedOn)
            {
                await EnsureFeedCapacityAsync(kind, pointId, configured, cancellationToken);
            }

            changes.AddRange(feedsSwitched.Select(k => k + "Enabled"));

            // The hourly switch (issue #724 §5): null keeps the stored value, like the feed switches. The cap is checked
            // when hourly history comes INTO EFFECT — the switch turned on, or measured history turned back on under a
            // kept switch — so a point over a lowered cap keeps its switch until it is turned off.
            var hourly = request.HourlyHistoryEnabled ?? point.HourlyHistoryEnabled;
            if (hourly && !point.HourlyHistoryEnabled && !history)
            {
                throw HourlyNeedsHistory();
            }

            var hourlyTurnedOn = hourly && !point.HourlyHistoryEnabled;
            var hourlyComesIntoEffect = hourly && history && !(point.HourlyHistoryEnabled && point.HistoryEnabled);
            if (hourlyComesIntoEffect)
            {
                await EnsureHourlyCapacityAsync(pointId, configured, cancellationToken);
            }

            if (hourly != point.HourlyHistoryEnabled)
            {
                changes.Add(nameof(WeatherPoint.HourlyHistoryEnabled));
            }

            if (point.ForecastEnabled != forecast)
            {
                changes.Add(nameof(WeatherPoint.ForecastEnabled));
            }

            if (point.HistoryEnabled != history)
            {
                changes.Add(nameof(WeatherPoint.HistoryEnabled));
            }

            if (point.IsTracked != tracked)
            {
                changes.Add(nameof(WeatherPoint.IsTracked));
            }

            var now = Now;

            // History windows (#436 §5.4): null keeps the stored set; an array replaces it. Turning history on over an
            // empty stored set stores the default window rather than refusing.
            var stored = await context.WeatherPointHistoryWindows.Where(w => w.WeatherPointId == pointId).ToListAsync(cancellationToken);
            windowCountBefore = stored.Count;
            var desired = request.HistoryWindows is { } sent ? Desired(sent)
                : history && stored.Count == 0 ? [DefaultWindow(now)]
                : null;
            var windowsChanged = desired is not null && ApplyWindows(pointId, stored, desired);
            windowCountAfter = desired?.Count ?? stored.Count;
            if (windowsChanged)
            {
                changes.Add("HistoryWindows");
            }

            if ((forecast || history || feeds.Any) && !(point.ForecastEnabled || point.HistoryEnabled || storedFeeds.Any))
            {
                point.EnabledAt = now;
            }

            var forecastTurnedOn = forecast && !point.ForecastEnabled;
            var historyTurnedOn = history && !point.HistoryEnabled;
            point.ForecastEnabled = forecast;
            point.HistoryEnabled = history;
            point.IsTracked = tracked;
            feeds.ApplyTo(point);
            point.HourlyHistoryEnabled = hourly;
            // Back of the hourly queue whenever it comes into effect, so it never displaces a point already served.
            if (hourlyComesIntoEffect)
            {
                point.HourlyHistoryEnabledAt = now;
            }

            var site = await context.WeatherPointSites.AsNoTracking()
                .FirstAsync(s => s.WeatherPointId == pointId && s.SiteVersion == point.CurrentSiteVersion, cancellationToken);
            moved = WeatherRules.Moved(request.Latitude!.Value, request.Longitude!.Value, request.AltitudeMeters, zone,
                site.Latitude, site.Longitude, site.AltitudeMeters, site.TimeZoneId);

            // Turning either half off fences off a fetch in flight (§3 Write fencing); turning one on makes that half
            // due now; a move rotates it too, so a fetch for the old site cannot store.
            var switched = changes.Contains(nameof(WeatherPoint.ForecastEnabled)) || changes.Contains(nameof(WeatherPoint.HistoryEnabled))
                || changes.Contains(nameof(WeatherPoint.HourlyHistoryEnabled));
            // A window edit rotates the fetch fence too, so an observation fetch that read the old windows cannot save
            // its plan over the new one (#436 §3.5, architect A1).
            if (switched || moved || windowsChanged)
            {
                var schedule = await context.WeatherPointSchedules.FirstAsync(s => s.WeatherPointId == pointId, cancellationToken);
                schedule.Version = Guid.NewGuid();
                schedule.LeaseUntilUtc = null;
                if (windowsChanged && history && schedule.ObservationFailureKind is null)
                {
                    schedule.NextObservationFetchAfterUtc = now;
                }

                if (forecastTurnedOn && schedule.NextForecastFetchAfterUtc is { } nextForecast && nextForecast > now && schedule.ForecastFailureKind is null)
                {
                    schedule.NextForecastFetchAfterUtc = now;
                }

                if (historyTurnedOn && schedule.NextObservationFetchAfterUtc is { } nextObservation && nextObservation > now && schedule.ObservationFailureKind is null)
                {
                    schedule.NextObservationFetchAfterUtc = now;
                }

                // Switching hourly on starts the hourly step from a clean state; the day's request budget is kept, so
                // switching off and on again cannot reset it (issue #724 §5).
                if (hourlyTurnedOn)
                {
                    ResetHourly(schedule);
                }

                if (moved)
                {
                    fromVersion = site.SiteVersion;
                    changes.Add("Site");
                    var next = NewSite(pointId, site.SiteVersion + 1, request.Latitude!.Value, request.Longitude!.Value,
                        request.AltitudeMeters, zone, now, userId);
                    context.WeatherPointSites.Add(next);
                    point.CurrentSiteVersion = next.SiteVersion;

                    // The stations were chosen for the old position: every group is looked up again for the new one.
                    context.WeatherStations.RemoveRange(
                        await context.WeatherStations.Where(st => st.WeatherPointId == pointId).ToListAsync(cancellationToken));
                    point.StationResolvedAtUtc = null;
                    // The hourly match was chosen for the old position too; its rows stay with the old site.
                    context.WeatherHourlyStations.RemoveRange(
                        await context.WeatherHourlyStations.Where(st => st.WeatherPointId == pointId).ToListAsync(cancellationToken));
                    context.WeatherHourlyStationCandidates.RemoveRange(
                        await context.WeatherHourlyStationCandidates.Where(c => c.WeatherPointId == pointId).ToListAsync(cancellationToken));
                    ResetHourly(schedule);

                    schedule.ForecastLastModified = null;
                    schedule.ForecastExpiresAtUtc = null;
                    // A move never shortens a pause.
                    schedule.NextForecastFetchAfterUtc = schedule.NextForecastFetchAfterUtc is { } pending && pending > now ? pending : now;
                    // The new site's observations start at its first owned date (the move day belongs to it).
                    var firstOwned = WeatherSiteTimeline.LocalDate(now, next);
                    schedule.ObservationsCheckedThroughDate = firstOwned.AddDays(-1);
                    schedule.NextObservationFetchAfterUtc = schedule.NextObservationFetchAfterUtc is { } obs && obs > now ? obs : now;
                }
            }

            // The feed fences (issue #696 §3 Fences): a switched feed, a move, a window edit or a history switch rotates
            // every affected feed schedule in this same save, so a feed fetch in flight stores nothing.
            var historySwitched = changes.Contains(nameof(WeatherPoint.HistoryEnabled));
            await ApplyFeedFencesAsync(pointId, feedsSwitched, feedsTurnedOn, moved || windowsChanged || historySwitched, moved, now, cancellationToken);

            // Every Admin PUT rotates the token, so a second editor holding the old one is refused (AC 7).
            point.SettingsVersion = Guid.NewGuid();
            point.UpdatedAt = now;
            point.UpdatedByUserId = userId;
            await SaveNamedAsync(cancellationToken);
            return true;
        }, cancellationToken));

        if (!found)
        {
            return null;
        }

        var warnings = new List<WeatherAdvisory>();
        if (moved)
        {
            logger.LogInformation(
                "Weather point {WeatherPointId} moved from site {FromVersion} to {ToVersion} by {ActorUserId}.",
                pointId, fromVersion, fromVersion + 1, userId);
        }

        logger.LogInformation(
            "Weather point {WeatherPointId} updated by {ActorUserId}; changed: [{ChangedFields}]; history windows {WindowCountBefore} -> {WindowCountAfter}.",
            pointId, userId, string.Join(", ", changes), windowCountBefore, windowCountAfter);
        return new WeatherPointUpdateResult
        {
            Point = (await GetAsync(pointId, cancellationToken))!,
            Warnings = warnings,
        };
    }

    // ── Refresh (endpoint 6) ──────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Forces a forecast fetch, still honouring MET's <c>Expires</c> and any pause, and makes the point's enabled alert
    /// and air-quality feeds due for the next tick (issue #696 §5.4). Null: no point, or one with neither the forecast
    /// nor alerts nor air quality on.
    /// </summary>
    public async Task<WeatherRefreshResult?> RefreshAsync(Guid pointId, string userId, CancellationToken cancellationToken)
    {
        var point = await context.WeatherPoints.AsNoTracking().FirstOrDefaultAsync(p => p.WeatherPointId == pointId, cancellationToken);
        if (point is null || !(point.ForecastEnabled || point.AlertsEnabled || point.AirQualityEnabled))
        {
            return null;
        }

        if (point.PurgeStartedAt is not null)
        {
            throw PurgeConflict();
        }

        if (!(await settings.GetAsync(cancellationToken)).IsConfigured)
        {
            throw new WeatherNotConfiguredException();
        }

        var feedsQueued = await QueueFeedsAsync(point, cancellationToken);
        if (!point.ForecastEnabled)
        {
            logger.LogInformation(
                "Weather feed refresh for point {WeatherPointId} by {ActorUserId}: {FeedsQueued} feed(s) queued.", pointId, userId, feedsQueued);
            return new WeatherRefreshResult { Fetched = false, FeedsQueued = feedsQueued };
        }

        var attempt = await fetch.FetchForecastAsync(pointId, WeatherFetchMode.Refresh, cancellationToken);
        var issued = attempt.IssuedAtUtc ?? await context.WeatherForecastRuns.AsNoTracking()
            .Where(r => r.WeatherPointId == pointId)
            .MaxAsync(r => (DateTime?)r.ProviderUpdatedAt, cancellationToken);
        var failure = await context.WeatherPointSchedules.AsNoTracking()
            .Where(s => s.WeatherPointId == pointId).Select(s => s.ForecastFailureKind).FirstOrDefaultAsync(cancellationToken);

        logger.LogInformation(
            "Weather forecast refresh for point {WeatherPointId} by {ActorUserId}: {Outcome}.",
            pointId, userId, attempt.Status);
        return new WeatherRefreshResult
        {
            Fetched = attempt.Status == WeatherAttemptStatus.Completed,
            IssuedAtUtc = issued is { } i ? DateTime.SpecifyKind(i, DateTimeKind.Utc) : null,
            ForecastFailureKind = failure,
            FeedsQueued = feedsQueued,
        };
    }

    // ── History windows (issue #436) ──────────────────────────────────────────────────────────────

    /// <summary>The window the server stores when none is sent: ongoing, from a year before <paramref name="now"/>.</summary>
    private static WeatherWindow DefaultWindow(DateTime now) => new(DateOnly.FromDateTime(now).AddYears(-1), null);

    /// <summary>A validated request set, sorted by start. Model validation has already refused a missing start.</summary>
    private static List<WeatherWindow> Desired(IEnumerable<WeatherHistoryWindowDto> sent) =>
        sent.Select(w => new WeatherWindow(w.From!.Value, w.To)).OrderBy(w => w.From).ToList();

    private static WeatherPointHistoryWindow NewWindow(Guid pointId, WeatherWindow window) => new()
    {
        WeatherPointHistoryWindowId = Guid.NewGuid(),
        WeatherPointId = pointId,
        FromDate = window.From,
        ToDate = window.To,
    };

    /// <summary>
    /// Replaces the stored set by a diff on <c>FromDate</c> (#436 §8.8): a kept start updates <c>ToDate</c> in place, a
    /// new start inserts, a vanished one is removed. A changed start is a remove and an insert of <b>different</b> keys,
    /// so the unique <c>(WeatherPointId, FromDate)</c> index cannot collide whatever order EF emits. Tracked operations
    /// only, so the fast tiers run it. True when anything changed.
    /// </summary>
    private bool ApplyWindows(Guid pointId, List<WeatherPointHistoryWindow> stored, IReadOnlyList<WeatherWindow> desired)
    {
        var changed = false;
        var byFrom = stored.ToDictionary(w => w.FromDate);
        var wanted = desired.Select(w => w.From).ToHashSet();
        foreach (var gone in stored.Where(w => !wanted.Contains(w.FromDate)))
        {
            context.WeatherPointHistoryWindows.Remove(gone);
            changed = true;
        }

        foreach (var window in desired)
        {
            if (byFrom.TryGetValue(window.From, out var row))
            {
                if (row.ToDate != window.To)
                {
                    row.ToDate = window.To;
                    changed = true;
                }
            }
            else
            {
                context.WeatherPointHistoryWindows.Add(NewWindow(pointId, window));
                changed = true;
            }
        }

        return changed;
    }

    private Task<WeatherPointSite?> CurrentSiteAsync(Guid pointId, int version, CancellationToken cancellationToken) =>
        context.WeatherPointSites.AsNoTracking()
            .FirstOrDefaultAsync(s => s.WeatherPointId == pointId && s.SiteVersion == version, cancellationToken);

    /// <summary>
    /// Case-insensitive, like the unique index's collation, so <c>Oslo</c> and <c>oslo</c> conflict on every
    /// provider; the index is the backstop for a concurrent insert (<see cref="SaveNamedAsync"/>).
    /// </summary>
    private async Task EnsureNameAvailableAsync(string name, Guid? excludeId, CancellationToken cancellationToken)
    {
        var names = await context.WeatherPoints.AsNoTracking()
            .Where(p => excludeId == null || p.WeatherPointId != excludeId)
            .Select(p => p.Name)
            .ToListAsync(cancellationToken);
        if (names.Any(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase)))
        {
            throw DuplicateName();
        }
    }

    private async Task SaveNamedAsync(CancellationToken cancellationToken)
    {
        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (DbErrors.IsDuplicateKeyOn(ex, "IX_WeatherPoints_Name"))
        {
            context.ChangeTracker.Clear();
            throw DuplicateName();
        }
    }

    private static WeatherConflictException DuplicateName() =>
        new(WeatherConflictException.DuplicateName, "Another weather point has this name.", NameField);

    private static WeatherConflictException StaleConflict() =>
        new(WeatherConflictException.Stale, "Someone else changed this weather point. Reload it and try again.");

    private static WeatherConflictException PurgeConflict() =>
        new(WeatherConflictException.PurgeInProgress, "This weather point's data is being deleted.");

    private static WeatherConflictException FetchConflict(string message) =>
        new(WeatherConflictException.FetchInProgress, message);

    private static string? CleanName(string? name) =>
        string.IsNullOrWhiteSpace(name) ? null : name.Trim();

    private static string RequireZone(string? zone) =>
        zone is { } z && IanaTimeZones.IsValid(z.Trim())
            ? z.Trim()
            : throw new DomainValidationException("The time zone must be an IANA time zone, e.g. Europe/Oslo.", code: null, field: "timeZoneId");

    private static WeatherPointSite NewSite(
        Guid pointId, int version, decimal latitude, decimal longitude, int? altitude, string zone, DateTime now, string userId) => new()
        {
            WeatherPointId = pointId,
            SiteVersion = version,
            Latitude = WeatherCoordinates.Round(latitude),
            Longitude = WeatherCoordinates.Round(longitude),
            AltitudeMeters = altitude,
            TimeZoneId = zone,
            AppliedAt = now,
            AppliedByUserId = userId,
        };

    private static DateTime Utc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);

    private static DateTime? Utc(DateTime? value) => value is { } v ? Utc(v) : null;

    /// <summary>
    /// An Admin write rotates the point's <see cref="WeatherPoint.SettingsVersion"/> and, when it fences a fetch, the
    /// schedule's <c>Version</c>. Losing on the first is a concurrent Admin edit (<c>stale</c>); losing on the second
    /// is a fetch claim or a purge fence that got there first (<c>fetch-in-progress</c>). Either is a 409, never a 500.
    /// </summary>
    private async Task<bool> FencedAsync(Func<Task<bool>> work)
    {
        try
        {
            return await work();
        }
        catch (DbUpdateConcurrencyException ex)
        {
            context.ChangeTracker.Clear();
            if (ex.Entries.Any(e => e.Entity is WeatherPoint))
            {
                throw StaleConflict();
            }

            throw FetchConflict("This weather point is changing right now. Try again in a minute.");
        }
    }

    /// <summary>
    /// Runs <paramref name="work"/> in one transaction inside the execution strategy (a retrying strategy refuses a
    /// bare user transaction). The tracker is reset on a retry so a failed attempt's changes cannot ride along.
    /// </summary>
    private async Task<bool> InTransactionAsync(Func<Task<bool>> work, CancellationToken cancellationToken)
    {
        var attempt = 0;
        var strategy = context.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            if (attempt++ > 0)
            {
                context.ChangeTracker.Clear();
            }

            await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
            var result = await work();
            await transaction.CommitAsync(cancellationToken);
            return result;
        });
    }
}
