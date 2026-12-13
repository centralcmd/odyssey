using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Odyssey.Core.Journal;
using Odyssey.Dtos;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Journal;

namespace Odyssey.Api.Controllers;

[ApiController]
[Route("api/journal-tags")]
public sealed class JournalTagsController(JournalTagService service)
    : TagsControllerBase<ExistingJournalTag, JournalTagsQueryParams, NewJournalTag, UpdateJournalTag>(service)
{
    [HttpGet(Name = "GetJournalTags")]
    [Authorize(Policy = PermissionClaims.JournalTagsRead)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(PagedResult<ExistingJournalTag>))]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(ProblemDetails))]
    [EndpointSummary("List journal tags with search, archival-status filter, sort and paging.")]
    public Task<IActionResult> Get([FromQuery] JournalTagsQueryParams query, CancellationToken cancellationToken = default) =>
        ListTags(query, cancellationToken);

    [HttpGet("{id}", Name = "GetJournalTag")]
    [Authorize(Policy = PermissionClaims.JournalTagsRead)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(ExistingJournalTag))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [EndpointSummary("Get a journal tag.")]
    public Task<IActionResult> Get([FromRoute(Name = "id")] Guid id, CancellationToken cancellationToken = default) =>
        GetTag(id, cancellationToken);

    [HttpPost(Name = "PostJournalTag")]
    [Authorize(Policy = PermissionClaims.JournalTagsCreate)]
    [ProducesResponseType(StatusCodes.Status201Created, Type = typeof(ExistingJournalTag))]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status409Conflict, Type = typeof(ProblemDetails))]
    [EndpointSummary("Create a journal tag.")]
    public Task<IActionResult> Post([FromBody] NewJournalTag request, CancellationToken cancellationToken = default) =>
        CreateTag(request, cancellationToken);

    [HttpPut("{id}", Name = "PutJournalTag")]
    [Authorize(Policy = PermissionClaims.JournalTagsUpdate)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(ExistingJournalTag))]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status409Conflict, Type = typeof(ProblemDetails))]
    [EndpointSummary("Update a journal tag and toggle its archival state.")]
    public Task<IActionResult> Put(
        [FromRoute(Name = "id")] Guid id, [FromBody] UpdateJournalTag request, CancellationToken cancellationToken = default) =>
        UpdateTag(id, request, cancellationToken);

    [HttpDelete("{id}", Name = "DeleteJournalTag")]
    [Authorize(Policy = PermissionClaims.JournalTagsDelete)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status409Conflict, Type = typeof(ProblemDetails))]
    [EndpointSummary("Delete an unused journal tag; a tag in use returns 409 (archive it instead).")]
    public Task<IActionResult> Delete([FromRoute(Name = "id")] Guid id, CancellationToken cancellationToken = default) =>
        DeleteTag(id, cancellationToken);

    protected override string GetTagRouteName => "GetJournalTag";

    protected override string NotFoundDetail(Guid id) => $"Journal tag ID {id} not found.";

    protected override Guid IdOf(ExistingJournalTag tag) => tag.JournalTagId;
}
