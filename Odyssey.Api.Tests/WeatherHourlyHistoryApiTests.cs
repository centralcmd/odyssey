using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Primitives;
using Odyssey.Dtos.Weather;
using Odyssey.Api.Tests.Infrastructure;
using Odyssey.Context;
using Odyssey.Core.Weather;
using Odyssey.Dtos;
using Odyssey.Dtos.Application;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Journal;
using Xunit;

namespace Odyssey.Api.Tests;

/// <summary>
/// Hourly measured weather over HTTP (issue #724 §5): the streamed <c>resolution=Hour</c> read, its fail-closed
/// concurrency partition, and the point switch with its two refusals.
/// </summary>
public class WeatherHourlyHistoryApiTests(WeatherApiTests.Host host) : SharedApiHostTests<WeatherApiTests.Host>(host)
{
    private static readonly string[] Reader = [PermissionClaims.WeatherRead, PermissionClaims.LocationsRead];

    private static readonly string[] Admin =
    [
        .. Reader,
        PermissionClaims.WeatherPointsRead,
        PermissionClaims.WeatherPointsUpdate,
    ];

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    private async Task<ExistingWeatherPoint> CreatePointAsync(bool history = true, bool? hourly = null)
    {
        var response = await Factory.ClientFor(Admin).PostAsJsonAsync("/api/weather/points", new NewWeatherPoint
        {
            Name = $"Hourly {Guid.NewGuid():N}"[..20],
            Latitude = 59.91349m,
            Longitude = 10.73889m,
            TimeZoneId = "Europe/Oslo",
            ForecastEnabled = true,
            HistoryEnabled = history,
            HourlyHistoryEnabled = hourly,
            IsTracked = false,
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ExistingWeatherPoint>(Json))!;
    }

    private async Task SeedAsync(Guid pointId)
    {
        using var scope = Factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<OdysseyContext>();
        // 10:00Z both stores, 11:00Z air quality only, 12:00Z measured only.
        context.WeatherAirQualitySteps.AddRange(
            new WeatherAirQualityStep { WeatherPointId = pointId, SiteVersion = 1, TimeUtc = Utc(10), ReferenceTimeUtc = Utc(0), Aqi = 1.5m },
            new WeatherAirQualityStep { WeatherPointId = pointId, SiteVersion = 1, TimeUtc = Utc(11), ReferenceTimeUtc = Utc(0), Aqi = 2.5m });
        context.WeatherObservationHours.AddRange(
            new WeatherObservationHour
            {
                WeatherPointId = pointId,
                HourUtc = Utc(10),
                SiteVersion = 1,
                AirTemperatureC = 4.2m,
                PrecipitationMm = 0.4m,
                WindSpeedMps = 6.1m,
                MaxWindGustMps = 11.3m,
                TemperatureStationId = "SN18700",
                PrecipitationStationId = "SN18700",
                WindStationId = "SN18701",
                FetchedAtUtc = Utc(13),
            },
            new WeatherObservationHour
            {
                WeatherPointId = pointId,
                HourUtc = Utc(12),
                SiteVersion = 1,
                AirTemperatureC = -0.5m,
                TemperatureStationId = "SN18700",
                FetchedAtUtc = Utc(13),
            });
        // The catalogue is shared by every point on the host: one row, added once.
        if (await context.WeatherObservationStations.FindAsync("SN18700") is null)
        {
            context.WeatherObservationStations.Add(new WeatherObservationStation
            {
                StationId = "SN18700",
                Name = "OSLO - BLINDERN",
                Latitude = 59.9423m,
                Longitude = 10.72m,
                FetchedAtUtc = Utc(13),
            });
        }

        context.WeatherDays.Add(new WeatherDay
        {
            WeatherPointId = pointId,
            LocalDate = new DateOnly(2025, 3, 2),
            ObservedMeanTempC = 3,
            ObservedFetchedAtUtc = Utc(13),
            ObservedSiteVersion = 1,
            ObservedTemperatureStationId = "SN18700",
            ObservedWindStationId = "SN99999",
            UpdatedAtUtc = Utc(13),
        });
        await context.SaveChangesAsync();
    }

    private static DateTime Utc(int hour) => new(2025, 3, 2, hour, 0, 0, DateTimeKind.Utc);

    private static string HourPath(Guid pointId) =>
        $"/api/weather/history?weatherPointId={pointId}&from=2025-03-02&to=2025-03-02&resolution=Hour";

    [Fact]
    public async Task Hour_merges_both_stores_by_instant_with_the_observed_measures_and_no_min_or_max()
    {
        var point = await CreatePointAsync();
        await SeedAsync(point.WeatherPointId);

        var response = await Factory.ClientFor(Reader).GetAsync(HourPath(point.WeatherPointId));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl is { Private: true, NoStore: true });
        var text = await response.Content.ReadAsStringAsync();

        // periods is written before the envelope, which depends on it.
        Assert.True(text.IndexOf("\"periods\"", StringComparison.Ordinal) < text.IndexOf("\"status\"", StringComparison.Ordinal));
        var body = JsonSerializer.Deserialize<WeatherHistoryResponse>(text, Json)!;
        Assert.Equal(WeatherStatus.Ok, body.Status);
        Assert.Equal([Utc(10), Utc(11), Utc(12)], body.Periods.Select(p => p.At!.Value.UtcDateTime));

        var both = body.Periods[0];
        Assert.Equal((4.2m, 0.4m, 6.1m, 11.3m, 1.5m), (both.MeanTempC!.Value, both.PrecipitationMm!.Value, both.MeanWindSpeedMps!.Value, both.MaxWindGustMps!.Value, both.Aqi!.Value));
        Assert.Equal((1, 1, 1, 1), (both.ObservedHours, both.ObservedDays, both.AirQualityHours, both.AirQualityDays));
        Assert.Null(both.MinTempC);
        Assert.Null(both.MaxTempC);
        Assert.Equal((0, 1), (body.Periods[1].ObservedHours, body.Periods[1].AirQualityHours));
        Assert.Equal((1, 0, -0.5m), (body.Periods[2].ObservedHours, body.Periods[2].AirQualityHours, body.Periods[2].MeanTempC!.Value));
    }

