using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

using Odyssey.Core.Finance;

namespace Odyssey.Api.Controllers;

/// <summary>
/// The shared bodies of the owner-scoped estimate endpoints (issue #718 DU-3):
/// <see cref="AccountEstimatesController"/> and <see cref="PropertyEstimatesController"/> are behaviourally
/// identical — same statuses, same rules, same null-body convention on <c>current</c>.
///
/// <para>
/// Each subclass keeps its own public actions, and with them everything that is part of the contract: the
/// route, the route name (the OpenAPI operation), the <c>[Authorize]</c> policy and the response types.
/// Attributes cannot name a type parameter, so they cannot move here; only the bodies do, as
/// <b>protected</b> helpers, which MVC never treats as actions. The owner label in the problem details is
/// passed in explicitly.
/// </para>
/// </summary>
public abstract class OwnedEstimatesControllerBase<TService, TNew, TExisting, TCurrent> : ControllerBase
    where TService : IOwnedEstimateService<TNew, TExisting, TCurrent>
    where TNew : class
    where TExisting : class
    where TCurrent : class
{
    private readonly string ownerLabel;

    /// <param name="service">The owner's estimate service.</param>
    /// <param name="ownerLabel">The owner in problem details, capitalised ("Account", "Property").</param>
    protected OwnedEstimatesControllerBase(TService service, string ownerLabel)
    {
        Service = service;
        this.ownerLabel = ownerLabel;
    }

    protected TService Service { get; }

    protected async Task<IActionResult> GetHistory(Guid ownerId, DateTime? asOf, CancellationToken cancellationToken)
    {
        var estimates = await Service.GetHistory(ownerId, asOf, cancellationToken);
        if (estimates is null)
        {
            return OwnerNotFound(ownerId);
        }

        return Ok(estimates);
    }

    protected async Task<IActionResult> GetCurrent(Guid ownerId, DateTime? asOf, CancellationToken cancellationToken)
    {
        if (!await Service.OwnerExists(ownerId, cancellationToken))
        {
            return OwnerNotFound(ownerId);
        }

        var estimate = await Service.GetCurrent(ownerId, asOf, cancellationToken);

        // Always 200: a null body means "no estimate in force" (Ok(null) would 204, but the
        // contract is a 200 with an empty/null body). JsonResult keeps the status and serializes null.
        return new JsonResult(estimate) { StatusCode = StatusCodes.Status200OK };
    }

    /// <param name="historyRouteName">The owner's history route, the <c>Location</c> of the created entry.</param>
    /// <param name="routeValues">The history route's values, e.g. <c>new { accountId }</c>.</param>
    protected async Task<IActionResult> Create(
        Guid ownerId, TNew newEstimate, string historyRouteName, object routeValues, CancellationToken cancellationToken)
    {
        var estimate = await Service.Create(ownerId, newEstimate, cancellationToken);
        return CreatedAtRoute(historyRouteName, routeValues, estimate);
    }

    protected async Task<IActionResult> Update(
        Guid ownerId, Guid estimateId, TNew putEstimate, CancellationToken cancellationToken)
    {
        var updated = await Service.Update(ownerId, estimateId, putEstimate, cancellationToken);
        if (!updated)
        {
            return NotAttached(ownerId, estimateId);
        }

        return NoContent();
    }

    protected async Task<IActionResult> Delete(Guid ownerId, Guid estimateId, CancellationToken cancellationToken)
    {
        var deleted = await Service.Delete(ownerId, estimateId, cancellationToken);
        if (!deleted)
        {
            return NotAttached(ownerId, estimateId);
        }

        return NoContent();
    }

    private ObjectResult OwnerNotFound(Guid ownerId) =>
        this.NotFoundProblem($"{ownerLabel} ID {ownerId} not found.");

    private ObjectResult NotAttached(Guid ownerId, Guid estimateId) =>
        this.NotFoundProblem(
            $"Estimate ID {estimateId} is not attached to {ownerLabel.ToLowerInvariant()} ID {ownerId}.");
}
