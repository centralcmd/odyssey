using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using Odyssey.Dtos.Journal;

namespace Odyssey.Core.Weather;

// The four MET Norway feed sources (issue #696 §3). Every one takes the EXISTING named client,
// CreateClient(nameof(MetNorwayForecastSource)): no new HttpClient registration (finding S4). All of them go through
// WeatherHttp, so the size caps, the time budget, the no-redirect rule and the failure mapping are shared.

/// <summary>
/// One feed request's outcome. <see cref="Payload"/> is set exactly when <see cref="FailureKind"/> is null and the
/// request was not <see cref="NotYetArchived"/>.
/// </summary>
public sealed record FeedFetch<T>(
    T? Payload,
    WeatherFetchFailureKind? FailureKind = null,
    TimeSpan? RetryAfter = null,
    DateTime? ExpiresUtc = null,
    bool NotYetArchived = false,
    DateOnly? LatestArchivedMonth = null,
    bool BadRequest = false)
    where T : class
{
    public static FeedFetch<T> Failed(WeatherFetchFailureKind kind, TimeSpan? retryAfter = null) => new(null, kind, retryAfter);
}

/// <summary>One parsed MET alert, sanitised and range-checked (§8). Times are UTC.</summary>
public sealed record AlertData(
    string ProviderAlertId,
    WeatherAlertMessageType MessageType,
    string Event,
    string EventName,
    byte AwarenessLevel,
    byte AwarenessType,
    string? AwarenessTypeName,
    string? Severity,
    string? Certainty,
    WeatherAlertDomain? GeographicDomain,
    string Title,
    string Area,
    string? Description,
    string? Instruction,
    string? Consequences,
    string? MoreInfoUrl,
    string? CapUrl,
    DateTime StartsAtUtc,
    DateTime EndsAtUtc)
{
    public override string ToString() => nameof(AlertData) + " { " + ProviderAlertId + " }";
}

/// <summary>A response's alerts, at most <see cref="MetAlertsSource.MaxAlertsPerResponse"/>; the excess is counted, not kept.</summary>
public sealed record AlertsPayload(IReadOnlyList<AlertData> Alerts, int Dropped);

/// <summary>The identifiers a CAP document's <c>&lt;references&gt;</c> names, at most 20, each matching the id pattern.</summary>
public sealed record CapReferences(IReadOnlyList<string> ProviderAlertIds);

public sealed record SunData(
    DateTime? SunriseUtc, DateTime? SunsetUtc, DateTime? SolarNoonUtc, decimal? SolarNoonElevationDeg, decimal? SolarMidnightElevationDeg);

public sealed record MoonData(DateTime? MoonriseUtc, DateTime? MoonsetUtc, DateTime? HighMoonUtc, decimal MoonPhaseDeg);

public sealed record AirQualityStepData(
    DateTime TimeUtc,
    decimal? Aqi, decimal? AqiNo2, decimal? AqiPm10, decimal? AqiPm25, decimal? AqiO3,
    decimal? No2, decimal? Pm10, decimal? Pm25, decimal? O3);

/// <summary>One air-quality run: its reference time, MET's statistical area name and the hourly steps.</summary>
public sealed record AirQualityRun(DateTime ReferenceTimeUtc, string? AreaName, IReadOnlyList<AirQualityStepData> Steps)
{
    public override string ToString() => nameof(AirQualityRun) + " { " + ReferenceTimeUtc.ToString("O", CultureInfo.InvariantCulture) + " }";
}

/// <summary>The retained air-quality runs, re-formatted from parsed UTC instants: the provider's strings are never forwarded.</summary>
public sealed record AirQualityReftimes(IReadOnlyList<DateTime> ReferenceTimesUtc);

/// <summary>Shared query formatting: coordinates at 3 decimals, invariant culture.</summary>
internal static class WeatherFeedQuery
{
    public static string Coordinates(WeatherSiteQuery site) =>
        string.Create(CultureInfo.InvariantCulture, $"lat={site.Latitude:0.###}&lon={site.Longitude:0.###}");

