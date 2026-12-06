using System.Net;
using System.Text;
using System.Text.Json;
using Odyssey.Core.Weather;
using Odyssey.Dtos.Journal;
using Xunit;

namespace Odyssey.Core.Tests;

/// <summary>
/// The two MET parsers and their HTTP mapping (issue #348 §7.8, §8), against a REAL Locationforecast
/// <c>/complete</c> response recorded for Oslo (<c>Fixtures/Weather/met-oslo-complete.json</c>) and a Frost
/// response written from the documented schema — Frost cannot be recorded without a client id.
/// </summary>
public class WeatherParsingTests
{
    private static string Fixture(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Weather", name));

    private static readonly WeatherSiteQuery Oslo = new(59.913m, 10.750m, 12);

    [Fact]
    public void Locationforecast_fixture_parses_every_step_with_its_period()
    {
        using var document = JsonDocument.Parse(Fixture("met-oslo-complete.json"));

        var payload = MetNorwayForecastSource.Parse(document.RootElement);

        Assert.NotNull(payload);
        Assert.Equal(new DateTime(2026, 10, 23, 21, 30, 7, DateTimeKind.Utc), payload!.UpdatedAtUtc);
        Assert.Equal(87, payload.Steps.Count);

        var first = payload.Steps[0];
        Assert.Equal(new DateTime(2026, 10, 23, 22, 0, 0, DateTimeKind.Utc), first.TimeUtc);
        Assert.Equal(1, first.PeriodHours);
        Assert.Equal(8.5m, first.AirTemperatureC);
        Assert.Equal("cloudy", first.SymbolCode);
        Assert.Equal(0.0m, first.PrecipitationMm);
        Assert.Equal(11.1m, first.PrecipitationProbabilityPct);
        Assert.Equal(1009.6m, first.AirPressureHpa);

        Assert.Equal(56, payload.Steps.Count(s => s.PeriodHours == 1 && s.SymbolCode is not null));
        var six = payload.Steps.Single(s => s.TimeUtc == new DateTime(2026, 10, 26, 6, 0, 0, DateTimeKind.Utc));
        Assert.Equal(6, six.PeriodHours);
        Assert.Equal("partlycloudy_day", six.SymbolCode);
        Assert.Equal(8.1m, six.TempMinC);
        Assert.Equal(12.2m, six.TempMaxC);
    }

    [Fact]
    public void Out_of_range_values_become_null_and_a_bad_symbol_is_dropped()
    {
        var json = """
        { "properties": { "meta": { "updated_at": "2026-10-23T21:30:07Z" }, "timeseries": [
          { "time": "2026-10-23T22:00:00Z", "data": {
            "instant": { "details": { "air_temperature": 75.0, "relative_humidity": 140, "wind_speed": 3.0 } },
            "next_1_hours": { "summary": { "symbol_code": "<script>" }, "details": { "precipitation_amount": 0.4 } } } } ] } }
        """;
        using var document = JsonDocument.Parse(json);

        var step = Assert.Single(MetNorwayForecastSource.Parse(document.RootElement)!.Steps);

        Assert.Null(step.AirTemperatureC);
        Assert.Null(step.RelativeHumidityPct);
        Assert.Null(step.SymbolCode);
        Assert.Equal(3.0m, step.WindSpeedMps);
        Assert.Equal(0.4m, step.PrecipitationMm);
    }

    public static TheoryData<string> MetLegendCodes()
    {
        var data = new TheoryData<string>();
        foreach (var line in File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Fixtures", "met-symbol-codes.txt")))
        {
            if (line.Length > 0 && line[0] != '#')
            {
                data.Add(line);
            }
        }
        return data;
    }

    // MET's legend has codes up to 42 characters (heavysleetshowersandthunder_polartwilight and the two
    // doubled-"s" bases); a cap below that silently dropped their symbol.
    [Theory]
    [MemberData(nameof(MetLegendCodes))]
    public void Every_met_legend_code_is_kept(string code)
    {
        var json = $$"""
        { "properties": { "meta": { "updated_at": "2026-10-23T21:30:07Z" }, "timeseries": [
          { "time": "2026-10-23T22:00:00Z", "data": {
            "instant": { "details": { "air_temperature": 5.0 } },
            "next_1_hours": { "summary": { "symbol_code": "{{code}}" } } } } ] } }
        """;
        using var document = JsonDocument.Parse(json);

        var step = Assert.Single(MetNorwayForecastSource.Parse(document.RootElement)!.Steps);

        Assert.Equal(code, step.SymbolCode);
        Assert.InRange(code.Length, 1, WeatherRules.SymbolCodeMaxLength);
    }

    [Theory]
    [InlineData("""{ "properties": { "timeseries": [] } }""")]
    [InlineData("""{ "properties": { "meta": { "updated_at": "2026-10-23T21:30:07Z" }, "timeseries": [] } }""")]
    [InlineData("""{ "type": "Feature" }""")]
    public void A_payload_without_updated_at_or_without_a_valid_step_is_malformed(string json)
    {
        using var document = JsonDocument.Parse(json);
        Assert.Null(MetNorwayForecastSource.Parse(document.RootElement));
    }

    [Fact]
    public async Task Request_carries_the_frozen_site_three_decimals_and_the_contact_user_agent()
    {
        HttpRequestMessage? sent = null;
        var source = new MetNorwayForecastSource(Client(request =>
        {
            sent = request;
            var response = Json(Fixture("met-oslo-complete.json"));
            response.Content.Headers.Expires = new DateTimeOffset(2026, 10, 23, 22, 5, 0, TimeSpan.Zero);
            response.Content.Headers.LastModified = new DateTimeOffset(2026, 10, 23, 21, 30, 7, TimeSpan.Zero);
            return response;
        }, MetNorwayForecastSource.BaseAddress));

        var result = await source.FetchAsync(Oslo, "ops@example.org", null, TimeSpan.FromSeconds(5), CancellationToken.None);

        Assert.Equal(WeatherFetchOutcome.Ok, result.Outcome);
        Assert.Equal("https://api.met.no/weatherapi/locationforecast/2.0/complete?lat=59.913&lon=10.75&altitude=12", sent!.RequestUri!.ToString());
        Assert.Contains("ops@example.org", sent.Headers.UserAgent.ToString(), StringComparison.Ordinal);
        Assert.Equal(new DateTime(2026, 10, 23, 22, 5, 0, DateTimeKind.Utc), result.ExpiresUtc);
        Assert.NotNull(result.LastModified);
    }

    [Fact]
    public async Task Not_modified_is_its_own_outcome_and_keeps_the_validator()
    {
        var source = new MetNorwayForecastSource(Client(_ => new HttpResponseMessage(HttpStatusCode.NotModified), MetNorwayForecastSource.BaseAddress));

        var result = await source.FetchAsync(Oslo, "ops@example.org", "Fri, 23 Oct 2026 21:30:07 GMT", TimeSpan.FromSeconds(5), CancellationToken.None);

        Assert.Equal(WeatherFetchOutcome.NotModified, result.Outcome);
        Assert.Equal("Fri, 23 Oct 2026 21:30:07 GMT", result.LastModified);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, WeatherFetchFailureKind.ProviderRejected)]
    [InlineData(HttpStatusCode.TooManyRequests, WeatherFetchFailureKind.RateLimited)]
    [InlineData(HttpStatusCode.InternalServerError, WeatherFetchFailureKind.ProviderError)]
    [InlineData(HttpStatusCode.ServiceUnavailable, WeatherFetchFailureKind.ProviderError)]
    public async Task Provider_statuses_map_to_a_failure_kind_and_never_relay_the_body(HttpStatusCode status, WeatherFetchFailureKind kind)
    {
        var source = new MetNorwayForecastSource(Client(_ => new HttpResponseMessage(status)
        {
            Content = new StringContent("secret provider text"),
        }, MetNorwayForecastSource.BaseAddress));

        var result = await source.FetchAsync(Oslo, "ops@example.org", null, TimeSpan.FromSeconds(5), CancellationToken.None);

        Assert.Equal(WeatherFetchOutcome.Failed, result.Outcome);
        Assert.Equal(kind, result.FailureKind);
        Assert.Null(result.Payload);
    }

    [Fact]
    public async Task A_response_over_two_megabytes_is_too_large_and_nothing_is_parsed()
    {
        var big = "{\"properties\":{\"meta\":{\"updated_at\":\"2026-10-23T21:30:07Z\"},\"pad\":\"" + new string('x', MetNorwayForecastSource.MaxResponseBytes) + "\"}}";
        var source = new MetNorwayForecastSource(Client(_ => Json(big), MetNorwayForecastSource.BaseAddress));

        var result = await source.FetchAsync(Oslo, "ops@example.org", null, TimeSpan.FromSeconds(5), CancellationToken.None);

        Assert.Equal(WeatherFetchFailureKind.ResponseTooLarge, result.FailureKind);
    }

    [Fact]
    public async Task A_slow_provider_times_out_within_the_budget()
    {
        var source = new MetNorwayForecastSource(Client(async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(30), ct);
            return Json("{}");
        }, MetNorwayForecastSource.BaseAddress));

