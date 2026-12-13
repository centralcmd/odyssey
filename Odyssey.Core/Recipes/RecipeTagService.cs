using Microsoft.EntityFrameworkCore;
using Odyssey.Context;
using Odyssey.Core.Journal;
using Odyssey.Core.Pagination;
using Odyssey.Core.Tags;
using Odyssey.Dtos;
using Odyssey.Dtos.Recipes;

namespace Odyssey.Core.Recipes;

/// <summary>
/// CRUD for recipe tags (issue #525), the <see cref="PhotoTagService"/> contract (<see cref="ModuleTagService{TEntity}"/>)
/// plus a recipe count: global case-insensitive name uniqueness across active and archived tags, and delete-if-unused
/// (in use → <c>409</c>). An omitted status filter returns active and archived tags alike.
/// </summary>
public sealed class RecipeTagService(OdysseyContext context, TimeProvider? timeProvider = null)
    : ModuleTagService<RecipeTag>(context, timeProvider),
        IModuleTagCrud<ExistingRecipeTag, RecipeTagsQueryParams, NewRecipeTag, UpdateRecipeTag>
{
    public async Task<PagedResult<ExistingRecipeTag>> ListAsync(
        RecipeTagsQueryParams query, CancellationToken cancellationToken = default)
    {
        var q = FilterTags(query.Search, query.Status);

        var ascending = ListQuery.Ascending(query.SortDir, naturalDefaultAscending: query.SortBy is not RecipeTagSortBy.RecipeCount);
        IOrderedQueryable<RecipeTag> sorted = query.SortBy switch
        {
            RecipeTagSortBy.Status => ByStatus(q, ascending),
            RecipeTagSortBy.RecipeCount => ascending ? q.OrderBy(t => t.Recipes.Count) : q.OrderByDescending(t => t.Recipes.Count),
            _ => ByName(q, ascending),
        };

        var rows = ThenByKey(sorted.ThenBy(t => t.Name))
            .Select(t => new TagRow(t.RecipeTagId, t.Name, t.Description, t.Archived, t.Icon, t.Color, t.Recipes.Count));

        return await rows.ToPagedResultAsync(query.Offset, query.Limit, ToDto, cancellationToken);
    }

    public async Task<ExistingRecipeTag?> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var row = await Context.RecipeTags.AsNoTracking()
            .Where(t => t.RecipeTagId == id)
            .Select(t => new TagRow(t.RecipeTagId, t.Name, t.Description, t.Archived, t.Icon, t.Color, t.Recipes.Count))
            .FirstOrDefaultAsync(cancellationToken);
        return row is null ? null : ToDto(row);
    }

    public async Task<ExistingRecipeTag> CreateAsync(NewRecipeTag request, CancellationToken cancellationToken = default)
    {
        var tag = await CreateTagAsync(request.Name, request.Description, request.Icon, request.Color, cancellationToken);
        return ToDto(new TagRow(tag.RecipeTagId, tag.Name, tag.Description, tag.Archived, tag.Icon, tag.Color, 0));
    }

    public async Task<ExistingRecipeTag?> UpdateAsync(Guid id, UpdateRecipeTag request, CancellationToken cancellationToken = default)
    {
        var tag = await UpdateTagAsync(
            id, request.Name, request.Description, request.Icon, request.Color, request.Archived, cancellationToken);
        if (tag is null)
        {
            return null;
        }

        var count = await Context.RecipeTagLinks.CountAsync(l => l.RecipeTagId == id, cancellationToken);
        return ToDto(new TagRow(tag.RecipeTagId, tag.Name, tag.Description, tag.Archived, tag.Icon, tag.Color, count));
    }

    public Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default) => DeleteTagAsync(id, cancellationToken);

    // A recipe linked the tag between the check and the delete; the RESTRICT key is the backstop.
    protected override bool BackstopsReferencedRow => true;

    protected override RecipeTag NewTag(string name) => new() { Name = name };

    protected override DomainConflictException NameTaken(string name, string existingName, bool archived) =>
        new("A recipe tag with that name already exists.", "name");

    protected override async Task<DomainException?> FindDeleteBlockerAsync(Guid id, CancellationToken cancellationToken) =>
        await Context.RecipeTagLinks.AnyAsync(l => l.RecipeTagId == id, cancellationToken) ? InUse("recipes") : null;

    private static ExistingRecipeTag ToDto(TagRow row) => new()
    {
        RecipeTagId = row.Id,
        Name = row.Name,
        Description = row.Description,
        Archived = row.Archived,
        Icon = TagIcons.Normalize(row.Icon),
        Color = HexColor.Normalize(row.Color),
        RecipeCount = row.RecipeCount,
    };

    private sealed record TagRow(
        Guid Id, string Name, string? Description, DateTime? Archived, string? Icon, string? Color, int RecipeCount);
}
