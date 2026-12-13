using Mapster;
using Microsoft.EntityFrameworkCore;
using Odyssey.Context;
using Odyssey.Core.Tags;
using Odyssey.Dtos;
using Odyssey.Dtos.Journal;

namespace Odyssey.Core.Journal;

/// <summary>
/// CRUD for the module-local photo tags, on the shared <see cref="ModuleTagService{TEntity}"/> contract: name search +
/// archival-status filter + allowlisted sort, <b>global</b> case-insensitive name uniqueness (across active and archived,
/// so keyword find-or-create cannot create a case/archival-variant duplicate — §6/§7), and a delete-if-unused guard
/// (in-use → 409).
/// </summary>
public class PhotoTagService(OdysseyContext context, TimeProvider? timeProvider = null)
    : ModuleTagService<PhotoTag>(context, timeProvider),
        IModuleTagCrud<ExistingPhotoTag, PhotoTagsQueryParams, NewPhotoTag, UpdatePhotoTag>
{
    public Task<PagedResult<ExistingPhotoTag>> ListAsync(
        PhotoTagsQueryParams query,
        CancellationToken cancellationToken = default) =>
        ListTagsAsync(
            query,
            query.Status,
            (q, ascending) => query.SortBy == PhotoTagSortBy.Status ? ByStatus(q, ascending) : ByName(q, ascending),
            t => t.Adapt<ExistingPhotoTag>(),
            cancellationToken);

    public async Task<ExistingPhotoTag?> Get(Guid id, CancellationToken cancellationToken = default) =>
        (await FindTagAsync(id, tracked: false, cancellationToken))?.Adapt<ExistingPhotoTag>();

    public async Task<ExistingPhotoTag> Create(NewPhotoTag request, CancellationToken cancellationToken = default) =>
        (await CreateTagAsync(request.Name, request.Description, request.Icon, request.Color, cancellationToken))
            .Adapt<ExistingPhotoTag>();

    public async Task<ExistingPhotoTag?> Update(Guid id, UpdatePhotoTag request, CancellationToken cancellationToken = default) =>
        (await UpdateTagAsync(id, request.Name, request.Description, request.Icon, request.Color, request.Archived, cancellationToken))
            ?.Adapt<ExistingPhotoTag>();

    public Task<bool> Delete(Guid id, CancellationToken cancellationToken = default) => DeleteTagAsync(id, cancellationToken);

    Task<ExistingPhotoTag?> IModuleTagCrud<ExistingPhotoTag, PhotoTagsQueryParams, NewPhotoTag, UpdatePhotoTag>.GetAsync(
        Guid id, CancellationToken cancellationToken) => Get(id, cancellationToken);

    Task<ExistingPhotoTag> IModuleTagCrud<ExistingPhotoTag, PhotoTagsQueryParams, NewPhotoTag, UpdatePhotoTag>.CreateAsync(
        NewPhotoTag request, CancellationToken cancellationToken) => Create(request, cancellationToken);

    Task<ExistingPhotoTag?> IModuleTagCrud<ExistingPhotoTag, PhotoTagsQueryParams, NewPhotoTag, UpdatePhotoTag>.UpdateAsync(
        Guid id, UpdatePhotoTag request, CancellationToken cancellationToken) => Update(id, request, cancellationToken);

    Task<bool> IModuleTagCrud<ExistingPhotoTag, PhotoTagsQueryParams, NewPhotoTag, UpdatePhotoTag>.DeleteAsync(
        Guid id, CancellationToken cancellationToken) => Delete(id, cancellationToken);

    protected override PhotoTag NewTag(string name) => new() { Name = name };

    // Photo tags have never translated the unique index's race error; it reaches the global handler unchanged.
    protected override bool IsDuplicateName(DbUpdateException exception) => false;

    // Not field-keyed, and an archived clash is not called out: the photo-tag contract predates both.
    protected override DomainConflictException NameTaken(string name, string existingName, bool archived) =>
        new($"A photo tag named '{name}' already exists.");

    protected override async Task<DomainException?> FindDeleteBlockerAsync(Guid id, CancellationToken cancellationToken) =>
        await Context.PhotoTagLinks.AnyAsync(l => l.PhotoTagId == id, cancellationToken) ? InUse("photos") : null;
}
