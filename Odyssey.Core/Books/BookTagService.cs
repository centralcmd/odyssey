using Microsoft.EntityFrameworkCore;
using Odyssey.Context;
using Odyssey.Core.Pagination;
using Odyssey.Core.Tags;
using Odyssey.Dtos;
using Odyssey.Dtos.Books;

namespace Odyssey.Core.Books;

/// <summary>
/// CRUD for the book tags (issue #527 §5), the photo-tag contract (<see cref="ModuleTagService{TEntity}"/>): name
/// search, archival filter, global case-insensitive name uniqueness across active and archived, and delete-if-unused
/// (in use → 409 <see cref="BookTagInUseException"/> with the book count, archive instead).
/// List rows carry <see cref="ExistingBookTag.BookCount"/>.
/// </summary>
public sealed class BookTagService(OdysseyContext context, TimeProvider? timeProvider = null)
    : ModuleTagService<BookTag>(context, timeProvider),
        IModuleTagCrud<ExistingBookTag, BookTagsQueryParams, NewBookTag, UpdateBookTag>
{
    public async Task<PagedResult<ExistingBookTag>> ListAsync(BookTagsQueryParams query, CancellationToken cancellationToken = default)
    {
        var q = FilterTags(query.Search, query.Status);

        var sortBy = query.SortBy ?? BookTagSortBy.Name;
        var ascending = ListQuery.Ascending(query.SortDir, naturalDefaultAscending: sortBy != BookTagSortBy.BookCount);
        IOrderedQueryable<BookTag> sorted = sortBy switch
        {
            BookTagSortBy.Status => ByStatus(q, ascending),
            BookTagSortBy.BookCount => ascending ? q.OrderBy(t => t.Links.Count) : q.OrderByDescending(t => t.Links.Count),
            _ => ByName(q, ascending),
        };

        return await ThenByKey(sorted)
            .Select(t => new { Tag = t, Count = t.Links.Count })
            .ToPagedResultAsync(query.Offset, query.Limit, row => Map(row.Tag, row.Count), cancellationToken);
    }

    public async Task<ExistingBookTag?> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var row = await Context.BookTags.AsNoTracking()
            .Where(t => t.BookTagId == id)
            .Select(t => new { Tag = t, Count = t.Links.Count })
            .FirstOrDefaultAsync(cancellationToken);
        return row is null ? null : Map(row.Tag, row.Count);
    }

    public async Task<ExistingBookTag> CreateAsync(NewBookTag request, CancellationToken cancellationToken = default) =>
        Map(await CreateTagAsync(request.Name, request.Description, request.Icon, request.Color, cancellationToken), 0);

    public async Task<ExistingBookTag?> UpdateAsync(Guid id, UpdateBookTag request, CancellationToken cancellationToken = default) =>
        await UpdateTagAsync(id, request.Name, request.Description, request.Icon, request.Color, request.Archived, cancellationToken) is null
            ? null
            : await GetAsync(id, cancellationToken);

    public Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default) => DeleteTagAsync(id, cancellationToken);

    // A link added between the check and the delete: the RESTRICT key is the backstop, and a fresh count names how
    // many books carry it now.
    protected override bool BackstopsReferencedRow => true;

    protected override BookTag NewTag(string name) => new() { Name = name };

    protected override DomainConflictException NameTaken(string name, string existingName, bool archived) =>
        new("A book tag with that name already exists.", "name");

    protected override async Task<DomainException?> FindDeleteBlockerAsync(Guid id, CancellationToken cancellationToken)
    {
        var inUse = await Context.BookTagLinks.CountAsync(l => l.BookTagId == id, cancellationToken);
        return inUse > 0 ? new BookTagInUseException(inUse) : null;
    }

    private static ExistingBookTag Map(BookTag tag, int count) => new()
    {
        BookTagId = tag.BookTagId,
        Name = tag.Name,
        Description = tag.Description,
        Archived = tag.Archived,
        Icon = TagIcons.Normalize(tag.Icon),
        Color = HexColor.Normalize(tag.Color),
        BookCount = count,
    };
}
