using System.Linq.Expressions;
using Mapster;
using Microsoft.EntityFrameworkCore;
using Odyssey.Context;
using Odyssey.Dtos.Finance;

namespace Odyssey.Core.Finance;

/// <summary>
/// The owner-generic body of the smart-tag watchlist services (issue #718 DU-3):
/// <see cref="AccountSmartTagService"/>, <see cref="ContractSmartTagService"/> and
/// <see cref="PropertySmartTagService"/> each keep a curated set of <see cref="TransactionTag"/>s on their
/// own sibling join table (<see cref="AccountSmartTag"/>, <see cref="ContractSmartTag"/>,
/// <see cref="PropertySmartTag"/>) and differ only in the owner. Associations are managed individually
/// (add/remove) rather than replaced in bulk, keeping the API idempotent; the returned shape is the tag
/// itself (<see cref="ExistingTransactionTag"/>), as the join row carries nothing client-visible beyond
/// the pairing.
///
/// <para>
/// Everything owner-specific is <b>passed in explicitly</b> by the subclass, never inferred: the tables,
/// the key selectors, the admin-editable cap (read from the owner's own limits lookup — this service is
/// the CONTROL, a client-side pre-check is a convenience, never the gate) and the wording of the
/// not-found and cap messages. The sibling tables themselves stay: a new owner gets its own table.
/// </para>
/// </summary>
/// <typeparam name="TOwner">The owning entity.</typeparam>
/// <typeparam name="TSmartTag">The owner's smart-tag join row.</typeparam>
public abstract class OwnedSmartTagService<TOwner, TSmartTag>
    where TOwner : class
    where TSmartTag : class
{
    private readonly TimeProvider timeProvider;

    protected OwnedSmartTagService(OdysseyContext context, TimeProvider? timeProvider)
    {
        Context = context;
        this.timeProvider = timeProvider ?? TimeProvider.System;
    }

    protected OdysseyContext Context { get; }

    /// <summary>The owner table, e.g. <c>Accounts</c>.</summary>
    protected abstract DbSet<TOwner> Owners { get; }

    /// <summary>The join table, e.g. <c>AccountSmartTags</c>.</summary>
    protected abstract DbSet<TSmartTag> SmartTags { get; }

    /// <summary>The owner's key, e.g. <c>a =&gt; a.AccountId</c>.</summary>
    protected abstract Expression<Func<TOwner, Guid>> OwnerKey { get; }

    /// <summary>The join row's owner key, e.g. <c>s =&gt; s.AccountId</c>.</summary>
    protected abstract Expression<Func<TSmartTag, Guid>> SmartTagOwnerKey { get; }

    /// <summary>The join row's tag key, <c>s =&gt; s.TransactionTagId</c>.</summary>
    protected abstract Expression<Func<TSmartTag, Guid>> SmartTagTagKey { get; }

    /// <summary>The join row's association time, <c>s =&gt; s.AddedAt</c> — the list order.</summary>
    protected abstract Expression<Func<TSmartTag, DateTime>> AddedAt { get; }

    /// <summary>The join row's tag navigation, <c>s =&gt; s.TransactionTag</c>.</summary>
    protected abstract Expression<Func<TSmartTag, TransactionTag>> Tag { get; }

    /// <summary>The owner noun in messages ("account", "contract", "property").</summary>
    protected abstract string OwnerNoun { get; }

    /// <summary>The message of the <see cref="DomainNotFoundException"/> when the owner is unknown.</summary>
    protected abstract string OwnerNotFoundMessage(Guid ownerId);

    /// <summary>The message of the <see cref="DomainUnprocessableException"/> when the owner is at the cap.</summary>
    protected abstract string CapReachedMessage(int maxSmartTags);

    /// <summary>The admin-editable cap, from the owner's limits lookup.</summary>
    protected abstract Task<int> MaxSmartTagsAsync(CancellationToken cancellationToken);

    /// <summary>A new, unsaved join row.</summary>
    protected abstract TSmartTag NewSmartTag(Guid ownerId, Guid tagId, DateTime addedAt);

    /// <summary>
    /// Returns the tags currently associated with the owner as smart tags (oldest association first), or
    /// <c>null</c> if the owner does not exist.
    /// </summary>
    public async Task<IList<ExistingTransactionTag>?> GetSmartTags(
        Guid ownerId, CancellationToken cancellationToken = default)
    {
        if (!await Owners.AnyAsync(OwnerKeyPredicate.Is(OwnerKey, ownerId), cancellationToken))
        {
            return null;
        }

        var tags = await SmartTags
            .Where(OwnerKeyPredicate.Is(SmartTagOwnerKey, ownerId))
            .OrderBy(AddedAt)
            .Select(Tag)
            .ToListAsync(cancellationToken);

        return tags.Adapt<List<ExistingTransactionTag>>();
    }

    /// <summary>
    /// Associates an existing, non-archived tag with the owner as a smart tag and returns the added tag.
    /// </summary>
    /// <exception cref="DomainNotFoundException">The owner or the tag does not exist.</exception>
    /// <exception cref="DomainConflictException">The tag is already a smart tag for the owner.</exception>
    /// <exception cref="DomainUnprocessableException">The tag is archived, or the owner is at the smart-tag limit.</exception>
    public async Task<ExistingTransactionTag> AddSmartTag(
        Guid ownerId, Guid tagId, CancellationToken cancellationToken = default)
    {
        if (!await Owners.AnyAsync(OwnerKeyPredicate.Is(OwnerKey, ownerId), cancellationToken))
        {
            throw new DomainNotFoundException(OwnerNotFoundMessage(ownerId));
        }

        var tag = await Context.TransactionTags
                .FirstOrDefaultAsync(t => t.TransactionTagId == tagId, cancellationToken)
            ?? throw new DomainNotFoundException($"Transaction tag with ID {tagId} was not found.");

        // An archived tag is retired vocabulary: linking one would surface a filter the user cannot
        // manage from the tags page. A tag archived AFTER being linked keeps its row — retroactively
        // dropping links would silently discard configuration.
        if (tag.Archived is not null)
        {
            throw new DomainUnprocessableException(
                $"Tag '{tag.Name}' is archived and cannot be added as a smart tag.");
        }

        var alreadyAssociated = await OwnedBy(ownerId)
            .Where(OwnerKeyPredicate.Is(SmartTagTagKey, tagId))
            .AnyAsync(cancellationToken);
        if (alreadyAssociated)
        {
            throw new DomainConflictException(
                $"Tag '{tag.Name}' is already a smart tag for this {OwnerNoun}.");
        }

        var maxSmartTags = await MaxSmartTagsAsync(cancellationToken);
        var smartTagCount = await OwnedBy(ownerId).CountAsync(cancellationToken);
        if (smartTagCount >= maxSmartTags)
        {
            throw new DomainUnprocessableException(CapReachedMessage(maxSmartTags));
        }

        SmartTags.Add(NewSmartTag(ownerId, tagId, timeProvider.GetUtcNow().UtcDateTime));
        await Context.SaveChangesAsync(cancellationToken);

        return tag.Adapt<ExistingTransactionTag>();
    }

    /// <summary>
    /// Removes a smart-tag association from the owner. Returns <c>false</c> if the association does not
    /// exist.
    /// </summary>
    public async Task<bool> RemoveSmartTag(Guid ownerId, Guid tagId, CancellationToken cancellationToken = default)
    {
        var smartTag = await OwnedBy(ownerId)
            .Where(OwnerKeyPredicate.Is(SmartTagTagKey, tagId))
            .FirstOrDefaultAsync(cancellationToken);
        if (smartTag is null)
        {
            return false;
        }

        SmartTags.Remove(smartTag);
        await Context.SaveChangesAsync(cancellationToken);
        return true;
    }

    private IQueryable<TSmartTag> OwnedBy(Guid ownerId) =>
        SmartTags.Where(OwnerKeyPredicate.Is(SmartTagOwnerKey, ownerId));
}
