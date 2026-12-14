using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Odyssey.Api.Tests.Infrastructure;
using Odyssey.Context;
using Odyssey.Context.Authorization;
using Odyssey.Core.Weather;
using Odyssey.Dtos;
using Odyssey.Dtos.Application;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Weather;
using Odyssey.Dtos.Locations;
using Xunit;

namespace Odyssey.Api.Tests;

/// <summary>
/// The weather HTTP contract (issue #348 §5; weather points, issue #387 §5 and its ACs). The MET clients are
/// replaced by an in-process stub — the provider mapping is covered in <c>Odyssey.Core.Tests</c> against a
/// recorded response — so nothing here leaves the test host. The purge runs through the tracked purger the
/// Testing environment registers, so its whole success path runs here.
/// </summary>
public class WeatherApiTests(WeatherApiTests.Host host) : SharedApiHostTests<WeatherApiTests.Host>(host)
{
    private static readonly string[] Reader = [PermissionClaims.WeatherRead, PermissionClaims.WeatherPreferencesUpdate, PermissionClaims.LocationsRead];

    private static readonly string[] Admin =
    [
        .. Reader,
        PermissionClaims.LocationsCreate,
        PermissionClaims.LocationsUpdate,
        PermissionClaims.WeatherPointsRead,
        PermissionClaims.WeatherPointsUpdate,
        PermissionClaims.WeatherPointsDelete,
        PermissionClaims.SystemSettingsRead,
        PermissionClaims.SystemSettingsUpdate,
        PermissionClaims.CalendarRead,
        PermissionClaims.JournalRead,
    ];

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    private static NewLocation Home(string name = "Home", decimal latitude = 59.91273m) => new()
    {
        Name = name,
        Latitude = latitude,
        Longitude = 10.75027m,
        AltitudeMeters = 12,
        TimeZoneId = "Europe/Oslo",
        Source = LocationSource.Manual,
    };

