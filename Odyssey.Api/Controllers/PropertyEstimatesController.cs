using Odyssey.Dtos.Finance;
using Odyssey.Dtos.Authorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

using Odyssey.Core.Finance;

namespace Odyssey.Api.Controllers;

/// <summary>
/// The property estimate endpoints (issue #167) — behaviourally identical to
/// <see cref="AccountEstimatesController"/>: same statuses, same rules, same null-body convention on
/// <c>current</c>, all of it in <see cref="OwnedEstimatesControllerBase{TService, TNew, TExisting, TCurrent}"/>
/// (issue #718 DU-3). No request body carries an owner id; the property comes from the route.
/// </summary>
[ApiController]
[Route("api/properties")]
public sealed class PropertyEstimatesController(PropertyEstimateService propertyEstimateService)
    : OwnedEstimatesControllerBase<PropertyEstimateService, NewPropertyEstimate, ExistingPropertyEstimate, CurrentPropertyEstimate>(
        propertyEstimateService, "Property")
{
    [HttpGet("{propertyId}/estimates", Name = "GetPropertyEstimates")]
    [Authorize(Policy = PermissionClaims.PropertiesEstimatesRead)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<ExistingPropertyEstimate>))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status500InternalServerError, Type = typeof(ProblemDetails))]
    [EndpointSummary("Get the estimated-value history for a property.")]
    [EndpointDescription(@"Lists the full estimate history for the property, newest effective date first.
                        Optionally cut off at an as-of date.")]
    public Task<IActionResult> GetPropertyEstimates(
        [FromRoute(Name = "propertyId")] Guid propertyId,
        [FromQuery(Name = "asOf")] DateTime? asOf = null, CancellationToken cancellationToken = default)
        => GetHistory(propertyId, asOf, cancellationToken);

    [HttpGet("{propertyId}/estimates/current", Name = "GetCurrentPropertyEstimate")]
    [Authorize(Policy = PermissionClaims.PropertiesEstimatesRead)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(CurrentPropertyEstimate))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status500InternalServerError, Type = typeof(ProblemDetails))]
    [EndpointSummary("Get the currently-effective estimated value for a property.")]
    [EndpointDescription(@"Returns the in-force estimate as of now or the supplied as-of date, or a null
                        body when the property has no estimate in force.")]
    public Task<IActionResult> GetCurrentPropertyEstimate(
        [FromRoute(Name = "propertyId")] Guid propertyId,
        [FromQuery(Name = "asOf")] DateTime? asOf = null, CancellationToken cancellationToken = default)
        => GetCurrent(propertyId, asOf, cancellationToken);

    [HttpPost("{propertyId}/estimates", Name = "PostPropertyEstimate")]
    [Authorize(Policy = PermissionClaims.PropertiesEstimatesWrite)]
    [ProducesResponseType(StatusCodes.Status201Created, Type = typeof(ExistingPropertyEstimate))]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status409Conflict, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status500InternalServerError, Type = typeof(ProblemDetails))]
    [EndpointSummary("Record a new estimated-value entry on a property.")]
    public Task<IActionResult> PostPropertyEstimate(
        [FromRoute(Name = "propertyId")] Guid propertyId,
        [FromBody] NewPropertyEstimate newEstimate, CancellationToken cancellationToken = default)
        => Create(propertyId, newEstimate, "GetPropertyEstimates", new { propertyId }, cancellationToken);

    [HttpPut("{propertyId}/estimates/{estimateId}", Name = "PutPropertyEstimate")]
    [Authorize(Policy = PermissionClaims.PropertiesEstimatesWrite)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status409Conflict, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status500InternalServerError, Type = typeof(ProblemDetails))]
    [EndpointSummary("Update an estimated-value entry on a property.")]
    public Task<IActionResult> PutPropertyEstimate(
        [FromRoute(Name = "propertyId")] Guid propertyId,
        [FromRoute(Name = "estimateId")] Guid estimateId,
        [FromBody] NewPropertyEstimate putEstimate, CancellationToken cancellationToken = default)
        => Update(propertyId, estimateId, putEstimate, cancellationToken);

    [HttpDelete("{propertyId}/estimates/{estimateId}", Name = "DeletePropertyEstimate")]
    [Authorize(Policy = PermissionClaims.PropertiesEstimatesWrite)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status500InternalServerError, Type = typeof(ProblemDetails))]
    [EndpointSummary("Delete an estimated-value entry from a property.")]
    public Task<IActionResult> DeletePropertyEstimate(
        [FromRoute(Name = "propertyId")] Guid propertyId,
        [FromRoute(Name = "estimateId")] Guid estimateId, CancellationToken cancellationToken = default)
        => Delete(propertyId, estimateId, cancellationToken);
}