    public static DateTime? ParseInstant(string? value) =>
        DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var parsed)
            && value!.Length <= 40
            ? parsed.UtcDateTime
            : null;

    public static decimal? Round(double? value, double min, double max, int decimals) =>
        value is { } v && v >= min && v <= max
            ? Math.Round((decimal)v, decimals, MidpointRounding.AwayFromZero)
            : null;
}

/// <summary>
/// MET's <c>metalerts/2.0</c>: the last 30 days (<c>/all</c>), the monthly archive and one CAP document per
/// <c>Update</c>/<c>Cancel</c> (issue #696 §3, §8).
/// </summary>
public sealed partial class MetAlertsSource(HttpClient http, WeatherFeedProviderState state)
{
    public const int MaxRecentBytes = 2 * 1024 * 1024;
    public const int MaxArchiveBytes = 4 * 1024 * 1024;
    public const int MaxCapBytes = 256 * 1024;

    /// <summary>The most alerts one response may store; the rest are dropped and counted.</summary>
    public const int MaxAlertsPerResponse = 500;

    /// <summary>The most <c>YYYY-MM</c> tokens read from the archive's "possible values" list.</summary>
    public const int MaxArchivePeriods = 1000;

    /// <summary>How long the archive's latest month is trusted before a later month is asked for again.</summary>
    public static readonly TimeSpan LatestMonthTtl = TimeSpan.FromHours(24);

    [GeneratedRegex(@"\b(\d{4})-(\d{2})\b", RegexOptions.CultureInvariant)]
    private static partial Regex PeriodToken();

    public async Task<FeedFetch<AlertsPayload>> FetchRecentAsync(
        WeatherSiteQuery site, string language, string contact, TimeSpan budget, CancellationToken cancellationToken)
    {
        var uri = $"weatherapi/metalerts/2.0/all.json?{WeatherFeedQuery.Coordinates(site)}&lang={Language(language)}";
        return await FetchAlertsAsync(uri, MaxRecentBytes, contact, budget, null, cancellationToken);
    }

    /// <summary>One archive month. A month MET has not archived yet answers <c>400</c> with the list of periods it has.</summary>
    public async Task<FeedFetch<AlertsPayload>> FetchArchiveAsync(
        WeatherSiteQuery site, DateOnly period, string language, string contact, TimeSpan budget, CancellationToken cancellationToken)
    {
        var uri = string.Create(CultureInfo.InvariantCulture,
            $"weatherapi/metalerts/2.0/archive.json?period={period:yyyy-MM}&{WeatherFeedQuery.Coordinates(site)}&lang={Language(language)}");
        return await FetchAlertsAsync(uri, MaxArchiveBytes, contact, budget, ClassifyArchive, cancellationToken);
    }

    /// <summary>
    /// The CAP document of one alert, through the raw-bytes mode (finding A-N1). <paramref name="capUrl"/> is checked
    /// again against <see cref="WeatherAlertRules.TryNormaliseCapUrl"/>: anything else sends no request.
    /// </summary>
    public async Task<FeedFetch<CapReferences>> FetchCapAsync(
        string capUrl, string providerAlertId, string contact, TimeSpan budget, CancellationToken cancellationToken)
    {
        if (WeatherAlertRules.TryNormaliseCapUrl(capUrl, providerAlertId) is not { } url)
        {
            return FeedFetch<CapReferences>.Failed(WeatherFetchFailureKind.ProviderRejected);
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(url, UriKind.Absolute));
        WeatherHttp.SetUserAgent(request, contact);
        using var response = await WeatherHttp.SendAsync(
            http, request, MaxCapBytes, budget, cancellationToken, mode: WeatherHttp.BodyMode.Raw);
        if (response.FailureKind is { } failure)
        {
            return FeedFetch<CapReferences>.Failed(failure, response.RetryAfter);
        }

        var references = ParseCap(response.Raw!);
        return references is null
            ? FeedFetch<CapReferences>.Failed(WeatherFetchFailureKind.MalformedPayload)
            : new FeedFetch<CapReferences>(references, ExpiresUtc: response.Expires);
    }

