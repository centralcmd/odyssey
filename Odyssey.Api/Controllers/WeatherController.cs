using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Odyssey.Core.Weather;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Weather;

namespace Odyssey.Api.Controllers;

/// <summary>
/// Weather reads, the point picker and the caller's own default (issue #348 §5 endpoints 1–5 and 11–13; issue
/// #387 §5 endpoints 9 and 12–14). The
/// event and entry reads sit here rather than on their own controllers so every weather read shares one
/// rate limit and one service, and they stack the owning module's claim on top of <c>weather.read</c>.
/// </summary>
[ApiController]
[Route("api/weather")]
public sealed class WeatherController(
    WeatherReadService service, WeatherBatchReadService batch, WeatherFeedReadService feeds, WeatherHistoryReadService history,
    ILogger<WeatherController> logger) : ControllerBase
{
    [HttpGet("current", Name = "GetWeatherCurrent")]
    [Authorize(Policy = PermissionClaims.WeatherRead)]
    [EnableRateLimiting(WeatherRateLimiting.ReadPolicy)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(WeatherCurrentResponse))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [EndpointSummary("The current conditions and today's summary for a place.")]
    public async Task<IActionResult> Current([FromQuery] WeatherPointQuery query, CancellationToken cancellationToken = default)
    {
        if (User.ActingUserId() is not { } userId)
        {
            return this.MissingUserProblem();
        }

        return Ok(await service.CurrentAsync(query.WeatherPointId, userId, cancellationToken));
    }

    [HttpGet("hourly", Name = "GetWeatherHourly")]
    [Authorize(Policy = PermissionClaims.WeatherRead)]
    [EnableRateLimiting(WeatherRateLimiting.ReadPolicy)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(WeatherHourlyResponse))]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [EndpointSummary("The effective forecast steps in a window of at most 10 days (fromUtc/toUtc), or of one point-local day (date).")]
    public async Task<IActionResult> Hourly([FromQuery] WeatherHourlyQuery query, CancellationToken cancellationToken = default)
    {
        if (User.ActingUserId() is not { } userId)
        {
            return this.MissingUserProblem();
        }

        return Ok(await service.HourlyAsync(query, userId, cancellationToken));
    }

    [HttpGet("daily", Name = "GetWeatherDaily")]
    [Authorize(Policy = PermissionClaims.WeatherRead)]
    [EnableRateLimiting(WeatherRateLimiting.ReadPolicy)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(WeatherDailyResponse))]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [EndpointSummary("Day summaries over a range of at most 366 days; days with no data are omitted.")]
    public async Task<IActionResult> Daily([FromQuery] WeatherDailyQuery query, CancellationToken cancellationToken = default)
    {
        if (User.ActingUserId() is not { } userId)
        {
            return this.MissingUserProblem();
        }

        return Ok(await service.DailyAsync(query, userId, cancellationToken));
    }

    [HttpGet("history", Name = "GetWeatherHistory")]
    [Authorize(Policy = PermissionClaims.WeatherRead)]
    [EnableRateLimiting(WeatherRateLimiting.HistoryPolicy)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(WeatherHistoryResponse))]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [EndpointSummary("A point's stored history — measured weather, sun, moon and air quality — folded into day, week, month or year periods, or air quality hour by hour, over any range.")]
    public async Task<IActionResult> History([FromQuery] WeatherHistoryQuery query, CancellationToken cancellationToken = default)
    {
        if (User.ActingUserId() is not { } userId)
        {
            return this.MissingUserProblem();
        }

        // The read resolves a point, so it is never cached (the rule for every read that carries a match).
        Response.Headers.CacheControl = NoStore;

        // Hour streams (issue #724 §3.3): everything that can fail as a problem response runs before the first byte.
        if (query.Resolution == WeatherHistoryResolution.Hour)
        {
            return Ok(new WeatherHistoryStreamResponse(await history.HourlyAsync(query, userId, cancellationToken), logger));
        }

        return Ok(await history.HistoryAsync(query, userId, cancellationToken));
    }

    // ── Feeds (issue #696 §5) ────────────────────────────────────────────────────────────────────

    [HttpGet("alerts", Name = "GetWeatherAlerts")]
    [Authorize(Policy = PermissionClaims.WeatherRead)]
    [EnableRateLimiting(WeatherRateLimiting.ReadPolicy)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(WeatherAlertsResponse))]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [EndpointSummary("MET's weather warnings for a point: the active and upcoming ones, or every one overlapping a date range (from/to).")]
    public async Task<IActionResult> Alerts([FromQuery] WeatherAlertsQuery query, CancellationToken cancellationToken = default)
    {
        if (User.ActingUserId() is not { } userId)
        {
            return this.MissingUserProblem();
        }

        Response.Headers.CacheControl = NoStore;
        return Ok(await feeds.AlertsAsync(query, userId, cancellationToken));
    }

    [HttpGet("astronomy", Name = "GetWeatherAstronomy")]
    [Authorize(Policy = PermissionClaims.WeatherRead)]
    [EnableRateLimiting(WeatherRateLimiting.ReadPolicy)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(WeatherAstronomyResponse))]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [EndpointSummary("Sunrise, sunset and the moon per day for a point; seven days from today unless from/to say otherwise.")]
    public async Task<IActionResult> Astronomy([FromQuery] WeatherAstronomyQuery query, CancellationToken cancellationToken = default)
    {
        if (User.ActingUserId() is not { } userId)
        {
            return this.MissingUserProblem();
        }

        Response.Headers.CacheControl = NoStore;
        return Ok(await feeds.AstronomyAsync(query, userId, cancellationToken));
    }

    [HttpGet("air-quality", Name = "GetWeatherAirQuality")]
    [Authorize(Policy = PermissionClaims.WeatherRead)]
    [EnableRateLimiting(WeatherRateLimiting.ReadPolicy)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(WeatherAirQualityResponse))]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [EndpointSummary("The hourly air-quality forecast for a point; the next 24 hours unless fromUtc/toUtc say otherwise.")]
    public async Task<IActionResult> AirQuality([FromQuery] WeatherAirQualityQuery query, CancellationToken cancellationToken = default)
    {
        if (User.ActingUserId() is not { } userId)
        {
            return this.MissingUserProblem();
        }

        Response.Headers.CacheControl = NoStore;
        return Ok(await feeds.AirQualityAsync(query, userId, cancellationToken));
    }

    [HttpGet("~/api/calendar-events/{id:guid}/weather", Name = "GetCalendarEventWeather")]
    [Authorize(Policy = PermissionClaims.CalendarRead)]
    [Authorize(Policy = PermissionClaims.WeatherRead)]
    [EnableRateLimiting(WeatherRateLimiting.ReadPolicy)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(CalendarEventWeatherResponse))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [EndpointSummary("The weather for a calendar event's time or dates.")]
    public async Task<IActionResult> CalendarEvent(
        [FromRoute(Name = "id")] Guid id, [FromQuery] WeatherPointQuery query, CancellationToken cancellationToken = default)
    {
        if (User.ActingUserId() is not { } userId)
        {
            return this.MissingUserProblem();
        }

        Response.Headers.CacheControl = NoStore;
        var weather = await service.CalendarEventAsync(id, query.WeatherPointId, userId, cancellationToken);
        return weather is null ? this.NotFoundProblem($"Calendar event ID {id} not found.") : Ok(weather);
    }

    [HttpGet("~/api/journal-entries/{id:guid}/weather", Name = "GetJournalEntryWeather")]
    [Authorize(Policy = PermissionClaims.JournalRead)]
    [Authorize(Policy = PermissionClaims.WeatherRead)]
    [EnableRateLimiting(WeatherRateLimiting.ReadPolicy)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(JournalEntryWeatherResponse))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [EndpointSummary("The weather for the day of a journal entry.")]
    public async Task<IActionResult> JournalEntry(
        [FromRoute(Name = "id")] Guid id, [FromQuery] WeatherPointQuery query, CancellationToken cancellationToken = default)
    {
        if (User.ActingUserId() is not { } userId)
        {
            return this.MissingUserProblem();
        }

        Response.Headers.CacheControl = NoStore;
        var weather = await service.JournalEntryAsync(id, query.WeatherPointId, userId, cancellationToken);
        return weather is null ? this.NotFoundProblem($"Journal entry ID {id} not found.") : Ok(weather);
    }

    /// <summary>
    /// The event and entry weather reads carry a place-less record's weather from the VIEWER's own default point,
    /// and place names, so no shared cache may keep them (issue #430 §7.11). Set directly, as the other
    /// controllers do; <c>[ResponseCache]</c> would emit a different value.
    /// </summary>
    private const string NoStore = "private, no-store";

    /// <summary>
    /// One error, keyed exactly <c>ids</c>, with a fixed message (issue #430 §8). Raised before any database work.
    /// The raw strings are bound so a malformed element never produces the framework's own <c>ids[3]</c> key with
    /// the submitted value echoed back.
    /// </summary>
    private IActionResult BatchIdsProblem()
    {
        ModelState.Clear();
        ModelState.AddModelError("ids", WeatherRules.BatchIdsMessage);
        return ValidationProblem(ModelState);
    }

    [HttpGet("~/api/calendar-events/weather", Name = "GetCalendarEventsWeather")]
    [Authorize(Policy = PermissionClaims.CalendarRead)]
    [Authorize(Policy = PermissionClaims.WeatherRead)]
    [EnableRateLimiting(WeatherRateLimiting.BatchPolicy)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(CalendarEventWeatherBatch))]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(ValidationProblemDetails))]
    [EndpointSummary("Weather summaries for up to 50 calendar events (repeated ids). Unknown ids are omitted; never fetches from MET.")]
    public async Task<IActionResult> CalendarEvents([FromQuery(Name = "ids")] string[]? ids, CancellationToken cancellationToken = default)
    {
        if (User.ActingUserId() is not { } userId)
        {
            return this.MissingUserProblem();
        }

        if (!WeatherBatchIds.TryParse(ids, out var parsed))
        {
            return BatchIdsProblem();
        }

        Response.Headers.CacheControl = NoStore;
        return Ok(await batch.CalendarEventsAsync(parsed, userId, cancellationToken));
    }

    [HttpGet("~/api/journal-entries/weather", Name = "GetJournalEntriesWeather")]
    [Authorize(Policy = PermissionClaims.JournalRead)]
    [Authorize(Policy = PermissionClaims.WeatherRead)]
    [EnableRateLimiting(WeatherRateLimiting.BatchPolicy)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(JournalEntryWeatherBatch))]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(ValidationProblemDetails))]
    [EndpointSummary("The day's weather for up to 50 journal entries (repeated ids). Unknown ids are omitted; never fetches from MET.")]
    public async Task<IActionResult> JournalEntries([FromQuery(Name = "ids")] string[]? ids, CancellationToken cancellationToken = default)
    {
        if (User.ActingUserId() is not { } userId)
        {
            return this.MissingUserProblem();
        }

        if (!WeatherBatchIds.TryParse(ids, out var parsed))
        {
            return BatchIdsProblem();
        }

        Response.Headers.CacheControl = NoStore;
        return Ok(await batch.JournalEntriesAsync(parsed, userId, cancellationToken));
    }

    [HttpGet("points/options", Name = "GetWeatherPointOptions")]
    [Authorize(Policy = PermissionClaims.WeatherRead)]
    [EnableRateLimiting(WeatherRateLimiting.ReadPolicy)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(WeatherPointOptions))]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [EndpointSummary("The weather points a user can pick, by name — or nearest first from nearLocationId (needs locations.read).")]
    public async Task<IActionResult> Options([FromQuery] WeatherPointOptionsQuery query, CancellationToken cancellationToken = default)
    {
        // A distance ordering is derived from a place's position, which locations.read guards.
        if (query.NearLocationId is not null && !User.HasPermission(PermissionClaims.LocationsRead))
        {
            return Forbid();
        }

        var options = await service.OptionsAsync(query.NearLocationId, cancellationToken);
        return options is null ? this.NotFoundProblem($"Location ID {query.NearLocationId} not found.") : Ok(options);
    }

    [HttpGet("preferences", Name = "GetWeatherPreferences")]
    [Authorize(Policy = PermissionClaims.WeatherRead)]
    [EnableRateLimiting(WeatherRateLimiting.ReadPolicy)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(WeatherPreferences))]
    [EndpointSummary("The caller's own weather place, and the household default.")]
    public async Task<IActionResult> Preferences(CancellationToken cancellationToken = default)
    {
        if (User.ActingUserId() is not { } userId)
        {
            return this.MissingUserProblem();
        }

        return Ok(await service.PreferencesAsync(userId, cancellationToken));
    }

    [HttpPut("preferences", Name = "PutWeatherPreferences")]
    [Authorize(Policy = PermissionClaims.WeatherPreferencesUpdate)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(ProblemDetails))]
    [EndpointSummary("Set the caller's own weather place; null follows the household default.")]
    public async Task<IActionResult> PutPreferences(
        [FromBody] UpdateWeatherPreferences request, CancellationToken cancellationToken = default)
    {
        if (User.ActingUserId() is not { } userId)
        {
            return this.MissingUserProblem();
        }

        await service.SetPreferenceAsync(userId, request, cancellationToken);
        return NoContent();
    }
}
