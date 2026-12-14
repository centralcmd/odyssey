using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;
using Odyssey.Dtos.Weather;

namespace Odyssey.Context;

/// <summary>
/// A weather point (issue #387): a named position with its own coordinates, fetched once, which any number of
/// household <see cref="Location"/>s use as their nearest point (issue #665, computed at read time). It owns the settings
/// and the <b>current</b> frozen site; the sites themselves are the append-only <see cref="WeatherPointSite"/>
/// history, so the time zone that owned a past date is never lost. A point has no key to a location: archiving,
/// merging or deleting a place never touches it.
/// </summary>
/// <remarks>
/// A point converted from a former per-location weather row keeps that location's GUID. Nothing may resolve a
/// bare id across <c>Locations</c> and <c>WeatherPoints</c>; every endpoint names which table its id belongs to.
/// </remarks>
[Index(nameof(Name), IsUnique = true)]
public class WeatherPoint
{
    [Key]
    public Guid WeatherPointId { get; set; }

    [Required]
    [StringLength(WeatherRules.PointNameMaxLength)]
    public required string Name { get; set; }

    /// <summary>Forecasts are fetched, and the point is selectable on the dashboard.</summary>
    public bool ForecastEnabled { get; set; }

    /// <summary>Measured days are fetched from MET Norway's Frost service.</summary>
    public bool HistoryEnabled { get; set; }

    public bool IsTracked { get; set; }

    public DateTime EnabledAt { get; set; }

    /// <summary>
    /// The version of the current site. Deliberately <b>no</b> foreign key: the site depends on the point, so a key
    /// back would be a cycle neither InnoDB nor EF can insert or delete. The point service writes the site and the
    /// point in one <c>SaveChangesAsync</c>; a real-MariaDB test pins that the site always exists.
    /// </summary>
    public int CurrentSiteVersion { get; set; }

    /// <summary>Set while a purge is running; the point is fenced until the purge's final transaction.</summary>
    public DateTime? PurgeStartedAt { get; set; }

    /// <summary>Which purge holds the fence; null exactly when <see cref="PurgeStartedAt"/> is.</summary>
    public WeatherPurgeMode? PurgeMode { get; set; }

    /// <summary>
    /// When every measure group had been looked up at least once for the current site; null until then. Written by
    /// the worker, which never rotates <see cref="SettingsVersion"/>.
    /// </summary>
    public DateTime? StationResolvedAtUtc { get; set; }

    /// <summary>
    /// The feed switches (issue #696). Each is the feed's own scheduling switch, independent of
    /// <see cref="ForecastEnabled"/> and <see cref="IsTracked"/>; turning one off keeps its schedule and data.
    /// </summary>
    public bool AlertsEnabled { get; set; }

    public bool SunEnabled { get; set; }

    public bool MoonEnabled { get; set; }

    public bool AirQualityEnabled { get; set; }

    /// <summary>
    /// Hourly measured history (issue #724): effective only while <see cref="HistoryEnabled"/> is on and the point is not
    /// purging. Turning history off keeps the switch; turning this off keeps the stored hours.
    /// </summary>
    public bool HourlyHistoryEnabled { get; set; }

    /// <summary>When <see cref="HourlyHistoryEnabled"/> last turned on: the hourly queue's order (issue #724).</summary>
    public DateTime? HourlyHistoryEnabledAt { get; set; }

    /// <summary>
    /// The Admin's concurrency token, rotated only by Admin writes (create, <c>PUT</c>, purge start). The fetch fence
    /// is <see cref="WeatherPointSchedule.Version"/>; the two guard different writers, so a background fetch never
    /// makes an Admin's <c>PUT</c> a spurious <c>409</c>.
    /// </summary>
    [ConcurrencyCheck]
    public Guid SettingsVersion { get; set; }

    public string? CreatedByUserId { get; set; }

    public string? UpdatedByUserId { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }
}

/// <summary>
/// One frozen site of a <see cref="WeatherPoint"/> — the position and time zone weather used from
/// <see cref="AppliedAt"/>. Append-only: never updated, removed only by the Admin purge. Cascades with the point.
/// </summary>
[PrimaryKey(nameof(WeatherPointId), nameof(SiteVersion))]
public class WeatherPointSite
{
    public Guid WeatherPointId { get; set; }

