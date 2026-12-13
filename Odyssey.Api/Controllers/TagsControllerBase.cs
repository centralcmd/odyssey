using Microsoft.AspNetCore.Mvc;
using Odyssey.Core.Tags;

namespace Odyssey.Api.Controllers;

/// <summary>
/// The bodies of the five actions every module-local tag resource shares (issue #718 DU-1): list → <c>200</c>; get →
/// <c>200</c>/<c>404</c>; create → <c>201</c> with the tag and a <c>Location</c> to the get route; full-replacement
/// update → <c>200</c>/<c>404</c>; delete → <c>204</c>/<c>404</c> (a tag in use is the service's <c>409</c>).
/// </summary>
/// <remarks>
/// The helpers are <c>protected</c>, so none of them is an action. Each subclass declares its own public actions,
/// which keep the route, the operation names, the <c>[Authorize(Policy = …)]</c> claims and the OpenAPI metadata
/// per module — attributes cannot take the type parameters, and the claims are constants.
/// </remarks>
public abstract class TagsControllerBase<TExisting, TQuery, TNew, TUpdate>(
    IModuleTagCrud<TExisting, TQuery, TNew, TUpdate> service) : ControllerBase
    where TExisting : class
{
    /// <summary>The route name of the module's get-one action, the target of a create's <c>Location</c>.</summary>
    protected abstract string GetTagRouteName { get; }

    /// <summary>The <c>404</c> problem detail for <paramref name="id"/>.</summary>
    protected abstract string NotFoundDetail(Guid id);

    /// <summary>The created tag's id, for the <c>Location</c> header.</summary>
    protected abstract Guid IdOf(TExisting tag);

    protected async Task<IActionResult> ListTags(TQuery query, CancellationToken cancellationToken) =>
        Ok(await service.ListAsync(query, cancellationToken));

    protected async Task<IActionResult> GetTag(Guid id, CancellationToken cancellationToken) =>
        await service.GetAsync(id, cancellationToken) is { } tag ? Ok(tag) : TagNotFound(id);

    protected async Task<IActionResult> CreateTag(TNew request, CancellationToken cancellationToken)
    {
        var created = await service.CreateAsync(request, cancellationToken);
        return CreatedAtRoute(GetTagRouteName, new { id = IdOf(created) }, created);
    }

    protected async Task<IActionResult> UpdateTag(Guid id, TUpdate request, CancellationToken cancellationToken) =>
        await service.UpdateAsync(id, request, cancellationToken) is { } tag ? Ok(tag) : TagNotFound(id);

    protected async Task<IActionResult> DeleteTag(Guid id, CancellationToken cancellationToken) =>
        await service.DeleteAsync(id, cancellationToken) ? NoContent() : TagNotFound(id);

    private ObjectResult TagNotFound(Guid id) => this.NotFoundProblem(NotFoundDetail(id));
}
