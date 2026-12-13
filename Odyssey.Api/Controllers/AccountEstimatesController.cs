using Odyssey.Dtos.Finance;
using Odyssey.Dtos.Authorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

using Odyssey.Core.Finance;

namespace Odyssey.Api.Controllers;

[ApiController]
[Route("api/accounts")]
public sealed class AccountEstimatesController(AccountEstimateService accountEstimateService)
    : OwnedEstimatesControllerBase<AccountEstimateService, NewAccountEstimate, ExistingAccountEstimate, CurrentAccountEstimate>(
        accountEstimateService, "Account")
{
    [HttpGet("{accountId}/estimates", Name = "GetAccountEstimates")]
    [Authorize(Policy = PermissionClaims.AccountsEstimatesRead)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<ExistingAccountEstimate>))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status500InternalServerError, Type = typeof(ProblemDetails))]
    [EndpointSummary("Get the estimated-value history for an account.")]
    [EndpointDescription(@"Lists the full estimate history for the account, newest effective date first.
                        Optionally filtered by an as-of date.")]
    public Task<IActionResult> GetAccountEstimates(
        [FromRoute(Name = "accountId")] Guid accountId,
        [FromQuery(Name = "asOf")] DateTime? asOf = null, CancellationToken cancellationToken = default)
        => GetHistory(accountId, asOf, cancellationToken);

    [HttpGet("{accountId}/estimates/current", Name = "GetCurrentAccountEstimate")]
    [Authorize(Policy = PermissionClaims.AccountsEstimatesRead)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(CurrentAccountEstimate))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status500InternalServerError, Type = typeof(ProblemDetails))]
    [EndpointSummary("Get the currently-effective estimated value for an account.")]
    [EndpointDescription(@"Returns the in-force estimate as of now or the supplied as-of date, or an empty
                        body when the account has no estimate in force.")]
    public Task<IActionResult> GetCurrentAccountEstimate(
        [FromRoute(Name = "accountId")] Guid accountId,
        [FromQuery(Name = "asOf")] DateTime? asOf = null, CancellationToken cancellationToken = default)
        => GetCurrent(accountId, asOf, cancellationToken);

    [HttpPost("{accountId}/estimates", Name = "PostAccountEstimate")]
    [Authorize(Policy = PermissionClaims.AccountsEstimatesWrite)]
    [ProducesResponseType(StatusCodes.Status201Created, Type = typeof(ExistingAccountEstimate))]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status409Conflict, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status500InternalServerError, Type = typeof(ProblemDetails))]
    [EndpointSummary("Create a new estimated-value entry on an account.")]
    public Task<IActionResult> PostAccountEstimate(
        [FromRoute(Name = "accountId")] Guid accountId,
        [FromBody] NewAccountEstimate newEstimate, CancellationToken cancellationToken = default)
        => Create(accountId, newEstimate, "GetAccountEstimates", new { accountId }, cancellationToken);

    [HttpPut("{accountId}/estimates/{estimateId}", Name = "PutAccountEstimate")]
    [Authorize(Policy = PermissionClaims.AccountsEstimatesWrite)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status409Conflict, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status500InternalServerError, Type = typeof(ProblemDetails))]
    [EndpointSummary("Update an estimated-value entry on an account.")]
    public Task<IActionResult> PutAccountEstimate(
        [FromRoute(Name = "accountId")] Guid accountId,
        [FromRoute(Name = "estimateId")] Guid estimateId,
        [FromBody] NewAccountEstimate putEstimate, CancellationToken cancellationToken = default)
        => Update(accountId, estimateId, putEstimate, cancellationToken);

    [HttpDelete("{accountId}/estimates/{estimateId}", Name = "DeleteAccountEstimate")]
    [Authorize(Policy = PermissionClaims.AccountsEstimatesWrite)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status500InternalServerError, Type = typeof(ProblemDetails))]
    [EndpointSummary("Delete an estimated-value entry from an account.")]
    public Task<IActionResult> DeleteAccountEstimate(
        [FromRoute(Name = "accountId")] Guid accountId,
        [FromRoute(Name = "estimateId")] Guid estimateId, CancellationToken cancellationToken = default)
        => Delete(accountId, estimateId, cancellationToken);
}