    [Fact]
    public async Task Hour_keeps_only_the_hours_the_owning_site_measured_across_a_move()
    {
        var point = await CreatePointAsync();
        using (var scope = Factory.Services.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<OdysseyContext>();
            // The point moved at 11:00Z: site 1 owns the hours before, site 2 the hours from then on. The site 1 row
            // is backdated so it owns the morning (a site is applied when it is created).
            var first = await context.WeatherPointSites.SingleAsync(s => s.WeatherPointId == point.WeatherPointId);
            first.AppliedAt = Utc(0).AddDays(-1);
            context.WeatherPointSites.Add(new WeatherPointSite
            {
                WeatherPointId = point.WeatherPointId,
                SiteVersion = 2,
                Latitude = 60.39m,
                Longitude = 5.32m,
                TimeZoneId = "Europe/Oslo",
                AppliedAt = Utc(11),
            });
            (await context.WeatherPoints.SingleAsync(p => p.WeatherPointId == point.WeatherPointId)).CurrentSiteVersion = 2;
            context.WeatherObservationHours.AddRange(
                Hour(point.WeatherPointId, Utc(10), site: 1, temperature: 1.0m),
                Hour(point.WeatherPointId, Utc(10), site: 2, temperature: 9.9m),
                Hour(point.WeatherPointId, Utc(12), site: 1, temperature: 9.9m),
                Hour(point.WeatherPointId, Utc(12), site: 2, temperature: 2.0m));
            await context.SaveChangesAsync();
        }

        var body = (await Factory.ClientFor(Reader).GetFromJsonAsync<WeatherHistoryResponse>(HourPath(point.WeatherPointId), Json))!;

        Assert.Equal(
            [(Utc(10), 1.0m), (Utc(12), 2.0m)],
            body.Periods.Select(p => (p.At!.Value.UtcDateTime, p.MeanTempC!.Value)));
    }

    [Fact]
    public async Task Hour_never_returns_an_hour_after_now()
    {
        var point = await CreatePointAsync();
        var future = DateTime.UtcNow.Date.AddDays(2).AddHours(10);
        using (var scope = Factory.Services.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<OdysseyContext>();
            // The only site owns every instant; the read stops at now.
            context.WeatherObservationHours.AddRange(
                Hour(point.WeatherPointId, DateTime.UtcNow.Date.AddDays(-1).AddHours(10), site: 1, temperature: 1.0m),
                Hour(point.WeatherPointId, future, site: 1, temperature: 2.0m));
            await context.SaveChangesAsync();
        }

        var to = DateOnly.FromDateTime(future).AddDays(1).ToString("yyyy-MM-dd");
        var body = (await Factory.ClientFor(Reader).GetFromJsonAsync<WeatherHistoryResponse>(
            $"/api/weather/history?weatherPointId={point.WeatherPointId}&from={DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-3):yyyy-MM-dd}&to={to}&resolution=Hour", Json))!;

        Assert.Equal([1.0m], body.Periods.Select(p => p.MeanTempC!.Value));
    }

