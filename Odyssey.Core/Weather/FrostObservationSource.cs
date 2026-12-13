using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Odyssey.Dtos.Journal;

namespace Odyssey.Core.Weather;

/// <summary>
/// MET Norway's Frost observations API (issue #348 §3, §8): for each measure group the nearest station that
/// reports it within that group's reach (<see cref="WeatherRules.StationMaxDistanceKm"/>), then daily values from
/// every chosen station in one request. The client id is a Basic-auth username attached to this client's
/// requests only — it never reaches the forecast host (AC 6).
/// </summary>
public sealed class FrostObservationSource(HttpClient http) : IWeatherObservationSource
{
    public const string BaseAddress = "https://frost.met.no/";

    /// <summary>1 MB after decompression (§7.8).</summary>
    public const int MaxResponseBytes = 1024 * 1024;

    /// <summary>Candidates per lookup: enough that the height rule rarely leaves temperature with none.</summary>
    private const int Candidates = 10;

    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(10);

    /// <summary>Daily mean cloud area fraction, in oktas (0 clear to 8 overcast).</summary>
    internal const string CloudElement = "mean(cloud_area_fraction P1D)";

    /// <summary>One okta is an eighth of the sky.</summary>
    private const decimal PercentPerOkta = 12.5m;

    /// <summary>The element a station must report to serve a group — the one the lookup filters on.</summary>
    public static string LookupElement(WeatherMeasureGroup group) => group switch
    {
        WeatherMeasureGroup.Precipitation => "sum(precipitation_amount P1D)",
        WeatherMeasureGroup.Wind => "mean(wind_speed P1D)",
        WeatherMeasureGroup.Cloud => CloudElement,
        _ => "mean(air_temperature P1D)",
    };

    /// <summary>Every element a group's station is asked for.</summary>
    public static IReadOnlyList<string> Elements(WeatherMeasureGroup group) => group switch
    {
        WeatherMeasureGroup.Precipitation => ["sum(precipitation_amount P1D)"],
        WeatherMeasureGroup.Wind => ["mean(wind_speed P1D)", "max(wind_speed_of_gust P1D)"],
        WeatherMeasureGroup.Cloud => [CloudElement],
        _ => ["mean(air_temperature P1D)", "min(air_temperature P1D)", "max(air_temperature P1D)"],
    };

