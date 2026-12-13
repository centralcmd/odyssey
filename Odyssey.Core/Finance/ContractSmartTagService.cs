using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Odyssey.Context;

namespace Odyssey.Core.Finance;

/// <summary>
/// Business logic for contract "smart tags" (issue #166): a curated set of <see cref="TransactionTag"/>
/// entities associated with a <see cref="Contract"/> to drive a persistent, per-contract saved
/// transaction filter. The whole flow is <see cref="OwnedSmartTagService{TOwner, TSmartTag}"/>, shared
/// with the account and property watchlists (issue #718 DU-3); this class names the contract table,
/// keys, cap and messages.
///
/// <para>
/// This service manages the watchlist only. The transactions it selects are resolved server-side by
/// ContractSmartTagTransactionService (issue #226), which scopes the tag match to the
/// contract's term and to merchants that are contract parties — rules that would otherwise have to be
/// copied into the client.
/// </para>
/// </summary>
public class ContractSmartTagService(
    OdysseyContext context, IContractLimitsLookup limits, TimeProvider? timeProvider = null)
    : OwnedSmartTagService<Contract, ContractSmartTag>(context, timeProvider)
{
    protected override DbSet<Contract> Owners => Context.Contracts;

    protected override DbSet<ContractSmartTag> SmartTags => Context.ContractSmartTags;

    protected override Expression<Func<Contract, Guid>> OwnerKey => owner => owner.ContractId;

    protected override Expression<Func<ContractSmartTag, Guid>> SmartTagOwnerKey => smartTag => smartTag.ContractId;

    protected override Expression<Func<ContractSmartTag, Guid>> SmartTagTagKey => smartTag => smartTag.TransactionTagId;

    protected override Expression<Func<ContractSmartTag, DateTime>> AddedAt => smartTag => smartTag.AddedAt;

    protected override Expression<Func<ContractSmartTag, TransactionTag>> Tag => smartTag => smartTag.TransactionTag;

    protected override string OwnerNoun => "contract";

    protected override string OwnerNotFoundMessage(Guid ownerId) => $"Contract with ID {ownerId} was not found.";

    protected override string CapReachedMessage(int maxSmartTags) =>
        $"A contract may have at most {maxSmartTags} smart tags.";

    // The cap is admin-editable, and this service is the CONTROL: a client-side pre-check is a
    // convenience, never the gate, so an over-cap add is rejected here whatever the browser believed.
    protected override async Task<int> MaxSmartTagsAsync(CancellationToken cancellationToken) =>
        (await limits.GetAsync(cancellationToken)).MaxSmartTagsPerContract;

    protected override ContractSmartTag NewSmartTag(Guid ownerId, Guid tagId, DateTime addedAt) =>
        new() { ContractId = ownerId, TransactionTagId = tagId, AddedAt = addedAt };
}