    public int SiteVersion { get; set; }

    [Precision(6, 3)]
    public decimal Latitude { get; set; }

    [Precision(7, 3)]
    public decimal Longitude { get; set; }

    public int? AltitudeMeters { get; set; }

    [Required]
    [StringLength(64)]
    public required string TimeZoneId { get; set; }

    public DateTime AppliedAt { get; set; }

    public string? AppliedByUserId { get; set; }
}

/// <summary>
/// The scheduler's state for one point (1:1, cascades with <see cref="WeatherPoint"/>). Claiming and
/// write fencing both rest on <see cref="Version"/>: a replica claims a due job by rotating it, and every
/// ingest saves under the version it claimed with, so disable, apply and purge — which also rotate it — make
/// an in-flight fetch's save fail rather than land afterwards.
/// </summary>
public class WeatherPointSchedule
{
    [Key]
    public Guid WeatherPointId { get; set; }

    [ConcurrencyCheck]
    public Guid Version { get; set; }

    public DateTime? LeaseUntilUtc { get; set; }

    public DateTime? NextForecastFetchAfterUtc { get; set; }

    [StringLength(64)]
    public string? ForecastLastModified { get; set; }

    /// <summary>
    /// The last forecast response's <c>Expires</c>. Kept apart from <see cref="NextForecastFetchAfterUtc"/>
    /// (which also carries the refresh interval) so an Admin's refresh can honour MET's expiry and any pause
    /// without being held back by the interval.
    /// </summary>
    public DateTime? ForecastExpiresAtUtc { get; set; }

    public DateTime? LastForecastSuccessUtc { get; set; }

    public WeatherFetchFailureKind? ForecastFailureKind { get; set; }

    public int ForecastConsecutiveFailures { get; set; }

    public DateTime? NextObservationFetchAfterUtc { get; set; }

    public DateTime? LastObservationSuccessUtc { get; set; }

    public DateOnly? ObservationsCheckedThroughDate { get; set; }

    public WeatherFetchFailureKind? ObservationFailureKind { get; set; }

    public int ObservationConsecutiveFailures { get; set; }

    /// <summary>When the last hourly re-check of the newest days was sent (issue #724): its 6-hour cadence.</summary>
    public DateTime? HourlyCheckedAtUtc { get; set; }

    /// <summary>The UTC day <see cref="HourlyRequestsUsed"/> counts; a claim on another day resets it.</summary>
    public DateOnly? HourlyBudgetDateUtc { get; set; }

    /// <summary>Every hourly Frost request (lookup, re-check, backfill) claimed on <see cref="HourlyBudgetDateUtc"/>.</summary>
    public int HourlyRequestsUsed { get; set; }

    /// <summary>The local days one hourly request asks for; halved by an answer at the size cap, doubled by a full success.</summary>
    public int HourlyChunkDays { get; set; } = WeatherHourlyRules.DefaultChunkDays;

    /// <summary>The smallest chunk that has hit the size cap for this point: doubling never reaches it again.</summary>
    public int? HourlyChunkCeilingDays { get; set; }

    public WeatherFetchFailureKind? HourlyFailureKind { get; set; }

    public int HourlyConsecutiveFailures { get; set; }

    /// <summary>The hourly step's own backoff: an hourly failure never delays the daily step.</summary>
    public DateTime? NextHourlyFetchAfterUtc { get; set; }
}

/// <summary>One forecast as MET issued it for one site. Append-only.</summary>
[Index(nameof(WeatherPointId), nameof(SiteVersion), nameof(ProviderUpdatedAt), IsUnique = true)]
public class WeatherForecastRun
{
    [Key]
    public Guid WeatherForecastRunId { get; set; }

    public Guid WeatherPointId { get; set; }

    public int SiteVersion { get; set; }

    public WeatherProvider Provider { get; set; }

    public DateTime ProviderUpdatedAt { get; set; }

    public DateTime FetchedAtUtc { get; set; }

    public DateTime? ExpiresAtUtc { get; set; }

