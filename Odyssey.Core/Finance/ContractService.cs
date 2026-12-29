using Mapster;
using Microsoft.EntityFrameworkCore;
using Odyssey.Context;
using ContextContractType = Odyssey.Context.ContractType;
using DtoAccountType = Odyssey.Dtos.Finance.AccountType;
using DtoContractType = Odyssey.Dtos.Finance.ContractType;
using DtoContractFileType = Odyssey.Dtos.Finance.ContractFileType;
using Odyssey.Dtos.Finance;
using Odyssey.Dtos;
using Microsoft.Extensions.Logging;
using ContextInterval = Odyssey.Context.Interval;
using ContextTermValueUnit = Odyssey.Context.TermValueUnit;
using ContextTermDirection = Odyssey.Context.TermDirection;
using DtoInterval = Odyssey.Dtos.Finance.Interval;
using DtoContractPartyRole = Odyssey.Dtos.Finance.ContractPartyRole;

namespace Odyssey.Core.Finance;

/// <summary>
/// CRUD for contracts: the list and detail reads, create, update and delete, the lifecycle stamps
/// (ready, signed, paused, archived) and the type-change guard over existing parties (issue #174).
/// Parties, files and the summary rollup live in <see cref="ContractPartyService"/>,
/// <see cref="ContractFileService"/> and <see cref="ContractSummaryService"/> (issue #287 M1); the
/// derived status they all report is <see cref="ContractStatusRules"/>. The controllers own claim
/// authorization and the file content-type allow-list. Note there is no archive guard on the write paths: archival
/// hides a contract from the default list, it does not lock it, and only <see cref="EnsureArchivable"/>
/// (the transition INTO archived) still refuses anything on that account.
///
/// All time-relative computation uses a single UTC "today" captured once per request from the injected
/// <see cref="TimeProvider"/>, so a contract cannot evaluate to different statuses within one request.
/// </summary>
public partial class ContractService
{
    private readonly OdysseyContext context;
    private readonly IContactLookup contactLookup;
    private readonly TimeProvider timeProvider;
    private readonly ILogger<ContractService> logger;

    public ContractService(
        OdysseyContext context,
        IContactLookup contactLookup,
        TimeProvider timeProvider,
        ILogger<ContractService> logger)
    {
        this.context = context;
        this.contactLookup = contactLookup;
        this.timeProvider = timeProvider;
        this.logger = logger;
    }

    private DateTime Today => timeProvider.GetUtcNow().UtcDateTime.Date;

    private DateTime UtcNow => timeProvider.GetUtcNow().UtcDateTime;

    /// <summary>
    /// The raw id of the user who added the contract, or null when none is recorded. Kept off
    /// <see cref="ExistingContract"/> on purpose: the API resolves it to a display label with the
    /// caller's claims, and the response carries the label only.
    /// </summary>
    public Task<string?> CreatedByUserIdOf(Guid id, CancellationToken cancellationToken = default) =>
        context.Contracts.AsNoTracking()
            .Where(c => c.ContractId == id)
            .Select(c => c.CreatedByUserId)
            .FirstOrDefaultAsync(cancellationToken);