    private async Task<FeedFetch<AlertsPayload>> FetchAlertsAsync(
        string uri, int maxBytes, string contact, TimeSpan budget, Func<string, WeatherHttp.BadRequest?>? classify,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        WeatherHttp.SetUserAgent(request, contact);
        using var response = await WeatherHttp.SendAsync(http, request, maxBytes, budget, cancellationToken, classify);
        if (response.Classified?.LatestArchivedMonth is { } latest)
        {
            state.SetLatestArchivedMonth(latest);
            return new FeedFetch<AlertsPayload>(null, NotYetArchived: true, LatestArchivedMonth: latest);
        }

        if (response.FailureKind is { } failure)
        {
            return FeedFetch<AlertsPayload>.Failed(failure, response.RetryAfter);
        }

        var payload = ParseAlerts(response.Body!.RootElement);
        return payload is null
            ? FeedFetch<AlertsPayload>.Failed(WeatherFetchFailureKind.MalformedPayload)
            : new FeedFetch<AlertsPayload>(payload, ExpiresUtc: response.Expires);
    }

    private static string Language(string language) =>
        WeatherAlertRules.IsValidLanguage(language) ? language : WeatherAlertRules.LanguageEnglish;

    /// <summary>
    /// The archive's <c>400</c>: a body containing "possible values are" lists the periods MET holds. Only
    /// <c>^\d{4}-\d{2}$</c> tokens are read, at most 1,000; the latest is the archive's last month.
    /// </summary>
    internal static WeatherHttp.BadRequest? ClassifyArchive(string body)
    {
        var at = body.IndexOf("possible values are", StringComparison.OrdinalIgnoreCase);
        if (at < 0)
        {
            return null;
        }

        DateOnly? latest = null;
        var count = 0;
        foreach (Match match in PeriodToken().Matches(body, at))
        {
            if (++count > MaxArchivePeriods)
            {
                break;
            }

            var year = int.Parse(match.Groups[1].ValueSpan, CultureInfo.InvariantCulture);
            var month = int.Parse(match.Groups[2].ValueSpan, CultureInfo.InvariantCulture);
            if (year is < 2000 or > 9999 || month is < 1 or > 12)
            {
                continue;
            }

            var period = new DateOnly(year, month, 1);
            if (latest is null || period > latest)
            {
                latest = period;
            }
        }

        return latest is null ? null : new WeatherHttp.BadRequest(WeatherFetchFailureKind.ProviderError, latest);
    }

    /// <summary>
    /// Maps a GeoJSON feature collection onto alerts (§8): only <c>status = Actual</c>, a known <c>type</c>, an id of the
    /// pattern, a level 1–4 and a valid interval are kept. Text is sanitised and capped; URLs pass the allow-list.
    /// </summary>
    internal static AlertsPayload? ParseAlerts(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("features", out var features)
            || features.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var alerts = new List<AlertData>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var dropped = 0;
        foreach (var feature in features.EnumerateArray())
        {
            if (ParseAlert(feature) is not { } alert || !seen.Add(alert.ProviderAlertId))
            {
                continue;
            }

            if (alerts.Count >= MaxAlertsPerResponse)
            {
                dropped++;
                continue;
            }

            alerts.Add(alert);
        }

        return new AlertsPayload(alerts, dropped);
    }