    [Precision(6, 3)]
    public decimal Latitude { get; set; }

    [Precision(7, 3)]
    public decimal Longitude { get; set; }

    public int? AltitudeMeters { get; set; }

    public List<WeatherForecastStep> Steps { get; set; } = [];
}

/// <summary>
/// One time step of a run. Append-only. The run's identity is denormalized onto the step so the
/// "effective step" pick (§3 Day composition) is one index range scan.
/// </summary>
[Index(nameof(WeatherForecastRunId), nameof(TimeUtc), IsUnique = true)]
[Index(nameof(WeatherPointId), nameof(TimeUtc), nameof(SiteVersion), nameof(RunProviderUpdatedAt), nameof(RunFetchedAtUtc))]
public class WeatherForecastStep
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public long WeatherForecastStepId { get; set; }

    public Guid WeatherForecastRunId { get; set; }

    public Guid WeatherPointId { get; set; }

    public int SiteVersion { get; set; }

    public DateTime RunProviderUpdatedAt { get; set; }

    public DateTime RunFetchedAtUtc { get; set; }

    public DateTime TimeUtc { get; set; }

    /// <summary>1, 6 or 12 — the period the period values cover.</summary>
    public byte PeriodHours { get; set; }

    [Precision(4, 1)] public decimal? AirTemperatureC { get; set; }
    [Precision(4, 1)] public decimal? RelativeHumidityPct { get; set; }
    [Precision(4, 1)] public decimal? CloudAreaFractionPct { get; set; }
    [Precision(5, 1)] public decimal? AirPressureHpa { get; set; }
    [Precision(4, 1)] public decimal? WindSpeedMps { get; set; }
    [Precision(4, 1)] public decimal? WindGustMps { get; set; }
    [Precision(4, 1)] public decimal? WindFromDirectionDeg { get; set; }
    [Precision(3, 1)] public decimal? UvIndexClearSky { get; set; }

    [StringLength(WeatherRules.SymbolCodeMaxLength)]
    public string? SymbolCode { get; set; }

    [Precision(5, 1)] public decimal? PrecipitationMm { get; set; }
    [Precision(4, 1)] public decimal? PrecipitationProbabilityPct { get; set; }
    [Precision(4, 1)] public decimal? TempMinC { get; set; }
    [Precision(4, 1)] public decimal? TempMaxC { get; set; }
}

/// <summary>
/// The Frost station one measure group of a point is measured at, for the current site. Each group has its
/// own because the measures differ in how far they hold and in how many stations report them. A row with no
/// <see cref="StationId"/> is a lookup that found nothing in reach; it is retried at most once per 24 h. The rows
/// go when the site changes or history is purged, and with the <see cref="WeatherPoint"/> (CASCADE).
/// </summary>
[PrimaryKey(nameof(WeatherPointId), nameof(Group))]
public class WeatherStation
{
    public Guid WeatherPointId { get; set; }

    public WeatherMeasureGroup Group { get; set; }

    [StringLength(WeatherRules.StationIdMaxLength)]
    public string? StationId { get; set; }

    [StringLength(WeatherRules.StationNameMaxLength)]
    public string? Name { get; set; }

    [Precision(5, 1)] public decimal? DistanceKm { get; set; }

    public int? AltitudeMeters { get; set; }

    public DateTime ResolvedAtUtc { get; set; }
}

/// <summary>
/// The station catalogue (issue #657 §4): public MET Norway metadata per Frost station, keyed on its id and shared by
/// every point. It holds no point, user or location data, and no foreign key reaches into or out of it — a point delete
/// or purge never touches it, and every read tolerates a missing row. A row with no <see cref="FetchedAtUtc"/> is a
/// placeholder Frost has not described yet; <see cref="LastFailedAtUtc"/> is when a by-id description last came back
/// without it, which holds it out of the fill for a week.
/// </summary>
[Index(nameof(FetchedAtUtc), nameof(LastFailedAtUtc), nameof(StationId))]
public class WeatherObservationStation
{
    [Key]
    [StringLength(WeatherRules.StationIdMaxLength)]
    public required string StationId { get; set; }

    [StringLength(WeatherRules.StationNameMaxLength)]
    public string? Name { get; set; }

