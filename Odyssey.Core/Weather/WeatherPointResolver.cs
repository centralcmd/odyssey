using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Odyssey.Context;
using Odyssey.Core.Preferences;
using Odyssey.Dtos.Journal;

namespace Odyssey.Core.Weather;

/// <summary>
/// What a weather read resolved to (issue #665 §3.2). <see cref="Point"/> is null when nothing resolved; then
/// <see cref="From"/> is null too. <see cref="Place"/> and <see cref="PlaceMatch"/> are filled whenever the item has a
/// place, whatever answered; <see cref="DistanceKm"/> only for <c>Nearest</c>; <see cref="MaxDistanceKm"/> only for
/// <c>NoneWithinRange</c>.
/// </summary>
public sealed record WeatherResolution(
    WeatherPointRef? Point,
    bool Selectable,
    bool Tracked,
    WeatherResolvedFrom? From = null,
    WeatherPlaceRef? Place = null,
    WeatherPlaceMatch? PlaceMatch = null,
    int? DistanceKm = null,
    int? MaxDistanceKm = null)
{
    /// <summary>The place has coordinates and no eligible point is close enough: <c>NoNearbyPoint</c>, no fallback.</summary>
    public bool NoNearbyPoint => Point is null && PlaceMatch == WeatherPlaceMatch.NoneWithinRange;

    /// <summary>The status of a read that found no point: <c>NoNearbyPoint</c> or <c>NoPlace</c>.</summary>
    public WeatherStatus EmptyStatus => NoNearbyPoint ? WeatherStatus.NoNearbyPoint : WeatherStatus.NoPlace;
}

/// <summary>
/// The one rule set for "which weather point answers this read, and with what status" (issue #430 §3.2, issue #665
/// §3.2), shared by the single reads (<see cref="WeatherReadService"/>) and the event/entry batch reads
/// (<see cref="WeatherBatchReadService"/>) so the two can never disagree.
/// <para>
/// Order: an explicit point id; then — for an event or entry whose place has coordinates — the nearest eligible point
/// for the kind the record needs (<see cref="NearestWeatherPoint"/>), and if none is within the cutoff, NOTHING
/// (<c>NoNearbyPoint</c>, no fallback); then, for an item with no place or a place without coordinates, the caller's
/// own preference if selectable, then the household default if selectable. An explicit id with no point is a 404. A
/// nearest point that is not selectable (a history match with forecast off) returns stored history and never fetches.
/// </para>
/// </summary>
public sealed class WeatherPointResolver
{
    /// <summary>The least age at which a forecast reads as stale, however short the refresh interval.</summary>
    private static readonly TimeSpan StaleFloor = TimeSpan.FromHours(3);

    private static readonly JsonSerializerOptions PreferenceJson = new(JsonSerializerDefaults.Web);

    private readonly OdysseyContext context;
    private readonly IWeatherSettingsLookup settings;
    private readonly TimeProvider time;

    public WeatherPointResolver(OdysseyContext context, IWeatherSettingsLookup settings, TimeProvider? time = null)
    {
        this.context = context;
        this.settings = settings;
        this.time = time ?? TimeProvider.System;
    }

    private DateTime Now => time.GetUtcNow().UtcDateTime;

    /// <summary>The stored shape, <c>{"defaultPointId": "…"}</c> (issue #387 renamed it from <c>defaultLocationId</c>).</summary>
    internal sealed record StoredPreference(Guid? DefaultPointId);

    internal static string SerializePreference(Guid? defaultPointId) =>
        JsonSerializer.Serialize(new StoredPreference(defaultPointId), PreferenceJson);

    // ── One item ─────────────────────────────────────────────────────────────────────────────────

    /// <summary>A read with no place (the dashboard reads): explicit, then preference, then household.</summary>
    public async Task<WeatherResolution> ResolveAsync(Guid? explicitId, string userId, CancellationToken cancellationToken)
    {
        if (explicitId is { } id)
        {
            return await ResolveFixedAsync(id, WeatherResolvedFrom.Explicit, cancellationToken)
                ?? throw new DomainNotFoundException($"Weather point ID {id} not found.");
        }

        var many = await ResolveManyAsync(userId, [], cancellationToken);
        return many.For(null, WeatherDataKind.Forecast);
    }

    /// <summary>
    /// An event's or entry's read (issue #665 §3.2–3.3): <paramref name="kindFor"/> picks the data kind from the place
    /// (its zone) BEFORE matching. An explicit id still wins, but the response keeps naming the item's place.
    /// </summary>
    public async Task<WeatherResolution> ResolveForPlaceAsync(
        Guid? explicitId, string userId, Guid? locationId, Func<WeatherPlace?, WeatherDataKind> kindFor, CancellationToken cancellationToken)
    {
        var many = await ResolveManyAsync(userId, locationId is { } l ? [l] : [], cancellationToken);
        var place = many.Place(locationId);
        var resolved = many.For(locationId, kindFor(place));
        if (explicitId is not { } id)
        {
            return resolved;
        }

        var fixedPoint = await ResolveFixedAsync(id, WeatherResolvedFrom.Explicit, cancellationToken)
            ?? throw new DomainNotFoundException($"Weather point ID {id} not found.");
        return fixedPoint with { Place = resolved.Place, PlaceMatch = resolved.PlaceMatch };
    }

