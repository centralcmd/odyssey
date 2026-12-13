using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Odyssey.Context;
using Odyssey.Dtos.Finance;

namespace Odyssey.Core.Finance;

/// <summary>
/// Business logic for time-versioned property estimates (issue #167) — a sibling of
/// <see cref="AccountEstimateService"/> over a sibling table, behaviourally identical to it because both
/// are <see cref="OwnedEstimateService{TOwner, TEstimate, TNew, TExisting, TCurrent}"/> (issue #718 DU-3).
/// This class only names the property tables, keys and messages.
///
/// <para>
/// The owner always comes from the route: no request body carries a property id, and update/delete
/// resolve the row by <c>(estimateId, propertyId)</c> together, so an estimate id belonging to another
/// property is a <c>404</c> that mutates nothing.
/// </para>
/// </summary>
public class PropertyEstimateService(OdysseyContext context, TimeProvider? timeProvider = null)
    : OwnedEstimateService<Property, PropertyEstimate, NewPropertyEstimate, ExistingPropertyEstimate, CurrentPropertyEstimate>(
        context, timeProvider)
{
    protected override DbSet<Property> Owners => Context.Properties;

    protected override DbSet<PropertyEstimate> Estimates => Context.PropertyEstimates;

    protected override Expression<Func<Property, Guid>> OwnerKey => property => property.PropertyId;

    protected override Expression<Func<PropertyEstimate, Guid>> EstimateOwnerKey => estimate => estimate.PropertyId;

    protected override Expression<Func<PropertyEstimate, Guid>> EstimateKey => estimate => estimate.PropertyEstimateId;

    protected override string OwnerNoun => "property";

    protected override string OwnerNotFoundMessage(Guid ownerId) => $"Property ID {ownerId} not found.";

    protected override string OwnerCurrency(Property owner) => owner.CurrencyCode;

    protected override PropertyEstimate NewEstimate(Guid ownerId, DateTime createdAtUtc) =>
        new() { PropertyId = ownerId, CreatedAtUtc = createdAtUtc };

    protected override EstimateInput Read(NewPropertyEstimate source) =>
        new(source.Value, source.CurrencyCode, source.EffectiveFrom, source.Note);

    protected override void Assign(PropertyEstimate estimate, EstimateInput validated)
    {
        estimate.Value = validated.Value;
        estimate.CurrencyCode = validated.CurrencyCode;
        estimate.EffectiveFrom = validated.EffectiveFrom;
        estimate.Note = validated.Note;
    }
}
