using Mapster;
using Microsoft.EntityFrameworkCore;
using Odyssey.Context;
using Odyssey.Core.Tags;
using Odyssey.Dtos;
using Odyssey.Dtos.Journal;

namespace Odyssey.Core.Journal;

/// <summary>
/// CRUD for the module-local journal tags, on the shared <see cref="ModuleTagService{TEntity}"/> contract: name search +
/// archival-status filter + allowlisted sort, case-insensitive name uniqueness across active and archived tags (an
/// archived clash says so; the design system's picker refuses it with "“X” is an archived tag. Restore it on the
/// Journal tags page to use it."), and a delete-if-unused guard (in-use → 409).
/// </summary>
public class JournalTagService(OdysseyContext context, TimeProvider? timeProvider = null)
    : ModuleTagService<JournalTag>(context, timeProvider),
        IModuleTagCrud<ExistingJournalTag, JournalTagsQueryParams, NewJournalTag, UpdateJournalTag>
{
    /// <summary>Server-side paged list (issue #277): name/description search + status filter + allowlisted sort.</summary>
    public Task<PagedResult<ExistingJournalTag>> ListAsync(
        JournalTagsQueryParams query,
        CancellationToken cancellationToken = default) =>
        ListTagsAsync(
            query,
            query.Status,
            (q, ascending) => query.SortBy == JournalTagSortBy.Status ? ByStatus(q, ascending) : ByName(q, ascending),
            t => t.Adapt<ExistingJournalTag>(),
            cancellationToken);

    public async Task<ExistingJournalTag?> Get(Guid id, CancellationToken cancellationToken = default) =>
        (await FindTagAsync(id, tracked: false, cancellationToken))?.Adapt<ExistingJournalTag>();

    public async Task<ExistingJournalTag> Create(NewJournalTag request, CancellationToken cancellationToken = default) =>
        (await CreateTagAsync(request.Name, request.Description, request.Icon, request.Color, cancellationToken))
            .Adapt<ExistingJournalTag>();

    public async Task<ExistingJournalTag?> Update(Guid id, UpdateJournalTag request, CancellationToken cancellationToken = default) =>
        (await UpdateTagAsync(id, request.Name, request.Description, request.Icon, request.Color, request.Archived, cancellationToken))
            ?.Adapt<ExistingJournalTag>();

    public Task<bool> Delete(Guid id, CancellationToken cancellationToken = default) => DeleteTagAsync(id, cancellationToken);

    Task<ExistingJournalTag?> IModuleTagCrud<ExistingJournalTag, JournalTagsQueryParams, NewJournalTag, UpdateJournalTag>.GetAsync(
        Guid id, CancellationToken cancellationToken) => Get(id, cancellationToken);

    Task<ExistingJournalTag> IModuleTagCrud<ExistingJournalTag, JournalTagsQueryParams, NewJournalTag, UpdateJournalTag>.CreateAsync(
        NewJournalTag request, CancellationToken cancellationToken) => Create(request, cancellationToken);

    Task<ExistingJournalTag?> IModuleTagCrud<ExistingJournalTag, JournalTagsQueryParams, NewJournalTag, UpdateJournalTag>.UpdateAsync(
        Guid id, UpdateJournalTag request, CancellationToken cancellationToken) => Update(id, request, cancellationToken);

    Task<bool> IModuleTagCrud<ExistingJournalTag, JournalTagsQueryParams, NewJournalTag, UpdateJournalTag>.DeleteAsync(
        Guid id, CancellationToken cancellationToken) => Delete(id, cancellationToken);

    protected override JournalTag NewTag(string name) => new() { Name = name };

    protected override bool IsDuplicateName(DbUpdateException exception) =>
        DbErrors.IsDuplicateKeyOn(exception, "IX_JournalTags_Name");

    // Keyed to `Name` so the tag dialogs render it at the field rather than as an unattributed toast.
    protected override DomainConflictException NameTaken(string name, string existingName, bool archived) =>
        NamedTagTaken("journal tag", name, archived);

    protected override async Task<DomainException?> FindDeleteBlockerAsync(Guid id, CancellationToken cancellationToken) =>
        await Context.JournalEntryTags.AnyAsync(t => t.JournalTagId == id, cancellationToken) ? InUse("entries") : null;
}
