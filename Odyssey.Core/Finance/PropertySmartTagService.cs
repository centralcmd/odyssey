using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Odyssey.Context;

namespace Odyssey.Core.Finance;

/// <summary>
/// Business logic for property "smart tags" (issue #167): a curated set of <see cref="TransactionTag"/>
/// entities associated with a <see cref="Property"/> to drive a persistent, per-property saved
/// transaction filter. The whole flow is <see cref="OwnedSmartTagService{TOwner, TSmartTag}"/>, shared
/// with the account and contract watchlists (issue #718 DU-3); this class names the property table,
/// keys, cap and messages.
///
/// <para>
/// <strong>Nothing here joins properties to transactions.</strong> The filter resolves client-side by
/// composing this endpoint with <c>GET /api/transactions?tagIds=…</c>, which keeps transaction data
/// behind <c>transactions.read</c> structurally rather than by a check.
/// </para>
/// </summary>
public class PropertySmartTagService(
    OdysseyContext context, IPropertyLimitsLookup limits, TimeProvider? timeProvider = null)
    : OwnedSmartTagService<Property, PropertySmartTag>(context, timeProvider)
{
    protected override DbSet<Property> Owners => Context.Properties;

    protected override DbSet<PropertySmartTag> SmartTags => Context.PropertySmartTags;

    protected override Expression<Func<Property, Guid>> OwnerKey => owner => owner.PropertyId;

    protected override Expression<Func<PropertySmartTag, Guid>> SmartTagOwnerKey => smartTag => smartTag.PropertyId;

    protected override Expression<Func<PropertySmartTag, Guid>> SmartTagTagKey => smartTag => smartTag.TransactionTagId;

    protected override Expression<Func<PropertySmartTag, DateTime>> AddedAt => smartTag => smartTag.AddedAt;

    protected override Expression<Func<PropertySmartTag, TransactionTag>> Tag => smartTag => smartTag.TransactionTag;

    protected override string OwnerNoun => "property";

    protected override string OwnerNotFoundMessage(Guid ownerId) => $"Property ID {ownerId} not found.";

    protected override string CapReachedMessage(int maxSmartTags) =>
        $"A property may have at most {maxSmartTags} smart tags.";

    // The cap is admin-editable, and this service is the CONTROL: a client-side pre-check is a
    // convenience, never the gate, so an over-cap add is rejected here whatever the browser believed.
    protected override async Task<int> MaxSmartTagsAsync(CancellationToken cancellationToken) =>
        (await limits.GetAsync(cancellationToken)).MaxSmartTagsPerProperty;

    protected override PropertySmartTag NewSmartTag(Guid ownerId, Guid tagId, DateTime addedAt) =>
        new() { PropertyId = ownerId, TransactionTagId = tagId, AddedAt = addedAt };
}
