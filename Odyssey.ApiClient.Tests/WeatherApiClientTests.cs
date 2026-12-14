using System.Net;
using System.Text;
using System.Text.Json;
using Odyssey.ApiClient.Resources;
using Odyssey.Dtos.Weather;
using Odyssey.Testing.Http;
using Xunit;

namespace Odyssey.ApiClient.Tests;

/// <summary>
/// <see cref="WeatherApiClient"/>'s routes, verbs and
/// query assembly (issues #387 §5, #388 §5, #665 §5.4) — and that no call still reaches a retired <c>/api/weather/locations</c> route.
/// </summary>
public class WeatherApiClientTests
{
    private static readonly Guid Point = Guid.Parse("4f5a1c2e-0000-4000-8000-000000000001");
    private static readonly Guid Place = Guid.Parse("4f5a1c2e-0000-4000-8000-000000000002");

    private static OdysseyApi Api(RecordingHttpHandler handler) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") });

    public static TheoryData<string, string, string> Calls => new()
    {
        { "points", "GET", "/api/weather/points?offset=25&limit=25&search=oslo&sortBy=EnabledAt&sortDir=desc" },
        { "point", "GET", $"/api/weather/points/{Point}" },
        { "nearby", "GET", $"/api/weather/points/{Point}/nearby-locations" },
        { "create", "POST", "/api/weather/points" },
        { "update", "PUT", $"/api/weather/points/{Point}" },
        { "refresh", "POST", $"/api/weather/points/{Point}/refresh" },
        { "purge", "DELETE", $"/api/weather/points/{Point}/history" },
        { "delete", "DELETE", $"/api/weather/points/{Point}" },
        { "options", "GET", "/api/weather/points/options" },
        { "near", "GET", $"/api/weather/points/options?nearLocationId={Place}" },
        { "current", "GET", $"/api/weather/current?weatherPointId={Point}" },
        { "daily", "GET", $"/api/weather/daily?from=2026-10-01&to=2026-10-02&weatherPointId={Point}" },
        { "history", "GET", $"/api/weather/history?weatherPointId={Point}&from=0001-01-01&to=9999-12-31&resolution=Month" },
    };

    [Theory]
    [MemberData(nameof(Calls))]
    public async Task Each_method_hits_its_route_with_its_verb(string call, string method, string pathAndQuery)
    {
        var handler = new RecordingHttpHandler(call == "points" ? """{"items":[],"offset":25,"limit":25,"totalCount":0}""" : "{}");
        var weather = new WeatherApiClient(Api(handler));

        await (call switch
        {
            "points" => (Task)weather.PointsAsync(2, 25, "oslo", "EnabledAt", "desc"),
            "point" => weather.PointAsync(Point),
            "nearby" => weather.NearbyLocationsAsync(Point),
            "create" => weather.CreatePointAsync(new NewWeatherPoint { Name = "Oslo" }),
            "update" => weather.UpdatePointAsync(Point, new UpdateWeatherPoint { Name = "Oslo" }),
            "refresh" => weather.RefreshPointAsync(Point),
            "purge" => weather.PurgePointHistoryAsync(Point),
            "delete" => weather.DeletePointAsync(Point),
            "options" => weather.OptionsAsync(),
            "near" => weather.OptionsAsync(Place),
            "current" => weather.CurrentAsync(Point),
            "daily" => weather.DailyAsync(new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 2), Point),
            "history" => weather.HistoryAsync(DateOnly.MinValue, DateOnly.MaxValue, WeatherHistoryResolution.Month, Point),
            _ => throw new ArgumentOutOfRangeException(nameof(call)),
        });

        Assert.Equal(new HttpMethod(method), handler.LastRequest!.Method);
        var expected = new Uri("http://localhost" + pathAndQuery);
        Assert.Equal(expected.AbsolutePath, handler.LastRequest!.RequestUri!.AbsolutePath);
        // The reads go through the shared query builder, which may add its window; every expected pair is there.
        var sent = handler.LastRequest!.RequestUri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries);
        Assert.All(expected.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries), pair => Assert.Contains(pair, sent));
        if (call is "options" or "points")
        {
            Assert.Equal(expected.Query, handler.LastRequest!.RequestUri.Query);
        }
        Assert.DoesNotContain("/api/weather/locations", handler.LastRequest!.RequestUri.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_preference_is_sent_as_defaultPointId()
    {
        var handler = new RecordingHttpHandler("{}");

        await new WeatherApiClient(Api(handler)).SetPreferenceAsync(Point);

        Assert.Equal("/api/weather/preferences", handler.LastRequest!.RequestUri!.PathAndQuery);
        using var body = JsonDocument.Parse(handler.LastBody!);
        Assert.Equal(Point, body.RootElement.GetProperty("defaultPointId").GetGuid());
    }

    [Fact]
    public async Task The_history_read_round_trips_its_response()
    {
        const string body = """
            {
              "point": { "weatherPointId": "4f5a1c2e-0000-4000-8000-000000000001", "name": "Oslo" },
              "resolvedFrom": "Preferred",
              "status": "Ok",
              "resolution": "Month",
              "from": "2025-01-01",
              "to": "2026-12-12",
              "airQualityBasis": "Forecast",
              "periods": [
                {
                  "start": "2025-03-01", "end": "2025-03-31", "partial": false,
                  "observedDays": 31, "sunDays": 31, "moonDays": 31, "airQualityDays": 31, "airQualityHours": 744,
                  "meanTempC": 1.4, "maxTempC": 11.2, "minTempC": -9.8, "precipitationMm": 38.6,
                  "meanWindSpeedMps": 3.9, "maxWindGustMps": 17.1,
                  "sunriseMinutes": 386, "sunsetMinutes": 1101, "solarNoonMinutes": 743, "daylightMinutes": 715,
                  "moonriseMinutes": null, "moonsetMinutes": null, "moonIlluminationPct": 49.6,
                  "aqi": 2.14, "aqiNo2": 1.87, "aqiPm10": 1.52, "aqiPm25": 1.21, "aqiO3": 1.44,
                  "no2UgM3": 24.3, "pm10UgM3": 16.8, "pm25UgM3": 8.1, "o3UgM3": 51.0
                }
              ],
              "history": { "measuredFrom": "2025-03-02", "measuredThrough": "2026-12-11", "hasObservationStation": true, "stations": [], "observationsConfigured": true }
            }
            """;
        var handler = new RecordingHttpHandler(body);

        var result = await new WeatherApiClient(Api(handler)).HistoryAsync(
            new DateOnly(2025, 1, 1), new DateOnly(2026, 12, 12), WeatherHistoryResolution.Month);

        Assert.True(result.IsSuccess);
        var read = result.Value!;
        Assert.Equal((WeatherStatus.Ok, WeatherResolvedFrom.Preferred, WeatherHistoryResolution.Month, WeatherHistoryBasis.Forecast),
            (read.Status, read.ResolvedFrom, read.Resolution, read.AirQualityBasis));
        var march = Assert.Single(read.Periods);
        Assert.Equal((new DateOnly(2025, 3, 1), new DateOnly(2025, 3, 31), 744), (march.Start, march.End, march.AirQualityHours));
        Assert.Equal((1.4m, 386, (int?)null, 2.14m, 51.0m), (march.MeanTempC, march.SunriseMinutes, march.MoonriseMinutes, march.Aqi, march.O3UgM3));
        Assert.Equal(new DateOnly(2026, 12, 11), read.History!.MeasuredThrough);
        Assert.DoesNotContain("weatherPointId", handler.LastRequest!.RequestUri!.Query, StringComparison.Ordinal);
    }
}
