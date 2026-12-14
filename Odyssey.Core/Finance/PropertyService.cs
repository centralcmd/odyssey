using System.Linq.Expressions;
using Mapster;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Odyssey.Context;
using Odyssey.Core.Locations;
using Odyssey.Core.Pagination;
using Odyssey.Dtos;
using Odyssey.Dtos.Finance;
using Odyssey.Dtos.Locations;

namespace Odyssey.Core.Finance;

/// <summary>
/// Business logic for properties (issue #167): a house, a cabin, a car, a boat — a thing the household
/// owns that holds value but generates no transactions. Owns the subtype invariant (exactly one detail
/// sub-record, matching <see cref="Property.Type"/>), the immutability of <c>Type</c> after creation,
/// currency validation, and the derived <see cref="PropertyStatus"/>.
///
/// <para>
/// <b>A type change is refused, unlike a contact's.</b> <c>ContactService</c> permits one and drops the
/// stale detail row, because a contact's identity survives the switch. A house that becomes a car is a
/// different asset whose estimate history no longer describes it, so the caller deletes and recreates.
/// </para>
///
/// <para>
/// Error messages echo the opaque route id and nothing else — never a name, an address, a registration
/// number or a VIN (§7.8): <c>GlobalExceptionHandler</c> logs every domain message.
/// </para>
/// </summary>
public class PropertyService
{
    private const string HomeownerAssociationField =
        $"{nameof(NewProperty.RealEstateDetails)}.{nameof(RealEstateDetailsDto.HomeownerAssociationId)}";

    private readonly OdysseyContext context;
    private readonly IContactLookup contactLookup;
    private readonly TimeProvider timeProvider;
    private readonly ILogger<PropertyService> logger;

    public PropertyService(
        OdysseyContext context, IContactLookup contactLookup, TimeProvider? timeProvider = null,
        ILogger<PropertyService>? logger = null)
    {
        this.context = context;
        this.contactLookup = contactLookup;
        this.timeProvider = timeProvider ?? TimeProvider.System;
        this.logger = logger ?? NullLogger<PropertyService>.Instance;
    }

    /// <summary>
    /// Server-side paged list: search, subtype and derived-status filters, allowlisted sort. The
    /// <see cref="PropertySortBy.Value"/> key is a correlated subquery resolved by
    /// <see cref="EstimateEffectiveDating.CurrentValue{TOwner,T}"/>, so the list and the estimate
    /// endpoints cannot disagree about which entry is current, and ordering happens in SQL before the
    /// page slice.
    /// </summary>
    /// <param name="includeEstimates">
    /// Whether the caller holds <c>properties.estimates.read</c>. Without it the estimate count and the
    /// in-force value are left <c>null</c> on every row, and <see cref="PropertySortBy.Value"/> is
    /// refused by the controller before this runs.
    /// </param>
    /// <param name="includeContractCount">
    /// Whether the caller holds <c>contracts.read</c> (issue #208). Without it
    /// <see cref="ExistingProperty.ContractCount"/> is left <c>null</c>. Pass it by name: it sits beside
    /// another <see cref="bool"/>.
    /// </param>
    public async Task<PagedResult<ExistingProperty>> ListAsync(
        PropertiesQueryParams query, bool includeEstimates = false, CancellationToken cancellationToken = default,
        bool includeContractCount = false, LocationClaims? claims = null)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var q = context.Properties.AsNoTracking().AsQueryable();

        var term = ListQuery.NormalizeSearch(query.Search);
        if (term is not null)
        {
            var pattern = ListQuery.ContainsPattern(term);
            q = q.Where(p =>
                EF.Functions.Like(p.Name, pattern) ||
                EF.Functions.Like(p.Description, pattern) ||
                (p.Notes != null && EF.Functions.Like(p.Notes, pattern)) ||
                (p.RealEstateDetails != null && (
                    (p.RealEstateDetails.Location != null && (
                        (p.RealEstateDetails.Location.Line1 != null && EF.Functions.Like(p.RealEstateDetails.Location.Line1, pattern)) ||
                        (p.RealEstateDetails.Location.City != null && EF.Functions.Like(p.RealEstateDetails.Location.City, pattern)))) ||
                    (p.RealEstateDetails.CadastralNumber != null && EF.Functions.Like(p.RealEstateDetails.CadastralNumber, pattern)))) ||
                (p.VehicleDetails != null && (
                    (p.VehicleDetails.RegistrationNumber != null && EF.Functions.Like(p.VehicleDetails.RegistrationNumber, pattern)) ||
                    (p.VehicleDetails.Vin != null && EF.Functions.Like(p.VehicleDetails.Vin, pattern)) ||
                    (p.VehicleDetails.Make != null && EF.Functions.Like(p.VehicleDetails.Make, pattern)) ||
                    (p.VehicleDetails.Model != null && EF.Functions.Like(p.VehicleDetails.Model, pattern)))));
        }

