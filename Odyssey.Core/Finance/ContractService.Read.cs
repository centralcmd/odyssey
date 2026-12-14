using Mapster;
using Microsoft.EntityFrameworkCore;
using Odyssey.Context;
using ContextContractType = Odyssey.Context.ContractType;
using DtoAccountType = Odyssey.Dtos.Finance.AccountType;
using DtoContractType = Odyssey.Dtos.Finance.ContractType;
using Odyssey.Dtos.Finance;
using Odyssey.Core.Pagination;
using Odyssey.Dtos;
using ContextContractPartyRole = Odyssey.Context.ContractPartyRole;
using ContextInterval = Odyssey.Context.Interval;
using ContextTermValueUnit = Odyssey.Context.TermValueUnit;
using ContextTermDirection = Odyssey.Context.TermDirection;
using DtoContractPartyRole = Odyssey.Dtos.Finance.ContractPartyRole;

namespace Odyssey.Core.Finance;

public partial class ContractService
{
    // ── Contracts ────────────────────────────────────────────────────────────────

    /// <summary>
    /// Server-side paged list (issue #277): SQL search + multi-type filter, then derive status, filter
    /// (multi-select) and sort in memory (status is a derived value that cannot be expressed in SQL),
    /// then slice. Archived contracts are shown by default (matching the design system) and only
    /// excluded when an explicit status filter omits the Archived status.
    /// </summary>
    public async Task<PagedResult<ContractListItem>> ListAsync(
        ContractsQueryParams query,
        CancellationToken cancellationToken = default)
    {
        var today = Today;
        var q = context.Contracts.AsNoTracking().AsQueryable();

        // Archived contracts are shown by default and only excluded when an explicit status filter
        // omits Archived (applied post-projection below) — matching the design system, which no
        // longer hides archived rows.
        var statusFilter = query.Statuses ?? [];

        var typeFilter = (query.Types ?? [])
            .Select(t => t.Adapt<ContextContractType>())
            .ToList();
        if (typeFilter.Count > 0)
        {
            q = q.Where(c => typeFilter.Contains(c.Type));
        }

        var term = ListQuery.NormalizeSearch(query.Search);
        if (term is not null)
        {
            var pattern = ListQuery.ContainsPattern(term);
            // Contacts are resolved through IContactLookup rather than a navigation join, so
            // pre-resolve matching contact ids and filter parties by membership.
            var contactMatchIds = (await contactLookup.SearchIdsByNameAsync(term, cancellationToken)).ToHashSet();
            q = q.Where(c =>
                EF.Functions.Like(c.Name, pattern) ||
                (c.Description != null && EF.Functions.Like(c.Description, pattern)) ||
                (c.ReferenceNumber != null && EF.Functions.Like(c.ReferenceNumber, pattern)) ||
                c.Parties.Any(p => p.ContactId != null && contactMatchIds.Contains(p.ContactId.Value)));
        }

        var projected = await q
            .Select(c => new
            {
                Contract = c,
                PartyCount = c.Parties.Count,
                FileCount = c.Files.Count,
                // A correlated subquery in the one list query, exactly like the two counts above —
                // never a second grouped read, so a page of 50 costs the same as a page of 1.
                TermCount = c.Terms.Count,
                // The event log's size, on the same terms: a correlated subquery in the one list
                // query. The log itself is unbounded and has its own paged endpoint — nothing on this
                // path loads its rows.
                EventCount = c.Events.Count,
                // The contract's saved tag filter, counted on the same terms (issue #166 §3.4): the
                // fifth correlated subquery in the one list query, never a second grouped read.
                SmartTagCount = c.SmartTags.Count,
                // Contact id of the first institution party (issue #325); its display name is resolved
                // after materialisation via the contact lookup (Contact now lives in OdysseyContext).
                InstitutionContactId = c.Parties
                    .Where(p => p.ContactId != null)
                    .OrderBy(p => p.ContractPartyId)
                    .Select(p => p.ContactId)
                    .FirstOrDefault(),
            })
            .ToListAsync(cancellationToken);

        var institutionContactIds = projected
            .Where(x => x.InstitutionContactId != null)
            .Select(x => x.InstitutionContactId!.Value)
            .Distinct()
            .ToList();
        var institutionRefs = institutionContactIds.Count == 0
            ? new Dictionary<Guid, ContactRef>()
            : await contactLookup.ResolveRefsAsync(institutionContactIds, cancellationToken);

        var incomingIds = await LoadContractsWithIncomingTermAsync(
            [.. projected.Select(x => x.Contract.ContractId)], today, cancellationToken);

        var items = projected.Select(x => new ContractListItem
        {
            ContractId = x.Contract.ContractId,
            Name = x.Contract.Name,
            Type = x.Contract.Type.Adapt<DtoContractType>(),
            Description = x.Contract.Description,
            ReferenceNumber = x.Contract.ReferenceNumber,
            StartDate = x.Contract.StartDate,
            EndDate = x.Contract.EndDate,
            CompletionDate = x.Contract.CompletionDate,
            Status = ContractStatusRules.DeriveStatus(x.Contract, today),
            InstitutionName = x.InstitutionContactId is { } cid && institutionRefs.TryGetValue(cid, out var institution)
                ? institution.Name
                : null,
            PartyCount = x.PartyCount,
            FileCount = x.FileCount,
            TermCount = x.TermCount,
            EventCount = x.EventCount,
            SmartTagCount = x.SmartTagCount,
            Archived = x.Contract.Archived,
            Paused = x.Contract.Paused,
            Ready = x.Contract.Ready,
            Signed = x.Contract.Signed,
            HasIncomingTerm = incomingIds.Contains(x.Contract.ContractId),
        });

        if (statusFilter.Length > 0)
        {
            items = items.Where(i => statusFilter.Contains(i.Status));
        }

        var ascending = ListQuery.Ascending(query.SortDir, naturalDefaultAscending: query.SortBy is null or ContractSortBy.Name or ContractSortBy.Type or ContractSortBy.Status or ContractSortBy.ReferenceNumber);
        IOrderedEnumerable<ContractListItem> sorted = query.SortBy switch
        {
            ContractSortBy.StartDate => ascending
                ? items.OrderBy(i => i.StartDate is null).ThenBy(i => i.StartDate)
                : items.OrderBy(i => i.StartDate is null).ThenByDescending(i => i.StartDate),
            ContractSortBy.EndDate => ascending
                ? items.OrderBy(i => i.EndDate is null).ThenBy(i => i.EndDate)
                : items.OrderBy(i => i.EndDate is null).ThenByDescending(i => i.EndDate),
            ContractSortBy.ReferenceNumber => ascending
                ? items.OrderBy(i => i.ReferenceNumber is null).ThenBy(i => i.ReferenceNumber)
                : items.OrderBy(i => i.ReferenceNumber is null).ThenByDescending(i => i.ReferenceNumber),
            ContractSortBy.Type => ascending ? items.OrderBy(i => i.Type) : items.OrderByDescending(i => i.Type),
            // The shared LIFECYCLE rank, not the enum ordinal (issue #145 §8): Draft = 5 and
            // Ready = 6 are APPENDED members — an ordinal is a wire and persistence contract and is
            // never renumbered — so ordering on it would sort the two EARLIEST lifecycle states last,
            // behind Archived. Only the reading order changes, and it lives in one place the client
            // reads too.
            ContractSortBy.Status => ascending
                ? items.OrderBy(i => ContractStatusOrder.Rank(i.Status))
                : items.OrderByDescending(i => ContractStatusOrder.Rank(i.Status)),
            _ => ascending ? items.OrderBy(i => i.Name) : items.OrderByDescending(i => i.Name),
        };
        var ordered = sorted.ThenBy(i => i.ContractId).ToList();
        return ListQuery.ToPagedResult(ordered, query.Offset, query.Limit);
    }