    /// <summary>
    /// Creates a contract. <paramref name="userId"/> is the acting user, for the signature-transition
    /// log line (issue #145 §7.7) — the same position and nullability the party writes already use. A
    /// <c>Signed</c> transition can happen on <c>POST</c> as well as <c>PUT</c>, so both call chains
    /// carry it; plumbing one and not the other would leave contracts entered already-signed with an
    /// unattributed line.
    /// </summary>
    public async Task<ExistingContract> Create(
        NewContract request, string? userId, CancellationToken cancellationToken = default)
    {
        var (startDate, endDate, completionDate) = NormalizeDates(request.StartDate, request.EndDate, request.CompletionDate);
        // The same helper PUT runs, so a rule enforced on one write path and not the other cannot
        // happen — the defect class this codebase keeps closing.
        var (ready, signed) = NormalizeSignature(request.Ready, request.Signed);
        // NewContract carries no scope: the server always copies the term as stored (issue #308 §8
        // rule 4), the same reading the migration backfill and the demo seed take.
        var (scopeStart, scopeEnd) = SmartTagScopeRules.FromTerm(startDate, endDate, completionDate);

        var contract = new Contract
        {
            Name = request.Name,
            Type = request.Type.Adapt<ContextContractType>(),
            Description = request.Description,
            ReferenceNumber = NormalizeReferenceNumber(request.ReferenceNumber),
            StartDate = startDate,
            EndDate = endDate,
            CompletionDate = completionDate,
            SmartTagScopeStart = scopeStart,
            SmartTagScopeEnd = scopeEnd,
            Archived = null,
            Paused = null,
            // Both omitted — the normal path — creates the contract in Draft.
            Ready = ready,
            Signed = signed,
            CreatedAtUtc = timeProvider.GetUtcNow().UtcDateTime,
            CreatedByUserId = string.IsNullOrWhiteSpace(userId) ? null : userId,
        };

        context.Contracts.Add(contract);

        // The same detector PUT runs, fired against an all-null "before" (issue #154 §8.1). That is why
        // Non-Goal 6 is scoped to the ACT of creating: a contract entered already-signed records its
        // Ready and Signed TRANSITIONS here, while nothing records the creation itself. Staged before
        // the save, so the contract and its events go out together and the log can neither miss a
        // transition that happened nor claim one that did not (§8.6).
        var nowUtc = UtcNow;
        var stamps = new ContractStamps(contract.Paused, contract.Archived, ready, signed);
        ContractEventRecorder.StageAll(
            context,
            contract.ContractId,
            DetectStampTransitions(ContractStamps.None, stamps, nowUtc),
            userId,
            nowUtc);

        await context.SaveChangesAsync(cancellationToken);

        // After the save: a log line describes a committed fact (§8.6).
        LogStampWrites(contract.ContractId, ContractStamps.None, stamps, userId);

        var loaded = await LoadWithDetails(contract.ContractId, cancellationToken);
        return await ToDto(loaded!, Today, cancellationToken);
    }

    /// <summary>
    /// Full-replacement update. <paramref name="userId"/> is the acting user, for the
    /// signature-transition log line (issue #145 §7.7).
    /// </summary>
    public async Task<ExistingContract?> Update(
        Guid id, UpdateContract request, string? userId, CancellationToken cancellationToken = default)
    {
        var contract = await LoadWithDetails(id, cancellationToken);
        if (contract is null)
        {
            return null;
        }

        // Before anything is written: a type change that would leave an existing party holding a role
        // the INCOMING type rejects is refused outright (issue #157 §3.3). The controller pre-checks
        // and shapes the structured body; this stays unconditional for direct (non-HTTP) callers, and
        // running it here — ahead of every other guard — is what makes "nothing is written" true.
        await EnsureTypeChangeKeepsPartiesLegalAsync(contract, request.Type, cancellationToken);

        var (startDate, endDate, completionDate) = NormalizeDates(request.StartDate, request.EndDate, request.CompletionDate);
        // Written only from its own fields, never derived from the term (issue #308 Non-Goal 1).
        var (scopeStart, scopeEnd) = NormalizeSmartTagScope(request.SmartTagScopeStart, request.SmartTagScopeEnd);
        // PUT is a full replacement, so a present value SETS each stamp and an omitted one CLEARS it.
        // Guarded before anything is written back, so "stored" below still means "as of before this
        // call".
        var (ready, signed) = NormalizeSignature(request.Ready, request.Signed);
        var previousCreatedAt = contract.CreatedAtUtc;
        var createdAt = NormalizeCreatedAt(request.CreatedAtUtc) ?? previousCreatedAt;
        // All four stamps as they stand, captured before anything is written back — the detector
        // compares this against what the request leaves behind (issue #154 §8.1). The two that were
        // already captured for the log line are simply the two the pattern started with.
        var previousStamps = new ContractStamps(contract.Paused, contract.Archived, contract.Ready, contract.Signed);

        contract.Name = request.Name;
        contract.Type = request.Type.Adapt<ContextContractType>();
        contract.Description = request.Description;
        contract.ReferenceNumber = NormalizeReferenceNumber(request.ReferenceNumber);
        contract.StartDate = startDate;
        contract.EndDate = endDate;
        contract.CompletionDate = completionDate;
        var scopeStartChanged = !Nullable.Equals(contract.SmartTagScopeStart, scopeStart);
        var scopeEndChanged = !Nullable.Equals(contract.SmartTagScopeEnd, scopeEnd);
        contract.SmartTagScopeStart = scopeStart;
        contract.SmartTagScopeEnd = scopeEnd;
        // The lifecycle is ORDERED, not orthogonal: archiving retires a contract that is already
        // over, so only an ended one can be archived. Validated against the request's dates, not the
        // stored ones, so a single PUT may end and archive in one go.
        // Widened by issue #145: an UNSIGNED contract is archivable whatever its dates, because
        // abandoning a negotiation is the single likeliest reason to archive a draft and a draft
        // typically has no end date at all — the un-widened rule would strand it forever.
        EnsureArchivable(contract, request.IsArchived, endDate, completionDate, signed);
        // Then the pause guard, against the same request dates plus the STORED archive stamp — so a
        // body asserting both on a contract that has ended is refused here, and one on a contract that
        // has not is refused above — and against the REQUEST'S signature stamps (issue #145 §8), so a
        // single PUT that signs a Draft contract and pauses it in the same body succeeds.
        EnsurePausable(contract, request.IsPaused, startDate, endDate, completionDate, ready, signed);

        // Archive (preserving the original archive stamp) or unarchive per the request.
        contract.Archived = request.IsArchived
            ? contract.Archived ?? timeProvider.GetUtcNow().UtcDateTime
            : null;

        // Pause or resume, same idempotence rule: a repeated or replayed PUT keeps the ORIGINAL stamp,
        // so "paused since" never resets. Neither stamp is auto-cleared by the other — archiving a
        // paused contract retains the pause, losslessly, and the derivation simply reports Archived.
        contract.Paused = request.IsPaused
            ? contract.Paused ?? timeProvider.GetUtcNow().UtcDateTime
            : null;

        // Full replacement, unlike the two stamps above: these carry a caller-supplied MOMENT, not a
        // boolean intent, so there is no original value to preserve and no idempotence rule to apply.
        contract.Ready = ready;
        contract.Signed = signed;
        contract.CreatedAtUtc = createdAt;

        var nowUtc = UtcNow;
        var stamps = new ContractStamps(contract.Paused, contract.Archived, contract.Ready, contract.Signed);
        // At most four extra INSERTs in the existing single save, and zero extra queries: the before
        // values were read off the already-loaded tracked entity.
        ContractEventRecorder.StageAll(
            context, id, DetectStampTransitions(previousStamps, stamps, nowUtc), userId, nowUtc);

        await context.SaveChangesAsync(cancellationToken);

        LogStampWrites(id, previousStamps, stamps, userId);
        LogSmartTagScopeChange(id, scopeStartChanged, scopeEndChanged, userId);
        LogCreatedAtChange(id, previousCreatedAt, createdAt, userId);

        var reloaded = await LoadWithDetails(id, cancellationToken);
        return await ToDto(reloaded!, Today, cancellationToken);
    }