    private static AlertData? ParseAlert(JsonElement feature)
    {
        var properties = WeatherHttp.Object(feature, "properties");
        // Older archive months carry "status": null (seen in 2023 data); only an explicit non-Actual status (Test,
        // Exercise, …) is refused.
        if (properties is null || WeatherHttp.String(properties, "status") is { } status && !string.Equals(status, "Actual", StringComparison.Ordinal))
        {
            return null;
        }

        var id = WeatherHttp.String(properties, "id");
        if (!WeatherAlertRules.IsValidProviderAlertId(id))
        {
            return null;
        }

        WeatherAlertMessageType? type = WeatherHttp.String(properties, "type") switch
        {
            "Alert" => WeatherAlertMessageType.Alert,
            "Update" => WeatherAlertMessageType.Update,
            "Cancel" => WeatherAlertMessageType.Cancel,
            _ => null,
        };
        if (type is null)
        {
            return null;
        }

        var (level, _) = Leading(WeatherHttp.String(properties, "awareness_level"));
        if (level is not (>= 1 and <= 4))
        {
            return null;
        }

        var (awarenessType, awarenessTypeName) = Leading(WeatherHttp.String(properties, "awareness_type"));
        var interval = WeatherHttp.Object(feature, "when") is { } when ? WeatherHttp.Array(when, "interval").ToList() : [];
        var starts = interval.Count == 2 && interval[0].ValueKind == JsonValueKind.String ? WeatherFeedQuery.ParseInstant(interval[0].GetString()) : null;
        var ends = interval.Count == 2 && interval[1].ValueKind == JsonValueKind.String ? WeatherFeedQuery.ParseInstant(interval[1].GetString()) : null;
        if (starts is null || ends is null || ends < starts)
        {
            return null;
        }

        var eventCode = WeatherAlertRules.Sanitise(WeatherHttp.String(properties, "event"), WeatherAlertRules.EventMaxLength);
        if (eventCode is null)
        {
            return null;
        }

        var eventName = WeatherAlertRules.Sanitise(WeatherHttp.String(properties, "eventAwarenessName"), WeatherAlertRules.EventNameMaxLength)
            ?? eventCode;
        var title = WeatherAlertRules.Sanitise(WeatherHttp.String(properties, "title"), WeatherAlertRules.TitleMaxLength) ?? eventName;
        var area = WeatherAlertRules.Sanitise(WeatherHttp.String(properties, "area"), WeatherAlertRules.AreaMaxLength) ?? string.Empty;
        WeatherAlertDomain? domain = WeatherHttp.String(properties, "geographicDomain") switch
        {
            "land" => WeatherAlertDomain.Land,
            "marine" => WeatherAlertDomain.Marine,
            _ => null,
        };

        string? capUrl = null;
        if (type != WeatherAlertMessageType.Alert)
        {
            foreach (var resource in WeatherHttp.Array(properties.Value, "resources"))
            {
                if (WeatherHttp.String(resource, "mimeType") == "application/xml"
                    && WeatherAlertRules.TryNormaliseCapUrl(WeatherHttp.String(resource, "uri"), id!) is { } url)
                {
                    capUrl = url;
                    break;
                }
            }
        }

        return new AlertData(
            id!,
            type.Value,
            eventCode,
            eventName,
            (byte)level.Value,
            (byte)(awarenessType is >= 0 and <= 255 ? awarenessType.Value : 0),
            WeatherAlertRules.Sanitise(awarenessTypeName, WeatherAlertRules.AwarenessTypeNameMaxLength),
            WeatherAlertRules.Sanitise(WeatherHttp.String(properties, "severity"), WeatherAlertRules.SeverityMaxLength),
            WeatherAlertRules.Sanitise(WeatherHttp.String(properties, "certainty"), WeatherAlertRules.SeverityMaxLength),
            domain,
            title,
            area,
            WeatherAlertRules.Sanitise(WeatherHttp.String(properties, "description"), WeatherAlertRules.TextMaxLength),
            WeatherAlertRules.Sanitise(WeatherHttp.String(properties, "instruction"), WeatherAlertRules.TextMaxLength),
            WeatherAlertRules.Sanitise(WeatherHttp.String(properties, "consequences"), WeatherAlertRules.TextMaxLength),
            WeatherAlertRules.TryNormaliseMoreInfoUrl(WeatherHttp.String(properties, "web")),
            capUrl,
            starts.Value,
            ends.Value);
    }

