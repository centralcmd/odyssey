using Odyssey.Dtos.Finance;
using Odyssey.Dtos;
using Odyssey.Dtos.Authorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;

using Odyssey.Api.Identity;
using Odyssey.Core.Finance;
using Odyssey.Core.Identity;

namespace Odyssey.Api.Controllers;

[ApiController]
[Route("api/budgets")]
public sealed class BudgetsController : ControllerBase
{
    private readonly ILogger<BudgetsController> logger;
    private readonly BudgetService budgetService;
    private readonly BudgetTotalsService budgetTotalsService;
    private readonly IUserDisplayNameResolver displayNames;

    public BudgetsController(
        ILogger<BudgetsController> logger,
        BudgetService budgetService,
        BudgetTotalsService budgetTotalsService,
        IUserDisplayNameResolver displayNames)
    {
        this.logger = logger;
        this.budgetService = budgetService;
        this.budgetTotalsService = budgetTotalsService;
        this.displayNames = displayNames;
    }

    [HttpGet(Name = "GetBudgets")]
    [Authorize(Policy = PermissionClaims.BudgetsRead)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(PagedResult<ExistingBudget>))]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status500InternalServerError, Type = typeof(ProblemDetails))]
    [EndpointSummary("List budgets.")]
    [EndpointDescription(@"List budgets with search, sorting and pagination.")]
    public async Task<IActionResult> Get(
        [FromQuery] BudgetsQueryParams query,
        CancellationToken cancellationToken = default)
    {
        var result = await budgetService.ListAsync(query, cancellationToken);
        return Ok(result);
    }

    [HttpGet("summary", Name = "GetBudgetSummary")]
    [Authorize(Policy = PermissionClaims.BudgetsRead)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(BudgetSummary))]
    [EndpointSummary("Summary rollup: active / archived counts and the combined planned balance.")]
    [EndpointDescription(@"Aggregated server-side so the page header does not have to fetch every budget and its items.")]
    public async Task<IActionResult> GetSummary(CancellationToken cancellationToken = default)
    {
        return Ok(await budgetService.GetSummary(cancellationToken));
    }

    [HttpGet("{id}", Name = "GetBudget")]
    [Authorize(Policy = PermissionClaims.BudgetsRead)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(ExistingBudget))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status500InternalServerError, Type = typeof(ProblemDetails))]
    [EndpointSummary("Get a budget based on the budget ID.")]
    [EndpointDescription(@"Get a budget based on the budget ID.")]
    public async Task<IActionResult> Get(
        [FromRoute(Name = "id")][Description(@"The ID for the budget to get.")] Guid id, CancellationToken cancellationToken = default)
    {
        var budget = await budgetService.Get(id, cancellationToken);
        if (budget is null)
        {
            return this.NotFoundProblem($"Budget ID {id} not found.");
        }

        return Ok(budget);
    }

    [HttpPost(Name = "PostBudget")]
    [Authorize(Policy = PermissionClaims.BudgetsCreate)]
    [ProducesResponseType(StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status409Conflict, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status500InternalServerError, Type = typeof(ProblemDetails))]
    [EndpointSummary("Create a new budget.")]
    [EndpointDescription(@"Create a new budget. If a new budget is created, the url for the new budget is 
                        returned in the location header.")]
    public async Task<IActionResult> Post(
        [FromBody][Description("The new budget to create.")] NewBudget newBudget, CancellationToken cancellationToken = default)
    {
        var budget = await budgetService.Create(newBudget, cancellationToken);
        return CreatedAtRoute("GetBudget", new { id = budget.BudgetId }, "");
    }

    [HttpPut("{id}", Name = "PutBudget")]
    [Authorize(Policy = PermissionClaims.BudgetsUpdate)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status409Conflict, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status500InternalServerError, Type = typeof(ProblemDetails))]
    [EndpointSummary("Update the details for a budget.")]
    [EndpointDescription(@"Update the details for a budget. Not an upsert: an unknown ID is a 404 and
                        nothing is created. Use POST to create.")]
    public async Task<IActionResult> Put(
        [FromRoute(Name = "id")][Description(@"The ID for the budget to update.")] Guid id,
        [FromBody][Description(@"The budget with the updated values.")] NewBudget newBudget, CancellationToken cancellationToken = default)
    {
        var budget = await budgetService.Update(id, newBudget, cancellationToken);
        return budget is null
            ? this.NotFoundProblem($"Budget ID {id} not found.")
            : NoContent();
    }

    [HttpDelete("{id}", Name = "DeleteBudget")]
    [Authorize(Policy = PermissionClaims.BudgetsDelete)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError, Type = typeof(ProblemDetails))]
    [EndpointSummary("Delete a budget based on the budget ID.")]
    [EndpointDescription(@"Delete a budget based on the budget ID.")]
    public async Task<IActionResult> Delete(
        [FromRoute(Name = "id")][Description(@"The ID for the budget to delete.")] Guid id, CancellationToken cancellationToken = default)
    {
        await budgetService.Delete(id, cancellationToken);
        return NoContent();
    }

    [HttpGet("{id}/transactions", Name = "GetBudgetTransactions")]
    [Authorize(Policy = PermissionClaims.TransactionsRead)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(BudgetReport))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status500InternalServerError, Type = typeof(ProblemDetails))]
    [EndpointSummary("Get transactions in a budget based on the budget ID.")]
    [EndpointDescription(@"Get transactions based on the budget ID.")]
    public async Task<IActionResult> GetBudgetTransactions(
        [FromRoute(Name = "id")][Description(@"The ID for the budget to get transactions for.")] Guid id, CancellationToken cancellationToken = default)
    {
        var transactions = await budgetService.GetTransactions(id, cancellationToken);
        if (transactions is null)
        {
            return this.NotFoundProblem($"Budget ID {id} not found.");
        }

        await displayNames.EnrichFileAttributionAsync(User, transactions.Transactions, cancellationToken);
        return Ok(transactions);
    }

    // Both claims: the actuals are sums over transactions, which GET /{id}/transactions guards with
    // transactions.read, so a caller without it must not read them in aggregate either.
    [HttpGet("{id}/totals", Name = "GetBudgetTotals")]
    [Authorize(Policy = PermissionClaims.BudgetsRead)]
    [Authorize(Policy = PermissionClaims.TransactionsRead)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(BudgetTotals))]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status500InternalServerError, Type = typeof(ProblemDetails))]
    [EndpointSummary("Get a budget's planned and actual income and expense totals.")]
    [EndpointDescription(@"Planned income and expenses summed over the budget's items, and the actuals its item
                        tags have collected in its period in its base currency — the same figures the Budgets
                        page shows. Actual expenses are money out less money in, so they are
                        negative when more came back than was spent. With currency, every amount is converted
                        from the base currency at the latest rate; when no rate exists the amounts stay in the
                        base currency and rateMissing is true. An unsupported or archived currency is rejected
                        with 400.")]
    public async Task<IActionResult> GetTotals(
        [FromRoute(Name = "id")][Description(@"The ID for the budget to total.")] Guid id,
        [FromQuery(Name = "currency")][StringLength(3)][Description(@"The currency to show the amounts in. Defaults to the budget's base currency.")] string? currency = null,
        CancellationToken cancellationToken = default)
    {
        var totals = await budgetTotalsService.GetAsync(id, currency, cancellationToken);
        if (totals is null)
        {
            return this.NotFoundProblem($"Budget ID {id} not found.");
        }

        return Ok(totals);
    }
}