    /// <summary>
    /// The contracts on this PAGE whose in-force terms include an <c>Incoming</c> one (issue #159),
    /// for the collapsed row's "Money in" marker.
    /// </summary>
    /// <remarks>
    /// <para>
    /// ONE query for the whole page, not one per row: the page's ids and <c>EffectiveFrom &lt;= today</c>
    /// narrow it in SQL, then <see cref="TermSeries"/> collapses each contract's candidates in memory —
    /// the same winner rule the record card, the <c>…/terms/current</c> endpoint and the run rate use,
    /// so "in force" still cannot mean different things on the row and inside it. A correlated
    /// <c>Any()</c> in the list projection could not do this: it would mark a contract whose incoming
    /// term has been superseded by an outgoing one, which is precisely the row that must not be marked.
    /// </para>
    /// <para>
    /// Direction is not part of the series key and is not a predicate before the collapse, so the
    /// winner is chosen exactly as it is everywhere else and only then read for its direction.
    /// </para>
    /// </remarks>
    private async Task<HashSet<Guid>> LoadContractsWithIncomingTermAsync(
        List<Guid> contractIds, DateTime today, CancellationToken cancellationToken)
    {
        if (contractIds.Count == 0)
        {
            return [];
        }

        var candidates = await context.Terms
            .AsNoTracking()
            .Where(t => contractIds.Contains(t.ContractId) && t.EffectiveFrom <= today)
            .ToListAsync(cancellationToken);

        return [.. candidates
            .GroupBy(t => t.ContractId)
            .Where(group => TermSeries.Current(group).Any(t => t.Direction == ContextTermDirection.Incoming))
            .Select(group => group.Key)];
    }