        if (query.Types is { Length: > 0 } types)
        {
            var typeFilter = types.Distinct().ToList();
            q = q.Where(p => typeFilter.Contains(p.Type));
        }

        // Status is derived from the Archived/DisposedDate columns; translate the requested set to a
        // predicate over them, exactly as DeriveStatus reads them.
        if (query.Statuses is { Length: > 0 } statuses)
        {
            var wantOwned = statuses.Contains(PropertyStatus.Owned);
            var wantDisposed = statuses.Contains(PropertyStatus.Disposed);
            var wantArchived = statuses.Contains(PropertyStatus.Archived);
            q = q.Where(p =>
                (wantArchived && p.Archived != null) ||
                (wantDisposed && p.Archived == null && p.DisposedDate != null && p.DisposedDate <= now) ||
                (wantOwned && p.Archived == null && (p.DisposedDate == null || p.DisposedDate > now)));
        }

        var ascending = ListQuery.Ascending(
            query.SortDir, naturalDefaultAscending: query.SortBy is null or PropertySortBy.Name or PropertySortBy.Type);

        IOrderedQueryable<Property> sorted;
        if (query.SortBy == PropertySortBy.Value)
        {
            // Nulls last in BOTH directions, stated explicitly rather than left to the provider: MariaDB
            // and the EF InMemory provider disagree on null ordering. The TransactionService shape.
            var currentValue = EstimateEffectiveDating.CurrentValue<Property, PropertyEstimate>(
                p => p.Estimates, e => e.Value, now);
            var hasNoValue = NoValue(currentValue);
            var withNullsLast = q.OrderBy(hasNoValue);
            sorted = ascending ? withNullsLast.ThenBy(currentValue) : withNullsLast.ThenByDescending(currentValue);
        }
        else
        {
            sorted = query.SortBy switch
            {
                PropertySortBy.Type => ascending ? q.OrderBy(p => p.Type) : q.OrderByDescending(p => p.Type),
                PropertySortBy.Acquired => ascending ? q.OrderBy(p => p.AcquiredDate) : q.OrderByDescending(p => p.AcquiredDate),
                _ => ascending ? q.OrderBy(p => p.Name) : q.OrderByDescending(p => p.Name),
            };
        }

        var ordered = sorted.ThenBy(p => p.PropertyId);

        var totalCount = await ordered.CountAsync(cancellationToken);
        var (safeOffset, safeLimit) = ListQuery.ResolveWindow(query.Offset, query.Limit);

        var properties = await ordered
            .Include(p => p.RealEstateDetails).ThenInclude(d => d!.Location)
            .Include(p => p.VehicleDetails)
            .Skip(safeOffset)
            .Take(safeLimit)
            .ToListAsync(cancellationToken);

        var items = properties.Select(p => ToDto(p, now)).ToList();
        await EnrichAsync(items, includeEstimates, includeContractCount, now, cancellationToken);
        await FillOtherUsesAsync(items, claims ?? LocationClaims.None, cancellationToken);