    /// <summary><c>"2; yellow; Moderate"</c> → (2, "yellow"); a value without a leading number → (null, null).</summary>
    private static (int? Number, string? Name) Leading(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return (null, null);
        }

        var parts = value.Split(';', 3, StringSplitOptions.TrimEntries);
        var number = int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : (int?)null;
        return (number, parts.Length > 1 && parts[1].Length > 0 ? parts[1] : null);
    }

    /// <summary>
    /// Reads <c>&lt;references&gt;</c> from a CAP document with DTDs prohibited and no resolver (§7.8). The value is
    /// whitespace-separated <c>sender,identifier,sent</c> triples; identifiers of the pattern are kept, at most 20.
    /// A document without the element has no references. Null when the XML does not parse.
    /// </summary>
    internal static CapReferences? ParseCap(byte[] document)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MaxCapBytes,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
        };

        try
        {
            using var stream = new MemoryStream(document, writable: false);
            using var reader = XmlReader.Create(stream, settings);
            var ids = new List<string>();
            while (reader.Read())
            {
                if (reader.NodeType != XmlNodeType.Element || reader.LocalName != "references")
                {
                    continue;
                }

                var text = reader.ReadElementContentAsString();
                foreach (var triple in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                {
                    var parts = triple.Split(',');
                    if (parts.Length == 3 && WeatherAlertRules.IsValidProviderAlertId(parts[1]) && !ids.Contains(parts[1]))
                    {
                        ids.Add(parts[1]);
                        if (ids.Count == WeatherAlertRules.MaxReferences)
                        {
                            return new CapReferences(ids);
                        }
                    }
                }
            }

            return new CapReferences(ids);
        }
        catch (XmlException)
        {
            return null;
        }
    }
}

/// <summary>
/// MET's <c>sunrise/3.0</c> for one point-local date (issue #696 §3). <c>offset</c> is the owning zone's UTC offset at
/// local midnight of that date, so MET answers that local calendar day.
/// </summary>
public abstract class MetAstronomySource(HttpClient http)
{
    public const int MaxResponseBytes = 64 * 1024;

    protected abstract string Body { get; }

    protected async Task<FeedFetch<T>> FetchAsync<T>(
        WeatherSiteQuery site, DateOnly date, TimeSpan offset, string contact, TimeSpan budget,
        Func<JsonElement, T?> parse, CancellationToken cancellationToken)
        where T : class
    {
        var sign = offset < TimeSpan.Zero ? "-" : "%2B";
        var abs = offset.Duration();
        var uri = string.Create(CultureInfo.InvariantCulture,
            $"weatherapi/sunrise/3.0/{Body}?{WeatherFeedQuery.Coordinates(site)}&date={date:yyyy-MM-dd}&offset={sign}{abs.Hours:00}:{abs.Minutes:00}");
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        WeatherHttp.SetUserAgent(request, contact);
        using var response = await WeatherHttp.SendAsync(http, request, MaxResponseBytes, budget, cancellationToken);
        if (response.FailureKind is { } failure)
        {
            return FeedFetch<T>.Failed(failure, response.RetryAfter);
        }

        var payload = parse(response.Body!.RootElement);
        return payload is null
            ? FeedFetch<T>.Failed(WeatherFetchFailureKind.MalformedPayload)
            : new FeedFetch<T>(payload, ExpiresUtc: response.Expires);
    }

    /// <summary>The time of <c>properties.{name}.time</c> as UTC; null for <c>time: null</c> or an unparseable value.</summary>
    internal static DateTime? Time(JsonElement? properties, string name) =>
        properties is { } p && WeatherHttp.Object(p, name) is { } e ? WeatherFeedQuery.ParseInstant(WeatherHttp.String(e, "time")) : null;

