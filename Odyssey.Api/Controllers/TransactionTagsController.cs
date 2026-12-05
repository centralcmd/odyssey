using Odyssey.Dtos.Finance;
using Odyssey.Dtos;
using Odyssey.Dtos.Authorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using System.ComponentModel;

using Odyssey.Core.Finance;

namespace Odyssey.Api.Controllers;

[ApiController]
[Route("api/transaction-tags")]
public sealed class TransactionTagsController : ControllerBase
{
    private readonly ILogger<TransactionTagsController> logger;
    private readonly TransactionTagService transactionTagService;

    public TransactionTagsController(
        ILogger<TransactionTagsController> logger,
        TransactionTagService transactionTagService)
    {
        this.logger = logger;
        this.transactionTagService = transactionTagService;
    }

    [HttpGet(Name = "GetTransactionTags")]
    [Authorize(Policy = PermissionClaims.TransactionTagsRead)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(PagedResult<ExistingTransactionTag>))]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status500InternalServerError, Type = typeof(ProblemDetails))]
    [EndpointSummary("List transaction tags.")]
    [EndpointDescription(@"List transaction tags with search, status filter, sorting and pagination.")]
    public async Task<IActionResult> Get(
        [FromQuery] TransactionTagsQueryParams query,
        CancellationToken cancellationToken = default)
    {
        var result = await transactionTagService.ListAsync(query, cancellationToken);
        return Ok(result);
    }

    [HttpGet("{id}", Name = "GetTransactionTag")]
    [Authorize(Policy = PermissionClaims.TransactionTagsRead)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(ExistingTransactionTag))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status500InternalServerError, Type = typeof(ProblemDetails))]
    [EndpointSummary("Get a transaction tag based on the transaction tag ID.")]
    [EndpointDescription(@"Get a transaction tag based on the transaction tag ID.")]
    public async Task<IActionResult> Get(
        [FromRoute(Name = "id")][Description(@"The ID for the transaction tag to get.")] Guid id, CancellationToken cancellationToken = default)
    {
        var transactionTag = await transactionTagService.Get(id, cancellationToken);
        if (transactionTag is null)
        {
            return this.NotFoundProblem($"Transaction Tag ID {id} not found.");
        }

        return Ok(transactionTag);
    }

    [HttpPost(Name = "PostTransactionTag")]
    [Authorize(Policy = PermissionClaims.TransactionTagsCreate)]
    [ProducesResponseType(StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(ValidationProblemDetails))]
    [ProducesResponseType(StatusCodes.Status409Conflict, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status500InternalServerError, Type = typeof(ProblemDetails))]
    [EndpointSummary("Create a new transaction tag.")]
    [EndpointDescription(@"Create a new transaction tag. If a new transaction tag is created, the url for the new transaction tag is
                        returned in the location header.")]
    public async Task<IActionResult> Post(
        [FromBody][Description("The new transaction tag to create.")] NewTransactionTag newTransactionTag, CancellationToken cancellationToken = default)
    {
        var transactionTag = await transactionTagService.Create(newTransactionTag, cancellationToken);
        return CreatedAtRoute("GetTransactionTag", new { id = transactionTag.TransactionTagId }, "");
    }

    [HttpPut("{id}", Name = "PutTransactionTag")]
    [Authorize(Policy = PermissionClaims.TransactionTagsUpdate)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(ValidationProblemDetails))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status409Conflict, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status500InternalServerError, Type = typeof(ProblemDetails))]
    [EndpointSummary("Update the details for a transaction tag.")]
    [EndpointDescription(@"Update the details for a transaction tag. Not an upsert: an unknown ID is a 404 and
                        nothing is created. Use POST to create.")]
    public async Task<IActionResult> Put(
        [FromRoute(Name = "id")][Description(@"The ID for the transaction tag to update.")] Guid id,
        [FromBody][Description(@"The transaction tag with the updated values.")] NewTransactionTag newTransactionTag, CancellationToken cancellationToken = default)
    {
        var transactionTag = await transactionTagService.Update(id, newTransactionTag, cancellationToken);
        return transactionTag is null
            ? this.NotFoundProblem($"Transaction tag ID {id} not found.")
            : NoContent();
    }

    [HttpDelete("{id}", Name = "DeleteTransactionTag")]
    [Authorize(Policy = PermissionClaims.TransactionTagsDelete)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status409Conflict, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status500InternalServerError, Type = typeof(ProblemDetails))]
    [EndpointSummary("Delete a transaction tag based on the transaction tag ID.")]
    [EndpointDescription(@"Delete a transaction tag based on the transaction tag ID. A tag that is planned for by a 
                        budget item, configured as an account, contract or property smart tag, or applied to a 
                        transaction is refused with a 409 naming how many of each reference it: code 
                        transaction-tag-in-use, with the counts budgetItemCount, accountCount, contractCount, 
                        propertyCount and transactionCount.")]
    public async Task<IActionResult> Delete(
        [FromRoute(Name = "id")][Description(@"The ID for the transaction tag to delete.")] Guid id, CancellationToken cancellationToken = default)
    {
        await transactionTagService.Delete(id, cancellationToken);
        return NoContent();
    }
}