    /// <summary>The point <paramref name="id"/> as a resolution, or null when no such point exists.</summary>
    public async Task<WeatherResolution?> ResolveFixedAsync(Guid id, WeatherResolvedFrom from, CancellationToken cancellationToken)
    {
        var row = await context.WeatherPoints.AsNoTracking()
            .Where(p => p.WeatherPointId == id)
            .Select(p => new PointRow(p.WeatherPointId, p.Name, p.ForecastEnabled, p.PurgeStartedAt, p.IsTracked))
            .FirstOrDefaultAsync(cancellationToken);
        return row is null ? null : Fixed(row, from);
    }

    /// <summary>Selectable: the point exists, its forecast is on and it is not being purged.</summary>
    public Task<bool> IsSelectableAsync(Guid pointId, CancellationToken cancellationToken) =>
        context.WeatherPoints.AsNoTracking()
            .AnyAsync(p => p.WeatherPointId == pointId && p.ForecastEnabled && p.PurgeStartedAt == null, cancellationToken);

    // ── Many items ───────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Prefetches everything resolution needs for a set of places — the places (forwarded to their survivors), every
    /// candidate point with its current site, the cutoff, the caller's preference and the household default — in a
    /// fixed number of queries, then answers each item from memory (issue #430 §3.2, issue #665 §10). No item is
    /// ever explicit here.
    /// </summary>
    public async Task<ResolutionSet> ResolveManyAsync(
        string userId, IReadOnlyCollection<Guid> locationIds, CancellationToken cancellationToken)
    {
        var places = await NearestWeatherPoint.LoadPlacesAsync(context, locationIds, cancellationToken);
        var weatherSettings = await settings.GetAsync(cancellationToken);
        var cutoff = weatherSettings.NearestMaxDistanceKm;
        IReadOnlyList<WeatherCandidate> candidates = places.Values.Any(p => p.HasCoordinates)
            ? await NearestWeatherPoint.LoadCandidatesAsync(context, cancellationToken)
            : [];

        var matches = new Dictionary<Guid, WeatherPlaceMatches>();
        foreach (var (id, place) in places)
        {
            if (place.HasCoordinates)
            {
                matches[id] = NearestWeatherPoint.Match(place.Latitude!.Value, place.Longitude!.Value, candidates, cutoff);
            }
        }

        var preferred = await PreferredPointIdAsync(userId, cancellationToken);
        var household = weatherSettings.HouseholdDefaultPointId;
        var fallbackIds = new[] { preferred, household }.Where(i => i is not null).Select(i => i!.Value).Distinct().ToList();
        var points = fallbackIds.Count == 0
            ? new Dictionary<Guid, PointRow>()
            : await context.WeatherPoints.AsNoTracking()
                .Where(p => fallbackIds.Contains(p.WeatherPointId))
                .Select(p => new PointRow(p.WeatherPointId, p.Name, p.ForecastEnabled, p.PurgeStartedAt, p.IsTracked))
                .ToDictionaryAsync(p => p.Id, cancellationToken);

        WeatherResolution? fallback = null;
        foreach (var (candidate, from) in new[] { (preferred, WeatherResolvedFrom.Preferred), (household, WeatherResolvedFrom.Household) })
        {
            if (candidate is { } id && points.TryGetValue(id, out var row) && Fixed(row, from) is { Selectable: true } resolved)
            {
                fallback = resolved;
                break;
            }
        }

        return new ResolutionSet(places, matches, fallback ?? new WeatherResolution(null, false, false), cutoff);
    }

    /// <summary>The prefetched answers of <see cref="ResolveManyAsync"/>.</summary>
    public sealed class ResolutionSet
    {
        private readonly IReadOnlyDictionary<Guid, WeatherPlace> places;
        private readonly IReadOnlyDictionary<Guid, WeatherPlaceMatches> matches;
        private readonly WeatherResolution fallback;
        private readonly int cutoffKm;

        internal ResolutionSet(
            IReadOnlyDictionary<Guid, WeatherPlace> places,
            IReadOnlyDictionary<Guid, WeatherPlaceMatches> matches,
            WeatherResolution fallback,
            int cutoffKm)
        {
            this.places = places;
            this.matches = matches;
            this.fallback = fallback;
            this.cutoffKm = cutoffKm;
        }

        /// <summary>The item's place (its survivor), or null when it has none or the id is unknown.</summary>
        public WeatherPlace? Place(Guid? locationId) =>
            locationId is { } id && places.TryGetValue(id, out var place) ? place : null;