    public async Task<StationLookupResult> FindStationAsync(
        WeatherSiteQuery site, WeatherMeasureGroup group, string contact, string clientId, CancellationToken cancellationToken)
    {
        var uri = string.Create(CultureInfo.InvariantCulture,
            $"sources/v0.jsonld?types=SensorSystem&elements={Uri.EscapeDataString(LookupElement(group))}&geometry={Uri.EscapeDataString($"nearest(POINT({site.Longitude:0.###} {site.Latitude:0.###}))")}&nearestmaxcount={Candidates}&fields=id,name,distance,masl,geometry,municipality");

        using var request = Request(uri, contact, clientId);
        using var response = await WeatherHttp.SendAsync(http, request, MaxResponseBytes, Budget, cancellationToken);

        // Frost answers "nothing matched" with a 404 or 412 rather than an empty list.
        if (response.Status is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.PreconditionFailed)
        {
            return new StationLookupResult(true, null);
        }

        if (response.FailureKind is { } failure)
        {
            return new StationLookupResult(false, null, failure, response.RetryAfter);
        }

        var candidates = WeatherHttp.Array(response.Body!.RootElement, "data").Select(source =>
        {
            var (latitude, longitude) = Position(source);
            return new FoundStation(
                WeatherHttp.String(source, "id") ?? "",
                WeatherStationText.Clean(WeatherHttp.String(source, "name"), WeatherRules.StationNameMaxLength),
                WeatherHttp.Number(source, "distance") ?? double.MaxValue,
                Masl(source),
                WeatherStationText.Clean(WeatherHttp.String(source, "municipality"), WeatherRules.StationMunicipalityMaxLength),
                latitude,
                longitude);
        });
        return new StationLookupResult(true, Choose(candidates, group, site.AltitudeMeters));
    }

    /// <summary>
    /// The by-id catalogue description (issue #657 §3 step 2): one request for up to 50 ids. Only ids that pass
    /// <see cref="WeatherRules.IsStationId"/> are joined into the URL, and only ids that were asked for and pass it
    /// are taken from the answer.
    /// </summary>
    public async Task<StationDescribeResult> DescribeStationsAsync(
        IReadOnlyCollection<string> stationIds, string contact, string clientId, CancellationToken cancellationToken)
    {
        var asked = stationIds.Where(WeatherRules.IsStationId).ToHashSet(StringComparer.Ordinal);
        if (asked.Count == 0)
        {
            return new StationDescribeResult(true, []);
        }

        var uri = "sources/v0.jsonld?ids=" + Uri.EscapeDataString(string.Join(',', asked.Order(StringComparer.Ordinal)))
            + "&fields=id,name,geometry,masl,municipality";
        using var request = Request(uri, contact, clientId);
        using var response = await WeatherHttp.SendAsync(http, request, MaxResponseBytes, Budget, cancellationToken);

        if (response.Status is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.PreconditionFailed)
        {
            return new StationDescribeResult(true, []);
        }

        if (response.FailureKind is { } failure)
        {
            return new StationDescribeResult(false, [], failure, response.RetryAfter);
        }

        return new StationDescribeResult(true, ParseSources(response.Body!.RootElement, asked));
    }

    internal static IReadOnlyList<DescribedStation> ParseSources(JsonElement root, IReadOnlySet<string> asked)
    {
        var described = new Dictionary<string, DescribedStation>(StringComparer.Ordinal);
        foreach (var source in WeatherHttp.Array(root, "data"))
        {
            var id = WeatherHttp.String(source, "id");
            if (!WeatherRules.IsStationId(id) || !asked.Contains(id!) || described.ContainsKey(id!))
            {
                continue;
            }

            var (latitude, longitude) = Position(source);
            described[id!] = new DescribedStation(
                id!,
                WeatherStationText.Clean(WeatherHttp.String(source, "name"), WeatherRules.StationNameMaxLength),
                WeatherStationText.Clean(WeatherHttp.String(source, "municipality"), WeatherRules.StationMunicipalityMaxLength),
                latitude,
                longitude,
                Masl(source));
        }

        return [.. described.Values];
    }

    private static int? Masl(JsonElement source) =>
        WeatherHttp.Number(source, "masl") is { } masl && masl is >= -1000 and <= 10000 ? (int)Math.Round(masl, MidpointRounding.AwayFromZero) : null;

    /// <summary>
    /// A GeoJSON <c>Point</c>'s position — <c>coordinates</c> is <c>[longitude, latitude]</c> — rounded half away from
    /// zero to 3 decimals. Anything else, or a coordinate out of range, is no position at all (issue #657 §8).
    /// </summary>
    internal static (decimal? Latitude, decimal? Longitude) Position(JsonElement source)
    {
        var geometry = WeatherHttp.Object(source, "geometry");
        if (!string.Equals(WeatherHttp.String(geometry, "@type"), "Point", StringComparison.Ordinal)
            || geometry is not { } g
            || !g.TryGetProperty("coordinates", out var coordinates)
            || coordinates.ValueKind != JsonValueKind.Array
            || coordinates.GetArrayLength() < 2
            || coordinates[0].ValueKind != JsonValueKind.Number || !coordinates[0].TryGetDouble(out var longitude)
            || coordinates[1].ValueKind != JsonValueKind.Number || !coordinates[1].TryGetDouble(out var latitude)
            || !double.IsFinite(longitude) || !double.IsFinite(latitude)
            || latitude is < -90 or > 90 || longitude is < -180 or > 180)
        {
            return (null, null);
        }

        return (Math.Round((decimal)latitude, WeatherRules.CoordinateScale, MidpointRounding.AwayFromZero),
            Math.Round((decimal)longitude, WeatherRules.CoordinateScale, MidpointRounding.AwayFromZero));
    }

    /// <summary>
    /// The nearest candidate in the group's reach — and, for temperature, within
    /// <see cref="WeatherRules.TemperatureStationMaxHeightDifferenceMeters"/> of the place when both heights are known.
    /// </summary>
    internal static FoundStation? Choose(IEnumerable<FoundStation> candidates, WeatherMeasureGroup group, int? siteAltitude) =>
        candidates
            .Where(c => WeatherRules.IsStationId(c.Id) && c.DistanceKm <= WeatherRules.StationMaxDistanceKm(group))
            .Where(c => group != WeatherMeasureGroup.Temperature || siteAltitude is not { } height || c.AltitudeMeters is not { } masl
                || Math.Abs(masl - height) <= WeatherRules.TemperatureStationMaxHeightDifferenceMeters)
            .OrderBy(c => c.DistanceKm)
            .FirstOrDefault();

    public async Task<ObservationFetchResult> FetchDailyAsync(
        IReadOnlyCollection<string> stationIds, IReadOnlyCollection<string> elements, DateOnly from, DateOnly to,
        string contact, string clientId, CancellationToken cancellationToken)
    {
        // Every station in one request (Frost takes a list of sources), so a place costs one request however many
        // stations its groups use. referencetime is end-exclusive in Frost; timeoffsets PT0H for temperature and
        // wind, PT6H for the 06–06 UTC precipitation day (§8).
        var uri = string.Create(CultureInfo.InvariantCulture,
            $"observations/v0.jsonld?sources={Uri.EscapeDataString(string.Join(',', stationIds))}&referencetime={from:yyyy-MM-dd}/{to.AddDays(1):yyyy-MM-dd}&elements={Uri.EscapeDataString(string.Join(',', elements))}&timeoffsets=PT0H,PT6H&levels=default");

        using var request = Request(uri, contact, clientId);
        using var response = await WeatherHttp.SendAsync(http, request, MaxResponseBytes, Budget, cancellationToken);

        if (response.Status is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.PreconditionFailed)
        {
            return new ObservationFetchResult(true, []);
        }

        if (response.FailureKind is { } failure)
        {
            return new ObservationFetchResult(false, [], failure, response.RetryAfter);
        }

        return new ObservationFetchResult(true, Parse(response.Body!.RootElement));
    }

    internal static IReadOnlyList<ObservationDayData> Parse(JsonElement root)
    {
        var days = new SortedDictionary<(string Station, DateOnly Date), Dictionary<string, decimal?>>();
        foreach (var item in WeatherHttp.Array(root, "data"))
        {
            if (!DateTime.TryParse(WeatherHttp.String(item, "referenceTime"), CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var reference))
            {
                continue;
            }

            // "SN18700:0" — the station and its sensor-system index; the station is what was asked for.
            var station = WeatherHttp.String(item, "sourceId") is { Length: > 0 } source ? source.Split(':')[0] : "";
            if (!WeatherRules.IsStationId(station))
            {
                continue;
            }

            var date = DateOnly.FromDateTime(reference);
            if (!days.TryGetValue((station, date), out var values))
            {
                days[(station, date)] = values = new Dictionary<string, decimal?>(StringComparer.Ordinal);
            }

            foreach (var observation in WeatherHttp.Array(item, "observations"))
            {
                var element = WeatherHttp.String(observation, "elementId");
                var offset = WeatherHttp.String(observation, "timeOffset") ?? "PT0H";
                var value = WeatherHttp.Number(observation, "value");
                if (element is null || value is null)
                {
                    continue;
                }

                var wantOffset = element.StartsWith("sum(precipitation_amount", StringComparison.Ordinal) ? "PT6H" : "PT0H";
                if (string.Equals(offset, wantOffset, StringComparison.Ordinal))
                {
                    values[element] = value is { } v ? (decimal)v : null;
                }
            }
        }

        return days
            .Select(day => new ObservationDayData(
                day.Key.Date,
                Temp(day.Value, "mean(air_temperature P1D)"),
                Temp(day.Value, "min(air_temperature P1D)"),
                Temp(day.Value, "max(air_temperature P1D)"),
                Wind(day.Value, "mean(wind_speed P1D)"),
                Wind(day.Value, "max(wind_speed_of_gust P1D)"),
                Get(day.Value, "sum(precipitation_amount P1D)", 0, 500),
                Get(day.Value, CloudElement, 0, 8) is { } oktas ? Math.Round(oktas * PercentPerOkta, 1) : null)
            {
                StationId = day.Key.Station,
            })
            .Where(day => day.MeanTempC is not null || day.MinTempC is not null || day.MaxTempC is not null
                || day.PrecipitationMm is not null || day.MeanWindSpeedMps is not null || day.MaxWindGustMps is not null
                || day.MeanCloudCoverPct is not null)
            .ToList();
    }

    private static decimal? Temp(Dictionary<string, decimal?> values, string key) => Get(values, key, -90, 60);

    private static decimal? Wind(Dictionary<string, decimal?> values, string key) => Get(values, key, 0, 120);

    private static decimal? Get(Dictionary<string, decimal?> values, string key, double min, double max) =>
        values.TryGetValue(key, out var value) ? WeatherHttp.InRange((double?)value, min, max) : null;

    /// <summary>A Frost request: the instance contact as User-Agent and the client id as the Basic-auth username.</summary>
    internal static HttpRequestMessage Request(string uri, string contact, string clientId)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        WeatherHttp.SetUserAgent(request, contact);
        request.Headers.Authorization = new AuthenticationHeaderValue(
            "Basic", Convert.ToBase64String(Encoding.ASCII.GetBytes(clientId + ":")));
        return request;
    }
}