    internal static decimal? Elevation(JsonElement? properties, string name) =>
        properties is { } p && WeatherHttp.Object(p, name) is { } e
            ? WeatherFeedQuery.Round(WeatherHttp.Number(e, "disc_centre_elevation"), -90, 90, 2)
            : null;
}

public sealed class MetSunSource(HttpClient http) : MetAstronomySource(http)
{
    protected override string Body => "sun";

    public Task<FeedFetch<SunData>> FetchAsync(
        WeatherSiteQuery site, DateOnly date, TimeSpan offset, string contact, TimeSpan budget, CancellationToken cancellationToken) =>
        FetchAsync(site, date, offset, contact, budget, Parse, cancellationToken);

    /// <summary>A body without <c>properties.solarnoon</c> is malformed; a <c>time: null</c> rise or set is data.</summary>
    internal static SunData? Parse(JsonElement root)
    {
        var properties = WeatherHttp.Object(root, "properties");
        if (properties is null || WeatherHttp.Object(properties.Value, "solarnoon") is null)
        {
            return null;
        }

        return new SunData(
            Time(properties, "sunrise"),
            Time(properties, "sunset"),
            Time(properties, "solarnoon"),
            Elevation(properties, "solarnoon"),
            Elevation(properties, "solarmidnight"));
    }
}

public sealed class MetMoonSource(HttpClient http) : MetAstronomySource(http)
{
    protected override string Body => "moon";

    public Task<FeedFetch<MoonData>> FetchAsync(
        WeatherSiteQuery site, DateOnly date, TimeSpan offset, string contact, TimeSpan budget, CancellationToken cancellationToken) =>
        FetchAsync(site, date, offset, contact, budget, Parse, cancellationToken);

    /// <summary><c>moonphase</c> must be in [0, 360); anything else is malformed.</summary>
    internal static MoonData? Parse(JsonElement root)
    {
        var properties = WeatherHttp.Object(root, "properties");
        var phase = WeatherHttp.Number(properties, "moonphase");
        if (properties is null || phase is not { } p || p < 0 || p >= 360)
        {
            return null;
        }

        var degrees = Math.Round((decimal)p, 2, MidpointRounding.ToZero);
        return new MoonData(Time(properties, "moonrise"), Time(properties, "moonset"), Time(properties, "high_moon"), degrees);
    }
}

/// <summary>MET's <c>airqualityforecast/0.1</c>: the newest run, one older run by <c>reftime</c>, and the list of retained runs.</summary>
public sealed class MetAirQualitySource(HttpClient http)
{
    public const int MaxResponseBytes = 2 * 1024 * 1024;
    public const int MaxReftimesBytes = 64 * 1024;

    /// <summary>The most reference times read from <c>/reftimes</c>.</summary>
    public const int MaxReftimes = 100;

    private const string ReftimeFormat = "yyyy-MM-dd'T'HH:mm:ss'Z'";

    public async Task<FeedFetch<AirQualityRun>> FetchAsync(
        WeatherSiteQuery site, DateTime? referenceTimeUtc, string contact, TimeSpan budget, CancellationToken cancellationToken)
    {
        var uri = $"weatherapi/airqualityforecast/0.1/?{WeatherFeedQuery.Coordinates(site)}";
        if (referenceTimeUtc is { } reftime)
        {
            uri += "&reftime=" + reftime.ToString(ReftimeFormat, CultureInfo.InvariantCulture);
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        WeatherHttp.SetUserAgent(request, contact);
        using var response = await WeatherHttp.SendAsync(http, request, MaxResponseBytes, budget, cancellationToken, Classify);
        if (response.FailureKind is { } failure)
        {
            return new FeedFetch<AirQualityRun>(null, failure, response.RetryAfter, BadRequest: response.Status == HttpStatusCode.BadRequest);
        }

        var run = Parse(response.Body!.RootElement);
        return run is null
            ? FeedFetch<AirQualityRun>.Failed(WeatherFetchFailureKind.MalformedPayload)
            : new FeedFetch<AirQualityRun>(run, ExpiresUtc: response.Expires);
    }

    public async Task<FeedFetch<AirQualityReftimes>> FetchReftimesAsync(string contact, TimeSpan budget, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "weatherapi/airqualityforecast/0.1/reftimes");
        WeatherHttp.SetUserAgent(request, contact);
        using var response = await WeatherHttp.SendAsync(http, request, MaxReftimesBytes, budget, cancellationToken);
        if (response.FailureKind is { } failure)
        {
            return FeedFetch<AirQualityReftimes>.Failed(failure, response.RetryAfter);
        }

        var reftimes = ParseReftimes(response.Body!.RootElement);
        return reftimes is null
            ? FeedFetch<AirQualityReftimes>.Failed(WeatherFetchFailureKind.MalformedPayload)
            : new FeedFetch<AirQualityReftimes>(reftimes, ExpiresUtc: response.Expires);
    }

