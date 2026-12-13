using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Odyssey.Core.Recipes;
using Odyssey.Dtos;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Recipes;

namespace Odyssey.Api.Controllers;

/// <summary>Recipe tags (issue #525 §5 items 6–10): the <c>/api/photo-tags</c> contract plus a recipe count.</summary>
[ApiController]
[Route("api/recipe-tags")]
public sealed class RecipeTagsController(RecipeTagService service)
    : TagsControllerBase<ExistingRecipeTag, RecipeTagsQueryParams, NewRecipeTag, UpdateRecipeTag>(service)
{
    [HttpGet(Name = "GetRecipeTags")]
    [Authorize(Policy = PermissionClaims.RecipeTagsRead)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(PagedResult<ExistingRecipeTag>))]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(ProblemDetails))]
    [EndpointSummary("List recipe tags; an omitted status returns active and archived tags.")]
    public Task<IActionResult> Get([FromQuery] RecipeTagsQueryParams query, CancellationToken cancellationToken = default) =>
        ListTags(query, cancellationToken);

    [HttpGet("{id}", Name = "GetRecipeTag")]
    [Authorize(Policy = PermissionClaims.RecipeTagsRead)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(ExistingRecipeTag))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [EndpointSummary("Get a recipe tag.")]
    public Task<IActionResult> Get([FromRoute(Name = "id")] Guid id, CancellationToken cancellationToken = default) =>
        GetTag(id, cancellationToken);

    [HttpPost(Name = "PostRecipeTag")]
    [Authorize(Policy = PermissionClaims.RecipeTagsCreate)]
    [ProducesResponseType(StatusCodes.Status201Created, Type = typeof(ExistingRecipeTag))]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status409Conflict, Type = typeof(ProblemDetails))]
    [EndpointSummary("Create a recipe tag; a name colliding with any existing tag (incl. archived) returns 409.")]
    public Task<IActionResult> Post([FromBody] NewRecipeTag request, CancellationToken cancellationToken = default) =>
        CreateTag(request, cancellationToken);

    [HttpPut("{id}", Name = "PutRecipeTag")]
    [Authorize(Policy = PermissionClaims.RecipeTagsUpdate)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(ExistingRecipeTag))]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status409Conflict, Type = typeof(ProblemDetails))]
    [EndpointSummary("Update a recipe tag and toggle its archived state.")]
    public Task<IActionResult> Put(
        [FromRoute(Name = "id")] Guid id, [FromBody] UpdateRecipeTag request, CancellationToken cancellationToken = default) =>
        UpdateTag(id, request, cancellationToken);

    [HttpDelete("{id}", Name = "DeleteRecipeTag")]
    [Authorize(Policy = PermissionClaims.RecipeTagsDelete)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status409Conflict, Type = typeof(ProblemDetails))]
    [EndpointSummary("Delete an unused recipe tag; a tag any recipe carries returns 409 (archive it instead).")]
    public Task<IActionResult> Delete([FromRoute(Name = "id")] Guid id, CancellationToken cancellationToken = default) =>
        DeleteTag(id, cancellationToken);

    protected override string GetTagRouteName => "GetRecipeTag";

    protected override string NotFoundDetail(Guid id) => $"Recipe tag ID {id} not found.";

    protected override Guid IdOf(ExistingRecipeTag tag) => tag.RecipeTagId;
}