        return new PagedResult<ExistingProperty>
        {
            Items = items,
            Offset = safeOffset,
            Limit = safeLimit,
            TotalCount = totalCount,
        };
    }

    /// <summary>One property with its detail sub-object, or <c>null</c> when unknown.</summary>
    /// <param name="includeContractCount">As on <see cref="ListAsync"/>.</param>
    public async Task<ExistingProperty?> Get(
        Guid id, bool includeEstimates = false, CancellationToken cancellationToken = default,
        bool includeContractCount = false, LocationClaims? claims = null)
    {
        var property = await context.Properties
            .AsNoTracking()
            .Include(p => p.RealEstateDetails).ThenInclude(d => d!.Location)
            .Include(p => p.VehicleDetails)
            .FirstOrDefaultAsync(p => p.PropertyId == id, cancellationToken);

        if (property is null)
        {
            return null;
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var dto = ToDto(property, now);
        await EnrichAsync([dto], includeEstimates, includeContractCount, now, cancellationToken);
        await FillOtherUsesAsync([dto], claims ?? LocationClaims.None, cancellationToken);
        return dto;
    }

    /// <summary>
    /// Fills the row counts (smart tags, events and documents) and, for a caller holding <c>properties.estimates.read</c>, the estimate in
    /// force now — one batched query each over the page's ids, never one per row. "In force" is picked
    /// by <see cref="EffectiveDatedExtensions.MostEffective{T}"/>, the in-memory counterpart of
    /// <see cref="EstimateEffectiveDating"/> that the account list uses the same way.
    /// </summary>
    private async Task EnrichAsync(
        IReadOnlyList<ExistingProperty> dtos, bool includeEstimates, bool includeContractCount, DateTime now,
        CancellationToken cancellationToken)
    {
        if (dtos.Count == 0)
        {
            return;
        }

        var ids = dtos.Select(d => d.PropertyId).ToList();

        var smartTagCounts = await context.PropertySmartTags
            .AsNoTracking()
            .Where(t => ids.Contains(t.PropertyId))
            .GroupBy(t => t.PropertyId)
            .Select(g => new { PropertyId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.PropertyId, x => x.Count, cancellationToken);

        var eventCounts = await context.PropertyEvents
            .AsNoTracking()
            .Where(e => ids.Contains(e.PropertyId))
            .GroupBy(e => e.PropertyId)
            .Select(g => new { PropertyId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.PropertyId, x => x.Count, cancellationToken);

        var fileCounts = await context.PropertyFiles
            .AsNoTracking()
            .Where(f => ids.Contains(f.PropertyId))
            .GroupBy(f => f.PropertyId)
            .Select(g => new { PropertyId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.PropertyId, x => x.Count, cancellationToken);

        foreach (var dto in dtos)
        {
            dto.SmartTagCount = smartTagCounts.GetValueOrDefault(dto.PropertyId);
            dto.EventCount = eventCounts.GetValueOrDefault(dto.PropertyId);
            dto.FileCount = fileCounts.GetValueOrDefault(dto.PropertyId);
        }

        await ResolveHomeownerAssociationsAsync(dtos, cancellationToken);

        if (includeContractCount)
        {
            var contractCounts = await CountContractsAsync(ids, cancellationToken);
            foreach (var dto in dtos)
            {
                dto.ContractCount = contractCounts.GetValueOrDefault(dto.PropertyId);
            }
        }

        if (!includeEstimates)
        {
            return;
        }

        var estimates = await context.PropertyEstimates
            .AsNoTracking()
            .Where(e => ids.Contains(e.PropertyId))
            .ToListAsync(cancellationToken);
        var byProperty = estimates.ToLookup(e => e.PropertyId);

        foreach (var dto in dtos)
        {
            var rows = byProperty[dto.PropertyId].ToList();
            dto.EstimateCount = rows.Count;

            if (rows.Where(e => e.EffectiveFrom <= now).MostEffective() is { } current)
            {
                dto.CurrentEstimatedValue = current.Value;
                dto.CurrentEstimatedValueEffectiveFrom = current.EffectiveFrom;
            }
        }
    }

    /// <summary>
    /// Fills <see cref="ExistingProperty.HomeownerAssociation"/> (issue #217) with one batched
    /// <see cref="IContactLookup.ResolveRefsAsync"/> over the distinct ids on the page — never one call
    /// per row, and no call at all when no row carries a link. An id that no longer resolves yields
    /// <c>null</c>. Only the three <see cref="PropertyHomeownerAssociation"/> members are copied off the
    /// <see cref="ContactRef"/>, so the type and organization number it also carries never reach a
    /// <c>properties.read</c> response.
    /// </summary>
    private async Task ResolveHomeownerAssociationsAsync(
        IReadOnlyList<ExistingProperty> dtos, CancellationToken cancellationToken)
    {
        var ids = dtos
            .Select(d => d.RealEstateDetails?.HomeownerAssociationId)
            .OfType<Guid>()
            .Distinct()
            .ToList();
        if (ids.Count == 0)
        {
            return;
        }

        var refs = await contactLookup.ResolveRefsAsync(ids, cancellationToken);
        foreach (var dto in dtos)
        {
            if (dto.RealEstateDetails?.HomeownerAssociationId is { } id && refs.TryGetValue(id, out var contact))
            {
                dto.HomeownerAssociation = new PropertyHomeownerAssociation
                {
                    ContactId = contact.ContactId,
                    Name = contact.Name,
                    Archived = contact.Archived,
                };
            }
        }
    }

    /// <summary>
    /// Validates a newly-set homeowner association (issue #217 §8.2, R1–R4, first failure wins). The
    /// caller runs it only when the id differs from the stored one (§8.3), so a <c>PUT</c> keeping a link
    /// whose contact has since been archived or re-typed is never refused. Messages echo the submitted
    /// id only — never the contact's name or type.
    /// </summary>
    /// <exception cref="DomainValidationException">The id is empty, unknown or names an archived contact.</exception>
    /// <exception cref="DomainUnprocessableException">The contact is not an <c>Organization</c>.</exception>
    private async Task ValidateHomeownerAssociation(Guid id, CancellationToken cancellationToken)
    {
        if (id == Guid.Empty)
        {
            throw new DomainValidationException(
                "A homeowner association ID must not be empty.", null, HomeownerAssociationField);
        }

        var refs = await contactLookup.ResolveRefsAsync([id], cancellationToken);
        if (!refs.TryGetValue(id, out var contact))
        {
            throw new DomainValidationException(
                $"Contact with ID {id} was not found.", null, HomeownerAssociationField);
        }

        if (contact.Archived is not null)
        {
            throw new DomainValidationException(
                $"Contact with ID {id} is archived and cannot be set as a homeowner association.",
                null, HomeownerAssociationField);
        }

        // A real, live contact in an illegal combination: the derived-bound case, so 422 rather than 400
        // — the same reasoning as a contract party role the contract's type rejects.
        if (contact.Type != ContactType.Organization)
        {
            throw new DomainUnprocessableException(
                $"Contact with ID {id} is not an organization and cannot be a homeowner association.",
                HomeownerAssociationField);
        }
    }

    /// <summary>
    /// Distinct contracts per property — a property named in two roles on one contract counts once. One
    /// batched query over the page's ids, the <c>AccountService.CountContractsAsync</c> shape.
    /// </summary>
    private async Task<Dictionary<Guid, int>> CountContractsAsync(
        IReadOnlyCollection<Guid> propertyIds, CancellationToken cancellationToken) =>
        await context.ContractParties
            .Where(p => p.PropertyId != null && propertyIds.Contains(p.PropertyId.Value))
            .Select(p => new { PropertyId = p.PropertyId!.Value, p.ContractId })
            .Distinct()
            .GroupBy(x => x.PropertyId)
            .Select(g => new { PropertyId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.PropertyId, x => x.Count, cancellationToken);

    /// <summary>
    /// Creates a property and exactly one detail row in a single <c>SaveChangesAsync</c>; the detail row
    /// shares the parent key, so the pair cannot half-exist.
    /// </summary>
    /// <param name="userId">
    /// The acting user, attributed on the system events the create records (issue #209 §8.5). Never read
    /// from the request body.
    /// </param>
    /// <exception cref="DomainValidationException">A shape, currency, date or year rule fails.</exception>
    /// <param name="claims">The caller's location claims (issue #380 §5.4); null is no capability at all (pass <see cref="LocationClaims.Trusted"/> explicitly for a trusted, non-HTTP caller).</param>
    public async Task<ExistingProperty> Create(
        NewProperty newProperty, string? userId, CancellationToken cancellationToken = default,
        LocationClaims? claims = null)
    {
        claims ??= LocationClaims.None;
        var type = ValidateShape(newProperty);
        var currencyCode = CurrencyValidationService.Normalize(newProperty.CurrencyCode);
        await CurrencyValidationService.EnsureSupportedAndActive(
            context, currencyCode, nameof(NewProperty.CurrencyCode), cancellationToken);

        // Nothing is stored yet, so any submitted association is a new one and always validated.
        if (type == PropertyType.RealEstate && newProperty.RealEstateDetails!.HomeownerAssociationId is { } associationId)
        {
            await ValidateHomeownerAssociation(associationId, cancellationToken);
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var property = new Property
        {
            Name = newProperty.Name,
            Description = newProperty.Description,
            Type = type,
            CurrencyCode = currencyCode,
            CreatedAt = now,
            UpdatedAt = now,
            Archived = newProperty.Archived ? now : null,
        };

        ApplyBaseAndDetails(property, newProperty, now);
        var resolver = new LocationResolver(context, timeProvider, logger);
        await ApplyAddressAsync(resolver, property, newProperty, claims, userId, isUpdate: false, cancellationToken);

        context.Properties.Add(property);

        // Staged on this context, after every validation above, so the property and its events commit in
        // the one save below or not at all.
        PropertyEventRecorder.StageAll(
            context, property, PropertyEventCatalogue.Detect(PropertyStamps.None, PropertyStamps.Of(property), now),
            userId, now);

        await resolver.SaveChangesAsync(cancellationToken);

        var dto = ToDto(property, now);
        await ResolveHomeownerAssociationsAsync([dto], cancellationToken);
        await FillOtherUsesAsync([dto], claims, cancellationToken);
        return dto;
    }

    /// <summary>
    /// Full replace of an existing property. Returns <c>null</c> when unknown — this is <b>not</b> an
    /// upsert, so an unknown id creates nothing.
    /// </summary>
    /// <exception cref="DomainUnprocessableException">The body's type differs from the stored one.</exception>
    /// <exception cref="DomainValidationException">
    /// A shape, currency, date or year rule fails, or the currency changes while estimates exist.
    /// </exception>
    /// <param name="userId">The acting user, attributed on any system events the update records.</param>
    public async Task<ExistingProperty?> Update(
        Guid id, NewProperty putProperty, string? userId, CancellationToken cancellationToken = default,
        LocationClaims? claims = null)
    {
        claims ??= LocationClaims.None;
        ExistingProperty? result = null;
        string? addressChange = null;

        // One transaction: an AllUses address edit locks and recounts the place, and must commit with the
        // property or not at all (issue #380 §5.4). Every attempt re-reads the property.
        await LocationTransactions.ExecuteAsync(context, async () =>
        {
            result = null;
            addressChange = null;
            var property = await context.Properties
                .Include(p => p.RealEstateDetails).ThenInclude(d => d!.Location)
                .Include(p => p.VehicleDetails)
                .FirstOrDefaultAsync(p => p.PropertyId == id, cancellationToken);
            if (property is null)
            {
                return;
            }

            var type = ValidateShape(putProperty);

            // A cross-row bound — it depends on the persisted row — so it is a 422 from here, not a 400 from
            // model validation. The body is not silently re-typed: a caller who believed it was changing the
            // type is told it did not.
            if (type != property.Type)
            {
                throw new DomainUnprocessableException(
                    "A property's type cannot be changed. Delete this property and create a new one of the required type.",
                    nameof(NewProperty.Type));
            }

            var currencyCode = CurrencyValidationService.Normalize(putProperty.CurrencyCode);
            await CurrencyValidationService.EnsureSupportedAndActive(
                context, currencyCode, nameof(NewProperty.CurrencyCode), cancellationToken);

            // Every estimate is stored in the property currency, so changing it would silently reinterpret
            // the recorded values — the rule AccountService applies to account estimates.
            if (!string.Equals(property.CurrencyCode, currencyCode, StringComparison.Ordinal)
                && await context.PropertyEstimates.AnyAsync(e => e.PropertyId == id, cancellationToken))
            {
                throw new DomainValidationException(
                    "Property currency cannot be changed when the property has value estimates.");
            }

            // Change-only (§8.3): a kept link is never re-validated, so a legacy row whose contact was later
            // archived or re-typed does not freeze every other field on the property.
            if (type == PropertyType.RealEstate
                && putProperty.RealEstateDetails!.HomeownerAssociationId is { } associationId
                && associationId != property.RealEstateDetails?.HomeownerAssociationId)
            {
                await ValidateHomeownerAssociation(associationId, cancellationToken);
            }

            var now = timeProvider.GetUtcNow().UtcDateTime;
            var before = PropertyStamps.Of(property);
            property.Name = putProperty.Name;
            property.Description = putProperty.Description;
            property.CurrencyCode = currencyCode;
            property.UpdatedAt = now;
            ApplyArchiveTransition(property, putProperty.Archived, now);
            ApplyBaseAndDetails(property, putProperty, now);
            var resolver = new LocationResolver(context, timeProvider, logger);
            addressChange = await ApplyAddressAsync(resolver, property, putProperty, claims, userId, isUpdate: true, cancellationToken);

            // After ApplyBaseAndDetails, whose date and year rules can still throw: a refused write stages
            // nothing, and an accepted one commits the change and its events in the same save.
            PropertyEventRecorder.StageAll(
                context, property, PropertyEventCatalogue.Detect(before, PropertyStamps.Of(property), now), userId, now);

            await resolver.SaveChangesAsync(cancellationToken);

            result = ToDto(property, now);
        }, System.Data.IsolationLevel.ReadCommitted, cancellationToken);

        if (result is null)
        {
            return null;
        }

        if (addressChange is not null)
        {
            logger.LogInformation(
                "Property {PropertyId} address {AddressChange} by {ActorUserId}; location {LocationId}.",
                id, addressChange, userId, result.RealEstateDetails?.LocationId);
        }

        await ResolveHomeownerAssociationsAsync([result], cancellationToken);
        await FillOtherUsesAsync([result], claims, cancellationToken);
        return result;
    }

    /// <summary>
    /// Hard-deletes a property. Returns <c>false</c> when unknown. The detail row, estimates, smart-tag
    /// links, document links and events cascade — included here so the cascade also happens under the EF
    /// InMemory provider, which enforces no foreign keys. The attached files themselves survive. There
    /// is no blocker and no <c>409</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Contract parties naming the property are removed too, and each removal is evented</b>
    /// (issue #208 §3 step 5, §7.7). The rows go by tracked <c>RemoveRange</c> — never
    /// <c>ExecuteDeleteAsync</c>, which the InMemory tier cannot run — with the FK <c>CASCADE</c> as the
    /// backstop on MariaDB. Each gets a <c>PartyRemoved</c> event on its own contract in the same
    /// <c>SaveChangesAsync</c>, and after the commit one shared-format log line
    /// (<see cref="ContractPartyAudit.DetachedByPropertyDelete"/>), so a contract's history explains
    /// why a party disappeared. The contracts themselves survive.
    /// </para>
    /// <para>
    /// Deliberately stricter than <c>AccountService.Delete</c>, which relies on the FK cascade alone.
    /// One clock reading stamps every event and line the delete produces.
    /// </para>
    /// </remarks>
    /// <param name="userId">The deleting caller, to whom each staged contract event is attributed.</param>
    public async Task<bool> Delete(Guid id, string? userId, CancellationToken cancellationToken = default)
    {
        var property = await context.Properties
            .Include(p => p.RealEstateDetails).ThenInclude(d => d!.Location)
            .Include(p => p.VehicleDetails)
            .Include(p => p.Estimates)
            .Include(p => p.SmartTags)
            .Include(p => p.Files)
            .Include(p => p.Events)
            .FirstOrDefaultAsync(p => p.PropertyId == id, cancellationToken);
        if (property is null)
        {
            return false;
        }

        var parties = await context.ContractParties
            .Where(p => p.PropertyId == id)
            .OrderBy(p => p.ContractPartyId)
            .ToListAsync(cancellationToken);

        var deletedAt = timeProvider.GetUtcNow().UtcDateTime;
        foreach (var party in parties)
        {
            ContractEventRecorder.Stage(
                context, party.ContractId, ContractEventCatalogue.PartyRemoved(party.Role, deletedAt), userId, deletedAt);
        }

        context.ContractParties.RemoveRange(parties);
        context.Properties.Remove(property);
        await context.SaveChangesAsync(cancellationToken);

        // After the save: a log line describes a committed fact.
        foreach (var party in parties)
        {
            ContractPartyAudit.Log(
                logger, ContractPartyAudit.DetachedByPropertyDelete, party, party.Role, userId,
                roleAfter: ContractPartyAudit.NoRole);
        }

        return true;
    }

    /// <summary>
    /// The status projection: <see cref="PropertyStatus.Archived"/> when archived, else
    /// <see cref="PropertyStatus.Disposed"/> when disposed on or before <paramref name="now"/>, else
    /// <see cref="PropertyStatus.Owned"/>. <see cref="ListAsync"/>'s status filter reads the same columns
    /// the same way.
    /// </summary>
    public static PropertyStatus DeriveStatus(DateTime? archived, DateTime? disposedDate, DateTime now) =>
        archived is not null ? PropertyStatus.Archived
        : disposedDate is { } disposed && disposed <= now ? PropertyStatus.Disposed
        : PropertyStatus.Owned;

    private static ExistingProperty ToDto(Property property, DateTime now)
    {
        var dto = property.Adapt<ExistingProperty>();
        dto.Status = DeriveStatus(property.Archived, property.DisposedDate, now);
        return dto;
    }

    private static Expression<Func<Property, bool>> NoValue(
        Expression<Func<Property, decimal?>> currentValue) =>
        Expression.Lambda<Func<Property, bool>>(
            Expression.Equal(
                currentValue.Body, Expression.Constant(null, typeof(decimal?))),
            currentValue.Parameters);

    /// <summary>
    /// Mirrors <see cref="NewProperty.Validate"/> for direct (non-HTTP) callers that bypass
    /// <c>[ApiController]</c> model validation, and returns the (required) type.
    /// </summary>
    private static PropertyType ValidateShape(NewProperty source)
    {
        var type = source.Type
            ?? throw new DomainValidationException("A property type is required.", null, nameof(NewProperty.Type));

        switch (type)
        {
            case PropertyType.RealEstate when source.RealEstateDetails is null || source.VehicleDetails is not null:
                throw new DomainValidationException(
                    "A RealEstate property requires real-estate details and no vehicle details.",
                    null, nameof(NewProperty.RealEstateDetails));
            case PropertyType.Vehicle when source.VehicleDetails is null || source.RealEstateDetails is not null:
                throw new DomainValidationException(
                    "A Vehicle property requires vehicle details and no real-estate details.",
                    null, nameof(NewProperty.VehicleDetails));
            case PropertyType.RealEstate or PropertyType.Vehicle:
                return type;
            default:
                throw new DomainValidationException(
                    $"'{(int)type}' is not a property type.", null, nameof(NewProperty.Type));
        }
    }

    private void ApplyBaseAndDetails(Property property, NewProperty source, DateTime now)
    {
        var acquired = DateTimeNormalization.NormalizeToUtc(source.AcquiredDate);
        var disposed = DateTimeNormalization.NormalizeToUtc(source.DisposedDate);
        if (acquired is not null && disposed is not null && disposed < acquired)
        {
            throw new DomainValidationException(
                "The disposed date must not precede the acquired date.", null, nameof(NewProperty.DisposedDate));
        }

        property.AcquiredDate = acquired;
        property.DisposedDate = disposed;
        property.Notes = source.Notes;

        // The type never changes after creation (Update refuses it), so only the matching detail row
        // is ever written and there is no stale sibling row to drop.
        if (property.Type == PropertyType.RealEstate)
        {
            var details = source.RealEstateDetails!;
            if (details.BuildYear is { } buildYear && buildYear > now.Year)
            {
                throw new DomainValidationException(
                    "The build year must not be in the future.", null,
                    $"{nameof(NewProperty.RealEstateDetails)}.{nameof(RealEstateDetailsDto.BuildYear)}");
            }

            property.RealEstateDetails ??= new RealEstateDetails();
            property.RealEstateDetails.Kind = details.Kind;
            property.RealEstateDetails.CadastralNumber = details.CadastralNumber;
            property.RealEstateDetails.LivingAreaSqm = details.LivingAreaSqm;
            property.RealEstateDetails.PlotAreaSqm = details.PlotAreaSqm;
            property.RealEstateDetails.BuildYear = details.BuildYear;
            property.RealEstateDetails.HomeownerAssociationId = details.HomeownerAssociationId;
        }
        else
        {
            var details = source.VehicleDetails!;
            if (details.ModelYear is { } modelYear && modelYear > now.Year + 1)
            {
                throw new DomainValidationException(
                    "The model year must not be more than one year in the future.", null,
                    $"{nameof(NewProperty.VehicleDetails)}.{nameof(VehicleDetailsDto.ModelYear)}");
            }

            property.VehicleDetails ??= new VehicleDetails();
            property.VehicleDetails.Kind = details.Kind;
            property.VehicleDetails.RegistrationNumber = NormalizeIdentifier(details.RegistrationNumber);
            property.VehicleDetails.Vin = NormalizeIdentifier(details.Vin);
            property.VehicleDetails.Make = details.Make;
            property.VehicleDetails.Model = details.Model;
            property.VehicleDetails.ModelYear = details.ModelYear;
            property.VehicleDetails.FirstRegisteredDate = DateTimeNormalization.NormalizeToUtc(details.FirstRegisteredDate);
        }
    }

    /// <summary>
    /// Links a real-estate property to its place (issue #380 §5.4), by id or by the four fields, under the
    /// contact address rules (§5.3) with three differences: a partial address is accepted; all four fields
    /// empty with no id unlinks, needing no claim beyond <c>properties.update</c> (v8); and an <c>AllUses</c>
    /// edit writes only <c>Line1</c>, <c>PostalCode</c>, <c>City</c> and <c>CountryCode</c>, keeping the
    /// place's <c>Line2</c> and <c>Region</c>. Fields equal to the linked place's four keep the link, which
    /// covers a partial, keyless address. Nothing here deletes a place.
    /// </summary>
    /// <returns>What happened to the link, for the audit line.</returns>
    private async Task<string?> ApplyAddressAsync(
        LocationResolver resolver, Property property, NewProperty source, LocationClaims claims, string? userId,
        bool isUpdate, CancellationToken cancellationToken)
    {
        if (property.Type != PropertyType.RealEstate || source.RealEstateDetails is not { } details)
        {
            return null;
        }

        var target = property.RealEstateDetails!;
        var current = target.LocationId is null ? null : target.Location;
        var fields = LocationAddress.Of(details.AddressLine, null, details.PostalCode, details.City, null, details.CountryCode);
        if (fields.CountryCode is { } country && (country.Length != 2 || !country.All(char.IsAsciiLetter)))
        {
            throw new DomainValidationException("The country must be a two-letter code.", null, AddressField(nameof(RealEstateDetailsDto.CountryCode)));
        }

        if (details.LocationId is { } id)
        {
            // A client clearing the address must also null the id (v8-L2): the stored id with empty fields
            // reads as fields that differ from the place's.
            if (id == current?.LocationId && fields.IsEmpty && !FourOf(current).IsEmpty)
            {
                throw BothSentMismatch();
            }

            var linked = await resolver.LinkByIdAsync(id, current?.LocationId, requireAddress: true, claims, cancellationToken);
            if (!fields.IsEmpty && fields != FourOf(linked))
            {
                throw BothSentMismatch();
            }

            target.LocationId = linked.LocationId;
            target.Location = linked;
            return linked.LocationId == current?.LocationId ? null : "relinked";
        }

        if (fields.IsEmpty)
        {
            if (current is null)
            {
                return null;
            }

            target.LocationId = null;
            target.Location = null;
            return "unlinked";
        }

        // The optional geocode (§5.3a, v9): validated on every fields-path write that is not an unlink, and
        // applied only to a place the resolver creates below — never to a kept link or an in-place edit.
        var geocode = LocationGeocode.From(
            details.Latitude, details.Longitude, details.TimeZoneId, details.Source, details.SourceReference);

        if (current is not null && fields == FourOf(current))
        {
            return null;
        }

        if (current is not null && isUpdate)
        {
            var resulting = LocationResolver.Resulting(current, fields, propertyFields: true);
            var sameKey = resulting.Key is { } key && key == current.AddressKey;
            if (sameKey || details.ApplyTo == AddressApplyTo.AllUses)
            {
                await resolver.EditInPlaceAsync(
                    new LocationResolver.InPlaceEdit(current.LocationId, fields, PropertyFields: true,
                        details.ExpectedOtherUses, LocationReferenceGuard.Kind.Property),
                    claims, userId, cancellationToken);
                return "edited in place";
            }

            if (details.ApplyTo != AddressApplyTo.ThisRecord)
            {
                throw new DomainUnprocessableException(
                    "Say whether the new address applies to this property only or to every use of the place.", "applyTo");
            }
        }

        var location = (await resolver.FindOrCreateAsync(
            fields, LocationSource.PropertyAddress, userId, claims, cancellationToken, geocode)).Location;
        target.LocationId = location.LocationId;
        target.Location = location;
        return "linked";
    }

    private static LocationAddress FourOf(Odyssey.Context.Location location) =>
        LocationAddress.Of(location.Line1, null, location.PostalCode, location.City, null, location.CountryCode);

    private static string AddressField(string member) => $"{nameof(NewProperty.RealEstateDetails)}.{member}";

    private static DomainUnprocessableException BothSentMismatch() => new(
        "Send either a place or address fields; these fields do not match that place.", LocationResolver.LocationIdField);

    /// <summary>Fills <see cref="RealEstateDetailsDto.OtherUses"/> from one batch of counts.</summary>
    private async Task FillOtherUsesAsync(IReadOnlyList<ExistingProperty> dtos, LocationClaims claims, CancellationToken cancellationToken)
    {
        var linked = dtos.Select(d => d.RealEstateDetails).Where(d => d?.LocationId is not null).ToList();
        if (linked.Count == 0)
        {
            return;
        }

        var counts = await new LocationReferenceGuard(context).CountAsync(linked.Select(d => d!.LocationId!.Value).ToList(), cancellationToken);
        foreach (var details in linked)
        {
            details!.OtherUses = LocationReferenceGuard.OtherUses(
                counts.GetValueOrDefault(details.LocationId!.Value) ?? LocationReferenceGuard.Counts.Zero,
                LocationReferenceGuard.Kind.Property, claims);
        }
    }

    private static void ApplyArchiveTransition(Property property, bool requestedArchived, DateTime now)
    {
        if (property.Archived is null && requestedArchived)
        {
            property.Archived = now;
        }
        else if (property.Archived is not null && !requestedArchived)
        {
            property.Archived = null;
        }
    }

    // Uppercased and whitespace-stripped; an all-whitespace value is stored as null rather than "".
    private static string? NormalizeIdentifier(string? value)
    {
        if (value is null)
        {
            return null;
        }

        var stripped = string.Concat(value.Where(c => !char.IsWhiteSpace(c))).ToUpperInvariant();
        return stripped.Length == 0 ? null : stripped;
    }
}
