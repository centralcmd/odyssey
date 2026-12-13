using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Odyssey.Core.Journal;
using Odyssey.Dtos;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Journal;

namespace Odyssey.Api.Controllers;

[ApiController]
[Route("api/task-tags")]
public sealed class JournalTaskTagsController(JournalTaskTagService service)
    : TagsControllerBase<ExistingJournalTaskTag, JournalTaskTagsQueryParams, NewJournalTaskTag, UpdateJournalTaskTag>(service)
{
    [HttpGet(Name = "GetJournalTaskTags")]
    [Authorize(Policy = PermissionClaims.TaskTagsRead)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(PagedResult<ExistingJournalTaskTag>))]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(ProblemDetails))]
    [EndpointSummary("List task tags (search, status filter, sort, paginate).")]
    public Task<IActionResult> Get([FromQuery] JournalTaskTagsQueryParams query, CancellationToken cancellationToken = default) =>
        ListTags(query, cancellationToken);

    [HttpGet("{id}", Name = "GetJournalTaskTag")]
    [Authorize(Policy = PermissionClaims.TaskTagsRead)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(ExistingJournalTaskTag))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [EndpointSummary("Get a task tag.")]
    public Task<IActionResult> Get([FromRoute(Name = "id")] Guid id, CancellationToken cancellationToken = default) =>
        GetTag(id, cancellationToken);

    [HttpPost(Name = "PostJournalTaskTag")]
    [Authorize(Policy = PermissionClaims.TaskTagsCreate)]
    [ProducesResponseType(StatusCodes.Status201Created, Type = typeof(ExistingJournalTaskTag))]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status409Conflict, Type = typeof(ProblemDetails))]
    [EndpointSummary("Create a task tag.")]
    public Task<IActionResult> Post([FromBody] NewJournalTaskTag request, CancellationToken cancellationToken = default) =>
        CreateTag(request, cancellationToken);

    [HttpPut("{id}", Name = "PutJournalTaskTag")]
    [Authorize(Policy = PermissionClaims.TaskTagsUpdate)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(ExistingJournalTaskTag))]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status409Conflict, Type = typeof(ProblemDetails))]
    [EndpointSummary("Rename, describe, or archive-toggle a task tag.")]
    public Task<IActionResult> Put(
        [FromRoute(Name = "id")] Guid id, [FromBody] UpdateJournalTaskTag request, CancellationToken cancellationToken = default) =>
        UpdateTag(id, request, cancellationToken);

    [HttpDelete("{id}", Name = "DeleteJournalTaskTag")]
    [Authorize(Policy = PermissionClaims.TaskTagsDelete)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status409Conflict, Type = typeof(ProblemDetails))]
    [EndpointSummary("Delete an unused task tag (in-use → 409; archive instead).")]
    public Task<IActionResult> Delete([FromRoute(Name = "id")] Guid id, CancellationToken cancellationToken = default) =>
        DeleteTag(id, cancellationToken);

    protected override string GetTagRouteName => "GetJournalTaskTag";

    protected override string NotFoundDetail(Guid id) => $"Task tag ID {id} not found.";

    protected override Guid IdOf(ExistingJournalTaskTag tag) => tag.JournalTaskTagId;
}