        var result = await source.FetchAsync(Oslo, "ops@example.org", null, TimeSpan.FromMilliseconds(200), CancellationToken.None);

        Assert.Equal(WeatherFetchFailureKind.Timeout, result.FailureKind);
    }

    [Fact]
    public void Frost_daily_parse_takes_the_06_utc_precipitation_day_and_drops_out_of_range_values()
    {
        using var document = JsonDocument.Parse(Fixture("frost-observations-daily.json"));

        var days = FrostObservationSource.Parse(document.RootElement);

        Assert.Equal(2, days.Count);
        var first = days[0];
        Assert.Equal(new DateOnly(2026, 10, 21), first.Date);
        Assert.Equal(6.8m, first.MeanTempC);
        Assert.Equal(3.6m, first.MinTempC);
        Assert.Equal(10.1m, first.MaxTempC);
        Assert.Equal(4.9m, first.MeanWindSpeedMps);
        Assert.Equal(15.2m, first.MaxWindGustMps);
        Assert.Equal(7.4m, first.PrecipitationMm);

        Assert.Equal(new DateOnly(2026, 10, 22), days[1].Date);
        Assert.Null(days[1].MinTempC);
        Assert.Equal(5.2m, days[1].MeanTempC);
    }

    [Fact]
    public async Task Frost_sends_basic_auth_and_treats_404_as_no_data()
    {
        HttpRequestMessage? sent = null;
        var source = new FrostObservationSource(Client(request =>
        {
            sent = request;
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }, FrostObservationSource.BaseAddress));

        var result = await source.FetchDailyAsync(["SN18700", "SN18950"], FrostObservationSource.Elements(WeatherMeasureGroup.Wind),
            new DateOnly(2026, 10, 16), new DateOnly(2026, 10, 22), "ops@example.org", "client-id", CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Empty(result.Days);
        Assert.Equal("Basic", sent!.Headers.Authorization!.Scheme);
        Assert.Equal(Convert.ToBase64String(Encoding.ASCII.GetBytes("client-id:")), sent.Headers.Authorization.Parameter);
        var query = Uri.UnescapeDataString(sent.RequestUri!.Query);
        Assert.Contains("referencetime=2026-10-16/2026-10-23", query, StringComparison.Ordinal);
        // Every station in one request, so a place costs one request however many stations its groups use.
        Assert.Contains("sources=SN18700,SN18950", query, StringComparison.Ordinal);
        Assert.Contains("elements=mean(wind_speed P1D),max(wind_speed_of_gust P1D)", query, StringComparison.Ordinal);
    }

    [Theory]
    // Each group has its own reach: 31 km is beyond temperature's 25 and wind's 30; 20 km is beyond precipitation's 15.
    [InlineData(WeatherMeasureGroup.Temperature, 31.2, null)]
    [InlineData(WeatherMeasureGroup.Wind, 31.2, null)]
    [InlineData(WeatherMeasureGroup.Wind, 28.0, "SN99999")]
    [InlineData(WeatherMeasureGroup.Precipitation, 20.0, null)]
    [InlineData(WeatherMeasureGroup.Precipitation, 14.0, "SN99999")]
    // Cloud cover is measured at few stations, so it reaches farthest: 50 km.
    [InlineData(WeatherMeasureGroup.Cloud, 48.0, "SN99999")]
    [InlineData(WeatherMeasureGroup.Cloud, 52.0, null)]
    public async Task Frost_station_lookup_keeps_each_group_within_its_own_reach(WeatherMeasureGroup group, double km, string? expected)
    {
        HttpRequestMessage? sent = null;
        var source = new FrostObservationSource(Client(request =>
        {
            sent = request;
            return Json($$"""{ "data": [ { "id": "SN99999", "name": "TEST - STATION", "distance": {{km.ToString(System.Globalization.CultureInfo.InvariantCulture)}}, "masl": 20 } ] }""");
        }, FrostObservationSource.BaseAddress));

        var result = await source.FindStationAsync(Oslo, group, "ops@example.org", "client-id", CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Equal(expected, result.Station?.Id);
        Assert.Contains($"elements={FrostObservationSource.LookupElement(group)}", Uri.UnescapeDataString(sent!.RequestUri!.Query), StringComparison.Ordinal);
    }

    [Fact]
    public void A_temperature_station_far_above_or_below_the_place_gives_way_to_a_farther_level_one()
    {
        FoundStation[] candidates =
        [
            new("SN1", "HIGH", 4, 520),
            new("SN2", "LEVEL", 18, 110),
            new("SN3", "NO HEIGHT", 22, null),
        ];

        // 400 m above a place at 120 m: beyond the 300 m rule, so the level station 18 km away is chosen.
        Assert.Equal("SN2", FrostObservationSource.Choose(candidates, WeatherMeasureGroup.Temperature, 120)?.Id);
        // Height means nothing to precipitation, and an unknown height never excludes a station.
        Assert.Equal("SN1", FrostObservationSource.Choose(candidates, WeatherMeasureGroup.Precipitation, 120)?.Id);
        Assert.Equal("SN1", FrostObservationSource.Choose(candidates, WeatherMeasureGroup.Temperature, null)?.Id);
    }

    [Theory]
    // Frost reports cloud cover in oktas; one okta is 12.5 %. Outside 0–8 the value is dropped.
    [InlineData(0.0, 0.0)]
    [InlineData(3.0, 37.5)]
    [InlineData(6.4, 80.0)]
    [InlineData(8.0, 100.0)]
    [InlineData(9.0, null)]
    [InlineData(-1.0, null)]
    public void Frost_cloud_cover_oktas_become_a_percentage(double oktas, double? expected)
    {
        using var json = JsonDocument.Parse($$"""
            { "data": [
              { "sourceId": "SN1:0", "referenceTime": "2026-10-21T00:00:00.000Z", "observations": [
                { "elementId": "mean(cloud_area_fraction P1D)", "value": {{oktas.ToString(System.Globalization.CultureInfo.InvariantCulture)}}, "timeOffset": "PT0H" },
                { "elementId": "mean(air_temperature P1D)", "value": 6.8, "timeOffset": "PT0H" } ] } ] }
            """);

        var day = Assert.Single(FrostObservationSource.Parse(json.RootElement));

        Assert.Equal(expected is { } pct ? (decimal)pct : null, day.MeanCloudCoverPct);
    }

    [Fact]
    public void A_frost_day_with_only_cloud_cover_is_kept()
    {
        using var json = JsonDocument.Parse("""
            { "data": [
              { "sourceId": "SN4:0", "referenceTime": "2026-10-21T00:00:00.000Z", "observations": [
                { "elementId": "mean(cloud_area_fraction P1D)", "value": 2, "timeOffset": "PT0H" } ] } ] }
            """);

        var day = Assert.Single(FrostObservationSource.Parse(json.RootElement));

        Assert.Equal((new DateOnly(2026, 10, 21), "SN4", 25m), (day.Date, day.StationId, day.MeanCloudCoverPct));
        Assert.Null(day.MaxTempC);
    }

    [Fact]
    public void Compose_takes_cloud_cover_only_from_the_cloud_station()
    {
        ObservationDayData[] days =
        [
            new(new DateOnly(2026, 10, 21), 6.8m, 3.6m, 10.1m, null, null, null, 25m) { StationId = "SN1" },
            new(new DateOnly(2026, 10, 21), null, null, null, null, null, null, 87.5m) { StationId = "SN2" },
        ];
        var chosen = new Dictionary<WeatherMeasureGroup, string>
        {
            [WeatherMeasureGroup.Temperature] = "SN1",
            [WeatherMeasureGroup.Cloud] = "SN2",
        };

        var day = Assert.Single(WeatherFetchService.Compose(chosen, days));

        Assert.Equal(10.1m, day.MaxTempC);
        Assert.Equal(87.5m, day.MeanCloudCoverPct);
    }

    [Fact]
    public void Frost_cloud_group_asks_for_the_daily_mean_cloud_area_fraction() =>
        Assert.Equal(["mean(cloud_area_fraction P1D)"], FrostObservationSource.Elements(WeatherMeasureGroup.Cloud));

    [Fact]
    public void Frost_days_say_which_station_they_came_from()
    {
        using var json = System.Text.Json.JsonDocument.Parse("""
            { "data": [
              { "sourceId": "SN1:0", "referenceTime": "2026-10-21T00:00:00.000Z", "observations": [
                { "elementId": "mean(air_temperature P1D)", "value": 6.8, "timeOffset": "PT0H" } ] },
              { "sourceId": "SN2:0", "referenceTime": "2026-10-21T00:00:00.000Z", "observations": [
                { "elementId": "sum(precipitation_amount P1D)", "value": 3.1, "timeOffset": "PT6H" } ] } ] }
            """);

        var days = FrostObservationSource.Parse(json.RootElement);

        Assert.Equal(6.8m, Assert.Single(days, d => d.StationId == "SN1").MeanTempC);
        Assert.Equal(3.1m, Assert.Single(days, d => d.StationId == "SN2").PrecipitationMm);
    }

    [Fact]
    public void Site_query_never_prints_its_coordinates()
    {
        Assert.DoesNotContain("59.913", Oslo.ToString(), StringComparison.Ordinal);
    }

    // ── Station catalogue (issue #657) ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task Frost_lookup_asks_for_position_and_municipality_and_swaps_geojson_order()
    {
        HttpRequestMessage? sent = null;
        var source = new FrostObservationSource(Client(request =>
        {
            sent = request;
            return Json("""
                { "data": [ { "id": "SN18700", "name": "OSLO - BLINDERN", "distance": 3.1, "masl": 94.4,
                  "municipality": "OSLO", "geometry": { "@type": "Point", "coordinates": [10.72045, 59.94235] } } ] }
                """);
        }, FrostObservationSource.BaseAddress));

        var result = await source.FindStationAsync(Oslo, WeatherMeasureGroup.Temperature, "ops@example.org", "client-id", CancellationToken.None);

        var station = Assert.IsType<FoundStation>(result.Station);
        Assert.Equal(59.942m, station.Latitude);
        Assert.Equal(10.720m, station.Longitude);
        Assert.Equal("OSLO", station.Municipality);
        Assert.Equal(94, station.AltitudeMeters);
        Assert.Contains("fields=id,name,distance,masl,geometry,municipality", Uri.UnescapeDataString(sent!.RequestUri!.Query), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{ "@type": "Point", "coordinates": [10.7, 91.0] }""")]
    [InlineData("""{ "@type": "Point", "coordinates": [181.0, 59.9] }""")]
    [InlineData("""{ "@type": "Polygon", "coordinates": [10.7, 59.9] }""")]
    [InlineData("""{ "@type": "Point", "coordinates": [10.7] }""")]
    [InlineData("""{ "@type": "Point", "coordinates": ["10.7", "59.9"] }""")]
    [InlineData("null")]
    public void An_unusable_geometry_is_no_position_and_never_a_rejected_station(string geometry)
    {
        using var json = System.Text.Json.JsonDocument.Parse(
            $$"""{ "data": [ { "id": "SN1", "name": "A", "municipality": "B", "masl": 3, "geometry": {{geometry}} } ] }""");

        var station = Assert.Single(FrostObservationSource.ParseSources(json.RootElement, new HashSet<string> { "SN1" }));

        Assert.Null(station.Latitude);
        Assert.Null(station.Longitude);
        Assert.Equal("A", station.Name);
        Assert.Equal("B", station.Municipality);
        Assert.Equal(3, station.AltitudeMeters);
    }

    [Theory]
    [InlineData("SN18700", true)]
    [InlineData("SN1", true)]
    [InlineData("SN123456789012", true)]
    [InlineData("SN1234567890123", false)]
    [InlineData("SN", false)]
    [InlineData("sn123", false)]
    [InlineData("SN1,SN2", false)]
    [InlineData("SN1&x=1", false)]
    [InlineData("SN1\n", false)]
    [InlineData("ABC", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Only_frost_shaped_ids_are_station_ids(string? id, bool valid)
    {
        Assert.Equal(valid, WeatherRules.IsStationId(id));
    }

    [Fact]
    public void A_lookup_never_chooses_an_id_that_is_not_frost_shaped()
    {
        FoundStation[] candidates = [new("SN1&x=1", "A", 1, null), new("sn2", "B", 2, null), new("SN3", "C", 3, null)];

        Assert.Equal("SN3", FrostObservationSource.Choose(candidates, WeatherMeasureGroup.Precipitation, null)?.Id);
    }

    [Fact]
    public async Task Frost_describe_joins_only_valid_ids_and_keeps_only_asked_ones()
    {
        HttpRequestMessage? sent = null;
        var source = new FrostObservationSource(Client(request =>
        {
            sent = request;
            return Json("""
                { "data": [
                  { "id": "SN2", "name": "TWO", "geometry": { "@type": "Point", "coordinates": [10.0, 60.0] } },
                  { "id": "SN9", "name": "NOT ASKED" },
                  { "id": "SN1,SN2", "name": "BAD" } ] }
                """);
        }, FrostObservationSource.BaseAddress));

        var result = await source.DescribeStationsAsync(["SN2", "SN1", "SN1&x=1", "ABC"], "ops@example.org", "client-id", CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Equal("SN2", Assert.Single(result.Stations).StationId);
        var query = Uri.UnescapeDataString(sent!.RequestUri!.Query);
        Assert.Contains("ids=SN1,SN2&", query, StringComparison.Ordinal);
        Assert.DoesNotContain("ABC", query, StringComparison.Ordinal);
        Assert.DoesNotContain("x=1", query, StringComparison.Ordinal);
        Assert.Equal("Basic", sent.Headers.Authorization?.Scheme);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, true)]
    [InlineData(HttpStatusCode.PreconditionFailed, true)]
    [InlineData(HttpStatusCode.ServiceUnavailable, false)]
    public async Task Frost_describe_reads_404_and_412_as_an_empty_answer(HttpStatusCode status, bool succeeded)
    {
        var source = new FrostObservationSource(Client(_ => new HttpResponseMessage(status), FrostObservationSource.BaseAddress));

        var result = await source.DescribeStationsAsync(["SN1"], "ops@example.org", "client-id", CancellationToken.None);

        Assert.Equal(succeeded, result.Succeeded);
        Assert.Empty(result.Stations);
    }

    [Fact]
    public void Observation_rows_from_a_station_id_that_is_not_frost_shaped_are_dropped()
    {
        using var json = System.Text.Json.JsonDocument.Parse("""
            { "data": [
              { "sourceId": "SN1&x=1:0", "referenceTime": "2026-10-21T00:00:00.000Z", "observations": [
                { "elementId": "mean(air_temperature P1D)", "value": 6.8, "timeOffset": "PT0H" } ] } ] }
            """);

        Assert.Empty(FrostObservationSource.Parse(json.RootElement));
    }

    [Fact]
    public void Station_text_loses_controls_bidi_overrides_and_separators()
    {
        Assert.Equal("OSLO - BLINDERN", WeatherStationText.Clean("\u202EOSLO\u0007 - BLIND\u2028ERN\u200F ", 128));
        Assert.Null(WeatherStationText.Clean("\u202E\u0000 ", 128));
        Assert.Equal("ABC", WeatherStationText.Clean("ABCDEF", 3));
        // A cut never leaves half a surrogate pair.
        Assert.Equal("A", WeatherStationText.Clean("A\U0001F600B", 2));
    }

    private static HttpResponseMessage Json(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static HttpClient Client(Func<HttpRequestMessage, HttpResponseMessage> respond, string baseAddress) =>
        Client((request, _) => Task.FromResult(respond(request)), baseAddress);

    private static HttpClient Client(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond, string baseAddress) =>
        new(new DelegateHandler(respond)) { BaseAddress = new Uri(baseAddress) };

    private sealed class DelegateHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            respond(request, cancellationToken);
    }
}
