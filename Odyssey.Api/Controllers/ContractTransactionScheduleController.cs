using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Odyssey.Api.Identity;
using Odyssey.Core.Finance.ContractSchedules;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Finance;

namespace Odyssey.Api.Controllers;

/// <summary>
/// A contract's scheduled-transactions opt-in (issue #776 §5). Both writes need <c>transactions.create</c> beside
/// <c>contracts.update</c>, because they make the worker create transactions.
/// </summary>
[ApiController]
[Route("api/contracts")]
public sealed class ContractTransactionScheduleController(ContractTransactionScheduleService scheduleService) : ControllerBase
{
    [HttpGet("{id}/transaction-schedule", Name = "GetContractTransactionSchedule")]
    [Authorize(Policy = PermissionClaims.ContractsRead)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(ExistingContractTransactionSchedule))]
    [ProducesResponseType(StatusCodes.Status403Forbidden, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [EndpointSummary("Get a contract's transaction schedule.")]
    [EndpointDescription(@"Whether the contract creates its expected payments ahead of time, on which account and
                        how many days ahead, plus why creation is on hold and each term's next due date. A
                        contract that never opted in reads as disabled, not as a 404.")]
    public async Task<IActionResult> Get(
        [FromRoute(Name = "id")] Guid id, CancellationToken cancellationToken = default)
    {
        var schedule = await scheduleService.GetAsync(id, cancellationToken);
        return schedule is null ? this.NotFoundProblem($"Contract ID {id} not found.") : Ok(schedule);
    }

    [HttpPut("{id}/transaction-schedule", Name = "PutContractTransactionSchedule")]
    [Authorize(Policy = PermissionClaims.ContractsUpdate)]
    [Authorize(Policy = PermissionClaims.TransactionsCreate)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(ExistingContractTransactionSchedule))]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status403Forbidden, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status409Conflict, Type = typeof(ProblemDetails))]
    [EndpointSummary("Replace a contract's transaction schedule (requires contracts.update + transactions.create).")]
    [EndpointDescription(@"Opts the contract in or out, or changes its account or window. The worker creates the
                        payments on its next tick. Opting out keeps the transactions already created. 'version'
                        is the value last read, null when no schedule exists yet; a stale one is a 409.")]
    public async Task<IActionResult> Put(
        [FromRoute(Name = "id")] Guid id,
        [FromBody] UpdateContractTransactionSchedule request, CancellationToken cancellationToken = default)
    {
        if (User.ActingUserId() is not { } userId)
        {
            return this.MissingUserProblem();
        }

        var schedule = await scheduleService.UpdateAsync(id, request, userId, cancellationToken);
        return schedule is null ? this.NotFoundProblem($"Contract ID {id} not found.") : Ok(schedule);
    }

    [HttpPut("{id}/transaction-schedule/generated-through", Name = "PutContractScheduleGeneratedThrough")]
    [Authorize(Policy = PermissionClaims.ContractsUpdate)]
    [Authorize(Policy = PermissionClaims.TransactionsCreate)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(ExistingContractTransactionSchedule))]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status403Forbidden, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status409Conflict, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity, Type = typeof(ProblemDetails))]
    [EndpointSummary("Create a contract's payments again after a date (requires contracts.update + transactions.create).")]
    [EndpointDescription(@"Moves the date the contract's payments have been created through back, to today at the
                        earliest. The worker then creates every later payment within the window again, for every
                        term. Existing transactions are never changed or removed, so duplicates are expected.")]
    public async Task<IActionResult> PutGeneratedThrough(
        [FromRoute(Name = "id")] Guid id,
        [FromBody] UpdateGeneratedThrough request, CancellationToken cancellationToken = default)
    {
        if (User.ActingUserId() is not { } userId)
        {
            return this.MissingUserProblem();
        }

        var schedule = await scheduleService.MoveBackAsync(id, request, userId, cancellationToken);
        return schedule is null ? this.NotFoundProblem($"Contract ID {id} not found.") : Ok(schedule);
    }
}
