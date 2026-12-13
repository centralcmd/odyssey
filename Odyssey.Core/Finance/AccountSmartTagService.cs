using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Odyssey.Context;

namespace Odyssey.Core.Finance;

/// <summary>
/// Business logic for account "smart tags": a curated set of <see cref="TransactionTag"/> entities
/// associated with an <see cref="Account"/> to drive a persistent, per-account saved transaction
/// filter. The whole flow is <see cref="OwnedSmartTagService{TOwner, TSmartTag}"/>, shared with the
/// contract and property watchlists (issue #718 DU-3); this class names the account table, keys,
/// cap and messages.
/// </summary>
public class AccountSmartTagService(
    OdysseyContext context, IAccountLimitsLookup limits, TimeProvider? timeProvider = null)
    : OwnedSmartTagService<Account, AccountSmartTag>(context, timeProvider)
{
    protected override DbSet<Account> Owners => Context.Accounts;

    protected override DbSet<AccountSmartTag> SmartTags => Context.AccountSmartTags;

    protected override Expression<Func<Account, Guid>> OwnerKey => owner => owner.AccountId;

    protected override Expression<Func<AccountSmartTag, Guid>> SmartTagOwnerKey => smartTag => smartTag.AccountId;

    protected override Expression<Func<AccountSmartTag, Guid>> SmartTagTagKey => smartTag => smartTag.TransactionTagId;

    protected override Expression<Func<AccountSmartTag, DateTime>> AddedAt => smartTag => smartTag.AddedAt;

    protected override Expression<Func<AccountSmartTag, TransactionTag>> Tag => smartTag => smartTag.TransactionTag;

    protected override string OwnerNoun => "account";

    protected override string OwnerNotFoundMessage(Guid ownerId) => $"Account with ID {ownerId} was not found.";

    protected override string CapReachedMessage(int maxSmartTags) =>
        $"An account may have at most {maxSmartTags} smart tags.";

    // The cap is admin-editable, and this service is the CONTROL: a client-side pre-check is a
    // convenience, never the gate, so an over-cap add is rejected here whatever the browser believed.
    protected override async Task<int> MaxSmartTagsAsync(CancellationToken cancellationToken) =>
        (await limits.GetAsync(cancellationToken)).MaxSmartTagsPerAccount;

    protected override AccountSmartTag NewSmartTag(Guid ownerId, Guid tagId, DateTime addedAt) =>
        new() { AccountId = ownerId, TransactionTagId = tagId, AddedAt = addedAt };
}
