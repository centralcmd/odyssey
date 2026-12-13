using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Odyssey.Core.Books;
using Odyssey.Dtos;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Books;

namespace Odyssey.Api.Controllers;

/// <summary>The book tags (issue #527), the <c>/api/photo-tags</c> contract under <c>books.tags.*</c>.</summary>
[ApiController]
[Route("api/book-tags")]
public sealed class BookTagsController(BookTagService service)
    : TagsControllerBase<ExistingBookTag, BookTagsQueryParams, NewBookTag, UpdateBookTag>(service)
{
    [HttpGet(Name = "GetBookTags")]
    [Authorize(Policy = PermissionClaims.BookTagsRead)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(PagedResult<ExistingBookTag>))]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(ProblemDetails))]
    [EndpointSummary("List book tags with search, archival-status filter, sort and paging.")]
    public Task<IActionResult> Get([FromQuery] BookTagsQueryParams query, CancellationToken cancellationToken = default) =>
        ListTags(query, cancellationToken);

    [HttpGet("{id}", Name = "GetBookTag")]
    [Authorize(Policy = PermissionClaims.BookTagsRead)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(ExistingBookTag))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [EndpointSummary("Get a book tag.")]
    public Task<IActionResult> Get([FromRoute(Name = "id")] Guid id, CancellationToken cancellationToken = default) =>
        GetTag(id, cancellationToken);

    [HttpPost(Name = "PostBookTag")]
    [Authorize(Policy = PermissionClaims.BookTagsCreate)]
    [ProducesResponseType(StatusCodes.Status201Created, Type = typeof(ExistingBookTag))]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status409Conflict, Type = typeof(ProblemDetails))]
    [EndpointSummary("Create a book tag; a name colliding with an existing (incl. archived) tag returns 409.")]
    public Task<IActionResult> Post([FromBody] NewBookTag request, CancellationToken cancellationToken = default) =>
        CreateTag(request, cancellationToken);

    [HttpPut("{id}", Name = "PutBookTag")]
    [Authorize(Policy = PermissionClaims.BookTagsUpdate)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(ExistingBookTag))]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status409Conflict, Type = typeof(ProblemDetails))]
    [EndpointSummary("Update a book tag and toggle its archival state.")]
    public Task<IActionResult> Put(
        [FromRoute(Name = "id")] Guid id, [FromBody] UpdateBookTag request, CancellationToken cancellationToken = default) =>
        UpdateTag(id, request, cancellationToken);

    [HttpDelete("{id}", Name = "DeleteBookTag")]
    [Authorize(Policy = PermissionClaims.BookTagsDelete)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status409Conflict, Type = typeof(ProblemDetails))]
    [EndpointSummary("Delete an unused book tag; a tag in use returns 409 (archive it instead).")]
    public Task<IActionResult> Delete([FromRoute(Name = "id")] Guid id, CancellationToken cancellationToken = default) =>
        DeleteTag(id, cancellationToken);

    protected override string GetTagRouteName => "GetBookTag";

    protected override string NotFoundDetail(Guid id) => $"Book tag ID {id} not found.";

    protected override Guid IdOf(ExistingBookTag tag) => tag.BookTagId;
}
