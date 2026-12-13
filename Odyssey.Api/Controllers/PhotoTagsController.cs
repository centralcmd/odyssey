using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Odyssey.Core.Journal;
using Odyssey.Dtos;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Journal;

namespace Odyssey.Api.Controllers;

[ApiController]
[Route("api/photo-tags")]
public sealed class PhotoTagsController(PhotoTagService service)
    : TagsControllerBase<ExistingPhotoTag, PhotoTagsQueryParams, NewPhotoTag, UpdatePhotoTag>(service)
{
    [HttpGet(Name = "GetPhotoTags")]
    [Authorize(Policy = PermissionClaims.PhotoTagsRead)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(PagedResult<ExistingPhotoTag>))]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(ProblemDetails))]
    [EndpointSummary("List photo tags with search, archival-status filter, sort and paging.")]
    public Task<IActionResult> Get([FromQuery] PhotoTagsQueryParams query, CancellationToken cancellationToken = default) =>
        ListTags(query, cancellationToken);

    [HttpGet("{id}", Name = "GetPhotoTag")]
    [Authorize(Policy = PermissionClaims.PhotoTagsRead)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(ExistingPhotoTag))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [EndpointSummary("Get a photo tag.")]
    public Task<IActionResult> Get([FromRoute(Name = "id")] Guid id, CancellationToken cancellationToken = default) =>
        GetTag(id, cancellationToken);

    [HttpPost(Name = "PostPhotoTag")]
    [Authorize(Policy = PermissionClaims.PhotoTagsCreate)]
    [ProducesResponseType(StatusCodes.Status201Created, Type = typeof(ExistingPhotoTag))]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status409Conflict, Type = typeof(ProblemDetails))]
    [EndpointSummary("Create a photo tag; a name colliding with an existing (incl. archived) tag returns 409.")]
    public Task<IActionResult> Post([FromBody] NewPhotoTag request, CancellationToken cancellationToken = default) =>
        CreateTag(request, cancellationToken);

    [HttpPut("{id}", Name = "PutPhotoTag")]
    [Authorize(Policy = PermissionClaims.PhotoTagsUpdate)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(ExistingPhotoTag))]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status409Conflict, Type = typeof(ProblemDetails))]
    [EndpointSummary("Update a photo tag and toggle its archival state.")]
    public Task<IActionResult> Put(
        [FromRoute(Name = "id")] Guid id, [FromBody] UpdatePhotoTag request, CancellationToken cancellationToken = default) =>
        UpdateTag(id, request, cancellationToken);

    [HttpDelete("{id}", Name = "DeletePhotoTag")]
    [Authorize(Policy = PermissionClaims.PhotoTagsDelete)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status409Conflict, Type = typeof(ProblemDetails))]
    [EndpointSummary("Delete an unused photo tag; a tag in use returns 409 (archive it instead).")]
    public Task<IActionResult> Delete([FromRoute(Name = "id")] Guid id, CancellationToken cancellationToken = default) =>
        DeleteTag(id, cancellationToken);

    protected override string GetTagRouteName => "GetPhotoTag";

    protected override string NotFoundDetail(Guid id) => $"Photo tag ID {id} not found.";

    protected override Guid IdOf(ExistingPhotoTag tag) => tag.PhotoTagId;
}