    [StringLength(WeatherRules.StationMunicipalityMaxLength)]
    public string? Municipality { get; set; }

    [Precision(6, 3)] public decimal? Latitude { get; set; }

    [Precision(7, 3)] public decimal? Longitude { get; set; }

    public int? AltitudeMeters { get; set; }

    public DateTime? FetchedAtUtc { get; set; }

    public DateTime? LastFailedAtUtc { get; set; }
}

/// <summary>One measured day from a Frost station. Append-only; a changed value inserts a new row.</summary>
[Index(nameof(WeatherPointId), nameof(LocalDate), nameof(SiteVersion), nameof(FetchedAtUtc))]
public class WeatherObservation
{
    [Key]
    public Guid WeatherObservationId { get; set; }

    public Guid WeatherPointId { get; set; }

    public int SiteVersion { get; set; }

    public WeatherProvider Provider { get; set; }

    /// <summary>The station each group's values came from; null where the group has no station.</summary>
    [StringLength(WeatherRules.StationIdMaxLength)]
    public string? TemperatureStationId { get; set; }

    [StringLength(WeatherRules.StationIdMaxLength)]
    public string? PrecipitationStationId { get; set; }

    [StringLength(WeatherRules.StationIdMaxLength)]
    public string? WindStationId { get; set; }

    [StringLength(WeatherRules.StationIdMaxLength)]
    public string? CloudStationId { get; set; }

    public DateOnly LocalDate { get; set; }

    [Precision(4, 1)] public decimal? MeanTempC { get; set; }
    [Precision(4, 1)] public decimal? MinTempC { get; set; }
    [Precision(4, 1)] public decimal? MaxTempC { get; set; }
    [Precision(4, 1)] public decimal? MeanWindSpeedMps { get; set; }
    [Precision(4, 1)] public decimal? MaxWindGustMps { get; set; }
    [Precision(5, 1)] public decimal? PrecipitationMm { get; set; }

    /// <summary>Daily mean cloud cover, 0–100 %.</summary>
    [Precision(4, 1)] public decimal? MeanCloudCoverPct { get; set; }

    public DateTime FetchedAtUtc { get; set; }
}

/// <summary>
/// The derived daily summary per point and local date — rebuildable from the append-only tables, so it
/// is upserted rather than appended. The forecast and observed halves are independent.
/// </summary>
[PrimaryKey(nameof(WeatherPointId), nameof(LocalDate))]
public class WeatherDay
{
    public Guid WeatherPointId { get; set; }

    public DateOnly LocalDate { get; set; }

    [StringLength(WeatherRules.SymbolCodeMaxLength)]
    public string? ForecastSymbolCode { get; set; }

    [Precision(4, 1)] public decimal? ForecastMinTempC { get; set; }
    [Precision(4, 1)] public decimal? ForecastMaxTempC { get; set; }
    [Precision(4, 1)] public decimal? ForecastMeanWindSpeedMps { get; set; }
    [Precision(4, 1)] public decimal? ForecastMaxWindGustMps { get; set; }
    [Precision(5, 1)] public decimal? ForecastPrecipitationMm { get; set; }

    /// <summary>The day's dominant wind direction, degrees FROM: the speed-weighted vector mean of the steps' directions.</summary>
    [Precision(4, 1)] public decimal? ForecastWindFromDirectionDeg { get; set; }

    [Precision(4, 1)] public decimal? ForecastMeanRelativeHumidityPct { get; set; }
    [Precision(5, 1)] public decimal? ForecastMeanAirPressureHpa { get; set; }

    /// <summary>The day's highest clear-sky UV index; null where no step carries one.</summary>
    [Precision(3, 1)] public decimal? ForecastMaxUvIndexClearSky { get; set; }

    public int? ForecastCoverageHours { get; set; }

    public DateTime? ForecastIssuedAtUtc { get; set; }

    public int? ForecastSiteVersion { get; set; }