    private static WeatherObservationHour Hour(Guid pointId, DateTime hourUtc, int site, decimal temperature) => new()
    {
        WeatherPointId = pointId,
        HourUtc = hourUtc,
        SiteVersion = site,
        AirTemperatureC = temperature,
        TemperatureStationId = "SN18700",
        FetchedAtUtc = hourUtc,
    };

    [Fact]
    public async Task Hour_names_the_hourly_stations_without_ids_and_compares_with_the_same_sites_daily_ones()
    {
        var point = await CreatePointAsync();
        await SeedAsync(point.WeatherPointId);

        var text = await Factory.ClientFor(Reader).GetStringAsync(HourPath(point.WeatherPointId));

        Assert.DoesNotContain("SN18700", text, StringComparison.Ordinal);
        var stations = JsonSerializer.Deserialize<WeatherHistoryResponse>(text, Json)!.History!.HourlyStations!;
        Assert.Equal(
            [(WeatherMeasureGroup.Temperature, true), (WeatherMeasureGroup.Precipitation, false), (WeatherMeasureGroup.Wind, false)],
            stations.Select(s => (s.Group, s.SameAsDaily)));
        Assert.NotNull(stations[0].Name);
        Assert.Equal(3, stations[0].DistanceKm);
        Assert.Null(stations[2].Name); // no catalogue row and no match name for SN18701

        // Only at Hour.
        using var day = JsonDocument.Parse(await Factory.ClientFor(Reader).GetStringAsync(
            HourPath(point.WeatherPointId).Replace("resolution=Hour", "resolution=Day", StringComparison.Ordinal)));
        Assert.False(day.RootElement.GetProperty("history").TryGetProperty("hourlyStations", out _));
    }

    [Fact]
    public async Task The_streamed_body_parses_to_the_same_object_as_the_buffered_response()
    {
        var point = await CreatePointAsync();
        await SeedAsync(point.WeatherPointId);
        var streamed = JsonNode.Parse(await Factory.ClientFor(Reader).GetStringAsync(HourPath(point.WeatherPointId)))!;

        using var scope = Factory.Services.CreateScope();
        var buffered = await scope.ServiceProvider.GetRequiredService<WeatherHistoryReadService>().HistoryAsync(new WeatherHistoryQuery
        {
            WeatherPointId = point.WeatherPointId,
            From = new DateOnly(2025, 3, 2),
            To = new DateOnly(2025, 3, 2),
            Resolution = WeatherHistoryResolution.Hour,
        }, "weather-actor", CancellationToken.None);
        var options = scope.ServiceProvider.GetRequiredService<Microsoft.Extensions.Options.IOptions<JsonOptions>>().Value.JsonSerializerOptions;

        Assert.True(JsonNode.DeepEquals(JsonSerializer.SerializeToNode(buffered, options), streamed));
    }