    public async Task<bool> Delete(Guid id, CancellationToken cancellationToken = default)
    {
        // Hard delete: removes the contract and cascades its party + file link rows, its term history
        // (issue #135), its event log (issue #138) and its smart-tag links (issue #166). The underlying
        // accounts/contacts/policies, FileMetadata/blobs and TransactionTags are left intact. Children
        // are loaded so the cascade also applies under the EF InMemory provider (used by tests), which
        // does not enforce database-level cascade — without the Terms/Events/SmartTags includes a
        // contract delete would orphan every such row on exactly the tier meant to catch it.
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await DeleteOnceAsync(id, cancellationToken);
            }
            catch (DbUpdateConcurrencyException) when (attempt < 3)
            {
                // The worker rotates the schedule's version at every run. Deleting is right whatever that run wrote.
                context.ChangeTracker.Clear();
            }
        }
    }

    private async Task<bool> DeleteOnceAsync(Guid id, CancellationToken cancellationToken)
    {
        var contract = await context.Contracts
            .Include(c => c.Parties)
            .Include(c => c.Files)
            .Include(c => c.Terms)
            .Include(c => c.Events)
            .Include(c => c.SmartTags)
            .Include(c => c.TransactionSchedule)
            .FirstOrDefaultAsync(c => c.ContractId == id, cancellationToken);
        if (contract is null)
        {
            return false;
        }

        context.Contracts.Remove(contract);
        await context.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<bool> Exists(Guid id, CancellationToken cancellationToken = default) =>
        await context.Contracts.AnyAsync(c => c.ContractId == id, cancellationToken);

    private static DateTime? AsUtc(DateTime? value) =>
        value is { } v ? DateTime.SpecifyKind(v, DateTimeKind.Utc) : null;
}