    [Precision(4, 1)] public decimal? ObservedMinTempC { get; set; }
    [Precision(4, 1)] public decimal? ObservedMaxTempC { get; set; }
    [Precision(4, 1)] public decimal? ObservedMeanTempC { get; set; }
    [Precision(4, 1)] public decimal? ObservedMeanWindSpeedMps { get; set; }
    [Precision(4, 1)] public decimal? ObservedMaxWindGustMps { get; set; }
    [Precision(5, 1)] public decimal? ObservedPrecipitationMm { get; set; }
    [Precision(4, 1)] public decimal? ObservedMeanCloudCoverPct { get; set; }

    public DateTime? ObservedFetchedAtUtc { get; set; }

    public int? ObservedSiteVersion { get; set; }

    /// <summary>
    /// The station each group's measured values came from, copied from the observation the day was composed from
    /// (issue #657 §4); null where the group had no station. Set and cleared with the other <c>Observed*</c> columns.
    /// </summary>
    [StringLength(WeatherRules.StationIdMaxLength)]
    public string? ObservedTemperatureStationId { get; set; }

    [StringLength(WeatherRules.StationIdMaxLength)]
    public string? ObservedPrecipitationStationId { get; set; }

    [StringLength(WeatherRules.StationIdMaxLength)]
    public string? ObservedWindStationId { get; set; }

    [StringLength(WeatherRules.StationIdMaxLength)]
    public string? ObservedCloudStationId { get; set; }

    public DateTime UpdatedAtUtc { get; set; }
}

/// <summary>
/// One history window of a <see cref="WeatherPoint"/> (issue #436): the point-local dates measured history is fetched
/// for, both ends inclusive, <see cref="ToDate"/> null for an ongoing window. A setting of the point, written only as a
/// whole set under the point's <see cref="WeatherPoint.SettingsVersion"/>; cascades with the point. Non-overlap and the
/// single ongoing window are enforced by <c>WeatherHistoryWindowRules</c>, not by the database.
/// </summary>
[Index(nameof(WeatherPointId), nameof(FromDate), IsUnique = true)]
public class WeatherPointHistoryWindow
{
    [Key]
    public Guid WeatherPointHistoryWindowId { get; set; }

    public Guid WeatherPointId { get; set; }

    public DateOnly FromDate { get; set; }

    public DateOnly? ToDate { get; set; }
}

/// <summary>
/// A date range of one site of a point that has been requested from Frost and its answer stored (issue #436) — derived
/// data that replaces the single backfill watermark so a point's history can have gaps. Rows of one (point, site) never
/// overlap; adjacent ones are merged. Cascades with the point.
/// </summary>
[PrimaryKey(nameof(WeatherPointId), nameof(SiteVersion), nameof(FromDate))]
public class WeatherObservationCoverage
{
    public Guid WeatherPointId { get; set; }

    public int SiteVersion { get; set; }

    public DateOnly FromDate { get; set; }

    public DateOnly ToDate { get; set; }
}

/// <summary>
/// One feed's schedule on a point (issue #696 §4): the claim fence, the forward and backfill backoff, the day's backfill
/// budget and the air-quality area. Created the first time the switch turns on; kept when it turns off. Cascades with
/// the point.
/// </summary>
[PrimaryKey(nameof(WeatherPointId), nameof(Kind))]
public class WeatherFeedSchedule
{
    public Guid WeatherPointId { get; set; }

    public WeatherFeedKind Kind { get; set; }

    /// <summary>The fence: rotated by every claim, fenced save and Admin change that must discard an in-flight fetch.</summary>
    [ConcurrencyCheck]
    public Guid Version { get; set; }

    public DateTime? LeaseUntilUtc { get; set; }

    public DateTime? NextFetchAfterUtc { get; set; }

    public DateTime? ExpiresAtUtc { get; set; }

    public DateTime? LastSuccessUtc { get; set; }

    public WeatherFetchFailureKind? FailureKind { get; set; }

    public int ConsecutiveFailures { get; set; }

    public DateTime? NextBackfillAfterUtc { get; set; }

    public WeatherFetchFailureKind? BackfillFailureKind { get; set; }

    public int BackfillConsecutiveFailures { get; set; }

    /// <summary>The UTC day <see cref="BackfillRequestsUsed"/> counts; a claim on another day resets it.</summary>
    public DateOnly? BackfillBudgetDateUtc { get; set; }