    [Fact]
    public async Task Hour_with_nothing_stored_is_no_data_and_an_unknown_point_is_still_a_404_problem()
    {
        var point = await CreatePointAsync();
        var empty = await Factory.ClientFor(Reader).GetFromJsonAsync<WeatherHistoryResponse>(HourPath(point.WeatherPointId), Json);
        Assert.Equal(WeatherStatus.NoData, empty!.Status);
        Assert.Empty(empty.Periods);

        var unknown = await Factory.ClientFor(Reader).GetAsync(HourPath(Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal("application/problem+json", unknown.Content.Headers.ContentType?.MediaType);
    }

    // ── The fail-closed partition and the limiter ─────────────────────────────────────────────────

    [Theory]
    [InlineData("Day", true)]
    [InlineData("week", true)]
    [InlineData("YEAR", true)]
    [InlineData("Hour", false)]
    [InlineData("hour", false)]
    [InlineData("HOUR", false)]
    [InlineData("0", false)]
    [InlineData("1", false)]
    [InlineData("-1", false)]
    [InlineData(" Day", false)]
    [InlineData("Day,Week", false)]
    [InlineData("Minute", false)]
    [InlineData("", false)]
    public void Only_one_known_non_hour_resolution_name_escapes_the_hourly_limit(string value, bool exempt) =>
        Assert.Equal(exempt, WeatherRateLimiting.IsExempt(new StringValues(value)));

    [Fact]
    public void A_missing_or_duplicated_resolution_is_limited()
    {
        Assert.False(WeatherRateLimiting.IsExempt(StringValues.Empty));
        Assert.False(WeatherRateLimiting.IsExempt(new StringValues(["Day", "Day"])));
    }

    [Fact]
    public async Task A_second_hourly_read_while_one_runs_is_refused_with_retry_after_five_and_released_after()
    {
        using var limiter = new WeatherHourReadLimiter(new FixedWindowRateLimiterOptions
        {
            PermitLimit = 100,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
        });

        var first = await limiter.AcquireAsync();
        Assert.True(first.IsAcquired);
        using (var second = limiter.AttemptAcquire())
        {
            Assert.False(second.IsAcquired);
            Assert.True(second.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter));
            Assert.Equal(TimeSpan.FromSeconds(5), retryAfter);
        }

        first.Dispose();
        using var third = limiter.AttemptAcquire();
        Assert.True(third.IsAcquired);
    }

    [Fact]
    public async Task The_read_window_still_applies_to_hourly_reads()
    {
        using var limiter = new WeatherHourReadLimiter(new FixedWindowRateLimiterOptions
        {
            PermitLimit = 1,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
        });

        (await limiter.AcquireAsync()).Dispose();
        using var refused = limiter.AttemptAcquire();
        Assert.False(refused.IsAcquired);
    }

    // ── The switch (§5 endpoints 2–4) ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_point_read_says_whether_hours_are_stored_whatever_the_switch_says()
    {
        var bare = await CreatePointAsync();
        var stored = await CreatePointAsync();
        Assert.False(bare.HasObservedHours);
        using (var scope = Factory.Services.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<OdysseyContext>();
            // Stored while the switch is off: the hours stay and are still shown, so the read must say so.
            context.WeatherObservationHours.Add(Hour(stored.WeatherPointId, Utc(10), site: 1, temperature: 1.0m));
            await context.SaveChangesAsync();
        }

        var single = await Factory.ClientFor(Admin).GetFromJsonAsync<ExistingWeatherPoint>($"/api/weather/points/{stored.WeatherPointId}", Json);
        Assert.True(single!.HasObservedHours);
        Assert.False(single.HourlyHistoryEnabled);

        // The list builds every row in one pass; a search for each name keeps the shared host's other points out.
        foreach (var (point, expected) in new[] { (stored, true), (bare, false) })
        {
            var list = await Factory.ClientFor(Admin).GetFromJsonAsync<PagedResult<ExistingWeatherPoint>>(
                $"/api/weather/points?search={Uri.EscapeDataString(point.Name)}", Json);
            Assert.Equal(expected, Assert.Single(list!.Items).HasObservedHours);
        }
    }

    [Fact]
    public async Task The_switch_round_trips_and_null_keeps_it()
    {
        var point = await CreatePointAsync(hourly: true);
        Assert.True(point.HourlyHistoryEnabled);

        var update = new UpdateWeatherPoint
        {
            Name = point.Name,
            Latitude = point.Site.Latitude,
            Longitude = point.Site.Longitude,
            TimeZoneId = point.Site.TimeZoneId,
            ForecastEnabled = point.ForecastEnabled,
            HistoryEnabled = point.HistoryEnabled,
            IsTracked = point.IsTracked,
            SettingsVersion = point.SettingsVersion,
            HourlyHistoryEnabled = null,
        };
        var response = await Factory.ClientFor(Admin).PutAsJsonAsync($"/api/weather/points/{point.WeatherPointId}", update);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var read = await Factory.ClientFor(Admin).GetFromJsonAsync<ExistingWeatherPoint>($"/api/weather/points/{point.WeatherPointId}", Json);
        Assert.True(read!.HourlyHistoryEnabled);
    }

    [Fact]
    public async Task Hourly_without_measured_history_is_a_422_keyed_on_the_switch()
    {
        var response = await Factory.ClientFor(Admin).PostAsJsonAsync("/api/weather/points", new NewWeatherPoint
        {
            Name = $"NoHistory {Guid.NewGuid():N}"[..20],
            Latitude = 59.91349m,
            Longitude = 10.73889m,
            TimeZoneId = "Europe/Oslo",
            ForecastEnabled = true,
            HistoryEnabled = false,
            HourlyHistoryEnabled = true,
            IsTracked = false,
        });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>();
        Assert.Contains("hourlyHistoryEnabled", problem!.Errors.Keys, StringComparer.OrdinalIgnoreCase);
    }
}