    private static async Task<ExistingLocation> CreateLocationAsync(HttpClient client, string name = "Home", decimal latitude = 59.91273m)
    {
        var response = await client.PostAsJsonAsync("/api/locations", Home(name, latitude));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ExistingLocation>())!;
    }

    private static NewWeatherPoint NewPoint(string name = "Oslo", bool tracked = false, bool forecast = true, bool history = true) => new()
    {
        Name = name,
        Latitude = 59.91349m,
        Longitude = 10.73889m,
        AltitudeMeters = 23,
        TimeZoneId = "Europe/Oslo",
        ForecastEnabled = forecast,
        HistoryEnabled = history,
        IsTracked = tracked,
    };

    private static async Task<ExistingWeatherPoint> CreatePointAsync(
        HttpClient client, string name = "Oslo", bool tracked = false, bool forecast = true, bool history = true)
    {
        var response = await client.PostAsJsonAsync("/api/weather/points", NewPoint(name, tracked, forecast, history));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ExistingWeatherPoint>(Json))!;
    }

    private static UpdateWeatherPoint Update(ExistingWeatherPoint p, bool? forecast = null, bool? history = null, decimal? latitude = null) => new()
    {
        Name = p.Name,
        Latitude = latitude ?? p.Site.Latitude,
        Longitude = p.Site.Longitude,
        AltitudeMeters = p.Site.AltitudeMeters,
        TimeZoneId = p.Site.TimeZoneId,
        ForecastEnabled = forecast ?? p.ForecastEnabled,
        HistoryEnabled = history ?? p.HistoryEnabled,
        IsTracked = p.IsTracked,
        SettingsVersion = p.SettingsVersion,
    };

    // ── Authorization (AC 9, 10) ──────────────────────────────────────────────────────────────────

    public static TheoryData<string, string> EveryEndpoint => new()
    {
        { "GET", "/api/weather/current" },
        { "GET", "/api/weather/hourly?fromUtc=2026-10-23T00:00:00Z&toUtc=2026-10-24T00:00:00Z" },
        { "GET", "/api/weather/hourly?date=2026-10-23" },
        { "GET", "/api/weather/daily?from=2026-10-23&to=2026-10-24" },
        { "GET", "/api/weather/history?from=2026-10-23&to=2026-10-24&resolution=Day" },
        { "GET", $"/api/calendar-events/{Guid.Empty}/weather" },
        { "GET", $"/api/journal-entries/{Guid.Empty}/weather" },
        { "GET", $"/api/calendar-events/weather?ids={Guid.Empty}" },
        { "GET", $"/api/journal-entries/weather?ids={Guid.Empty}" },
        { "GET", "/api/weather/points" },
        { "GET", $"/api/weather/points/{Guid.Empty}" },
        { "GET", $"/api/weather/points/{Guid.Empty}/nearby-locations" },
        { "POST", "/api/weather/points" },
        { "PUT", $"/api/weather/points/{Guid.Empty}" },
        { "POST", $"/api/weather/points/{Guid.Empty}/refresh" },
        { "DELETE", $"/api/weather/points/{Guid.Empty}/history" },
        { "DELETE", $"/api/weather/points/{Guid.Empty}" },
        { "GET", "/api/weather/points/options" },
        { "GET", "/api/weather/preferences" },
        { "PUT", "/api/weather/preferences" },
        { "GET", "/api/weather/alerts" },
        { "GET", "/api/weather/astronomy" },
        { "GET", "/api/weather/air-quality" },
    };

    [Theory]
    [MemberData(nameof(EveryEndpoint))]
    public async Task Every_endpoint_is_403_without_its_claim(string method, string path)
    {
        // Everything except the weather claims, so the 403 can only come from the weather gate.
        using var client = Factory.ClientFor(
            [PermissionClaims.LocationsRead, PermissionClaims.LocationsUpdate, PermissionClaims.CalendarRead, PermissionClaims.JournalRead]);

        var response = await client.SendAsync(new HttpRequestMessage(new HttpMethod(method), path)
        {
            Content = method is "PUT" or "POST" ? JsonContent.Create(new { weatherPointId = (Guid?)null }) : null,
        });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Theory]
    [InlineData("/api/calendar-events/{0}/weather", PermissionClaims.CalendarRead)]
    [InlineData("/api/journal-entries/{0}/weather", PermissionClaims.JournalRead)]
    public async Task Event_and_entry_weather_need_both_claims(string template, string moduleClaim)
    {
        using var weatherOnly = Factory.ClientFor([PermissionClaims.WeatherRead]);
        Assert.Equal(HttpStatusCode.Forbidden, (await weatherOnly.GetAsync(string.Format(template, Guid.NewGuid()))).StatusCode);

        using var moduleOnly = Factory.ClientFor([moduleClaim]);
        Assert.Equal(HttpStatusCode.Forbidden, (await moduleOnly.GetAsync(string.Format(template, Guid.NewGuid()))).StatusCode);

        using var both = Factory.ClientFor([moduleClaim, PermissionClaims.WeatherRead]);
        Assert.Equal(HttpStatusCode.NotFound, (await both.GetAsync(string.Format(template, Guid.NewGuid()))).StatusCode);
    }

    public static TheoryData<string, string> PointEndpoints => new()
    {
        { "GET", "/api/weather/points" },
        { "GET", $"/api/weather/points/{Guid.NewGuid()}" },
        { "GET", $"/api/weather/points/{Guid.NewGuid()}/nearby-locations" },
        { "POST", "/api/weather/points" },
        { "PUT", $"/api/weather/points/{Guid.NewGuid()}" },
        { "POST", $"/api/weather/points/{Guid.NewGuid()}/refresh" },
        { "DELETE", $"/api/weather/points/{Guid.NewGuid()}/history" },
        { "DELETE", $"/api/weather/points/{Guid.NewGuid()}" },
    };

    [Theory]
    [MemberData(nameof(PointEndpoints))]
    public async Task Owner_user_and_guest_get_403_on_every_point_endpoint(string method, string path)
    {
        foreach (var role in new[] { RolePermissions.OwnerClaims, RolePermissions.UserClaims, RolePermissions.GuestClaims })
        {
            var factory = Factory;
            var response = await factory.ClientFor(role).SendAsync(new HttpRequestMessage(new HttpMethod(method), path)
            {
                Content = method is "PUT" or "POST" ? JsonContent.Create(NewPoint()) : null,
            });
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
    }

    // ── Create (AC 1–5) ───────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Create_is_201_with_a_location_header_and_a_rounded_site_one()
    {
        var factory = Factory;
        using var client = factory.ClientFor(Admin);

        var response = await client.PostAsJsonAsync("/api/weather/points", NewPoint());

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = (await response.Content.ReadFromJsonAsync<ExistingWeatherPoint>(Json))!;
        Assert.EndsWith($"/api/weather/points/{created.WeatherPointId}", response.Headers.Location!.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal((1, 59.913m, 10.739m), (created.Site.Version, created.Site.Latitude, created.Site.Longitude));
        var page = await client.GetFromJsonAsync<PagedResult<ExistingWeatherPoint>>("/api/weather/points", Json);
        Assert.Equal("Oslo", Assert.Single(page!.Items).Name);
    }

    public static TheoryData<string> BadCreateBodies => new()
    {
        // both sources
        """{"name":"X","latitude":1,"longitude":1,"timeZoneId":"UTC","fromLocationId":"6f1c9b9e-6a7e-4d4c-9b1d-2a3b4c5d6e7f","expectedLocationFingerprint":"x","forecastEnabled":true,"historyEnabled":true,"isTracked":false}""",
        // neither
        """{"name":"X","forecastEnabled":true,"historyEnabled":true,"isTracked":false}""",
        // fromLocationId without a fingerprint
        """{"fromLocationId":"6f1c9b9e-6a7e-4d4c-9b1d-2a3b4c5d6e7f","forecastEnabled":true,"historyEnabled":true,"isTracked":false}""",
        // coordinates without a name
        """{"latitude":1,"longitude":1,"timeZoneId":"UTC","forecastEnabled":true,"historyEnabled":true,"isTracked":false}""",
        // out of range, and a zone that is not IANA
        """{"name":"X","latitude":91,"longitude":1,"timeZoneId":"UTC","forecastEnabled":true,"historyEnabled":true,"isTracked":false}""",
        """{"name":"X","latitude":1,"longitude":1,"timeZoneId":"Not/A_Zone","forecastEnabled":true,"historyEnabled":true,"isTracked":false}""",
    };

    [Theory]
    [MemberData(nameof(BadCreateBodies))]
    public async Task A_malformed_create_is_400(string body)
    {
        var factory = Factory;
        var response = await factory.ClientFor(Admin).PostAsync("/api/weather/points",
            new StringContent(body, System.Text.Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Create_from_a_location_copies_the_fingerprinted_position_and_the_place_then_uses_it()
    {
        var factory = Factory;
        using var client = factory.ClientFor(Admin);
        var location = await CreateLocationAsync(client, "Storgata 1");
        Assert.Equal(WeatherRules.Fingerprint(59.913m, 10.750m, 12, "Europe/Oslo"), location.WeatherFingerprint);

        var stale = await client.PostAsJsonAsync("/api/weather/points", new NewWeatherPoint
        {
            FromLocationId = location.LocationId,
            ExpectedLocationFingerprint = "v1:0.000:0.000:-:UTC",
            ForecastEnabled = true,
            HistoryEnabled = true,
            IsTracked = false,
        });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        var body = await stale.Content.ReadAsStringAsync();
        Assert.Contains(WeatherConflictException.LocationChanged, body, StringComparison.Ordinal);
        Assert.DoesNotContain("59.9", body, StringComparison.Ordinal);

        var created = await client.PostAsJsonAsync("/api/weather/points", new NewWeatherPoint
        {
            FromLocationId = location.LocationId,
            ExpectedLocationFingerprint = location.WeatherFingerprint,
            ForecastEnabled = true,
            HistoryEnabled = true,
            IsTracked = false,
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var point = (await created.Content.ReadFromJsonAsync<ExistingWeatherPoint>(Json))!;
        Assert.Equal(("Storgata 1", 59.913m, 12), (point.Name, point.Site.Latitude, point.Site.AltitudeMeters!.Value));
        // Nothing is linked; the place simply has the new point as its nearest (issue #665).
        var weather = (await client.GetFromJsonAsync<ExistingLocation>($"/api/locations/{location.LocationId}", Json))!.Weather!;
        Assert.Equal((point.WeatherPointId, 0), (weather.Forecast!.WeatherPointId, weather.Forecast.DistanceKm));
    }

    [Fact]
    public async Task Create_from_a_location_needs_locations_read_and_a_place_with_coordinates()
    {
        var factory = Factory;
        using var noRead = factory.ClientFor([PermissionClaims.WeatherPointsUpdate, PermissionClaims.WeatherPointsRead]);
        var forbidden = await noRead.PostAsJsonAsync("/api/weather/points", new NewWeatherPoint
        {
            FromLocationId = Guid.NewGuid(),
            ExpectedLocationFingerprint = "x",
            ForecastEnabled = true,
            HistoryEnabled = true,
            IsTracked = false,
        });
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        using var client = factory.ClientFor(Admin);
        var bare = await client.PostAsJsonAsync("/api/locations", new NewLocation { Name = "Bare", Source = LocationSource.Manual });
        var place = (await bare.Content.ReadFromJsonAsync<ExistingLocation>())!;
        Assert.Null(place.WeatherFingerprint);

        var refused = await client.PostAsJsonAsync("/api/weather/points", new NewWeatherPoint
        {
            FromLocationId = place.LocationId,
            ExpectedLocationFingerprint = "v1:none",
            ForecastEnabled = true,
            HistoryEnabled = true,
            IsTracked = false,
        });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        var problem = await refused.Content.ReadFromJsonAsync<ValidationProblemDetails>();
        Assert.Contains("fromLocationId", problem!.Errors.Keys, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_duplicate_name_is_409_duplicate_name_and_a_stale_put_is_409_stale()
    {
        var factory = Factory;
        using var client = factory.ClientFor(Admin);
        var oslo = await CreatePointAsync(client, "Oslo");
        var bergen = await CreatePointAsync(client, "Bergen");

        var duplicate = await client.PostAsJsonAsync("/api/weather/points", NewPoint("OSLO"));
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.Contains(WeatherConflictException.DuplicateName, await duplicate.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var renamed = Update(bergen);
        renamed.Name = "Oslo";
        var onPut = await client.PutAsJsonAsync($"/api/weather/points/{bergen.WeatherPointId}", renamed);
        Assert.Equal(HttpStatusCode.Conflict, onPut.StatusCode);
        Assert.Contains(WeatherConflictException.DuplicateName, await onPut.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync($"/api/weather/points/{oslo.WeatherPointId}", Update(oslo, history: false))).StatusCode);
        var stale = await client.PutAsJsonAsync($"/api/weather/points/{oslo.WeatherPointId}", Update(oslo, forecast: false));
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Contains("\"stale\"", await stale.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.True((await client.GetFromJsonAsync<ExistingWeatherPoint>($"/api/weather/points/{oslo.WeatherPointId}", Json))!.ForecastEnabled);

        Assert.Equal(HttpStatusCode.NotFound,
            (await client.PutAsJsonAsync($"/api/weather/points/{Guid.NewGuid()}", Update(oslo))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await client.PutAsJsonAsync($"/api/weather/points/{oslo.WeatherPointId}", new { name = "Oslo" })).StatusCode);
    }

    [Fact]
    public async Task A_move_reports_site_two_and_no_advisory()
    {
        // Issue #665 §5.5: the move advisory is retired; nearby-locations shows a move's effect.
        var factory = Factory;
        using var client = factory.ClientFor(Admin);
        var point = await CreatePointAsync(client);
        await CreateLocationAsync(client, "A");

        var moved = await client.PutAsJsonAsync($"/api/weather/points/{point.WeatherPointId}", Update(point, latitude: 60.39299m));

        Assert.Equal(HttpStatusCode.OK, moved.StatusCode);
        using var raw = JsonDocument.Parse(await moved.Content.ReadAsStringAsync());
        Assert.Equal(2, raw.RootElement.GetProperty("point").GetProperty("site").GetProperty("version").GetInt32());
        Assert.Equal(0, raw.RootElement.GetProperty("warnings").GetArrayLength());
    }

    // ── Nearby places (issue #665 §5.4, AC 20) ───────────────────────────────────────────────────

    [Fact]
    public async Task The_linked_count_sort_is_a_400_keyed_sortBy_and_the_point_row_carries_no_count()
    {
        var factory = Factory;
        using var client = factory.ClientFor(Admin);
        var point = await CreatePointAsync(client);

        var sorted = await client.GetAsync("/api/weather/points?sortBy=LinkedLocationCount");
        Assert.Equal(HttpStatusCode.BadRequest, sorted.StatusCode);
        Assert.Contains("sortBy", (await sorted.Content.ReadFromJsonAsync<ValidationProblemDetails>())!.Errors.Keys, StringComparer.OrdinalIgnoreCase);

        using var page = JsonDocument.Parse(await client.GetStringAsync("/api/weather/points"));
        var row = Assert.Single(page.RootElement.GetProperty("items").EnumerateArray());
        Assert.Equal(point.WeatherPointId, row.GetProperty("weatherPointId").GetGuid());
        Assert.False(row.TryGetProperty("linkedLocationCount", out _));
    }

    [Fact]
    public async Task Nearby_locations_lists_the_places_a_point_serves_and_needs_locations_read()
    {
        var factory = Factory;
        using var client = factory.ClientFor(Admin);
        var point = await CreatePointAsync(client);
        var place = await CreateLocationAsync(client, "Storgata 1", latitude: 59.92m);
        await CreateLocationAsync(client, "Far", latitude: 64.4m);

        var response = await client.GetAsync($"/api/weather/points/{point.WeatherPointId}/nearby-locations");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var cache = response.Headers.CacheControl!;
        Assert.True(cache.Private && cache.NoStore);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(["items", "truncated", "limit", "maxDistanceKm"], body.RootElement.EnumerateObject().Select(p => p.Name));
        Assert.False(body.RootElement.GetProperty("truncated").GetBoolean());
        Assert.Equal(WeatherPointService.NearbyLocationsLimit, body.RootElement.GetProperty("limit").GetInt32());
        Assert.Equal(50, body.RootElement.GetProperty("maxDistanceKm").GetInt32());
        var only = Assert.Single(body.RootElement.GetProperty("items").EnumerateArray());
        Assert.Equal(
            ["locationId", "name", "archived", "distanceKm", "servesForecast", "servesHistory"],
            only.EnumerateObject().Select(p => p.Name));
        Assert.Equal(place.LocationId, only.GetProperty("locationId").GetGuid());
        Assert.Equal(1, only.GetProperty("distanceKm").GetInt32());
        Assert.True(only.GetProperty("servesForecast").GetBoolean() && only.GetProperty("servesHistory").GetBoolean());

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/weather/points/{Guid.NewGuid()}/nearby-locations")).StatusCode);
        using var blindClient = factory.ClientFor([PermissionClaims.WeatherPointsRead]);
        Assert.Equal(HttpStatusCode.Forbidden, (await blindClient.GetAsync($"/api/weather/points/{point.WeatherPointId}/nearby-locations")).StatusCode);
    }

    // ── Purge and delete (AC 11a, 20, 21) ────────────────────────────────────────────────────────

    [Fact]
    public async Task Purge_and_delete_each_turn_off_what_they_remove_then_204_and_the_place_has_no_point_in_range()
    {
        var factory = Factory;
        using var client = factory.ClientFor(Admin);
        var point = await CreatePointAsync(client);
        var place = await CreateLocationAsync(client);
        Assert.Equal(HttpStatusCode.NoContent,
            (await client.PutAsJsonAsync("/api/weather/preferences", new UpdateWeatherPreferences { DefaultPointId = point.WeatherPointId })).StatusCode);

        // History is still on: the history delete turns it off itself, in one step, and keeps the forecast.
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/weather/points/{point.WeatherPointId}/history")).StatusCode);
        var afterHistory = (await client.GetFromJsonAsync<ExistingWeatherPoint>($"/api/weather/points/{point.WeatherPointId}", Json))!;
        Assert.False(afterHistory.HistoryEnabled);
        Assert.False(afterHistory.PurgeInProgress);

        // The forecast is still on: the point delete turns it off itself, in one step.
        Assert.True(afterHistory.ForecastEnabled);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/weather/points/{point.WeatherPointId}")).StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/weather/points/{point.WeatherPointId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync($"/api/weather/points/{point.WeatherPointId}")).StatusCode);
        Assert.Equal(WeatherPlaceMatch.NoneWithinRange,
            (await client.GetFromJsonAsync<ExistingLocation>($"/api/locations/{place.LocationId}", Json))!.Weather!.PlaceMatch);
        Assert.Null((await client.GetFromJsonAsync<WeatherPreferences>("/api/weather/preferences", Json))!.DefaultPoint);
    }

    [Fact]
    public async Task Deleting_the_household_default_is_409_household_default()
    {
        var factory = Factory;
        using var client = factory.ClientFor(Admin);
        var point = await CreatePointAsync(client);
        await client.PutAsJsonAsync("/api/system-settings", new SystemSettingsUpdate { WeatherDefaultPointId = point.WeatherPointId.ToString() });
        using (var scope = factory.Services.CreateScope())
        {
            // Switched off behind the API's back: the default rule refuses that through PUT.
            var context = scope.ServiceProvider.GetRequiredService<OdysseyContext>();
            var row = await context.WeatherPoints.SingleAsync();
            row.ForecastEnabled = false;
            row.HistoryEnabled = false;
            await context.SaveChangesAsync();
        }

        var response = await client.DeleteAsync($"/api/weather/points/{point.WeatherPointId}");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains(WeatherConflictException.HouseholdDefault, await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Refresh_without_a_contact_is_503_weather_not_configured()
    {
        var factory = Factory;
        using var client = factory.ClientFor(Admin);
        await factory.SetSystemSettingAsync(SystemSettingsKeys.WeatherUserAgentContact, SystemSettingsDefaults.WeatherUserAgentContact);
        Evict(factory);
        var point = await CreatePointAsync(client);

        var response = await client.PostAsync($"/api/weather/points/{point.WeatherPointId}/refresh", null);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Contains(WeatherNotConfiguredException.ErrorCode, await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal(0, factory.Forecasts.Calls);
    }

    [Fact]
    public async Task Refresh_fetches_and_reports_the_issue_time()
    {
        var factory = Factory;
        using var client = factory.ClientFor(Admin);
        var point = await CreatePointAsync(client, tracked: true);

        var result = await client.PostAsync($"/api/weather/points/{point.WeatherPointId}/refresh", null);

        Assert.Equal(HttpStatusCode.OK, result.StatusCode);
        var body = await result.Content.ReadFromJsonAsync<WeatherRefreshResult>(Json);
        Assert.True(body!.Fetched);
        Assert.NotNull(body.IssuedAtUtc);
        Assert.Equal(1, factory.Forecasts.Calls);
    }

    // ── The location read (issue #665 §5.2, AC 7–10) ─────────────────────────────────────────────

    [Fact]
    public async Task A_location_put_takes_no_weather_point()
    {
        var factory = Factory;
        using var client = factory.ClientFor(Admin);
        var point = await CreatePointAsync(client);
        var place = await CreateLocationAsync(client);

        var put = await client.PutAsJsonAsync($"/api/locations/{place.LocationId}", new
        {
            name = place.Name,
            latitude = place.Latitude,
            longitude = place.Longitude,
            altitudeMeters = place.AltitudeMeters,
            timeZoneId = place.TimeZoneId,
            source = (int)LocationSource.Manual,
            weatherPointId = Guid.NewGuid(),
        });

        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        Assert.Equal(point.WeatherPointId,
            (await client.GetFromJsonAsync<ExistingLocation>($"/api/locations/{place.LocationId}", Json))!.Weather!.Forecast!.WeatherPointId);

        // The link endpoint is gone (issue #665 §5.5).
        var retired = await client.PutAsJsonAsync($"/api/locations/{place.LocationId}/weather-point", new { weatherPointId = point.WeatherPointId });
        Assert.Contains(retired.StatusCode, new[] { HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed });
    }

    [Fact]
    public async Task The_location_reads_carry_the_nearest_points_only_for_a_weather_read_holder_and_are_not_stored()
    {
        var factory = Factory;
        using var client = factory.ClientFor(Admin);
        var point = await CreatePointAsync(client, forecast: false);
        var place = await CreateLocationAsync(client);

        foreach (var path in new[] { $"/api/locations/{place.LocationId}", "/api/locations" })
        {
            var response = await client.GetAsync(path);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var cache = response.Headers.CacheControl!;
            Assert.True(cache.Private && cache.NoStore);
        }

        using var raw = JsonDocument.Parse(await client.GetStringAsync($"/api/locations/{place.LocationId}"));
        var weather = raw.RootElement.GetProperty("weather");
        Assert.Equal(["placeMatch", "maxDistanceKm", "forecast", "history"], weather.EnumerateObject().Select(p => p.Name));
        Assert.Equal("Nearest", weather.GetProperty("placeMatch").GetString());
        Assert.Equal(50, weather.GetProperty("maxDistanceKm").GetInt32());
        Assert.Equal(JsonValueKind.Null, weather.GetProperty("forecast").ValueKind);
        var history = weather.GetProperty("history");
        Assert.Equal(
            ["weatherPointId", "name", "distanceKm", "forecastEnabled", "historyEnabled", "hasStoredHistory", "timeZoneMismatch",
             "alertsEnabled", "sunEnabled", "moonEnabled", "airQualityEnabled"],
            history.EnumerateObject().Select(p => p.Name));
        Assert.Equal((point.WeatherPointId, 1), (history.GetProperty("weatherPointId").GetGuid(), history.GetProperty("distanceKm").GetInt32()));
        Assert.False(raw.RootElement.TryGetProperty("weatherPoint", out _));

        // The same place, read by a caller without weather.read.
        using var blindClient = factory.ClientFor([PermissionClaims.LocationsRead, PermissionClaims.LocationsCreate, PermissionClaims.LocationsUpdate]);
        using var hidden = JsonDocument.Parse(await blindClient.GetStringAsync($"/api/locations/{place.LocationId}"));
        Assert.Equal(JsonValueKind.Null, hidden.RootElement.GetProperty("weather").ValueKind);
    }

    // ── Options (AC 17) ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Options_expose_no_coordinate_site_schedule_or_station_and_nearLocationId_needs_locations_read()
    {
        var factory = Factory;
        using var client = factory.ClientFor(Admin);
        var point = await CreatePointAsync(client);
        var place = await CreateLocationAsync(client);

        using var plain = JsonDocument.Parse(await client.GetStringAsync("/api/weather/points/options"));
        Assert.Equal(["points", "householdDefaultPointId"], plain.RootElement.EnumerateObject().Select(p => p.Name));
        var entry = Assert.Single(plain.RootElement.GetProperty("points").EnumerateArray());
        Assert.Equal(
            ["weatherPointId", "name", "forecastEnabled", "historyEnabled", "alertsEnabled", "sunEnabled", "moonEnabled", "airQualityEnabled", "distanceKm",
                "measuredFrom", "measuredThrough", "historyFrom", "historyThrough"],
            entry.EnumerateObject().Select(p => p.Name));
        Assert.Equal(JsonValueKind.Null, entry.GetProperty("distanceKm").ValueKind);

        using var near = JsonDocument.Parse(await client.GetStringAsync($"/api/weather/points/options?nearLocationId={place.LocationId}"));
        var nearest = Assert.Single(near.RootElement.GetProperty("points").EnumerateArray());
        Assert.Equal(point.WeatherPointId, nearest.GetProperty("weatherPointId").GetGuid());
        Assert.Equal(JsonValueKind.Number, nearest.GetProperty("distanceKm").ValueKind);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/weather/points/options?nearLocationId={Guid.NewGuid()}")).StatusCode);

        using var guestClient = factory.ClientFor([PermissionClaims.WeatherRead]);
        Assert.Equal(HttpStatusCode.OK, (await guestClient.GetAsync("/api/weather/points/options")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await guestClient.GetAsync($"/api/weather/points/options?nearLocationId={place.LocationId}")).StatusCode);
    }

    // ── Reads ─────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Current_with_no_place_is_NoPlace_and_an_unknown_point_is_404()
    {
        var factory = Factory;
        using var client = factory.ClientFor(Reader);

        var current = await client.GetFromJsonAsync<WeatherCurrentResponse>("/api/weather/current", Json);
        Assert.Equal(WeatherStatus.NoPlace, current!.Status);
        Assert.Equal("Weather data from MET Norway", current.Attribution.Text);

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/weather/current?weatherPointId={Guid.NewGuid()}")).StatusCode);
    }

    [Fact]
    public async Task Current_for_an_untracked_point_is_fetched_on_demand()
    {
        var factory = Factory;
        using var client = factory.ClientFor(Admin);
        var point = await CreatePointAsync(client);

        using var raw = JsonDocument.Parse(await client.GetStringAsync($"/api/weather/current?weatherPointId={point.WeatherPointId}"));

        Assert.Equal("Ok", raw.RootElement.GetProperty("status").GetString());
        Assert.Equal(["weatherPointId", "name"], raw.RootElement.GetProperty("point").EnumerateObject().Select(p => p.Name));
        Assert.Equal(point.WeatherPointId, raw.RootElement.GetProperty("point").GetProperty("weatherPointId").GetGuid());
        Assert.Equal(1, factory.Forecasts.Calls);
    }

    [Theory]
    [InlineData("/api/weather/hourly?fromUtc=2026-10-23T00:00:00Z&toUtc=2026-11-03T00:00:00Z")]
    [InlineData("/api/weather/hourly?fromUtc=2026-10-23T00:00:00Z&toUtc=2026-10-22T00:00:00Z")]
    [InlineData("/api/weather/hourly")]
    [InlineData("/api/weather/daily?from=2025-01-01&to=2026-01-02")]
    [InlineData("/api/weather/daily?from=2026-03-05&to=2026-03-01")]
    public async Task An_invalid_window_is_400(string path)
    {
        var factory = Factory;
        Assert.Equal(HttpStatusCode.BadRequest, (await factory.ClientFor(Reader).GetAsync(path)).StatusCode);
    }

    [Fact]
    public async Task Preferences_accept_only_a_selectable_point_and_take_no_user_id()
    {
        var factory = Factory;
        using var client = factory.ClientFor(Admin);
        var off = await CreatePointAsync(client, "Off", forecast: false);
        var home = await CreatePointAsync(client, "Home");

        var refused = await client.PutAsJsonAsync("/api/weather/preferences", new UpdateWeatherPreferences { DefaultPointId = off.WeatherPointId });
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        var problem = await refused.Content.ReadFromJsonAsync<ValidationProblemDetails>();
        Assert.Contains("defaultPointId", problem!.Errors.Keys, StringComparer.OrdinalIgnoreCase);

        Assert.Equal(HttpStatusCode.NoContent,
            (await client.PutAsJsonAsync("/api/weather/preferences", new UpdateWeatherPreferences { DefaultPointId = home.WeatherPointId })).StatusCode);
        using var raw = JsonDocument.Parse(await client.GetStringAsync("/api/weather/preferences"));
        Assert.Equal(["defaultPoint", "householdDefaultPoint"], raw.RootElement.EnumerateObject().Select(p => p.Name));
        Assert.Equal(home.WeatherPointId, raw.RootElement.GetProperty("defaultPoint").GetProperty("weatherPointId").GetGuid());
    }

    // ── Settings ──────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_household_default_must_be_a_point_with_its_forecast_on()
    {
        var factory = Factory;
        using var client = factory.ClientFor(Admin);
        var off = await CreatePointAsync(client, "Off", forecast: false);
        var home = await CreatePointAsync(client, "Home");

        var refused = await client.PutAsJsonAsync("/api/system-settings", new SystemSettingsUpdate { WeatherDefaultPointId = off.WeatherPointId.ToString() });
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains(nameof(SystemSettingsUpdate.WeatherDefaultPointId), await refused.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);

        var accepted = await client.PutAsJsonAsync("/api/system-settings", new SystemSettingsUpdate { WeatherDefaultPointId = home.WeatherPointId.ToString() });
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);

        var preferences = await client.GetFromJsonAsync<WeatherPreferences>("/api/weather/preferences", Json);
        Assert.Equal(home.WeatherPointId, preferences!.HouseholdDefaultPoint!.WeatherPointId);
        var options = await client.GetFromJsonAsync<WeatherPointOptions>("/api/weather/points/options", Json);
        Assert.Equal(home.WeatherPointId, options!.HouseholdDefaultPointId);

        // …and its forecast cannot then be switched off.
        var disable = await client.PutAsJsonAsync($"/api/weather/points/{home.WeatherPointId}", Update(home, forecast: false));
        Assert.Equal(HttpStatusCode.Conflict, disable.StatusCode);
    }

    [Theory]
    [InlineData("not an address")]
    [InlineData("http://example.org/contact")]
    public async Task An_unusable_contact_is_refused(string contact)
    {
        var factory = Factory;
        var response = await factory.ClientFor(Admin).PutAsJsonAsync("/api/system-settings", new SystemSettingsUpdate { WeatherUserAgentContact = contact });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    // ── Success paths ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Hourly_and_daily_return_the_fetched_forecast()
    {
        var factory = Factory;
        using var client = factory.ClientFor(Admin);
        var point = await CreatePointAsync(client);
        var from = DateTime.UtcNow;

        var hourly = await client.GetFromJsonAsync<WeatherHourlyResponse>(
            $"/api/weather/hourly?weatherPointId={point.WeatherPointId}&fromUtc={from:yyyy-MM-ddTHH:mm:ssZ}&toUtc={from.AddHours(6):yyyy-MM-ddTHH:mm:ssZ}", Json);
        Assert.Equal(WeatherStatus.Ok, hourly!.Status);
        Assert.InRange(hourly.Steps.Count, 5, 7);
        Assert.All(hourly.Steps, step => Assert.Equal(7.5m, step.AirTemperatureC));

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var daily = await client.GetFromJsonAsync<WeatherDailyResponse>(
            $"/api/weather/daily?weatherPointId={point.WeatherPointId}&from={today.AddDays(-1):yyyy-MM-dd}&to={today.AddDays(3):yyyy-MM-dd}", Json);
        Assert.Equal(WeatherStatus.Ok, daily!.Status);
        Assert.NotEmpty(daily.Days);
        Assert.All(daily.Days, day => Assert.Equal(7.5m, day.Forecast!.MaxTempC));

        // The history bounds travel on every resolved daily response, under the names the client pages by.
        using var raw = JsonDocument.Parse(await client.GetStringAsync(
            $"/api/weather/daily?weatherPointId={point.WeatherPointId}&from={today.AddDays(-60):yyyy-MM-dd}&to={today.AddDays(-1):yyyy-MM-dd}"));
        var history = raw.RootElement.GetProperty("history");
        Assert.Equal(JsonValueKind.Null, history.GetProperty("measuredFrom").ValueKind);
        Assert.Equal(JsonValueKind.Null, history.GetProperty("measuredThrough").ValueKind);
        // Nothing has looked a station up yet, so none is reported missing; Frost is not configured here.
        Assert.Equal(JsonValueKind.True, history.GetProperty("hasObservationStation").ValueKind);
        Assert.Equal(JsonValueKind.False, history.GetProperty("observationsConfigured").ValueKind);
    }

    [Fact]
    public async Task Event_and_entry_weather_at_a_nearby_place_name_the_place_and_the_distance()
    {
        var factory = Factory;
        using var client = factory.ClientFor(Admin);
        var point = await CreatePointAsync(client);
        var place = await CreateLocationAsync(client, "Storgata 1", latitude: 59.92m);

        var start = DateTime.UtcNow.AddHours(1);
        var eventId = Guid.NewGuid();
        var entryId = Guid.NewGuid();
        using (var scope = factory.Services.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<OdysseyContext>();
            context.CalendarEvents.Add(new CalendarEvent
            {
                CalendarEventId = eventId,
                CalendarId = Guid.NewGuid(),
                Title = "Walk",
                LocationId = place.LocationId,
                StartDateTime = start,
                EndDateTime = start.AddHours(2),
            });
            context.JournalEntries.Add(new JournalEntry
            {
                JournalEntryId = entryId,
                ExternalUid = "e1",
                Title = "Today",
                Content = "…",
                EntryDate = DateTime.UtcNow,
                LocationId = place.LocationId,
            });
            await context.SaveChangesAsync();
        }

        using var forEvent = JsonDocument.Parse(await client.GetStringAsync($"/api/calendar-events/{eventId}/weather"));
        Assert.Equal("Ok", forEvent.RootElement.GetProperty("status").GetString());
        Assert.Equal("Nearest", forEvent.RootElement.GetProperty("resolvedFrom").GetString());
        Assert.Equal("Nearest", forEvent.RootElement.GetProperty("placeMatch").GetString());
        Assert.Equal(point.WeatherPointId, forEvent.RootElement.GetProperty("point").GetProperty("weatherPointId").GetGuid());
        Assert.Equal(["locationId", "name"], forEvent.RootElement.GetProperty("place").EnumerateObject().Select(p => p.Name));
        Assert.Equal(JsonValueKind.Number, forEvent.RootElement.GetProperty("distanceKm").ValueKind);
        Assert.Equal(1, forEvent.RootElement.GetProperty("distanceKm").GetInt32());

        var forEntry = await client.GetFromJsonAsync<JournalEntryWeatherResponse>($"/api/journal-entries/{entryId}/weather", Json);
        Assert.Equal(WeatherStatus.Ok, forEntry!.Status);
        Assert.Equal(WeatherResolvedFrom.Nearest, forEntry.ResolvedFrom);
        Assert.Equal((place.LocationId, WeatherPlaceMatch.Nearest), (forEntry.Place!.LocationId, forEntry.PlaceMatch!.Value));
        Assert.NotNull(forEntry.Day);
    }

    [Fact]
    public async Task A_place_far_from_every_point_is_NoNearbyPoint_with_the_cutoff_and_no_fallback()
    {
        var factory = Factory;
        using var client = factory.ClientFor(Admin);
        var point = await CreatePointAsync(client);
        Assert.Equal(HttpStatusCode.NoContent,
            (await client.PutAsJsonAsync("/api/weather/preferences", new UpdateWeatherPreferences { DefaultPointId = point.WeatherPointId })).StatusCode);
        var far = await CreateLocationAsync(client, "Far", latitude: 64.4m);
        var eventId = Guid.NewGuid();
        var entryId = Guid.NewGuid();
        using (var scope = factory.Services.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<OdysseyContext>();
            var start = DateTime.UtcNow.AddHours(1);
            context.CalendarEvents.Add(new CalendarEvent
            {
                CalendarEventId = eventId,
                CalendarId = Guid.NewGuid(),
                Title = "Trip",
                LocationId = far.LocationId,
                StartDateTime = start,
                EndDateTime = start.AddHours(2),
            });
            context.JournalEntries.Add(new JournalEntry
            {
                JournalEntryId = entryId,
                ExternalUid = "e-far",
                Title = "Far",
                Content = "…",
                EntryDate = DateTime.UtcNow.AddDays(-3),
                LocationId = far.LocationId,
            });
            await context.SaveChangesAsync();
        }

        using var single = JsonDocument.Parse(await client.GetStringAsync($"/api/calendar-events/{eventId}/weather"));
        Assert.Equal("NoNearbyPoint", single.RootElement.GetProperty("status").GetString());
        Assert.Equal("NoneWithinRange", single.RootElement.GetProperty("placeMatch").GetString());
        Assert.Equal(50, single.RootElement.GetProperty("maxDistanceKm").GetInt32());
        Assert.Equal(far.LocationId, single.RootElement.GetProperty("place").GetProperty("locationId").GetGuid());
        Assert.False(single.RootElement.TryGetProperty("point", out var p) && p.ValueKind != JsonValueKind.Null);

        var batch = await client.GetFromJsonAsync<JournalEntryWeatherBatch>($"/api/journal-entries/weather?ids={entryId}", Json);
        var item = Assert.Single(batch!.Items);
        Assert.Equal((WeatherStatus.NoNearbyPoint, WeatherPlaceMatch.NoneWithinRange, 50), (item.Status, item.PlaceMatch!.Value, item.MaxDistanceKm!.Value));
        Assert.Null(item.Point);
    }

    // ── Station catalogue (issue #657) ────────────────────────────────────────────────────────────

    /// <summary>AC 10, 12, 14: station metadata on the point and daily reads, and nowhere else.</summary>
    [Fact]
    public async Task Station_metadata_reaches_the_point_and_daily_reads_only()
    {
        var factory = Factory;
        using var client = factory.ClientFor(Admin);
        var point = await CreatePointAsync(client, "Stations");
        var place = await CreateLocationAsync(client, "Stations place");
        var day = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-2);
        var eventId = Guid.NewGuid();
        var entryId = Guid.NewGuid();
        using (var scope = factory.Services.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<OdysseyContext>();
            var now = DateTime.UtcNow;
            context.WeatherObservationStations.AddRange(
                new WeatherObservationStation { StationId = "SN657001", Name = "OSLO - BLINDERN", Municipality = "OSLO", Latitude = 59.942m, Longitude = 10.72m, AltitudeMeters = 94, FetchedAtUtc = now },
                new WeatherObservationStation { StationId = "SN657002" });
            context.WeatherStations.AddRange(
                new WeatherStation { WeatherPointId = point.WeatherPointId, Group = WeatherMeasureGroup.Temperature, StationId = "SN657001", Name = "OSLO - BLINDERN", DistanceKm = 3.4m, AltitudeMeters = 94, ResolvedAtUtc = now },
                new WeatherStation { WeatherPointId = point.WeatherPointId, Group = WeatherMeasureGroup.Precipitation, StationId = "SN657002", Name = "BLINDERN", DistanceKm = 3.4m, ResolvedAtUtc = now });
            context.WeatherDays.Add(new WeatherDay
            {
                WeatherPointId = point.WeatherPointId,
                LocalDate = day,
                ObservedMinTempC = 1,
                ObservedMaxTempC = 4,
                ObservedMeanTempC = 2,
                ObservedFetchedAtUtc = now,
                ObservedSiteVersion = 1,
                ObservedTemperatureStationId = "SN657001",
                ObservedPrecipitationStationId = "SN657002",
                UpdatedAtUtc = now,
            });
            context.CalendarEvents.Add(new CalendarEvent
            {
                CalendarEventId = eventId,
                CalendarId = Guid.NewGuid(),
                Title = "Walk",
                LocationId = place.LocationId,
                StartDateTime = day.ToDateTime(new TimeOnly(10, 0)),
                EndDateTime = day.ToDateTime(new TimeOnly(12, 0)),
            });
            context.JournalEntries.Add(new JournalEntry
            {
                JournalEntryId = entryId,
                ExternalUid = "stations-657",
                Title = "Then",
                Content = "…",
                EntryDate = day.ToDateTime(new TimeOnly(12, 0)),
                LocationId = place.LocationId,
            });
            await context.SaveChangesAsync();
        }

        using var read = JsonDocument.Parse(await client.GetStringAsync($"/api/weather/points/{point.WeatherPointId}"));
        var stations = read.RootElement.GetProperty("stations").EnumerateArray().ToList();
        var temperature = stations.Single(s => s.GetProperty("stationId").GetString() == "SN657001");
        Assert.Equal("SN657001", temperature.GetProperty("stationId").GetString());
        Assert.Equal("Oslo", temperature.GetProperty("municipality").GetString());
        Assert.Equal(59.942m, temperature.GetProperty("latitude").GetDecimal());
        Assert.Equal(10.72m, temperature.GetProperty("longitude").GetDecimal());
        Assert.Equal(94, temperature.GetProperty("altitudeMeters").GetInt32());
        var placeholder = stations.Single(s => s.GetProperty("stationId").GetString() == "SN657002");
        Assert.Equal(JsonValueKind.Null, placeholder.GetProperty("latitude").ValueKind);
        Assert.Equal(JsonValueKind.Null, placeholder.GetProperty("municipality").ValueKind);

        // A guest reads the stations' coordinates on the daily read, and still no point site.
        using var guest = factory.ClientFor(RolePermissions.GuestClaims);
        var path = $"/api/weather/daily?weatherPointId={point.WeatherPointId}&from={day:yyyy-MM-dd}&to={day:yyyy-MM-dd}";
        using var daily = JsonDocument.Parse(await guest.GetStringAsync(path));
        var dayStations = Assert.Single(daily.RootElement.GetProperty("observedDayStations").EnumerateArray().ToList());
        Assert.Equal("SN657001", dayStations.GetProperty("temperatureStationId").GetString());
        Assert.Equal(JsonValueKind.Null, dayStations.GetProperty("windStationId").ValueKind);
        var catalogue = daily.RootElement.GetProperty("observationStations").EnumerateArray().ToList();
        Assert.Equal(["SN657001", "SN657002"], catalogue.Select(s => s.GetProperty("stationId").GetString()));
        Assert.Equal(59.942m, catalogue[0].GetProperty("latitude").GetDecimal());
        Assert.Equal(94, catalogue[0].GetProperty("altitudeMeters").GetInt32());
        Assert.Equal(JsonValueKind.Number, catalogue[0].GetProperty("distanceKm").ValueKind);
        Assert.Equal(JsonValueKind.Null, catalogue[1].GetProperty("latitude").ValueKind);
        Assert.Equal(JsonValueKind.Null, catalogue[1].GetProperty("distanceKm").ValueKind);
        Assert.DoesNotContain("site", Names(daily.RootElement));

        // The shared summary shapes carry none of it.
        var from = DateTime.UtcNow;
        foreach (var other in new[]
        {
            $"/api/weather/current?weatherPointId={point.WeatherPointId}",
            $"/api/weather/hourly?weatherPointId={point.WeatherPointId}&fromUtc={from:yyyy-MM-ddTHH:mm:ssZ}&toUtc={from.AddHours(6):yyyy-MM-ddTHH:mm:ssZ}",
            $"/api/calendar-events/{eventId}/weather",
            $"/api/journal-entries/{entryId}/weather",
        })
        {
            using var body = JsonDocument.Parse(await client.GetStringAsync(other));
            var names = Names(body.RootElement);
            Assert.DoesNotContain(names, n => n is "observedDayStations" or "observationStations" || n.EndsWith("StationId", StringComparison.Ordinal));
        }
    }

    private static HashSet<string> Names(JsonElement element)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        Collect(element);
        return names;

        void Collect(JsonElement e)
        {
            if (e.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in e.EnumerateObject())
                {
                    names.Add(property.Name);
                    Collect(property.Value);
                }
            }
            else if (e.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in e.EnumerateArray())
                {
                    Collect(item);
                }
            }
        }
    }

    // ── Event and entry batches (issue #430) ──────────────────────────────────────────────────────

    [Theory]
    [InlineData("/api/calendar-events/weather?ids={0}", PermissionClaims.CalendarRead)]
    [InlineData("/api/journal-entries/weather?ids={0}", PermissionClaims.JournalRead)]
    public async Task Batch_reads_need_both_claims_and_reach_the_batch_action_not_the_record(string template, string moduleClaim)
    {
        using var weatherOnly = Factory.ClientFor([PermissionClaims.WeatherRead]);
        Assert.Equal(HttpStatusCode.Forbidden, (await weatherOnly.GetAsync(string.Format(template, Guid.NewGuid()))).StatusCode);

        using var moduleOnly = Factory.ClientFor([moduleClaim]);
        Assert.Equal(HttpStatusCode.Forbidden, (await moduleOnly.GetAsync(string.Format(template, Guid.NewGuid()))).StatusCode);

        using var both = Factory.ClientFor([moduleClaim, PermissionClaims.WeatherRead]);
        var response = await both.GetAsync(string.Format(template, Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(0, body.RootElement.GetProperty("items").GetArrayLength());
        Assert.True(body.RootElement.TryGetProperty("attribution", out _));
    }

    public static TheoryData<string> MalformedIds => new()
    {
        "",
        "?ids=",
        "?ids=not-a-guid-SECRET",
        "?ids={6f1c4a8e-0000-4000-8000-000000000001}",
        "?ids=6f1c4a8e000040008000000000000001",
        "?" + string.Join("&", Enumerable.Range(0, WeatherRules.BatchMaxIds + 1).Select(_ => $"ids={Guid.NewGuid()}")),
    };

    [Theory]
    [MemberData(nameof(MalformedIds))]
    public async Task A_malformed_ids_list_is_one_400_keyed_ids_that_echoes_nothing(string query)
    {
        var factory = Factory;

        var response = await factory.ClientFor([PermissionClaims.JournalRead, PermissionClaims.WeatherRead]).GetAsync($"/api/journal-entries/weather{query}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        using var body = JsonDocument.Parse(text);
        var errors = body.RootElement.GetProperty("errors").EnumerateObject().ToList();
        var error = Assert.Single(errors);
        Assert.Equal("ids", error.Name);
        Assert.Equal([WeatherRules.BatchIdsMessage], error.Value.EnumerateArray().Select(e => e.GetString()));
        Assert.DoesNotContain("SECRET", text);
        Assert.DoesNotContain("6f1c4a8e", text);
    }

    [Fact]
    public async Task Fifty_ids_and_two_spellings_of_one_id_are_accepted()
    {
        var factory = Factory;
        using var client = factory.ClientFor([PermissionClaims.CalendarRead, PermissionClaims.WeatherRead]);
        var fifty = string.Join("&", Enumerable.Range(0, WeatherRules.BatchMaxIds).Select(_ => $"ids={Guid.NewGuid()}"));
        var id = Guid.NewGuid();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/calendar-events/weather?{fifty}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(
            $"/api/calendar-events/weather?ids={id.ToString("D").ToLowerInvariant()}&ids={id.ToString("D").ToUpperInvariant()}")).StatusCode);
    }

    [Fact]
    public async Task The_four_event_and_entry_reads_send_private_no_store()
    {
        var factory = Factory;
        using var client = factory.ClientFor(Admin);
        var eventId = Guid.NewGuid();
        var entryId = Guid.NewGuid();
        using (var scope = factory.Services.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<OdysseyContext>();
            context.CalendarEvents.Add(new CalendarEvent
            {
                CalendarEventId = eventId,
                CalendarId = Guid.NewGuid(),
                Title = "Walk",
                StartDateTime = DateTime.UtcNow.AddDays(-3),
                EndDateTime = DateTime.UtcNow.AddDays(-3).AddHours(1),
            });
            context.JournalEntries.Add(new JournalEntry
            {
                JournalEntryId = entryId,
                ExternalUid = "e-cache",
                Title = "Today",
                Content = "…",
                EntryDate = DateTime.UtcNow.AddDays(-3),
            });
            await context.SaveChangesAsync();
        }

        foreach (var path in new[]
        {
            $"/api/calendar-events/{eventId}/weather", $"/api/journal-entries/{entryId}/weather",
            $"/api/calendar-events/weather?ids={eventId}", $"/api/journal-entries/weather?ids={entryId}",
        })
        {
            var response = await client.GetAsync(path);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            // HttpClient parses the header (and prints it back reordered), so assert its meaning: exactly
            // private + no-store, and no directive that would let any cache keep the response.
            var cache = response.Headers.CacheControl!;
            Assert.True(cache.Private && cache.NoStore);
            Assert.False(cache.Public || cache.NoCache || cache.MaxAge is not null || cache.SharedMaxAge is not null);
            Assert.Empty(cache.Extensions);
        }
    }

    [Fact]
    public async Task Batch_reads_have_their_own_budget_and_do_not_spend_the_single_reads()
    {
        await using var factory = new WeatherFactory(Admin, configuration: new Dictionary<string, string?>
        {
            ["RateLimiting:WeatherReadBatch:PermitLimit"] = "1",
            ["RateLimiting:WeatherReadBatch:WindowSeconds"] = "3600",
        });
        using var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/journal-entries/weather?ids={Guid.NewGuid()}")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await client.GetAsync($"/api/calendar-events/weather?ids={Guid.NewGuid()}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/weather/current")).StatusCode);
    }

    [Fact]
    public async Task The_shipped_batch_budget_is_twenty_a_minute_and_leaves_the_single_reads_alone()
    {
        // AC 18 with the shipped configuration — no override — so a changed default fails here.
        Assert.Equal((20, 60), (new WeatherReadBatchRateLimitOptions().PermitLimit, new WeatherReadBatchRateLimitOptions().WindowSeconds));
        await using var factory = new WeatherFactory(Admin); // a fresh host: this test spends a real rate-limit window
        using var client = factory.CreateClient();

        for (var i = 0; i < 20; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/journal-entries/weather?ids={Guid.NewGuid()}")).StatusCode);
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, (await client.GetAsync($"/api/calendar-events/weather?ids={Guid.NewGuid()}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/weather/current")).StatusCode);
    }

    [Fact]
    public async Task A_batch_answers_a_nearby_place_with_its_point_in_request_order()
    {
        var factory = Factory;
        using var client = factory.ClientFor(Admin);
        var point = await CreatePointAsync(client);
        var place = await CreateLocationAsync(client, "Storgata 1", latitude: 59.92m);
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        using (var scope = factory.Services.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<OdysseyContext>();
            foreach (var id in new[] { first, second })
            {
                context.JournalEntries.Add(new JournalEntry
                {
                    JournalEntryId = id,
                    ExternalUid = $"e-{id}",
                    Title = "Day",
                    Content = "…",
                    EntryDate = DateTime.UtcNow,
                    LocationId = place.LocationId,
                });
            }

            await context.SaveChangesAsync();
        }

        var batch = await client.GetFromJsonAsync<JournalEntryWeatherBatch>($"/api/journal-entries/weather?ids={second}&ids={first}", Json);

        Assert.Equal([second, first], batch!.Items.Select(i => i.JournalEntryId));
        Assert.All(batch.Items, i =>
        {
            Assert.Equal(WeatherResolvedFrom.Nearest, i.ResolvedFrom);
            Assert.Equal(point.WeatherPointId, i.Point!.WeatherPointId);
            Assert.Equal((place.LocationId, WeatherPlaceMatch.Nearest, 1), (i.Place!.LocationId, i.PlaceMatch!.Value, i.DistanceKm!.Value));
        });
    }

    // ── Rate limits ───────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Reads_are_limited_per_user()
    {
        await using var factory = new WeatherFactory(Reader, configuration: new Dictionary<string, string?>
        {
            ["RateLimiting:WeatherRead:PermitLimit"] = "2",
            ["RateLimiting:WeatherRead:WindowSeconds"] = "3600",
        });
        using var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/weather/current")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/weather/points/options")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await client.GetAsync("/api/weather/preferences")).StatusCode);
    }

    [Fact]
    public async Task Refresh_purge_and_delete_share_one_admin_budget()
    {
        await using var factory = new WeatherFactory(Admin, configuration: new Dictionary<string, string?>
        {
            ["RateLimiting:WeatherRefresh:PermitLimit"] = "2",
            ["RateLimiting:WeatherRefresh:WindowSeconds"] = "3600",
        });
        using var client = factory.CreateClient();
        var point = await CreatePointAsync(client, tracked: true);

        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync($"/api/weather/points/{point.WeatherPointId}/refresh", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/weather/points/{point.WeatherPointId}/history")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await client.DeleteAsync($"/api/weather/points/{point.WeatherPointId}")).StatusCode);
    }

    // ── Scheduler ─────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_scheduler_fetches_only_the_first_places_within_the_cap()
    {
        var factory = Factory;
        using var client = factory.ClientFor(Admin);
        foreach (var name in new[] { "One", "Two", "Three" })
        {
            await CreatePointAsync(client, name, tracked: true);
        }

        // Lowered below the three already scheduled: only the first two by enable order refresh.
        await factory.SetSystemSettingAsync(SystemSettingsKeys.WeatherMaxTrackedPoints, "2");
        Evict(factory);
        await Scheduler(factory).RunOnceAsync(CancellationToken.None);

        Assert.Equal(2, factory.Forecasts.Calls);
        var rows = (await client.GetFromJsonAsync<PagedResult<ExistingWeatherPoint>>("/api/weather/points", Json))!.Items;
        Assert.Equal(["Three"], rows.Where(r => r.TrackingSuspended).Select(r => r.Name));
    }

    [Fact]
    public async Task The_scheduler_sends_nothing_without_a_contact()
    {
        var factory = Factory;
        using var client = factory.ClientFor(Admin);
        await CreatePointAsync(client, tracked: true);
        await factory.SetSystemSettingAsync(SystemSettingsKeys.WeatherUserAgentContact, "");
        Evict(factory);

        await Scheduler(factory).RunOnceAsync(CancellationToken.None);

        Assert.Equal(0, factory.Forecasts.Calls);
    }

    [Fact]
    public async Task The_scheduler_makes_no_frost_request_while_the_secret_is_not_set()
    {
        var factory = Factory;
        using var client = factory.ClientFor(Admin);
        await CreatePointAsync(client, tracked: false);

        await Scheduler(factory).RunOnceAsync(CancellationToken.None);

        Assert.Equal(0, factory.Observations.Calls);
        Assert.Equal(0, factory.Forecasts.Calls);
    }

    /// <summary>A row written directly bypasses the save path's eviction; the lookup caches for 30 s.</summary>
    private static void Evict(WeatherFactory factory) =>
        factory.Services.GetRequiredService<Microsoft.Extensions.Caching.Memory.IMemoryCache>()
            .Remove(Odyssey.Core.SystemSettings.WeatherSettingsLookup.CacheKey);

    private static WeatherScheduleJob Scheduler(WeatherFactory factory) => new(
        factory.Services.GetRequiredService<IServiceScopeFactory>(),
        TimeProvider.System,
        Microsoft.Extensions.Logging.Abstractions.NullLogger<WeatherScheduleJob>.Instance);

    // ── Settings lookup ───────────────────────────────────────────────────────────────────────────

    public static TheoryData<string, string, string?, int, int> LookupRows => new()
    {
        // contact, interval, default → expected interval, expected cap
        { "ops@example.org", "120", null, 120, 5 },
        { "ops@example.org", "9999", null, 1440, 5 },
        { "ops@example.org", "not-a-number", null, 1440, 5 },
    };

    [Theory]
    [MemberData(nameof(LookupRows))]
    public async Task The_lookup_clamps_and_degrades_the_interval_toward_fewer_requests(
        string contact, string interval, string? unused, int expectedInterval, int expectedCap)
    {
        var factory = Factory;
        await factory.SetSystemSettingAsync(SystemSettingsKeys.WeatherUserAgentContact, contact);
        await factory.SetSystemSettingAsync(SystemSettingsKeys.WeatherRefreshIntervalMinutes, interval);
        Evict(factory);

        using var scope = factory.Services.CreateScope();
        var settings = await scope.ServiceProvider.GetRequiredService<IWeatherSettingsLookup>().GetAsync();

        Assert.Equal(expectedInterval, settings.RefreshIntervalMinutes);
        Assert.Equal(expectedCap, settings.MaxTrackedPoints);
        Assert.Equal(interval == "not-a-number", settings.IsDegraded);
        Assert.Null(unused);
    }

    [Theory]
    [InlineData("ops@example.org\r\nX-Injected: 1")]
    [InlineData("http://example.org")]
    [InlineData("not an address")]
    public async Task A_stored_contact_the_rule_rejects_reads_as_not_configured(string stored)
    {
        var factory = Factory;
        await factory.SetSystemSettingAsync(SystemSettingsKeys.WeatherUserAgentContact, stored);
        Evict(factory);

        using var scope = factory.Services.CreateScope();
        var settings = await scope.ServiceProvider.GetRequiredService<IWeatherSettingsLookup>().GetAsync();

        Assert.Null(settings.Contact);
        Assert.False(settings.IsConfigured);
        Assert.True(settings.IsDegraded);
    }

    [Fact]
    public async Task An_unparseable_household_default_is_none_and_degraded()
    {
        var factory = Factory;
        factory.ClientFor(Reader).Dispose();
        await factory.SetSystemSettingAsync(SystemSettingsKeys.WeatherDefaultPointId, "not-a-guid");
        Evict(factory);

        using var scope = factory.Services.CreateScope();
        var settings = await scope.ServiceProvider.GetRequiredService<IWeatherSettingsLookup>().GetAsync();

        Assert.Null(settings.HouseholdDefaultPointId);
        Assert.True(settings.IsDegraded);
    }

    // ── Hours of one day (issue #414) ─────────────────────────────────────────────────────────────

    /// <summary>The point's today as the SERVER computes it, so a run that straddles Oslo midnight cannot disagree with it.</summary>
    private static async Task<DateOnly> PointTodayAsync(HttpClient client, Guid pointId)
    {
        // The UTC date is the point's today or one day either side; the day block's isToday says which.
        var utc = DateOnly.FromDateTime(DateTime.UtcNow);
        foreach (var candidate in new[] { utc, utc.AddDays(1), utc.AddDays(-1) })
        {
            var response = await client.GetFromJsonAsync<WeatherHourlyResponse>(
                $"/api/weather/hourly?weatherPointId={pointId}&date={candidate:yyyy-MM-dd}", Json);
            if (response!.Day!.IsToday)
            {
                return candidate;
            }
        }

        throw new InvalidOperationException("No date within a day of UTC is the point's today.");
    }

    [Theory]
    [InlineData("/api/weather/hourly?date=2026-10-23&fromUtc=2026-10-23T00:00:00Z", "date")]
    [InlineData("/api/weather/hourly", "fromUtc")]
    [InlineData("/api/weather/hourly?fromUtc=2026-10-23T00:00:00Z", "toUtc")]
    [InlineData("/api/weather/hourly?date=2026-13-40", "date")]
    [InlineData("/api/weather/hourly?date=2026-1-5", "date")]
    [InlineData("/api/weather/hourly?date=05.11.2026", "date")]
    [InlineData("/api/weather/hourly?date=2026-11-05%0A", "date")]
    [InlineData("/api/weather/hourly?date=%EF%BC%92%EF%BC%90%EF%BC%92%EF%BC%96-%EF%BC%91%EF%BC%91-%EF%BC%90%EF%BC%95", "date")]
    public async Task A_malformed_hourly_query_is_400_keyed_on_the_field_at_fault(string path, string key)
    {
        var factory = Factory;
        var response = await factory.ClientFor(Reader).GetAsync(path);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>();
        Assert.Contains(problem!.Errors.Keys, k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Day_mode_returns_the_point_local_day_with_local_times_and_nothing_of_the_site()
    {
        var factory = Factory;
        using var client = factory.ClientFor(Admin);
        var point = await CreatePointAsync(client);
        var tomorrow = (await PointTodayAsync(client, point.WeatherPointId)).AddDays(1);

        using var raw = JsonDocument.Parse(await client.GetStringAsync(
            $"/api/weather/hourly?weatherPointId={point.WeatherPointId}&date={tomorrow:yyyy-MM-dd}"));
        var root = raw.RootElement;

        Assert.Equal("Ok", root.GetProperty("status").GetString());
        var day = root.GetProperty("day");
        Assert.Equal(tomorrow.ToString("yyyy-MM-dd"), day.GetProperty("date").GetString());
        Assert.False(day.GetProperty("isToday").GetBoolean());
        var fromUtc = day.GetProperty("fromUtc").GetDateTime().ToUniversalTime();
        var toUtc = day.GetProperty("toUtc").GetDateTime().ToUniversalTime();
        Assert.Equal((decimal)(toUtc - fromUtc).TotalHours, day.GetProperty("lengthHours").GetDecimal());

        var steps = root.GetProperty("steps").EnumerateArray().ToList();
        Assert.NotEmpty(steps);
        DateTimeOffset? previousEnd = null;
        foreach (var step in steps)
        {
            var start = step.GetProperty("localStart").GetDateTimeOffset();
            var end = step.GetProperty("localEnd").GetDateTimeOffset();
            Assert.Equal(step.GetProperty("timeUtc").GetDateTime().ToUniversalTime(), start.UtcDateTime);
            Assert.True(end.UtcDateTime > fromUtc && start.UtcDateTime < toUtc);
            Assert.True(previousEnd is null || start >= previousEnd);
            previousEnd = end;
        }

        // The point's clock travels as an offset, never as a zone id or a position (#414 §7.3).
        var text = root.GetRawText();
        foreach (var hidden in new[] { "timeZoneId", "latitude", "longitude", "altitudeMeters", "siteVersion" })
        {
            Assert.DoesNotContain($"\"{hidden}\"", text, StringComparison.OrdinalIgnoreCase);
        }

        Assert.DoesNotContain("Europe/Oslo", text, StringComparison.Ordinal);
        Assert.DoesNotContain("59.91", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Day_mode_outside_the_window_is_OutOfRange_with_no_bounds_and_never_fetches()
    {
        var factory = Factory;
        using var client = factory.ClientFor(Admin);
        var point = await CreatePointAsync(client);
        var today = await PointTodayAsync(client, point.WeatherPointId);
        var callsBefore = factory.Forecasts.Calls;

        foreach (var date in new[] { today.AddDays(-1), today.AddDays(WeatherRules.DayModeMaxDaysAhead + 1), DateOnly.MinValue, DateOnly.MaxValue })
        {
            var response = await client.GetFromJsonAsync<WeatherHourlyResponse>(
                $"/api/weather/hourly?weatherPointId={point.WeatherPointId}&date={date:yyyy-MM-dd}", Json);
            Assert.Equal(WeatherStatus.OutOfRange, response!.Status);
            Assert.Equal(date, response.Day!.Date);
            Assert.Null(response.Day.FromUtc);
            Assert.Null(response.Day.LengthHours);
            Assert.Empty(response.Steps);
        }

        Assert.Equal(callsBefore, factory.Forecasts.Calls);

        var last = await client.GetFromJsonAsync<WeatherHourlyResponse>(
            $"/api/weather/hourly?weatherPointId={point.WeatherPointId}&date={today.AddDays(WeatherRules.DayModeMaxDaysAhead):yyyy-MM-dd}", Json);
        Assert.NotEqual(WeatherStatus.OutOfRange, last!.Status);
    }

    [Fact]
    public async Task Every_other_weather_read_keeps_its_wire_shape()
    {
        var factory = Factory;
        using var client = factory.ClientFor(Admin);
        var point = await CreatePointAsync(client);
        var place = await CreateLocationAsync(client, "Storgata 1", latitude: 59.92m);
        var from = DateTime.UtcNow;

        var start = from.AddHours(1);
        var eventId = Guid.NewGuid();
        var entryId = Guid.NewGuid();
        using (var scope = factory.Services.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<OdysseyContext>();
            context.CalendarEvents.Add(new CalendarEvent
            {
                CalendarEventId = eventId,
                CalendarId = Guid.NewGuid(),
                Title = "Walk",
                LocationId = place.LocationId,
                StartDateTime = start,
                EndDateTime = start.AddHours(2),
            });
            context.JournalEntries.Add(new JournalEntry
            {
                JournalEntryId = entryId,
                ExternalUid = "e1",
                Title = "Today",
                Content = "…",
                EntryDate = from,
                LocationId = place.LocationId,
            });
            await context.SaveChangesAsync();
        }

        var range = await client.GetStringAsync(
            $"/api/weather/hourly?weatherPointId={point.WeatherPointId}&fromUtc={from:yyyy-MM-ddTHH:mm:ssZ}&toUtc={from.AddHours(6):yyyy-MM-ddTHH:mm:ssZ}");
        using (var doc = JsonDocument.Parse(range))
        {
            Assert.False(doc.RootElement.TryGetProperty("day", out _));
            Assert.NotEmpty(doc.RootElement.GetProperty("steps").EnumerateArray());
        }

        // (body, carries steps): the journal-entry read carries a day summary and no step, so for it the absence of the
        // local times is trivially true; for the others it is a fact about a real step.
        foreach (var (body, carriesSteps) in new[]
        {
            (range, true),
            (await client.GetStringAsync($"/api/weather/current?weatherPointId={point.WeatherPointId}"), true),
            (await client.GetStringAsync($"/api/calendar-events/{eventId}/weather"), true),
            (await client.GetStringAsync($"/api/journal-entries/{entryId}/weather"), false),
        })
        {
            if (carriesSteps)
            {
                Assert.Contains("\"timeUtc\"", body, StringComparison.Ordinal);
            }

            Assert.DoesNotContain("\"localStart\"", body, StringComparison.Ordinal);
            Assert.DoesNotContain("\"localEnd\"", body, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Day_mode_shares_the_weather_read_limit()
    {
        await using var factory = new WeatherFactory(Reader, configuration: new Dictionary<string, string?>
        {
            ["RateLimiting:WeatherRead:PermitLimit"] = "1",
            ["RateLimiting:WeatherRead:WindowSeconds"] = "3600",
        });
        using var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/weather/hourly?date=2026-10-23")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await client.GetAsync("/api/weather/hourly?date=2026-10-24")).StatusCode);
    }

    [Fact]
    public async Task The_openapi_document_lists_the_hourly_parameters_and_requires_none()
    {
        await using var factory = new WeatherFactory(Reader, configuration: new Dictionary<string, string?> { ["ApiDocs:Enabled"] = "true", ["ApiDocs:RequireLogin"] = "false" });
        using var document = JsonDocument.Parse(await factory.CreateClient().GetStringAsync("/openapi/v1.json"));

        var parameters = document.RootElement.GetProperty("paths").GetProperty("/api/weather/hourly").GetProperty("get")
            .GetProperty("parameters").EnumerateArray().ToList();
        Assert.Equal(["date", "fromutc", "toutc", "weatherpointid"],
            parameters.Select(p => p.GetProperty("name").GetString()!.ToLowerInvariant()).Order(StringComparer.Ordinal).ToList());
        Assert.All(parameters, p => Assert.False(p.TryGetProperty("required", out var required) && required.GetBoolean()));
    }

    // ── History windows (issue #436) ───────────────────────────────────────────────────────────────

    private static WeatherHistoryWindowDto Window(string from, string? to = null) =>
        new() { From = DateOnly.Parse(from), To = to is null ? null : DateOnly.Parse(to) };

    [Fact]
    public async Task Windows_round_trip_with_a_status_and_the_list_carries_only_the_summary()
    {
        var factory = Factory;
        using var client = factory.ClientFor(Admin);
        var request = NewPoint();
        request.HistoryWindows = [Window("2026-06-10", "2026-06-17"), Window("2025-07-01", "2025-07-07")];
        var created = await client.PostAsJsonAsync("/api/weather/points", request);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var point = (await created.Content.ReadFromJsonAsync<ExistingWeatherPoint>(Json))!;

        var single = (await client.GetFromJsonAsync<ExistingWeatherPoint>($"/api/weather/points/{point.WeatherPointId}", Json))!;
        Assert.Equal([new DateOnly(2025, 7, 1), new DateOnly(2026, 6, 10)], single.HistoryWindows!.Select(w => w.From));
        Assert.All(single.HistoryWindows!, w => Assert.True(Enum.IsDefined(w.Status)));

        var list = await client.GetStringAsync("/api/weather/points");
        Assert.DoesNotContain("\"historyWindows\"", list, StringComparison.Ordinal);
        Assert.Contains("\"historyWindowSummary\"", list, StringComparison.Ordinal);
        Assert.Contains("\"count\":2", list, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Put_without_windows_keeps_them_and_with_an_array_replaces_them()
    {
        var factory = Factory;
        using var client = factory.ClientFor(Admin);
        var request = NewPoint();
        request.HistoryWindows = [Window("2026-06-10", "2026-06-17")];
        var point = (await (await client.PostAsJsonAsync("/api/weather/points", request)).Content.ReadFromJsonAsync<ExistingWeatherPoint>(Json))!;

        var keep = await client.PutAsJsonAsync($"/api/weather/points/{point.WeatherPointId}", Update(point));
        Assert.Equal(HttpStatusCode.OK, keep.StatusCode);
        var kept = (await keep.Content.ReadFromJsonAsync<WeatherPointUpdateResult>(Json))!.Point;
        Assert.Equal(new DateOnly(2026, 6, 10), Assert.Single(kept.HistoryWindows!).From);

        var replace = Update(kept);
        replace.HistoryWindows = [Window("2026-08-01", "2026-08-07"), Window("2026-09-01")];
        var replaced = (await (await client.PutAsJsonAsync($"/api/weather/points/{point.WeatherPointId}", replace)).Content.ReadFromJsonAsync<WeatherPointUpdateResult>(Json))!.Point;
        Assert.Equal([new DateOnly(2026, 8, 1), new DateOnly(2026, 9, 1)], replaced.HistoryWindows!.Select(w => w.From));
    }

    private static string PointBody(string windowsJson) =>
        $$"""{"name":"Oslo","latitude":59.9,"longitude":10.7,"timeZoneId":"Europe/Oslo","forecastEnabled":true,"historyEnabled":true,"isTracked":false,"historyWindows":{{windowsJson}}}""";

    private static StringContent JsonBody(string json) => new(json, System.Text.Encoding.UTF8, "application/json");

    /// <summary>The server's today (UTC, as <c>WeatherPointValidation</c> takes it) plus a number of days.</summary>
    private static string ServerToday(int plusDays) => DateOnly.FromDateTime(DateTime.UtcNow).AddDays(plusDays).ToString("yyyy-MM-dd");

    /// <summary>
    /// Stands for "today + 731" in <see cref="InvalidWindowSets"/>, filled in when the request is sent. xUnit enumerates
    /// member data at discovery, so a date computed there could be a day stale by the time the test runs across UTC
    /// midnight — and one day is exactly what separates the refused 731st day from the accepted 730th.
    /// </summary>
    private const string FirstRefusedDay = "@today+731";

    // AC 6: each case names the ONE key it must produce, and the test compares the whole key set, so a stray second key
    // (a per-element attribute error, a duplicate under another casing) fails as surely as a missing one.
    public static TheoryData<string, string> InvalidWindowSets => new()
    {
        { """[{"from":"2026-06-10","to":"2026-06-17"},{"from":"2026-06-17","to":"2026-06-20"}]""", "HistoryWindows[1]" },
        { """[{"from":"2025-01-01"},{"from":"2026-06-10","to":"2026-06-17"}]""", "HistoryWindows[0]" },
        { """[{"from":"2025-01-01"},{"from":"2026-01-01"}]""", "HistoryWindows[0]" },
        { """[{"from":"2026-06-10","to":"2026-06-09"}]""", "HistoryWindows[0].To" },
        { """[{"from":"1949-12-31","to":"2026-06-09"}]""", "HistoryWindows[0].From" },
        { $$"""[{"from":"{{FirstRefusedDay}}"}]""", "HistoryWindows[0].From" },
        { $$"""[{"from":"2026-06-10","to":"{{FirstRefusedDay}}"}]""", "HistoryWindows[0].To" },
        { """[{"to":"2026-06-09"}]""", "HistoryWindows[0].From" },
        { """[]""", "HistoryWindows" },
    };

    [Theory]
    [MemberData(nameof(InvalidWindowSets))]
    public async Task An_invalid_window_set_is_a_400_keyed_on_exactly_the_member_path(string windowsJson, string key)
    {
        var factory = Factory;
        using var client = factory.ClientFor(Admin);

        // The server reads its clock during the request, so equal UTC dates on both sides of it mean the server's today
        // is the one the body was built from; a request that straddled midnight proves nothing and is sent again.
        HttpResponseMessage response;
        DateOnly before;
        do
        {
            before = DateOnly.FromDateTime(DateTime.UtcNow);
            var body = windowsJson.Replace(FirstRefusedDay, before.AddDays(731).ToString("yyyy-MM-dd"), StringComparison.Ordinal);
            response = await client.PostAsync("/api/weather/points", JsonBody(PointBody(body)));
        }
        while (DateOnly.FromDateTime(DateTime.UtcNow) != before);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = (await response.Content.ReadFromJsonAsync<ValidationProblemDetails>())!;
        Assert.Equal([key], problem.Errors.Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task The_last_allowed_day_and_adjacent_windows_are_accepted()
    {
        var factory = Factory;
        using var client = factory.ClientFor(Admin);

        var response = await client.PostAsync("/api/weather/points", JsonBody(PointBody(
            $$"""[{"from":"2026-06-10","to":"2026-06-17"},{"from":"2026-06-18","to":"2026-06-20"},{"from":"{{ServerToday(730)}}"}]""")));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task An_impossibly_large_set_is_one_list_error_with_no_per_element_errors()
    {
        // AC 24: the spec's shape — 700 000 empty elements, under the 4 MB write limit, far above D. Every element is
        // individually invalid (no From), so any per-element work would surface as a per-element key. No wall-clock
        // bound in the fast tier: the single key is the proof that nothing ran per element.
        var factory = Factory;
        using var client = factory.ClientFor(Admin);
        const int count = 700_000;
        Assert.True(count > WeatherHistoryWindowRules.MaxValidCount(DateOnly.FromDateTime(DateTime.UtcNow)));
        var impossible = PointBody($"[{string.Join(",", Enumerable.Repeat("{}", count))}]");
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(impossible) < 4 * 1024 * 1024);

        var refused = await client.PostAsync("/api/weather/points", JsonBody(impossible));

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        var problem = (await refused.Content.ReadFromJsonAsync<ValidationProblemDetails>())!;
        var error = Assert.Single(problem.Errors);
        Assert.Equal("HistoryWindows", error.Key);
        Assert.Equal("There are more history windows than there are days they could cover.", Assert.Single(error.Value));
    }

    [Fact]
    public async Task An_unknown_member_on_a_window_element_is_ignored_and_sets_no_id()
    {
        // AC 14 / §7.4: unknown members are ignored by the binder; a window id is always server-generated.
        var factory = Factory;
        using var client = factory.ClientFor(Admin);
        var forged = Guid.NewGuid();
        var response = await client.PostAsync("/api/weather/points", JsonBody(PointBody(
            $$"""[{"from":"2026-06-10","to":"2026-06-17","id":"{{forged}}","weatherPointHistoryWindowId":"{{forged}}","weatherPointId":"{{forged}}","status":"Complete","extra":[1,"x"]}]""")));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var point = (await response.Content.ReadFromJsonAsync<ExistingWeatherPoint>(Json))!;
        using (var scope = factory.Services.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<OdysseyContext>();
            var stored = await context.WeatherPointHistoryWindows.AsNoTracking().SingleAsync();
            Assert.NotEqual(forged, stored.WeatherPointHistoryWindowId);
            Assert.NotEqual(Guid.Empty, stored.WeatherPointHistoryWindowId);
            Assert.Equal(point.WeatherPointId, stored.WeatherPointId);
            Assert.Equal((new DateOnly(2026, 6, 10), (DateOnly?)new DateOnly(2026, 6, 17)), (stored.FromDate, stored.ToDate));
        }

        var single = await client.GetStringAsync($"/api/weather/points/{point.WeatherPointId}");
        Assert.DoesNotContain(forged.ToString(), single, StringComparison.OrdinalIgnoreCase);

        // Nothing on the element could capture them: no [JsonExtensionData] bag, no id member.
        Assert.DoesNotContain(typeof(WeatherHistoryWindowDto).GetProperties(), p =>
            p.IsDefined(typeof(System.Text.Json.Serialization.JsonExtensionDataAttribute), true)
            || p.Name.Contains("Id", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_oversized_body_maps_to_a_generic_413()
    {
        // The in-process host cannot enforce [RequestSizeLimit] (and the Testing environment refuses to run on Kestrel),
        // so the transport half is Odyssey.E2ETests.Api's; this pins the handler half: status 413 only, no exception text.
        var context = new Microsoft.AspNetCore.Http.DefaultHttpContext
        {
            RequestServices = new ServiceCollection().AddLogging().BuildServiceProvider(),
            Response = { Body = new MemoryStream() },
        };
        context.Features.Set<Microsoft.AspNetCore.Diagnostics.IExceptionHandlerFeature>(new Microsoft.AspNetCore.Diagnostics.ExceptionHandlerFeature
        {
            Error = new Microsoft.AspNetCore.Http.BadHttpRequestException("Request body too large. The max request body size is 4194304 bytes.", 413),
        });

        await Odyssey.Api.GlobalExceptionHandler.HandleAsync(context);

        Assert.Equal(StatusCodes.Status413PayloadTooLarge, context.Response.StatusCode);
        context.Response.Body.Position = 0;
        var body = await new StreamReader(context.Response.Body).ReadToEndAsync();
        Assert.DoesNotContain("4194304", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Both_point_writes_carry_the_4_mb_limit()
    {
        // Read off the routed endpoints' metadata — the public IRequestSizeLimitMetadata surface the request-size
        // middleware consults — rather than the attribute's private field.
        var factory = Factory;
        using var client = factory.ClientFor(Admin);
        var endpoints = factory.Services.GetServices<Microsoft.AspNetCore.Routing.EndpointDataSource>()
            .SelectMany(source => source.Endpoints).ToList();

        foreach (var name in new[] { "PostWeatherPoint", "PutWeatherPoint" })
        {
            var endpoint = Assert.Single(endpoints,
                e => e.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.IRouteNameMetadata>()?.RouteName == name);
            var limit = endpoint.Metadata.GetMetadata<Microsoft.AspNetCore.Http.Metadata.IRequestSizeLimitMetadata>();
            Assert.Equal(4L * 1024 * 1024, limit?.MaxRequestBodySize);
        }
    }

    [Fact]
    public async Task A_window_only_edit_with_a_stale_token_is_a_409_and_changes_nothing()
    {
        var factory = Factory;
        using var client = factory.ClientFor(Admin);
        var request = NewPoint();
        request.HistoryWindows = [Window("2026-06-10", "2026-06-17")];
        var point = (await (await client.PostAsJsonAsync("/api/weather/points", request)).Content.ReadFromJsonAsync<ExistingWeatherPoint>(Json))!;
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync($"/api/weather/points/{point.WeatherPointId}", Update(point))).StatusCode);

        var stale = Update(point);
        stale.HistoryWindows = [Window("2026-07-01", "2026-07-07")];
        Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync($"/api/weather/points/{point.WeatherPointId}", stale)).StatusCode);

        var after = (await client.GetFromJsonAsync<ExistingWeatherPoint>($"/api/weather/points/{point.WeatherPointId}", Json))!;
        Assert.Equal(new DateOnly(2026, 6, 10), Assert.Single(after.HistoryWindows!).From);
    }

    /// <summary>
    /// A windowed point with measured days stored inside its trip, a place near it, and a calendar event and a
    /// journal entry on a trip day at that place — so every <c>weather.read</c> surface (AC 9a) answers for this point
    /// with real data rather than vacuously.
    /// </summary>
    private static async Task<(ExistingWeatherPoint Point, string[] Paths)> WindowedPointWithEveryReadAsync(WeatherFactory factory, HttpClient client)
    {
        var request = NewPoint();
        request.HistoryWindows = [Window("2026-06-10", "2026-06-17"), Window("2025-07-01", "2025-07-07")];
        var point = (await (await client.PostAsJsonAsync("/api/weather/points", request)).Content.ReadFromJsonAsync<ExistingWeatherPoint>(Json))!;
        var place = await CreateLocationAsync(client, "Storgata 1", latitude: 59.92m);

        var eventId = Guid.NewGuid();
        var entryId = Guid.NewGuid();
        var tripDay = new DateTime(2026, 6, 12, 10, 0, 0, DateTimeKind.Utc);
        using (var scope = factory.Services.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<OdysseyContext>();
            for (var day = new DateOnly(2026, 6, 10); day <= new DateOnly(2026, 6, 17); day = day.AddDays(1))
            {
                context.WeatherDays.Add(new WeatherDay
                {
                    WeatherPointId = point.WeatherPointId,
                    LocalDate = day,
                    ObservedMinTempC = 9.5m,
                    ObservedMaxTempC = 18.5m,
                    ObservedMeanTempC = 14m,
                    ObservedPrecipitationMm = 1.2m,
                    ObservedFetchedAtUtc = new DateTime(2026, 6, 20, 7, 0, 0, DateTimeKind.Utc),
                    ObservedSiteVersion = 1,
                    UpdatedAtUtc = new DateTime(2026, 6, 20, 7, 0, 0, DateTimeKind.Utc),
                });
            }

            context.CalendarEvents.Add(new CalendarEvent
            {
                CalendarEventId = eventId,
                CalendarId = Guid.NewGuid(),
                Title = "Hike",
                LocationId = place.LocationId,
                StartDateTime = tripDay,
                EndDateTime = tripDay.AddHours(3),
            });
            context.JournalEntries.Add(new JournalEntry
            {
                JournalEntryId = entryId,
                ExternalUid = "trip",
                Title = "Trip",
                Content = "…",
                EntryDate = tripDay,
                LocationId = place.LocationId,
            });
            await context.SaveChangesAsync();
        }

        var now = DateTime.UtcNow;
        var hourFrom = new DateTime(now.Year, now.Month, now.Day, now.Hour, 0, 0, DateTimeKind.Utc);
        var pointToday = await PointTodayAsync(client, point.WeatherPointId);
        var id = point.WeatherPointId;
        return (point,
        [
            "/api/weather/points/options",
            $"/api/weather/current?weatherPointId={id}",
            $"/api/weather/hourly?weatherPointId={id}&fromUtc={hourFrom:yyyy-MM-ddTHH:mm:ssZ}&toUtc={hourFrom.AddHours(6):yyyy-MM-ddTHH:mm:ssZ}",
            $"/api/weather/hourly?weatherPointId={id}&date={pointToday.AddDays(1):yyyy-MM-dd}",
            // The daily read carries the history bounds (WeatherDailyResponse.History), the "history bounds" of AC 9a.
            $"/api/weather/daily?weatherPointId={id}&from=2026-06-01&to=2026-06-30",
            $"/api/calendar-events/{eventId}/weather",
            $"/api/journal-entries/{entryId}/weather",
        ]);
    }

    /// <summary>Every member name a window, its summary or its status travels under, plus the status values.</summary>
    private static readonly string[] WindowVocabulary =
    [
        "historyWindow", "coveredDays", "fetchableDays", "earliestFrom", "latestTo", "hasOpenEnd",
        "\"Upcoming\"", "\"Collecting\"", "\"Backfilling\"", "\"Complete\"", "\"Unavailable\"",
    ];

    [Fact]
    public async Task Weather_read_surfaces_carry_no_window_data()
    {
        var factory = Factory;
        using var client = factory.ClientFor(Admin);
        var (point, paths) = await WindowedPointWithEveryReadAsync(factory, client);

        foreach (var path in paths)
        {
            var response = await client.GetAsync(path);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await response.Content.ReadAsStringAsync();
            foreach (var word in WindowVocabulary)
            {
                Assert.DoesNotContain(word, body, StringComparison.OrdinalIgnoreCase);
            }
        }

        // Not vacuous: the bounds read answers with the stored trip days, and the event/entry reads resolve this point.
        using var daily = JsonDocument.Parse(await client.GetStringAsync(paths[4]));
        var history = daily.RootElement.GetProperty("history");
        Assert.Equal("2026-06-10", history.GetProperty("measuredFrom").GetString());
        Assert.Equal("2026-06-17", history.GetProperty("measuredThrough").GetString());
        Assert.Equal(8, daily.RootElement.GetProperty("days").GetArrayLength());
        foreach (var path in paths[5..])
        {
            using var doc = JsonDocument.Parse(await client.GetStringAsync(path));
            Assert.Equal(point.WeatherPointId, doc.RootElement.GetProperty("point").GetProperty("weatherPointId").GetGuid());
        }
    }

    [Fact]
    public async Task Weather_read_responses_are_byte_identical_when_only_the_windows_change()
    {
        // AC 9b: same stored data, different windows → the same bytes on every weather.read surface, so the accepted
        // exposure (§7.3: the measured days themselves) is exactly what is described and no wider.
        var factory = Factory;
        using var client = factory.ClientFor(Admin);
        var (point, paths) = await WindowedPointWithEveryReadAsync(factory, client);

        async Task<List<string>> ReadAllAsync()
        {
            var bodies = new List<string>();
            foreach (var path in paths)
            {
                var response = await client.GetAsync(path);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                bodies.Add(await response.Content.ReadAsStringAsync());
            }

            return bodies;
        }

        // A first pass settles the on-demand forecast fetch, so the comparison is about windows and nothing else.
        await ReadAllAsync();
        var before = await ReadAllAsync();

        var current = (await client.GetFromJsonAsync<ExistingWeatherPoint>($"/api/weather/points/{point.WeatherPointId}", Json))!;
        var edit = Update(current);
        edit.HistoryWindows = [Window("2024-03-01", "2024-03-05"), Window("2026-06-12", "2026-06-13"), Window("2026-09-01")];
        var edited = await client.PutAsJsonAsync($"/api/weather/points/{point.WeatherPointId}", edit);
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        var changed = (await edited.Content.ReadFromJsonAsync<WeatherPointUpdateResult>(Json))!.Point;
        Assert.Equal(3, changed.HistoryWindowSummary.Count);
        Assert.NotEqual(current.SettingsVersion, changed.SettingsVersion);

        var after = await ReadAllAsync();

        for (var i = 0; i < paths.Length; i++)
        {
            Assert.True(before[i] == after[i], $"{paths[i]} changed when only the windows did:\n{before[i]}\n---\n{after[i]}");
        }
    }

    // ── History (issue #710) ─────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("from=2026-01-01&to=2026-01-02", "resolution")]
    [InlineData("from=2026-01-01&to=2026-01-02&resolution=Fortnight", "resolution")]
    [InlineData("from=2026-01-01&to=2026-01-02&resolution=99", "resolution")]
    [InlineData("from=2026-01-01&to=2026-01-02&resolution=3", "resolution")]
    [InlineData("from=2026-01-01&to=2026-01-02&resolution=Day,Week", "resolution")]
    [InlineData("from=2026-01-01&to=2026-01-02&resolution=Day,Month", "resolution")]
    [InlineData("from=2026-03-05&to=2026-03-01&resolution=Day", "to")]
    [InlineData("to=2026-03-01&resolution=Day", "from")]
    [InlineData("from=2026-03-01&resolution=Day", "to")]
    [InlineData("from=2026-13-01&to=2026-03-01&resolution=Day", "from")]
    public async Task History_names_the_rejected_field(string query, string field)
    {
        var response = await Factory.ClientFor(Reader).GetAsync($"/api/weather/history?{query}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>();
        Assert.Contains(field, problem!.Errors.Keys, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task History_404s_an_unknown_explicit_point()
    {
        var response = await Factory.ClientFor(Reader).GetAsync(
            $"/api/weather/history?weatherPointId={Guid.NewGuid()}&from=2026-01-01&to=2026-01-02&resolution=Day");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task History_folds_stored_days_for_every_role_in_the_named_wire_shape()
    {
        var factory = Factory;
        using var admin = factory.ClientFor(Admin);
        var point = await CreatePointAsync(admin, $"History {Guid.NewGuid():N}"[..20]);
        await SeedMeasuredAsync(factory, point.WeatherPointId, new DateOnly(2025, 3, 2), new DateOnly(2025, 3, 3), new DateOnly(2025, 5, 9));
        var path = $"/api/weather/history?weatherPointId={point.WeatherPointId}&from=2025-01-01&to=2025-12-31&resolution=Month";

        foreach (var role in new[] { RolePermissions.AdminClaims, RolePermissions.OwnerClaims, RolePermissions.UserClaims, RolePermissions.GuestClaims })
        {
            Assert.Equal(HttpStatusCode.OK, (await factory.ClientFor(role).GetAsync(path)).StatusCode);
        }

        using var body = JsonDocument.Parse(await factory.ClientFor(Reader).GetStringAsync(path));
        var root = body.RootElement;
        Assert.Equal("Ok", root.GetProperty("status").GetString());
        Assert.Equal("Month", root.GetProperty("resolution").GetString());
        Assert.Equal("Forecast", root.GetProperty("airQualityBasis").GetString());
        Assert.Equal("Explicit", root.GetProperty("resolvedFrom").GetString());
        Assert.Equal("2025-01-01", root.GetProperty("from").GetString());
        var periods = root.GetProperty("periods").EnumerateArray().ToList();
        Assert.Equal(["2025-03-01", "2025-05-01"], periods.Select(p => p.GetProperty("start").GetString()));
        Assert.Equal("2025-03-31", periods[0].GetProperty("end").GetString());
        Assert.Equal(2, periods[0].GetProperty("observedDays").GetInt32());
        Assert.Equal(4.5m, periods[0].GetProperty("meanTempC").GetDecimal());
        Assert.Equal(JsonValueKind.Null, periods[0].GetProperty("aqi").ValueKind);
        Assert.Equal(JsonValueKind.Null, periods[0].GetProperty("moonriseMinutes").ValueKind);
        Assert.False(periods[0].TryGetProperty("at", out _)); // only an hour carries its start
        Assert.Equal("2025-05-09", root.GetProperty("history").GetProperty("measuredThrough").GetString());
    }

    [Fact]
    public async Task History_at_hour_answers_each_stored_air_quality_hour_with_its_local_start_and_offset()
    {
        var factory = Factory;
        using var admin = factory.ClientFor(Admin);
        var point = await CreatePointAsync(admin, $"Hourly {Guid.NewGuid():N}"[..20]);
        var hours = new[] { new DateTime(2025, 3, 2, 10, 0, 0, DateTimeKind.Utc), new DateTime(2025, 3, 2, 11, 0, 0, DateTimeKind.Utc) };
        await SeedMeasuredAsync(factory, point.WeatherPointId, new DateOnly(2025, 3, 2));
        await SeedAirQualityAsync(factory, point.WeatherPointId, hours);

        using var body = JsonDocument.Parse(await factory.ClientFor(Reader).GetStringAsync(
            $"/api/weather/history?weatherPointId={point.WeatherPointId}&from=2025-03-02&to=2025-03-02&resolution=Hour"));

        var root = body.RootElement;
        Assert.Equal("Hour", root.GetProperty("resolution").GetString());
        var periods = root.GetProperty("periods").EnumerateArray().ToList();
        Assert.Equal(hours, periods.Select(p => DateTimeOffset.Parse(p.GetProperty("at").GetString()!, CultureInfo.InvariantCulture).UtcDateTime));
        Assert.All(periods, p => Assert.Matches(@"^2025-03-02T\d{2}:00:00[+-]\d{2}:\d{2}$", p.GetProperty("at").GetString()));
        Assert.Equal([1.5m, 2.5m], periods.Select(p => p.GetProperty("aqi").GetDecimal()));
        Assert.All(periods, p => Assert.Equal(JsonValueKind.Null, p.GetProperty("meanTempC").ValueKind));
    }

    [Fact]
    public async Task History_has_no_span_cap_and_reads_the_whole_calendar()
    {
        var factory = Factory;
        using var admin = factory.ClientFor(Admin);
        var point = await CreatePointAsync(admin, $"Decades {Guid.NewGuid():N}"[..20]);
        await SeedMeasuredAsync(factory, point.WeatherPointId, new DateOnly(2006, 1, 2), new DateOnly(2016, 6, 1), new DateOnly(2025, 12, 31));
        using var client = factory.ClientFor(Reader);

        var twentyYears = await client.GetFromJsonAsync<WeatherHistoryResponse>(
            $"/api/weather/history?weatherPointId={point.WeatherPointId}&from=2006-01-01&to=2025-12-31&resolution=Day", Json);
        var calendar = await client.GetFromJsonAsync<WeatherHistoryResponse>(
            $"/api/weather/history?weatherPointId={point.WeatherPointId}&from=0001-01-01&to=9999-12-31&resolution=Year", Json);
        var numeric = await client.GetFromJsonAsync<WeatherHistoryResponse>(
            $"/api/weather/history?weatherPointId={point.WeatherPointId}&from=0001-01-01&to=9999-12-31&resolution=4", Json);

        Assert.Equal(3, twentyYears!.Periods.Count);
        Assert.Equal([2006, 2016, 2025], calendar!.Periods.Select(p => p.Start.Year));
        Assert.Equal(WeatherHistoryResolution.Month, numeric!.Resolution);
        Assert.Equal(3, numeric.Periods.Count);
    }

    [Fact]
    public async Task Point_options_carry_the_history_bounds()
    {
        var factory = Factory;
        using var admin = factory.ClientFor(Admin);
        var point = await CreatePointAsync(admin, $"Bounds {Guid.NewGuid():N}"[..20]);
        await SeedMeasuredAsync(factory, point.WeatherPointId, new DateOnly(2024, 4, 1), new DateOnly(2025, 4, 1));

        using var body = JsonDocument.Parse(await factory.ClientFor(Reader).GetStringAsync("/api/weather/points/options"));
        var option = body.RootElement.GetProperty("points").EnumerateArray()
            .Single(p => p.GetProperty("weatherPointId").GetGuid() == point.WeatherPointId);

        Assert.Equal("2024-04-01", option.GetProperty("measuredFrom").GetString());
        Assert.Equal("2025-04-01", option.GetProperty("measuredThrough").GetString());
        Assert.Equal("2024-04-01", option.GetProperty("historyFrom").GetString());
        Assert.Equal("2025-04-01", option.GetProperty("historyThrough").GetString());
    }

    private static async Task SeedMeasuredAsync(Host factory, Guid pointId, params DateOnly[] dates)
    {
        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<OdysseyContext>();
        var fetched = new DateTime(2026, 1, 1, 6, 0, 0, DateTimeKind.Utc);
        context.WeatherDays.AddRange(dates.Select((date, i) => new WeatherDay
        {
            WeatherPointId = pointId,
            LocalDate = date,
            ObservedMeanTempC = 4m + i,
            ObservedFetchedAtUtc = fetched,
            ObservedSiteVersion = 1,
            UpdatedAtUtc = fetched,
        }));
        await context.SaveChangesAsync();
    }

    private static async Task SeedAirQualityAsync(Host factory, Guid pointId, params DateTime[] hoursUtc)
    {
        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<OdysseyContext>();
        context.WeatherAirQualitySteps.AddRange(hoursUtc.Select((time, i) => new WeatherAirQualityStep
        {
            WeatherPointId = pointId,
            SiteVersion = 1,
            TimeUtc = time,
            ReferenceTimeUtc = time.AddHours(-12),
            Aqi = 1.5m + i,
        }));
        await context.SaveChangesAsync();
    }

    // ── Feeds (issue #696) ───────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("/api/weather/alerts")]
    [InlineData("/api/weather/astronomy")]
    [InlineData("/api/weather/air-quality")]
    public async Task Feed_reads_are_private_no_store_and_404_an_unknown_explicit_point(string path)
    {
        using var client = Factory.ClientFor(Reader);

        var response = await client.GetAsync($"{path}?weatherPointId={Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);

        using var admin = Factory.ClientFor(Admin);
        var point = await CreatePointAsync(admin, $"Feeds {Guid.NewGuid():N}"[..20], forecast: false, history: false);
        var ok = await client.GetAsync($"{path}?weatherPointId={point.WeatherPointId}");
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var cache = ok.Headers.CacheControl!;
        Assert.True(cache.Private && cache.NoStore);
        using var body = JsonDocument.Parse(await ok.Content.ReadAsStringAsync());
        Assert.Equal("FeedDisabled", body.RootElement.GetProperty("status").GetString());
        Assert.False(body.RootElement.GetProperty("feedEnabled").GetBoolean());
        Assert.Equal("Explicit", body.RootElement.GetProperty("resolvedFrom").GetString());
    }

    [Fact]
    public async Task A_stored_active_alert_reads_back_in_the_ok_wire_shape()
    {
        var factory = Factory;
        using var admin = factory.ClientFor(Admin);
        var point = await CreatePointAsync(admin, $"Alerts {Guid.NewGuid():N}"[..20], forecast: false, history: false);
        var now = DateTime.UtcNow;
        var starts = new DateTime(now.Year, now.Month, now.Day, now.Hour, 0, 0, DateTimeKind.Utc).AddHours(-1);
        using (var scope = factory.Services.CreateScope())
        {
            // Stored behind the API's back: the job is not part of this tier.
            var context = scope.ServiceProvider.GetRequiredService<OdysseyContext>();
            var row = await context.WeatherPoints.SingleAsync(p => p.WeatherPointId == point.WeatherPointId);
            row.AlertsEnabled = true;
            context.WeatherAlerts.Add(new WeatherAlert
            {
                WeatherAlertId = Guid.NewGuid(),
                WeatherPointId = point.WeatherPointId,
                SiteVersion = 1,
                ProviderAlertId = "2.49.0.1.578.0.20261202130415.097",
                MessageType = WeatherAlertMessageType.Update,
                Event = "rain",
                EventName = "Rain",
                AwarenessLevel = 3,
                AwarenessType = 10,
                Title = "Orange warning for rain",
                Area = "Oslo",
                MoreInfoUrl = "https://www.met.no/",
                StartsAtUtc = starts,
                EndsAtUtc = starts.AddHours(6),
                Language = "en",
                Source = WeatherAlertSource.Recent,
                FirstSeenUtc = starts,
                LastSeenUtc = starts,
            });
            await context.SaveChangesAsync();
        }

        using var client = factory.ClientFor(Reader);
        var response = await client.GetAsync($"/api/weather/alerts?weatherPointId={point.WeatherPointId}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = body.RootElement;
        Assert.Equal("Ok", root.GetProperty("status").GetString());
        Assert.True(root.GetProperty("feedEnabled").GetBoolean());
        var alert = Assert.Single(root.GetProperty("alerts").EnumerateArray().ToList());
        Assert.Equal("2.49.0.1.578.0.20261202130415.097", alert.GetProperty("providerAlertId").GetString());
        Assert.Equal("Update", alert.GetProperty("messageType").GetString());
        Assert.True(alert.GetProperty("isActive").GetBoolean());
        Assert.False(alert.GetProperty("isUpcoming").GetBoolean());
        Assert.False(alert.GetProperty("isSuperseded").GetBoolean());
        Assert.Equal(3, alert.GetProperty("awarenessLevel").GetInt32());
        Assert.Equal("Orange", alert.GetProperty("awarenessColour").GetString());
        Assert.Equal("https://www.met.no/", alert.GetProperty("moreInfoUrl").GetString());
        Assert.Equal(starts, alert.GetProperty("startsAt").GetDateTimeOffset().UtcDateTime);
        Assert.False(alert.TryGetProperty("capUrl", out _));
    }

    [Theory]
    [InlineData("/api/weather/alerts?from=2026-12-01")]
    [InlineData("/api/weather/alerts?from=2026-12-02&to=2026-12-01")]
    [InlineData("/api/weather/alerts?from=2025-01-01&to=2026-12-01")]
    [InlineData("/api/weather/astronomy?from=2026-12-02&to=2026-12-01")]
    [InlineData("/api/weather/astronomy?from=1949-12-31")]
    [InlineData("/api/weather/air-quality?fromUtc=2026-12-02T00:00:00Z&toUtc=2026-12-01T00:00:00Z")]
    [InlineData("/api/weather/air-quality?fromUtc=2026-11-01T00:00:00Z&toUtc=2026-12-10T00:00:00Z")]
    [InlineData("/api/weather/alerts?weatherPointId=not-a-guid")]
    public async Task Invalid_feed_ranges_are_400(string path)
    {
        using var client = Factory.ClientFor(Reader);

        var response = await client.GetAsync(path);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Astronomy_past_the_forward_range_is_a_400_naming_the_field()
    {
        using var admin = Factory.ClientFor(Admin);
        var point = await CreatePointAsync(admin, $"Astro {Guid.NewGuid():N}"[..20], forecast: false, history: false);
        using var client = Factory.ClientFor(Reader);
        var far = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(WeatherRules.AstronomyForwardDays + 2).ToString("yyyy-MM-dd");

        var response = await client.GetAsync($"/api/weather/astronomy?weatherPointId={point.WeatherPointId}&from={far}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>();
        Assert.Contains("from", problem!.Errors.Keys, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Feed_switches_round_trip_and_the_admin_row_carries_four_feeds()
    {
        using var client = Factory.ClientFor(Admin);
        var request = NewPoint($"Switch {Guid.NewGuid():N}"[..20], forecast: false, history: false);
        request.AlertsEnabled = true;
        request.AirQualityEnabled = true;
        var created = await client.PostAsJsonAsync("/api/weather/points", request);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var point = (await created.Content.ReadFromJsonAsync<ExistingWeatherPoint>(Json))!;

        Assert.Equal(["Alerts", "Sun", "Moon", "AirQuality"], point.Feeds.Select(f => f.Kind.ToString()));
        Assert.True(point.Feeds[0].Enabled);
        Assert.False(point.Feeds[1].Enabled);

        // A PUT without the switches keeps them; extra members ("feeds", "alerts") change nothing.
        var update = Update(point);
        var body = JsonSerializer.SerializeToNode(update, Json)!.AsObject();
        body["feeds"] = new System.Text.Json.Nodes.JsonArray();
        body["alerts"] = new System.Text.Json.Nodes.JsonArray();
        var put = await client.PutAsync($"/api/weather/points/{point.WeatherPointId}",
            new StringContent(body.ToJsonString(), System.Text.Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);

        var read = (await client.GetFromJsonAsync<ExistingWeatherPoint>($"/api/weather/points/{point.WeatherPointId}", Json))!;
        Assert.True(read.Feeds[0].Enabled);
        Assert.True(read.Feeds[3].Enabled);

        var refresh = await client.PostAsync($"/api/weather/points/{point.WeatherPointId}/refresh", null);
        Assert.Equal(HttpStatusCode.OK, refresh.StatusCode);
        var queued = (await refresh.Content.ReadFromJsonAsync<WeatherRefreshResult>(Json))!;
        Assert.Equal(2, queued.FeedsQueued);
    }

    /// <summary>The class's shared host: every caller's claims travel per request (<see cref="SharedApiHostClients"/>).</summary>
    public sealed class Host() : WeatherFactory([]);

    public class WeatherFactory : OdysseyApiFactory
    {
        public WeatherFactory(
            IReadOnlyCollection<string> permissions, string? contact = "ops@example.org",
            IReadOnlyDictionary<string, string?>? configuration = null)
            : this(permissions, contact, new StubForecasts(), configuration, new NoObservations())
        {
        }

        private WeatherFactory(
            IReadOnlyCollection<string> permissions, string? contact, StubForecasts forecasts,
            IReadOnlyDictionary<string, string?>? configuration, NoObservations observations)
            : base(permissions, "weather-actor", configuration, services =>
            {
                services.RemoveAll<IWeatherForecastSource>();
                services.AddSingleton<IWeatherForecastSource>(forecasts);
                services.RemoveAll<IWeatherObservationSource>();
                services.AddSingleton<IWeatherObservationSource>(observations);
            })
        {
            Forecasts = forecasts;
            Observations = observations;
            Contact = contact;
        }

        public StubForecasts Forecasts { get; }

        /// <summary>The Frost stand-in: counts every call, then throws, since no test here may reach Frost.</summary>
        public NoObservations Observations { get; }

        private string? Contact { get; }

        public new HttpClient CreateClient()
        {
            var client = base.CreateClient();
            if (Contact is not null && !contactSet)
            {
                SetSystemSettingAsync(SystemSettingsKeys.WeatherUserAgentContact, Contact).GetAwaiter().GetResult();
                contactSet = true;
            }

            return client;
        }

        private bool contactSet;

        /// <summary>A shared host starts each test as a fresh one would: no forecast calls, the contact set.</summary>
        public override async Task ResetStoreAsync()
        {
            await base.ResetStoreAsync();
            Forecasts.Reset();
            Observations.Reset();
            contactSet = false;
            if (Contact is not null)
            {
                await SetSystemSettingAsync(SystemSettingsKeys.WeatherUserAgentContact, Contact);
                contactSet = true;
            }
        }
    }

    public sealed class StubForecasts : IWeatherForecastSource
    {
        private int calls;

        public int Calls => calls;

        public void Reset() => Interlocked.Exchange(ref calls, 0);

        public Task<ForecastFetchResult> FetchAsync(
            WeatherSiteQuery site, string contact, string? ifModifiedSince, TimeSpan budget, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref calls);
            var now = DateTime.UtcNow;
            var from = new DateTime(now.Year, now.Month, now.Day, now.Hour, 0, 0, DateTimeKind.Utc).AddHours(-1);
            var steps = Enumerable.Range(0, 48).Select(h => new ForecastStepData(
                from.AddHours(h), 1, 7.5m, 70, 50, 1010, 3, 6, 180, 0.5m, "cloudy", 0.2m, 20, null, null)).ToList();
            return Task.FromResult(new ForecastFetchResult(WeatherFetchOutcome.Ok, new ForecastPayload(now.AddMinutes(-10), steps),
                ExpiresUtc: now.AddMinutes(30), LastModified: "Fri, 23 Oct 2026 11:30:00 GMT"));
        }
    }

    public sealed class NoObservations : IWeatherObservationSource
    {
        private int calls;

        /// <summary>Every call, counted before it throws: a caller that swallows the throw is still seen.</summary>
        public int Calls => calls;

        public void Reset() => Interlocked.Exchange(ref calls, 0);

        public Task<StationLookupResult> FindStationAsync(WeatherSiteQuery site, WeatherMeasureGroup group, string contact, string clientId, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref calls);
            throw new InvalidOperationException("No read may call Frost.");
        }

        public Task<StationDescribeResult> DescribeStationsAsync(
            IReadOnlyCollection<string> stationIds, string contact, string clientId, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref calls);
            throw new InvalidOperationException("No read may call Frost.");
        }

        public Task<ObservationFetchResult> FetchDailyAsync(
            IReadOnlyCollection<string> stationIds, IReadOnlyCollection<string> elements, DateOnly from, DateOnly to, string contact, string clientId, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref calls);
            throw new InvalidOperationException("No read may call Frost.");
        }
    }
}
