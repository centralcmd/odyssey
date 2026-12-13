using Mapster;
using Odyssey.Context;
using Odyssey.Core.Pagination;
using Odyssey.Core.Tags;
using Odyssey.Dtos;
using Odyssey.Dtos.Finance;
using Microsoft.EntityFrameworkCore;

namespace Odyssey.Core.Finance;

/// <summary>
/// CRUD for the transaction tags, on the shared <see cref="ModuleTagService{TEntity}"/> contract with the finance
/// differences: the search matches the name only, the sort also offers the description, the name is stored as sent,
/// an update looks the tag up before validating it, and a delete names every blocker class with its count.
/// </summary>
public class TransactionTagService(OdysseyContext context, TimeProvider? timeProvider = null)
    : ModuleTagService<TransactionTag>(context, timeProvider)
{
    /// <summary>Server-side paged list (issue #277): name search + status filter + name/description/status sort.</summary>
    public Task<PagedResult<ExistingTransactionTag>> ListAsync(
        TransactionTagsQueryParams query,
        CancellationToken cancellationToken = default) =>
        ListTagsAsync(
            query,
            query.Status,
            (q, ascending) => query.SortBy switch
            {
                TransactionTagSortBy.Description => ascending ? q.OrderBy(t => t.Description) : q.OrderByDescending(t => t.Description),
                TransactionTagSortBy.Status => ByStatus(q, ascending),
                _ => ByName(q, ascending),
            },
            t => t.Adapt<ExistingTransactionTag>(),
            cancellationToken);

    public async Task<ExistingTransactionTag?> Get(Guid transactionTagId, CancellationToken cancellationToken = default) =>
        (await FindTagAsync(transactionTagId, tracked: true, cancellationToken))?.Adapt<ExistingTransactionTag>();

    public async Task<ExistingTransactionTag> Create(NewTransactionTag newTransactionTag, CancellationToken cancellationToken = default) =>
        (await CreateTagAsync(
            newTransactionTag.Name, newTransactionTag.Description, newTransactionTag.Icon, newTransactionTag.Color, cancellationToken))
        .Adapt<ExistingTransactionTag>();

    public async Task<ExistingTransactionTag?> Update(Guid id, NewTransactionTag putTransactionTag, CancellationToken cancellationToken = default) =>
        (await UpdateTagAsync(
            id,
            putTransactionTag.Name,
            putTransactionTag.Description,
            putTransactionTag.Icon,
            putTransactionTag.Color,
            putTransactionTag.Archived,
            cancellationToken))
        ?.Adapt<ExistingTransactionTag>();

    /// <summary>Deletes the tag; an unknown id is a no-op. A tag in use throws <see cref="TransactionTagInUseException"/>.</summary>
    public async Task Delete(Guid id, CancellationToken cancellationToken = default) =>
        await DeleteTagAsync(id, cancellationToken);

    protected override bool SearchesDescription => false;

    protected override bool LooksUpBeforeValidating => true;

    protected override string StoredName(string name) => name;

    protected override TransactionTag NewTag(string name) => new() { Name = name };

    /// <summary>
    /// A tag name is unique case-insensitively across ALL tags, archived included (issue #75 §5.11) — it is an identity
    /// now, naming every budget item that plans for the tag, so two same-named tags would render as two
    /// indistinguishable budget rows. The message names the holder's stored spelling, keyed to <c>Name</c> so the tag
    /// dialogs render it at the field. Naming the archived case matters: an archived clash has no inline remedy —
    /// restoring or renaming the archived tag is an action on the transaction tags page.
    /// </summary>
    protected override DomainConflictException NameTaken(string name, string existingName, bool archived) =>
        new(archived
                ? $"A tag called '{existingName}' already exists but is archived. Restore it, or rename it, to reuse the name."
                : $"A tag called '{existingName}' already exists. Pick a different name.",
            nameof(NewTransactionTag.Name));

    /// <summary>
    /// Every reason the tag cannot be hard-deleted, one explaining clause per blocker class
    /// (issues #75 §7.9, #165, #166, #167), as the <see cref="TransactionTagInUseException"/> to throw —
    /// or <c>null</c> when nothing blocks. The exception also carries each count, which the client's
    /// blocked-delete dialog reads.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Each clause corresponds to one of the five <c>RESTRICT</c> foreign keys pointing at
    /// <c>TransactionTags</c> — <c>BudgetItems</c>, <c>AccountSmartTags</c>,
    /// <c>ContractSmartTags</c>, <c>PropertySmartTags</c> and the <c>TransactionTagLinks</c> join table.
    /// Those keys say the same thing on MariaDB, but their violation reaches
    /// <c>GlobalExceptionHandler</c> as a generic 409 naming no surface — and the EF InMemory tiers
    /// enforce no foreign keys at all, so there the delete would simply succeed and leave the link
    /// row orphaned. This pre-check is what makes the refusal explain itself, and what makes it
    /// happen on every tier. Refusing before <c>Remove()</c> also closes the tracked-context path,
    /// where severing a required relationship throws <see cref="InvalidOperationException"/> ahead of
    /// <c>SaveChangesAsync</c> and so reaches neither <c>DbUpdateException</c> arm of the handler.
    /// </para>
    /// <para>
    /// Every blocker class is counted before any is reported, so a tag blocked by two of them names
    /// both rather than the first one found. Adding a class is one more count and one more clause
    /// here; do not collapse them into a single message that could only describe one. The contract
    /// clause is exactly that — issue #166 §9.4 asked whichever of the two smart-tag halves landed
    /// first to leave the second as one added clause, and this is the second.
    /// </para>
    /// <para>
    /// Each clause names a COUNT and never the blocking records: naming them would reach past
    /// <c>transactions.tags.delete</c>'s own boundary.
    /// </para>
    /// </remarks>
    protected override async Task<DomainException?> FindDeleteBlockerAsync(Guid id, CancellationToken cancellationToken)
    {
        var blockers = new List<string>();

        var plannedFor = await Context.BudgetItems
            .CountAsync(item => item.TransactionTagId == id, cancellationToken);

        if (plannedFor > 0)
        {
            blockers.Add(
                $"This tag is planned for by {plannedFor} budget item{(plannedFor == 1 ? "" : "s")}. "
                + "Remove those items on the Budgets page first.");
        }

        var watchedBy = await Context.AccountSmartTags
            .CountAsync(link => link.TransactionTagId == id, cancellationToken);

        if (watchedBy > 0)
        {
            blockers.Add(
                $"This tag is a smart tag on {watchedBy} account{(watchedBy == 1 ? "" : "s")}. "
                + "Remove it there first.");
        }

        var watchedByContracts = await Context.ContractSmartTags
            .CountAsync(link => link.TransactionTagId == id, cancellationToken);

        if (watchedByContracts > 0)
        {
            blockers.Add(
                $"This tag is a smart tag on {watchedByContracts} "
                + $"contract{(watchedByContracts == 1 ? "" : "s")}. Remove it there first.");
        }

        var watchedByProperties = await Context.PropertySmartTags
            .CountAsync(link => link.TransactionTagId == id, cancellationToken);

        if (watchedByProperties > 0)
        {
            blockers.Add(
                $"This tag is a smart tag on {watchedByProperties} "
                + $"propert{(watchedByProperties == 1 ? "y" : "ies")}. Remove it there first.");
        }

        var appliedTo = await Context.TransactionTagLinks
            .CountAsync(link => link.TransactionTagId == id, cancellationToken);

        if (appliedTo > 0)
        {
            blockers.Add(
                $"This tag is used on {appliedTo} transaction{(appliedTo == 1 ? "" : "s")}. "
                + "Remove it from those transactions first.");
        }

        return blockers.Count == 0
            ? null
            : new TransactionTagInUseException(
                string.Join(" ", blockers), plannedFor, watchedBy, watchedByContracts, watchedByProperties, appliedTo);
    }
}