        /// <summary>The resolution for an item whose place is <paramref name="locationId"/> (or none), for one data kind.</summary>
        public WeatherResolution For(Guid? locationId, WeatherDataKind kind)
        {
            if (Place(locationId) is not { } place)
            {
                return fallback;
            }

            if (!place.HasCoordinates)
            {
                return fallback with { Place = place.Ref, PlaceMatch = WeatherPlaceMatch.NoCoordinates };
            }

            if (matches[locationId!.Value].For(kind) is not { } match)
            {
                return new WeatherResolution(
                    null, false, false, Place: place.Ref, PlaceMatch: WeatherPlaceMatch.NoneWithinRange, MaxDistanceKm: cutoffKm);
            }

            var point = match.Point;
            return new WeatherResolution(
                new WeatherPointRef { WeatherPointId = point.WeatherPointId, Name = point.Name },
                point.ForecastEnabled,
                point.ForecastEnabled && point.IsTracked,
                WeatherResolvedFrom.Nearest,
                place.Ref,
                WeatherPlaceMatch.Nearest,
                match.Km);
        }
    }

    // ── Status and staleness ─────────────────────────────────────────────────────────────────────

    /// <summary>The status rule, pure: data wins; else a non-selectable point; else configuration decides.</summary>
    public static WeatherStatus Status(WeatherResolution resolution, bool hasData, bool isConfigured)
    {
        if (hasData)
        {
            return WeatherStatus.Ok;
        }

        if (!resolution.Selectable)
        {
            // A nearest point is used as if named explicitly, with no fallback (issue #665 §3.4): with its forecast
            // off it simply has no forecast data.
            return resolution.From == WeatherResolvedFrom.Nearest ? WeatherStatus.NoData : WeatherStatus.WeatherDisabled;
        }

        return isConfigured ? WeatherStatus.NoData : WeatherStatus.NotConfigured;
    }

    public async Task<WeatherStatus> StatusAsync(WeatherResolution resolution, bool hasData, CancellationToken cancellationToken) =>
        hasData
            ? WeatherStatus.Ok
            : Status(resolution, hasData, (await settings.GetAsync(cancellationToken)).IsConfigured);

    /// <summary>Whether the weather settings say MET Norway can be reached at all (a contact is set).</summary>
    public async Task<bool> IsConfiguredAsync(CancellationToken cancellationToken) =>
        (await settings.GetAsync(cancellationToken)).IsConfigured;

    /// <summary>
    /// Stale: the last refresh failed, OR the newest forecast is older than three refresh intervals (never
    /// under 3 h). The age half covers what a recorded failure cannot: a scheduled place paused past a
    /// lowered cap, or a scheduler that is not running, would otherwise serve a frozen forecast as current.
    /// A point that is not selectable is never stale.
    /// </summary>
    public async Task<bool> StaleAsync(WeatherResolution resolution, Guid pointId, CancellationToken cancellationToken)
    {
        if (!resolution.Selectable)
        {
            return false;
        }

        var stale = await StalePointsAsync([pointId], cancellationToken);
        return stale.Contains(pointId);
    }

    /// <summary>The points of <paramref name="pointIds"/> that read as stale, in one query (issue #430 §3.3 step 6).</summary>
    public async Task<IReadOnlySet<Guid>> StalePointsAsync(IReadOnlyCollection<Guid> pointIds, CancellationToken cancellationToken)
    {
        if (pointIds.Count == 0)
        {
            return new HashSet<Guid>();
        }

        var schedules = await context.WeatherPointSchedules.AsNoTracking()
            .Where(s => pointIds.Contains(s.WeatherPointId))
            .Select(s => new { s.WeatherPointId, s.ForecastFailureKind, s.LastForecastSuccessUtc })
            .ToListAsync(cancellationToken);
        if (schedules.Count == 0)
        {
            return new HashSet<Guid>();
        }

        var interval = TimeSpan.FromMinutes((await settings.GetAsync(cancellationToken)).RefreshIntervalMinutes);
        var staleAfter = interval * 3 > StaleFloor ? interval * 3 : StaleFloor;
        var now = Now;
        return schedules
            .Where(s => s.ForecastFailureKind is not null || (s.LastForecastSuccessUtc is { } last && now - last > staleAfter))
            .Select(s => s.WeatherPointId)
            .ToHashSet();
    }

    // ── Preference ───────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The caller's stored point id, or null. A row that does not parse reads as no preference, never a failure;
    /// whatever it names is re-checked for selectability by every caller, so a deleted point reads as absent.
    /// </summary>
    public async Task<Guid?> PreferredPointIdAsync(string userId, CancellationToken cancellationToken)
    {
        var json = await context.UserPreferences.AsNoTracking()
            .Where(p => p.UserId == userId && p.Key == UserPreferencesService.WeatherKey)
            .Select(p => p.PreferencesJson)
            .FirstOrDefaultAsync(cancellationToken);
        if (string.IsNullOrEmpty(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<StoredPreference>(json, PreferenceJson)?.DefaultPointId;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // ── Shared ───────────────────────────────────────────────────────────────────────────────────

    private sealed record PointRow(Guid Id, string Name, bool ForecastEnabled, DateTime? PurgeStartedAt, bool IsTracked);

    private static WeatherResolution Fixed(PointRow row, WeatherResolvedFrom from)
    {
        var selectable = row.ForecastEnabled && row.PurgeStartedAt is null;
        return new WeatherResolution(
            new WeatherPointRef { WeatherPointId = row.Id, Name = row.Name }, selectable, selectable && row.IsTracked, from);
    }
}
