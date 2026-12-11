using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Odyssey.Core.Weather;
using Odyssey.Dtos;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Journal;

namespace Odyssey.Api.Controllers;

/// <summary>
/// The Admin side of weather points (issue #387 §5 endpoints 1–8), replacing <c>/api/weather/locations</c>. Only
/// an Admin can send a position to MET Norway: creating or moving a point is what freezes a site. The picker
/// (<c>GET options</c>, endpoint 9) is every role's and lives on <see cref="WeatherController"/>.
/// </summary>
[ApiController]
[Route("api/weather/points")]
public sealed class WeatherPointsController(WeatherPointService service) : ControllerBase
{
    /// <summary>
    /// The write body limit (issue #436 §7.7). Not a window cap: the largest valid window set is ≈ 1.2 MB compact and
    /// ≈ 2 MB pretty-printed, so no valid save reaches it; it replaces the upload-sized transport ceiling.
    /// </summary>
    public const long WeatherPointWriteMaxBytes = 4 * 1024 * 1024;

    [HttpGet(Name = "GetWeatherPoints")]
    [Authorize(Policy = PermissionClaims.WeatherPointsRead)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(PagedResult<ExistingWeatherPoint>))]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [EndpointSummary("Every weather point, paged.")]
    public async Task<IActionResult> Get([FromQuery] WeatherPointsQueryParams query, CancellationToken cancellationToken = default)
    {
        // Places pick their nearest point at read time (issue #665 §5.5): there is no stored link left to count.
        if (query.SortBy == WeatherPointSortBy.LinkedLocationCount)
        {
            ModelState.AddModelError("sortBy", "Sorting by linked places is no longer supported.");
            return ValidationProblem(ModelState);
        }

        return Ok(await service.ListAsync(query, cancellationToken));
    }

    [HttpGet("{weatherPointId:guid}", Name = "GetWeatherPoint")]
    [Authorize(Policy = PermissionClaims.WeatherPointsRead)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(ExistingWeatherPoint))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [EndpointSummary("One weather point.")]
    public async Task<IActionResult> Get([FromRoute] Guid weatherPointId, CancellationToken cancellationToken = default)
    {
        var point = await service.GetAsync(weatherPointId, cancellationToken);
        return point is null ? PointNotFound(weatherPointId) : Ok(point);
    }

    [HttpGet("{weatherPointId:guid}/nearby-locations", Name = "GetWeatherPointNearbyLocations")]
    [Authorize(Policy = PermissionClaims.WeatherPointsRead)]
    [Authorize(Policy = PermissionClaims.LocationsRead)]
    [EnableRateLimiting(WeatherRateLimiting.ReadPolicy)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(WeatherPointNearbyLocations))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [EndpointSummary("The places whose nearest weather point (forecast or history, within the cutoff) is this one.")]
    public async Task<IActionResult> NearbyLocations([FromRoute] Guid weatherPointId, CancellationToken cancellationToken = default)
    {
        Response.Headers.CacheControl = "private, no-store";
        var nearby = await service.NearbyLocationsAsync(weatherPointId, cancellationToken);
        return nearby is null ? PointNotFound(weatherPointId) : Ok(nearby);
    }

    [HttpPost(Name = "PostWeatherPoint")]
    [RequestSizeLimit(WeatherPointWriteMaxBytes)]
    [ProducesResponseType(StatusCodes.Status413PayloadTooLarge, Type = typeof(ProblemDetails))]
    [Authorize(Policy = PermissionClaims.WeatherPointsUpdate)]
    [ProducesResponseType(StatusCodes.Status201Created, Type = typeof(ExistingWeatherPoint))]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status409Conflict, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity, Type = typeof(ProblemDetails))]
    [EndpointSummary("Create a weather point from coordinates, or by copying a reviewed place's position. Links nothing.")]
    public async Task<IActionResult> Post([FromBody] NewWeatherPoint request, CancellationToken cancellationToken = default)
    {
        if (User.ActingUserId() is not { } userId)
        {
            return this.MissingUserProblem();
        }

        // Copying a place's position reads that place (AC 4).
        if (request.FromLocationId is not null && !CanReadLocations())
        {
            return Forbid();
        }

        var created = await service.CreateAsync(request, userId, cancellationToken);
        return CreatedAtRoute("GetWeatherPoint", new { weatherPointId = created.WeatherPointId }, created);
    }

    [HttpPut("{weatherPointId:guid}", Name = "PutWeatherPoint")]
    [RequestSizeLimit(WeatherPointWriteMaxBytes)]
    [ProducesResponseType(StatusCodes.Status413PayloadTooLarge, Type = typeof(ProblemDetails))]
    [Authorize(Policy = PermissionClaims.WeatherPointsUpdate)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(WeatherPointUpdateResult))]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status409Conflict, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity, Type = typeof(ProblemDetails))]
    [EndpointSummary("Change a weather point's settings; a changed position, altitude or time zone starts a new site. Not an upsert.")]
    public async Task<IActionResult> Put(
        [FromRoute] Guid weatherPointId, [FromBody] UpdateWeatherPoint request, CancellationToken cancellationToken = default)
    {
        if (User.ActingUserId() is not { } userId)
        {
            return this.MissingUserProblem();
        }

        var result = await service.UpdateAsync(weatherPointId, request, userId, cancellationToken);
        return result is null ? PointNotFound(weatherPointId) : Ok(result);
    }

    [HttpPost("{weatherPointId:guid}/refresh", Name = "RefreshWeatherPoint")]
    [Authorize(Policy = PermissionClaims.WeatherPointsUpdate)]
    [EnableRateLimiting(WeatherRateLimiting.RefreshPolicy)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(WeatherRefreshResult))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status409Conflict, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable, Type = typeof(ProblemDetails))]
    [EndpointSummary("Fetch the forecast now, still honouring MET's expiry and any pause.")]
    public async Task<IActionResult> Refresh([FromRoute] Guid weatherPointId, CancellationToken cancellationToken = default)
    {
        if (User.ActingUserId() is not { } userId)
        {
            return this.MissingUserProblem();
        }

        var result = await service.RefreshAsync(weatherPointId, userId, cancellationToken);
        return result is null ? this.NotFoundProblem($"No weather point ID {weatherPointId} with its forecast, alerts or air quality on.") : Ok(result);
    }

    [HttpDelete("{weatherPointId:guid}/history", Name = "DeleteWeatherPointHistory")]
    [Authorize(Policy = PermissionClaims.WeatherPointsDelete)]
    [EnableRateLimiting(WeatherRateLimiting.RefreshPolicy)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status409Conflict, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests, Type = typeof(ProblemDetails))]
    [EndpointSummary("Delete a weather point's measured data, turning its history off. The point and its forecast stay.")]
    public async Task<IActionResult> DeleteHistory([FromRoute] Guid weatherPointId, CancellationToken cancellationToken = default)
    {
        if (User.ActingUserId() is not { } userId)
        {
            return this.MissingUserProblem();
        }

        return await service.PurgeHistoryAsync(weatherPointId, userId, cancellationToken) ? NoContent() : PointNotFound(weatherPointId);
    }

    [HttpDelete("{weatherPointId:guid}", Name = "DeleteWeatherPoint")]
    [Authorize(Policy = PermissionClaims.WeatherPointsDelete)]
    [EnableRateLimiting(WeatherRateLimiting.RefreshPolicy)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status409Conflict, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests, Type = typeof(ProblemDetails))]
    [EndpointSummary("Delete a weather point and all its data, turning its forecast and history off. Its places become unlinked.")]
    public async Task<IActionResult> Delete([FromRoute] Guid weatherPointId, CancellationToken cancellationToken = default)
    {
        if (User.ActingUserId() is not { } userId)
        {
            return this.MissingUserProblem();
        }

        return await service.DeleteAsync(weatherPointId, userId, cancellationToken) ? NoContent() : PointNotFound(weatherPointId);
    }

    private bool CanReadLocations() => User.HasPermission(PermissionClaims.LocationsRead);

    private ObjectResult PointNotFound(Guid weatherPointId) => this.NotFoundProblem($"Weather point ID {weatherPointId} not found.");
}
