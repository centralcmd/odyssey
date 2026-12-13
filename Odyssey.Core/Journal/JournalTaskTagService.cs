using Mapster;
using Microsoft.EntityFrameworkCore;
using Odyssey.Context;
using Odyssey.Core.Tags;
using Odyssey.Dtos;
using Odyssey.Dtos.Journal;

namespace Odyssey.Core.Journal;

/// <summary>
/// CRUD for the module-local task tags, on the shared <see cref="ModuleTagService{TEntity}"/> contract: name search +
/// archival-status filter + allowlisted sort, case-insensitive name uniqueness across active and archived tags (an
/// archived clash says so; the design system's picker refuses it with "“X” is an archived tag. Restore it on the
/// Task tags page to use it."), and a delete-if-unused guard (in-use → 409).
/// </summary>
public class JournalTaskTagService(OdysseyContext context, TimeProvider? timeProvider = null)
    : ModuleTagService<JournalTaskTag>(context, timeProvider),
        IModuleTagCrud<ExistingJournalTaskTag, JournalTaskTagsQueryParams, NewJournalTaskTag, UpdateJournalTaskTag>
{
    /// <summary>Server-side paged list (issue #277): name/description search + status filter + allowlisted sort.</summary>
    public Task<PagedResult<ExistingJournalTaskTag>> ListAsync(
        JournalTaskTagsQueryParams query,
        CancellationToken cancellationToken = default) =>
        ListTagsAsync(
            query,
            query.Status,
            (q, ascending) => query.SortBy == JournalTaskTagSortBy.Status ? ByStatus(q, ascending) : ByName(q, ascending),
            t => t.Adapt<ExistingJournalTaskTag>(),
            cancellationToken);

    public async Task<ExistingJournalTaskTag?> Get(Guid id, CancellationToken cancellationToken = default) =>
        (await FindTagAsync(id, tracked: false, cancellationToken))?.Adapt<ExistingJournalTaskTag>();

    public async Task<ExistingJournalTaskTag> Create(NewJournalTaskTag request, CancellationToken cancellationToken = default) =>
        (await CreateTagAsync(request.Name, request.Description, request.Icon, request.Color, cancellationToken))
            .Adapt<ExistingJournalTaskTag>();

    public async Task<ExistingJournalTaskTag?> Update(Guid id, UpdateJournalTaskTag request, CancellationToken cancellationToken = default) =>
        (await UpdateTagAsync(id, request.Name, request.Description, request.Icon, request.Color, request.Archived, cancellationToken))
            ?.Adapt<ExistingJournalTaskTag>();

    public Task<bool> Delete(Guid id, CancellationToken cancellationToken = default) => DeleteTagAsync(id, cancellationToken);

    Task<ExistingJournalTaskTag?> IModuleTagCrud<ExistingJournalTaskTag, JournalTaskTagsQueryParams, NewJournalTaskTag, UpdateJournalTaskTag>.GetAsync(
        Guid id, CancellationToken cancellationToken) => Get(id, cancellationToken);

    Task<ExistingJournalTaskTag> IModuleTagCrud<ExistingJournalTaskTag, JournalTaskTagsQueryParams, NewJournalTaskTag, UpdateJournalTaskTag>.CreateAsync(
        NewJournalTaskTag request, CancellationToken cancellationToken) => Create(request, cancellationToken);

    Task<ExistingJournalTaskTag?> IModuleTagCrud<ExistingJournalTaskTag, JournalTaskTagsQueryParams, NewJournalTaskTag, UpdateJournalTaskTag>.UpdateAsync(
        Guid id, UpdateJournalTaskTag request, CancellationToken cancellationToken) => Update(id, request, cancellationToken);

    Task<bool> IModuleTagCrud<ExistingJournalTaskTag, JournalTaskTagsQueryParams, NewJournalTaskTag, UpdateJournalTaskTag>.DeleteAsync(
        Guid id, CancellationToken cancellationToken) => Delete(id, cancellationToken);

    protected override JournalTaskTag NewTag(string name) => new() { Name = name };

    protected override bool IsDuplicateName(DbUpdateException exception) =>
        DbErrors.IsDuplicateKeyOn(exception, "IX_JournalTaskTags_Name");

    // Keyed to `Name` so the tag dialogs render it at the field rather than as an unattributed toast.
    protected override DomainConflictException NameTaken(string name, string existingName, bool archived) =>
        NamedTagTaken("task tag", name, archived);

    protected override async Task<DomainException?> FindDeleteBlockerAsync(Guid id, CancellationToken cancellationToken) =>
        await Context.JournalTaskTagLinks.AnyAsync(t => t.JournalTaskTagId == id, cancellationToken) ? InUse("tasks") : null;
}