    public int BackfillRequestsUsed { get; set; }

    /// <summary>Air quality only: the site version whose retained runs have been backfilled.</summary>
    public int? BackfillDoneSiteVersion { get; set; }

    /// <summary>
    /// Air quality only: the newest retained run already backfilled for the current site, so the run backfill resumes
    /// oldest first after it. Null before the first run and once <see cref="BackfillDoneSiteVersion"/> is set.
    /// </summary>
    public DateTime? BackfillCursorUtc { get; set; }

    /// <summary>Air quality only: the newest run's statistical area name, public geography.</summary>
    [StringLength(WeatherFeedRules.AreaNameMaxLength)]
    public string? AreaName { get; set; }
}

/// <summary>
/// A month of MET's alert archive fetched for one site of a point (issue #696 §4), or failing: after 5 consecutive
/// failures it is skipped for 30 days. Cascades with the point.
/// </summary>
[PrimaryKey(nameof(WeatherPointId), nameof(SiteVersion), nameof(Period))]
public class WeatherAlertArchiveMonth
{
    public Guid WeatherPointId { get; set; }

    public int SiteVersion { get; set; }

    /// <summary>The first of the month.</summary>
    public DateOnly Period { get; set; }

    /// <summary>When the month was stored; null while it has only failed.</summary>
    public DateTime? FetchedAtUtc { get; set; }

    public int ConsecutiveFailures { get; set; }

    public DateTime? SkipUntilUtc { get; set; }
}

/// <summary>
/// One MET warning as fetched for one site of a point (issue #696 §4). Text is sanitised plain text. Active, upcoming
/// and superseded are derived at read time, never stored. References the point with RESTRICT: a point delete goes
/// through the batched purger.
/// </summary>
[Index(nameof(WeatherPointId), nameof(SiteVersion), nameof(ProviderAlertId), IsUnique = true)]
[Index(nameof(WeatherPointId), nameof(SiteVersion), nameof(EndsAtUtc))]
public class WeatherAlert
{
    [Key]
    public Guid WeatherAlertId { get; set; }

    public Guid WeatherPointId { get; set; }

    public int SiteVersion { get; set; }

    [StringLength(WeatherAlertRules.ProviderAlertIdMaxLength)]
    public required string ProviderAlertId { get; set; }

    public WeatherAlertMessageType MessageType { get; set; }

    [StringLength(WeatherAlertRules.EventMaxLength)]
    public required string Event { get; set; }

    [StringLength(WeatherAlertRules.EventNameMaxLength)]
    public required string EventName { get; set; }

    public byte AwarenessLevel { get; set; }

    public byte AwarenessType { get; set; }

    [StringLength(WeatherAlertRules.AwarenessTypeNameMaxLength)]
    public string? AwarenessTypeName { get; set; }

    [StringLength(WeatherAlertRules.SeverityMaxLength)]
    public string? Severity { get; set; }

    [StringLength(WeatherAlertRules.SeverityMaxLength)]
    public string? Certainty { get; set; }

    public WeatherAlertDomain? GeographicDomain { get; set; }

    [StringLength(WeatherAlertRules.TitleMaxLength)]
    public required string Title { get; set; }

    [StringLength(WeatherAlertRules.AreaMaxLength)]
    public required string Area { get; set; }

    [StringLength(WeatherAlertRules.TextMaxLength)]
    public string? Description { get; set; }

    [StringLength(WeatherAlertRules.TextMaxLength)]
    public string? Instruction { get; set; }

    [StringLength(WeatherAlertRules.TextMaxLength)]
    public string? Consequences { get; set; }

    [StringLength(WeatherAlertRules.UrlMaxLength)]
    public string? MoreInfoUrl { get; set; }

    /// <summary>The CAP document of an <c>Update</c> or <c>Cancel</c>, kept until its references are resolved.</summary>
    [StringLength(WeatherAlertRules.CapUrlMaxLength)]
    public string? CapUrl { get; set; }

    public bool ReferencesResolved { get; set; }

    public byte CapAttempts { get; set; }

    public DateTime? NextCapAttemptUtc { get; set; }