    /// <summary>A <c>400</c> whose JSON <c>detail</c> starts with "unknown location": the position is outside MET's coverage.</summary>
    internal static WeatherHttp.BadRequest? Classify(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 8 });
            var detail = WeatherHttp.String(document.RootElement, "detail");
            return detail is not null && detail.StartsWith("unknown location", StringComparison.OrdinalIgnoreCase)
                ? new WeatherHttp.BadRequest(WeatherFetchFailureKind.OutsideCoverage)
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Each value is parsed exactly to a UTC instant; anything else (a header injection, a stray suffix) is dropped.</summary>
    internal static AirQualityReftimes? ParseReftimes(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("reftimes", out var values)
            || values.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var result = new SortedSet<DateTime>();
        var read = 0;
        foreach (var value in values.EnumerateArray())
        {
            if (++read > MaxReftimes)
            {
                break;
            }

            if (value.ValueKind == JsonValueKind.String
                && DateTime.TryParseExact(value.GetString(), ReftimeFormat, CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var parsed))
            {
                result.Add(DateTime.SpecifyKind(parsed, DateTimeKind.Utc));
            }
        }

        return new AirQualityReftimes(result.ToList());
    }

    /// <summary>
    /// Reads <c>meta.reftime</c>, <c>meta.location.name</c> and, per hourly step, only the nine variables used (§8). A
    /// step not on the hour is dropped. No reference time is malformed.
    /// </summary>
    internal static AirQualityRun? Parse(JsonElement root)
    {
        var meta = WeatherHttp.Object(root, "meta");
        var reftime = WeatherFeedQuery.ParseInstant(WeatherHttp.String(meta, "reftime"));
        if (reftime is null)
        {
            return null;
        }

        var location = meta is { } m ? WeatherHttp.Object(m, "location") : null;
        var area = WeatherAlertRules.Sanitise(WeatherHttp.String(location, "name"), WeatherFeedRules.AreaNameMaxLength);
        var data = WeatherHttp.Object(root, "data");
        var steps = new List<AirQualityStepData>();
        var seen = new HashSet<DateTime>();
        foreach (var entry in data is { } d ? WeatherHttp.Array(d, "time") : [])
        {
            if (WeatherFeedQuery.ParseInstant(WeatherHttp.String(entry, "from")) is not { } time
                || time.Minute != 0 || time.Second != 0 || time.Millisecond != 0
                || !seen.Add(time))
            {
                continue;
            }

            var variables = WeatherHttp.Object(entry, "variables");
            decimal? Index(string name) => WeatherFeedQuery.Round(Value(variables, name), 0, 99.99, 2);
            decimal? Concentration(string name) => WeatherFeedQuery.Round(Value(variables, name), 0, 99_999.9, 1);
            steps.Add(new AirQualityStepData(
                time,
                Index("AQI"), Index("AQI_no2"), Index("AQI_pm10"), Index("AQI_pm25"), Index("AQI_o3"),
                Concentration("no2_concentration"), Concentration("pm10_concentration"),
                Concentration("pm25_concentration"), Concentration("o3_concentration")));
        }

        return new AirQualityRun(reftime.Value, area, steps);
    }

    private static double? Value(JsonElement? variables, string name) =>
        variables is { } v && WeatherHttp.Object(v, name) is { } variable ? WeatherHttp.Number(variable, "value") : null;
}

