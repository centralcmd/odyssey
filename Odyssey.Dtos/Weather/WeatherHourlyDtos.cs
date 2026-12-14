using System.ComponentModel.DataAnnotations;

namespace Odyssey.Dtos.Weather;

/// <summary>
/// The shared limits of the hourly measured history (issue #724): one declaration named by the entities, their CHECKs,
/// the Frost hourly parser and the tests.
/// </summary>
public static class WeatherHourlyRules
{
    /// <summary>The local days one hourly request starts at, and the floor and ceiling the size cap moves it between.</summary>
    public const int DefaultChunkDays = 7;

    public const int MinChunkDays = 1;

    public const int MaxChunkDays = 31;

    /// <summary>The newest complete local days the re-check asks for again; coverage never includes them.</summary>
    public const int RecheckDays = 7;

    /// <summary>How often the re-check runs, at most.</summary>
    public const int RecheckIntervalHours = 6;

    /// <summary>How long a lookup that found no hourly station waits before it asks again.</summary>
    public const int EmptyLookupRetryDays = 7;

    /// <summary>The nearest stations one hourly lookup asks Frost for.</summary>
    public const int LookupCandidates = 10;

    public const int ProviderMaxLength = 16;

    public const int CapGateNameMaxLength = 32;

    /// <summary>The bounds a stored hourly value must lie in; anything outside is stored as null (§7.6).</summary>
    public const decimal MinTemperatureC = -90m;

    public const decimal MaxTemperatureC = 60m;

    public const decimal MaxPrecipitationMm = 500m;

    public const decimal MaxWindMps = 120m;
}

/// <summary>
/// Where one measure group's hours came from on a <c>resolution=Hour</c> history read (issue #724 §5): the
/// <see cref="WeatherStationRef"/> fields plus whether it is the group's daily station. No station id.
/// </summary>
public sealed record WeatherHourlyStationRef
{
    [EnumDataType(typeof(WeatherMeasureGroup))]
    public WeatherMeasureGroup Group { get; set; }

    [StringLength(WeatherRules.StationNameMaxLength)]
    public string? Name { get; set; }

    public int? DistanceKm { get; set; }

    public int MaxDistanceKm { get; set; }

    /// <summary>The same site's daily observations in the range name this station for the group.</summary>
    public bool SameAsDaily { get; set; }
}