    public DateTime StartsAtUtc { get; set; }

    public DateTime EndsAtUtc { get; set; }

    [StringLength(WeatherAlertRules.LanguageMaxLength)]
    public required string Language { get; set; }

    public WeatherAlertSource Source { get; set; }

    public DateTime FirstSeenUtc { get; set; }

    public DateTime LastSeenUtc { get; set; }

    public List<WeatherAlertReference> References { get; set; } = [];
}

/// <summary>An earlier alert an <c>Update</c> or <c>Cancel</c> replaces, from its CAP <c>&lt;references&gt;</c>. Cascades with the alert.</summary>
[PrimaryKey(nameof(WeatherAlertId), nameof(ReferencedProviderAlertId))]
public class WeatherAlertReference
{
    public Guid WeatherAlertId { get; set; }

    [StringLength(WeatherAlertRules.ProviderAlertIdMaxLength)]
    public required string ReferencedProviderAlertId { get; set; }
}

/// <summary>
/// Sun and moon for one point-local day (issue #696 §4), in the zone of the site that owns the date. Each half is null
/// until fetched; a null rise or set in a fetched half is data (polar day or night, a moonless day). A half shows only
/// when its site version owns the date. RESTRICT to the point.
/// </summary>
[PrimaryKey(nameof(WeatherPointId), nameof(LocalDate))]
public class WeatherAstronomyDay
{
    public Guid WeatherPointId { get; set; }

    public DateOnly LocalDate { get; set; }

    public int? SunSiteVersion { get; set; }

    public DateTime? SunriseUtc { get; set; }

    public DateTime? SunsetUtc { get; set; }

    public DateTime? SolarNoonUtc { get; set; }

    [Precision(5, 2)] public decimal? SolarNoonElevationDeg { get; set; }

    [Precision(5, 2)] public decimal? SolarMidnightElevationDeg { get; set; }

    public DateTime? SunFetchedAtUtc { get; set; }

    public int? MoonSiteVersion { get; set; }

    public DateTime? MoonriseUtc { get; set; }

    public DateTime? MoonsetUtc { get; set; }

    public DateTime? HighMoonUtc { get; set; }

    [Precision(5, 2)] public decimal? MoonPhaseDeg { get; set; }

    public DateTime? MoonFetchedAtUtc { get; set; }
}

/// <summary>
/// One hour of MET's air-quality forecast for one site of a point (issue #696 §4): the latest run made for it within
/// the site version. RESTRICT to the point.
/// </summary>
[PrimaryKey(nameof(WeatherPointId), nameof(SiteVersion), nameof(TimeUtc))]
public class WeatherAirQualityStep
{
    public Guid WeatherPointId { get; set; }

    public int SiteVersion { get; set; }

    public DateTime TimeUtc { get; set; }

    /// <summary>The run the values come from; a step only ever moves to a newer run of the same site version.</summary>
    public DateTime ReferenceTimeUtc { get; set; }

    [Precision(4, 2)] public decimal? Aqi { get; set; }
    [Precision(4, 2)] public decimal? AqiNo2 { get; set; }
    [Precision(4, 2)] public decimal? AqiPm10 { get; set; }
    [Precision(4, 2)] public decimal? AqiPm25 { get; set; }
    [Precision(4, 2)] public decimal? AqiO3 { get; set; }

    [Precision(6, 1)] public decimal? No2 { get; set; }
    [Precision(6, 1)] public decimal? Pm10 { get; set; }
    [Precision(6, 1)] public decimal? Pm25 { get; set; }
    [Precision(6, 1)] public decimal? O3 { get; set; }
}

/// <summary>
/// One measured hour of one site of a point (issue #724): the latest accepted Frost answer for it. Upserted per measure
/// group, never appended. <see cref="HourUtc"/> is the start of the UTC hour the values describe. RESTRICT to the point:
/// a point delete goes through the batched purger.
/// </summary>
[PrimaryKey(nameof(WeatherPointId), nameof(HourUtc), nameof(SiteVersion))]
public class WeatherObservationHour
{
    public Guid WeatherPointId { get; set; }

    public DateTime HourUtc { get; set; }