    public async Task<ExistingContract?> Get(Guid id, CancellationToken cancellationToken = default)
    {
        var contract = await LoadWithDetails(id, cancellationToken);
        return contract is null ? null : await ToDto(contract, Today, cancellationToken);
    }

    /// <summary>
    /// Every contract naming <paramref name="accountId"/> as a party, one row per contract with each
    /// role the account holds there, for the account record's Contracts section. Returns
    /// <see langword="null"/> when the account does not exist, so the route can tell a missing account
    /// from one that is simply party to nothing.
    /// </summary>
    /// <remarks>
    /// Archived contracts are included, as they are on the contracts list by default: the link is still
    /// on record and the tile states the status. Ordered by name, then id, so the order is stable.
    /// </remarks>
    public async Task<List<AccountContractLink>?> ListForAccountAsync(
        Guid accountId, CancellationToken cancellationToken = default)
    {
        if (!await context.Accounts.AnyAsync(a => a.AccountId == accountId, cancellationToken))
        {
            return null;
        }

        var today = Today;
        var rows = await context.Contracts
            .AsNoTracking()
            .Where(c => c.Parties.Any(p => p.AccountId == accountId))
            .Select(c => new
            {
                Contract = c,
                Roles = c.Parties
                    .Where(p => p.AccountId == accountId)
                    .OrderBy(p => p.ContractPartyId)
                    .Select(p => p.Role)
                    .ToList(),
            })
            .ToListAsync(cancellationToken);

        return
        [
            .. rows
                .Select(x => new AccountContractLink
                {
                    ContractId = x.Contract.ContractId,
                    Name = x.Contract.Name,
                    Type = x.Contract.Type.Adapt<DtoContractType>(),
                    Status = ContractStatusRules.DeriveStatus(x.Contract, today),
                    Roles = [.. x.Roles.Select(r => r.Adapt<DtoContractPartyRole>())],
                })
                .OrderBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(l => l.ContractId),
        ];
    }

    /// <summary>
    /// Every contract naming <paramref name="propertyId"/> as a party, one row per contract with each
    /// role the property holds there, for the property record's Contracts section (issue #208 §5.5).
    /// <see cref="ListForAccountAsync"/> line for line: <see langword="null"/> when the property does
    /// not exist, archived contracts included, ordered by name then id.
    /// </summary>
    public async Task<List<PropertyContractLink>?> ListForPropertyAsync(
        Guid propertyId, CancellationToken cancellationToken = default)
    {
        if (!await context.Properties.AnyAsync(p => p.PropertyId == propertyId, cancellationToken))
        {
            return null;
        }

        var today = Today;
        var rows = await context.Contracts
            .AsNoTracking()
            .Where(c => c.Parties.Any(p => p.PropertyId == propertyId))
            .Select(c => new
            {
                Contract = c,
                Roles = c.Parties
                    .Where(p => p.PropertyId == propertyId)
                    .OrderBy(p => p.ContractPartyId)
                    .Select(p => p.Role)
                    .ToList(),
            })
            .ToListAsync(cancellationToken);

        return
        [
            .. rows
                .Select(x => new PropertyContractLink
                {
                    ContractId = x.Contract.ContractId,
                    Name = x.Contract.Name,
                    Type = x.Contract.Type.Adapt<DtoContractType>(),
                    Status = ContractStatusRules.DeriveStatus(x.Contract, today),
                    Roles = [.. x.Roles.Select(r => r.Adapt<DtoContractPartyRole>())],
                })
                .OrderBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(l => l.ContractId),
        ];
    }