/// <summary>
/// The feed path's per-process provider state (issue #696 §7.6, §3): the pause after a <c>403</c>/<c>429</c> on any feed
/// request, and the alert archive's latest month. Not persisted, like the station catalogue fill's backoff: after a
/// restart other rows can send at most one more request each before the next refusal re-arms it (accepted, S9).
/// </summary>
public sealed class WeatherFeedProviderState(TimeProvider? time = null)
{
    /// <summary>The longest a provider's <c>Retry-After</c> may pause the feed path.</summary>
    public static readonly TimeSpan MaxPause = TimeSpan.FromHours(24);

    /// <summary>The pause when a refusal carries no <c>Retry-After</c>.</summary>
    public static readonly TimeSpan DefaultPause = TimeSpan.FromHours(6);

    private readonly TimeProvider clock = time ?? TimeProvider.System;
    private readonly Lock gate = new();
    private DateTime? pausedUntilUtc;
    private DateOnly? latestArchivedMonth;
    private DateTime latestArchivedMonthSetUtc;

    public DateTime? PausedUntilUtc
    {
        get
        {
            lock (gate)
            {
                return pausedUntilUtc;
            }
        }
    }

    public bool IsPaused(DateTime nowUtc)
    {
        lock (gate)
        {
            return pausedUntilUtc is { } until && nowUtc < until;
        }
    }

    /// <summary>Pauses every feed request until <c>now + clamp(retryAfter ?? 6 h, 24 h)</c>; never shortens a longer pause.</summary>
    public DateTime Pause(DateTime nowUtc, TimeSpan? retryAfter)
    {
        var wait = retryAfter is { } r && r > TimeSpan.Zero ? (r > MaxPause ? MaxPause : r) : DefaultPause;

        lock (gate)
        {
            var until = nowUtc + wait;
            if (pausedUntilUtc is null || until > pausedUntilUtc)
            {
                pausedUntilUtc = until;
            }

            return pausedUntilUtc.Value;
        }
    }

    /// <summary>The archive's latest month, while it is younger than <see cref="MetAlertsSource.LatestMonthTtl"/>.</summary>
    public DateOnly? LatestArchivedMonth
    {
        get
        {
            lock (gate)
            {
                return latestArchivedMonth is not null && clock.GetUtcNow().UtcDateTime - latestArchivedMonthSetUtc < MetAlertsSource.LatestMonthTtl
                    ? latestArchivedMonth
                    : null;
            }
        }
    }

    /// <summary>How long the air-quality <c>/reftimes</c> list is reused before it is asked for again.</summary>
    public static readonly TimeSpan ReftimesTtl = TimeSpan.FromHours(1);

    private IReadOnlyList<DateTime>? reftimes;
    private DateTime reftimesSetUtc;

    /// <summary>The retained air-quality runs, while younger than <see cref="ReftimesTtl"/>; shared by every point.</summary>
    public IReadOnlyList<DateTime>? Reftimes(DateTime nowUtc)
    {
        lock (gate)
        {
            return reftimes is not null && nowUtc - reftimesSetUtc < ReftimesTtl ? reftimes : null;
        }
    }

    public void SetReftimes(IReadOnlyList<DateTime> values, DateTime nowUtc)
    {
        lock (gate)
        {
            reftimes = values;
            reftimesSetUtc = nowUtc;
        }
    }

    public void SetLatestArchivedMonth(DateOnly month)
    {
        lock (gate)
        {
            latestArchivedMonth = month;
            latestArchivedMonthSetUtc = clock.GetUtcNow().UtcDateTime;
        }
    }
}