    public int SiteVersion { get; set; }

    /// <summary>Copies of the station each group's value came from; no key, like the daily columns.</summary>
    [StringLength(WeatherRules.StationIdMaxLength)]
    public string? TemperatureStationId { get; set; }

    [StringLength(WeatherRules.StationIdMaxLength)]
    public string? PrecipitationStationId { get; set; }

    [StringLength(WeatherRules.StationIdMaxLength)]
    public string? WindStationId { get; set; }

    [Precision(4, 1)] public decimal? AirTemperatureC { get; set; }
    [Precision(5, 1)] public decimal? PrecipitationMm { get; set; }
    [Precision(4, 1)] public decimal? WindSpeedMps { get; set; }
    [Precision(4, 1)] public decimal? MaxWindGustMps { get; set; }

    public DateTime FetchedAtUtc { get; set; }
}

/// <summary>
/// The Frost station one measure group of a point is measured at hourly, for the current site (issue #724): the hourly
/// twin of <see cref="WeatherStation"/>. A null <see cref="StationId"/> is a lookup that found nothing in reach.
/// Temperature, precipitation and wind only. Cascades with the point.
/// </summary>
[PrimaryKey(nameof(WeatherPointId), nameof(Group))]
public class WeatherHourlyStation
{
    public Guid WeatherPointId { get; set; }

    public WeatherMeasureGroup Group { get; set; }

    [StringLength(WeatherRules.StationIdMaxLength)]
    public string? StationId { get; set; }

    [StringLength(WeatherRules.StationNameMaxLength)]
    public string? Name { get; set; }

    [Precision(5, 1)] public decimal? DistanceKm { get; set; }

    public int? AltitudeMeters { get; set; }

    /// <summary>The group's daily station was chosen, so a day and its hours come from one station.</summary>
    public bool SameAsDaily { get; set; }

    public DateTime ResolvedAtUtc { get; set; }
}

/// <summary>
/// A station that passed the nearest-station filter, kept between the two calls of an hourly station lookup (issue
/// #724). At most 11 per (point, group). Cascades with the point.
/// </summary>
[PrimaryKey(nameof(WeatherPointId), nameof(Group), nameof(StationId))]
public class WeatherHourlyStationCandidate
{
    public Guid WeatherPointId { get; set; }

    public WeatherMeasureGroup Group { get; set; }

    [StringLength(WeatherRules.StationIdMaxLength)]
    public required string StationId { get; set; }

    [StringLength(WeatherRules.StationNameMaxLength)]
    public string? Name { get; set; }

    [Precision(5, 1)] public decimal DistanceKm { get; set; }

    public int? AltitudeMeters { get; set; }
}

/// <summary>
/// A range of point-local dates of one site whose hours were requested and stored (issue #724): the hourly twin of
/// <see cref="WeatherObservationCoverage"/>, never over the newest re-checked days. Cascades with the point.
/// </summary>
[PrimaryKey(nameof(WeatherPointId), nameof(SiteVersion), nameof(FromDate))]
public class WeatherObservationHourCoverage
{
    public Guid WeatherPointId { get; set; }

    public int SiteVersion { get; set; }

    public DateOnly FromDate { get; set; }

    public DateOnly ToDate { get; set; }
}

/// <summary>
/// A provider's instance-wide pause after a rate limit (issue #724). Frost limits per client id, not per point, so one
/// <c>429</c> pauses every Frost call. Writes only ever raise <see cref="PausedUntilUtc"/>. Not keyed on a point.
/// </summary>
public class WeatherProviderPause
{
    [Key]
    [StringLength(WeatherHourlyRules.ProviderMaxLength)]
    public required string Provider { get; set; }

    public DateTime PausedUntilUtc { get; set; }

    public WeatherFetchFailureKind Reason { get; set; }
}

/// <summary>
/// A sentinel row locked <c>FOR UPDATE</c> to serialise a cap check (issue #724): the hourly switch's count and write
/// run under it in one transaction. Not keyed on a point.
/// </summary>
public class WeatherCapGate
{
    [Key]
    [StringLength(WeatherHourlyRules.CapGateNameMaxLength)]
    public required string Name { get; set; }
}