    // ── Loading & mapping ───────────────────────────────────────────────────────────

    private async Task<Contract?> LoadWithDetails(Guid id, CancellationToken cancellationToken = default)
    {
        return await context.Contracts
            .Include(c => c.Parties).ThenInclude(p => p.Account)
            .Include(c => c.Parties).ThenInclude(p => p.Property)
            .Include(c => c.Files).ThenInclude(f => f.FileMetadata)
            .FirstOrDefaultAsync(c => c.ContractId == id, cancellationToken);
    }

    /// <summary>
    /// The in-force entry of each of the contract's term series (issue #135) — <b>one</b> additional
    /// indexed read on the detail path, filtered on the contract and the cutoff in SQL and collapsed
    /// per series in memory by the shared <see cref="TermSeries.Current"/> rule. Deliberately not an
    /// <c>Include</c> on <see cref="LoadWithDetails"/>: that would materialise the whole history
    /// (bounded only by the per-contract cap) to return at most one row per series.
    /// </summary>
    private async Task<List<AccountCurrentTerm>> LoadCurrentTermsAsync(
        Guid contractId, DateTime asOf, CancellationToken cancellationToken)
    {
        var candidates = await context.Terms
            .AsNoTracking()
            .Where(t => t.ContractId == contractId && t.EffectiveFrom <= asOf)
            .ToListAsync(cancellationToken);

        return TermSeries.Current(candidates).Adapt<List<AccountCurrentTerm>>();
    }

    private async Task<ExistingContract> ToDto(Contract contract, DateTime today, CancellationToken cancellationToken)
    {
        // Batch-resolve the distinct, non-null party contact ids in one IContactLookup call rather
        // than a navigation include.
        var contactIds = contract.Parties
            .Where(p => p.ContactId is not null)
            .Select(p => p.ContactId!.Value)
            .Distinct()
            .ToList();
        IReadOnlyDictionary<Guid, ContactRef> contacts = contactIds.Count == 0
            ? new Dictionary<Guid, ContactRef>()
            : await contactLookup.ResolveRefsAsync(contactIds, cancellationToken);

        // Resolved against the same "today" the derived status uses, so one request cannot report a
        // contract as expired while pricing it as in force.
        var currentTerms = await LoadCurrentTermsAsync(contract.ContractId, today, cancellationToken);

        return new ExistingContract
        {
            ContractId = contract.ContractId,
            Name = contract.Name,
            Type = contract.Type.Adapt<DtoContractType>(),
            Description = contract.Description,
            ReferenceNumber = contract.ReferenceNumber,
            StartDate = contract.StartDate,
            EndDate = contract.EndDate,
            CompletionDate = contract.CompletionDate,
            // Relabelled Utc: EF materialises datetime(6) as Unspecified, and the scope is a UTC day.
            SmartTagScopeStart = AsUtc(contract.SmartTagScopeStart),
            SmartTagScopeEnd = AsUtc(contract.SmartTagScopeEnd),
            Status = ContractStatusRules.DeriveStatus(contract, today),
            Parties = contract.Parties
                .OrderBy(p => p.ContractPartyId)
                .Select(p => ContractProjection.ToPartyDto(p, contacts))
                .ToList(),
            Files = contract.Files
                .Where(f => f.FileMetadata is not null)
                .OrderBy(f => f.AttachedAtUtc)
                .Select(ContractProjection.ToFileDto)
                .ToList(),
            CurrentTerms = currentTerms,
            Archived = contract.Archived,
            Paused = contract.Paused,
            Ready = contract.Ready,
            Signed = contract.Signed,
            CreatedAtUtc = contract.CreatedAtUtc,
        };
    }
}
