using Mapster;
using Microsoft.EntityFrameworkCore;
using Odyssey.Context;
using ContextContractFileType = Odyssey.Context.ContractFileType;
using DtoAccountType = Odyssey.Dtos.Finance.AccountType;
using DtoContractType = Odyssey.Dtos.Finance.ContractType;
using Odyssey.Dtos.Finance;
using Odyssey.Dtos;
using Microsoft.Extensions.Logging;
using ContextContractPartyRole = Odyssey.Context.ContractPartyRole;
using ContextInterval = Odyssey.Context.Interval;
using ContextTermValueUnit = Odyssey.Context.TermValueUnit;
using ContextTermDirection = Odyssey.Context.TermDirection;
using DtoInterval = Odyssey.Dtos.Finance.Interval;
using DtoContractPartyRole = Odyssey.Dtos.Finance.ContractPartyRole;

namespace Odyssey.Core.Finance;

public partial class ContractService
{
    /// <summary>
    /// Refuses a contract type change that would orphan an existing party (issue #157 §3.3). No-op
    /// when the type is unchanged, so an ordinary edit costs nothing.
    /// </summary>
    private async Task EnsureTypeChangeKeepsPartiesLegalAsync(
        Contract contract, DtoContractType requestedType, CancellationToken cancellationToken)
    {
        var offending = await FindPartiesRejectedByTypeAsync(contract, requestedType, cancellationToken);
        if (offending.Count == 0)
        {
            return;
        }

        // The structured list is the controller's to shape; this message is what a non-HTTP caller
        // gets, and it names the same two routes out.
        throw new DomainUnprocessableException(
            $"{offending.Count} part{(offending.Count == 1 ? "y" : "ies")} on this contract "
            + $"hold{(offending.Count == 1 ? "s" : "")} a role a {requestedType} contract cannot have. "
            + "Re-role or detach them first.",
            nameof(UpdateContract.Type));
    }

    /// <summary>
    /// The parties on <paramref name="contractId"/> whose role <paramref name="requestedType"/> would
    /// reject, projected to what the <c>422</c> body names them by. Empty when the change is safe, and
    /// when the contract does not exist.
    /// </summary>
    /// <remarks>
    /// Public because <c>ContractsController</c> pre-checks with it to build the claim-free structured
    /// body, exactly as the contact-delete <c>409</c> pre-checks with <c>IContactReferenceGuard</c>:
    /// a <c>DomainException</c> cannot carry a list of objects. Both callers therefore have to agree
    /// on <em>when</em> the rule applies, which is why the "only on a type CHANGE" condition lives
    /// here rather than at either call site.
    /// </remarks>
    public async Task<IReadOnlyList<BlockingContractParty>> FindPartiesRejectedByTypeAsync(
        Guid contractId, DtoContractType requestedType, CancellationToken cancellationToken = default)
    {
        var contract = await context.Contracts
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.ContractId == contractId, cancellationToken);
        return contract is null
            ? []
            : await FindPartiesRejectedByTypeAsync(contract, requestedType, cancellationToken);
    }

    private async Task<IReadOnlyList<BlockingContractParty>> FindPartiesRejectedByTypeAsync(
        Contract contract, DtoContractType requestedType, CancellationToken cancellationToken)
    {
        // Only a type CHANGE is checked. A contract keeping its type is never refused, however
        // illegal an existing party's role is: such a row is a legacy one the migration could not
        // reach or one stranded by an earlier change, and freezing every other field on its contract
        // would not help — the party endpoint is where it gets fixed. It also means an ordinary edit
        // costs no query at all.
        if (contract.Type.Adapt<DtoContractType>() == requestedType)
        {
            return [];
        }

        // One projection of this contract's own party rows — bounded by the parties on a single
        // contract, so single digits in practice (§10).
        var parties = await context.ContractParties
            .AsNoTracking()
            .Where(p => p.ContractId == contract.ContractId)
            .Select(p => new
            {
                p.ContractPartyId,
                p.Role,
                p.ContactId,
                AccountName = p.Account != null ? p.Account.Name : null,
                PropertyName = p.Property != null ? p.Property.Name : null,
            })
            .OrderBy(p => p.ContractPartyId)
            .ToListAsync(cancellationToken);

        var rejected = parties
            .Where(p => !ContractPartyRoleMatrix.IsLegal(requestedType, p.Role.Adapt<DtoContractPartyRole>()))
            .ToList();
        if (rejected.Count == 0)
        {
            return [];
        }

        var contactIds = rejected.Where(p => p.ContactId is not null).Select(p => p.ContactId!.Value).Distinct().ToList();
        IReadOnlyDictionary<Guid, ContactRef> contacts = contactIds.Count == 0
            ? new Dictionary<Guid, ContactRef>()
            : await contactLookup.ResolveRefsAsync(contactIds, cancellationToken);

        return
        [
            .. rejected.Select(p => new BlockingContractParty
            {
                ContractPartyId = p.ContractPartyId,
                Role = p.Role.Adapt<DtoContractPartyRole>(),
                // An unresolvable target keeps its row and loses its name — the rule the link
                // link collections already follow.
                // Resolved contact → account → property (issue #208 §8).
                DisplayName = p.ContactId is { } contactId
                    ? contacts.GetValueOrDefault(contactId)?.Name
                    : p.AccountName ?? p.PropertyName,
            }),
        ];
    }

    /// <summary>
    /// Archiving requires a contract that is over — the lifecycle is ordered, so Archived implies
    /// ended and the status chip renders one state rather than a stack of flags.
    ///
    /// <para>
    /// "Over" is not the same as the derived <see cref="ContractStatus.Expired"/>: a one-off whose
    /// completion date has passed stays <c>Active</c> in the status derivation (it is a settled
    /// record, not a lapsed term), and it is archivable. Hence the two-branch check rather than a
    /// status comparison.
    /// </para>
    ///
    /// <para>
    /// Only the <b>transition</b> into archived is checked. A row archived before this rule existed
    /// stays editable and restorable: re-validating it on every save would strand it, since the only
    /// way out is a PUT that carries <c>IsArchived = true</c> right up until the one that clears it.
    /// Restoring is always allowed.
    /// </para>
    /// </summary>
    private void EnsureArchivable(
        Contract contract, bool isArchived, DateTime? endDate, DateTime? completionDate, DateTime? signed)
    {
        if (!isArchived || contract.Archived is not null)
        {
            return;
        }

        // Widened by issue #145: archiving is permitted when the contract has ended OR when the
        // request leaves it UNSIGNED. Abandoning a negotiation is the likeliest reason to archive a
        // draft, and a draft typically has no end date at all — without this branch the un-widened
        // rule would leave an abandoned draft un-archivable forever, with no step the reader could
        // take to satisfy it.
        if (signed is null)
        {
            return;
        }

        if (!ContractLifecycle.HasEnded(endDate, completionDate, Today))
        {
            throw new DomainValidationException(
                "A contract can only be archived once it has ended. Set an EndDate before today, or a CompletionDate on or before today, first.");
        }
    }

    /// <summary>
    /// The mirror of <see cref="EnsureArchivable"/> for the pause stamp (issue #140 §8): a
    /// <b>transition into</b> paused is permitted only from <c>Active</c>.
    ///
    /// <para>
    /// Evaluated against the <b>request's</b> dates and the <b>stored</b> archive stamp, exactly as the
    /// archive guard is, so one PUT may move a start date into the past and pause in the same write.
    /// </para>
    ///
    /// <para>
    /// Only the transition is checked. A contract already paused is never re-validated, so one that
    /// later expires or is archived is never stranded in a state it cannot be written out of — and
    /// <b>clearing a pause is never refused</b>, on any contract in any state. A guard on the way out
    /// is how a row gets stranded.
    /// </para>
    /// </summary>
    private void EnsurePausable(
        Contract contract, bool isPaused, DateTime? startDate, DateTime? endDate, DateTime? completionDate,
        DateTime? ready, DateTime? signed)
    {
        if (!isPaused || contract.Paused is not null)
        {
            return;
        }

        // The base status, not the full one: the contract is not paused yet, so there is nothing for
        // the Paused member to replace, and asking for it back would be circular. It is now
        // SIGNATURE-AWARE, so pausing a Draft or Ready contract refuses under the existing code with a
        // message naming the actual state — a pause is a stamp with nothing to suspend on a contract
        // nobody has signed, and it would put the row into a state the derivation never reports.
        //
        // It reads the REQUEST'S signature stamps, not the stored ones (issue #145 §8), and that is a
        // deliberate asymmetry with the STORED archive stamp beside it. EnsureArchivable has already
        // adjudicated the archive transition one line above, so re-reading the request's archive
        // intent here would double-judge it; no such prior guard exists for the signature stamps, so
        // the same stale read would be a defect rather than a mirror of one — a single PUT that signs
        // a Draft contract AND pauses it would be judged against the still-null stored Signed and
        // refused, for a contract the very same body makes Active.
        var status = ContractStatusRules.DeriveBaseStatus(startDate, endDate, completionDate, contract.Archived, ready, signed, Today);
        if (status != ContractStatus.Active)
        {
            throw new DomainValidationException(
                $"Only an active contract can be paused. This contract is {status} — clear its archive, or move its dates so it is running today, first.",
                "contract_pause_requires_active",
                nameof(UpdateContract.IsPaused));
        }
    }

    // ── Validation helpers ─────────────────────────────────────────────────────────

    /// <summary>
    /// Trim, then blank to null (issue #181). Called from <c>Create</c> and <c>Update</c> alike, so
    /// "no reference number" has one stored representation on both write paths.
    /// </summary>
    private static string? NormalizeReferenceNumber(string? referenceNumber) =>
        ContractReferenceNumber.Normalize(referenceNumber);

    /// <summary>
    /// Validates the term/one-off dates and returns the normalized triple: a one-off (completion set)
    /// clears the term dates; a term validates <c>end ≥ start</c> when both are present.
    /// </summary>
    private static (DateTime? StartDate, DateTime? EndDate, DateTime? CompletionDate) NormalizeDates(
        DateTime? startDate, DateTime? endDate, DateTime? completionDate)
    {
        if (completionDate is not null)
        {
            return (null, null, completionDate);
        }
        if (endDate is { } end && startDate is { } start && end.Date < start.Date)
        {
            throw new DomainValidationException("EndDate must be on or after StartDate.");
        }
        return (startDate, endDate, null);
    }

    /// <summary>
    /// The smart-tag scope's write rules (issue #308 §8): each bound to its UTC calendar day (rule 2),
    /// the bounds re-checked AFTER normalisation (an offset input on 1900-01-01 can land on
    /// 1899-12-31, past the <c>[Range]</c> floor it passed as bound), then start ≤ end (rule 3). The
    /// scope is never validated against the term — a scope outside it is the point of the feature.
    /// </summary>
    private static (DateTime? Start, DateTime? End) NormalizeSmartTagScope(DateTime? start, DateTime? end)
    {
        var scopeStart = SmartTagScopeRules.NormalizeDay(start);
        var scopeEnd = SmartTagScopeRules.NormalizeDay(end);
        if (SmartTagScopeRules.IsOutOfRange(scopeStart))
        {
            throw new DomainValidationException(
                SmartTagScopeRules.OutOfRangeMessage, null, nameof(UpdateContract.SmartTagScopeStart));
        }
        if (SmartTagScopeRules.IsOutOfRange(scopeEnd))
        {
            throw new DomainValidationException(
                SmartTagScopeRules.OutOfRangeMessage, null, nameof(UpdateContract.SmartTagScopeEnd));
        }
        // A combination of individually valid values, hence 422 rather than 400.
        if (SmartTagScopeRules.IsInverted(scopeStart, scopeEnd))
        {
            throw new DomainUnprocessableException(
                SmartTagScopeRules.InvertedMessage, nameof(UpdateContract.SmartTagScopeEnd));
        }
        return (scopeStart, scopeEnd);
    }

    /// <summary>
    /// Normalizes both signature stamps to UTC and runs the three signature guards (issue #145 §8).
    /// Shared verbatim by <c>Create</c> and <c>Update</c>: a rule enforced on one write path and not
    /// the other is the defect class this codebase keeps closing.
    ///
    /// <para>
    /// <b>Clearing is never refused.</b> Both null, or a cleared <c>Signed</c> on a signed contract in
    /// any state, passes every guard — a guard on the way out is how a row gets stranded, which is the
    /// rule <c>EnsurePausable</c> already states in so many words.
    /// </para>
    ///
    /// <para>
    /// The two future checks run first so the field a client highlights matches the field the server
    /// names for the same body: the shared client-side helper (<c>conSignatureError</c> in the design
    /// system) tests them in this order.
    /// </para>
    /// </summary>
    private (DateTime? Ready, DateTime? Signed) NormalizeSignature(DateTime? ready, DateTime? signed)
    {
        // Through the same funnel every client-supplied date on this surface already passes, so a
        // Local or Unspecified kind cannot store a value off by a timezone offset.
        var readyUtc = DateTimeNormalization.NormalizeToUtc(ready);
        var signedUtc = DateTimeNormalization.NormalizeToUtc(signed);

        var today = Today;

        // G3 — DATE granularity, not instant: a client clock a few minutes ahead of the server must
        // not turn an ordinary "signed just now" into a 400, while a value dated tomorrow or later is
        // still refused. Both stamps record something that has HAPPENED, which is what makes Signed a
        // fact rather than a schedule.
        if (readyUtc is { } readyValue && readyValue.Date > today)
        {
            throw new DomainValidationException(
                "A ready date records something that has happened — it cannot be in the future.",
                "contract_signature_date_in_future",
                nameof(UpdateContract.Ready));
        }

        if (signedUtc is { } signedValue && signedValue.Date > today)
        {
            throw new DomainValidationException(
                "A signed date records something that has happened — it cannot be in the future.",
                "contract_signature_date_in_future",
                nameof(UpdateContract.Signed));
        }

        // G1 — ONE rule, not two. Under the full-replacement PUT, "clearing Ready on a signed
        // contract" and "signing a contract that was never marked ready" are the same request shape
        // (signed present, ready absent), so they take one guard and one code.
        if (signedUtc is not null && readyUtc is null)
        {
            throw new DomainValidationException(
                "A signed contract needs a ready date too. Set when it was ready for signature, or clear the signed date.",
                "contract_signed_requires_ready",
                nameof(UpdateContract.Signed));
        }

        // G2 — INSTANT granularity, unlike G3. Both values come from the same request body, so there
        // is no clock to be skewed against: a caller that sends a signed one second before its own
        // ready has contradicted itself, and rounding that away to date granularity would silently
        // accept it.
        if (signedUtc is { } s2 && readyUtc is { } r2 && s2 < r2)
        {
            throw new DomainValidationException(
                "A contract cannot be signed before it was ready for signature.",
                "contract_signed_before_ready",
                nameof(UpdateContract.Signed));
        }

        return (readyUtc, signedUtc);
    }

    /// <summary>
    /// The caller-supplied creation time as UTC, or null to keep the stored one. Refused in the future by
    /// the event log's own bound, since the two sit on one timeline. Never checked against the events or the
    /// term: the reader decides where the record's history starts.
    /// </summary>
    private DateTime? NormalizeCreatedAt(DateTime? createdAt)
    {
        var utc = DateTimeNormalization.NormalizeToUtc(createdAt);
        if (utc is { } value && value > UtcNow + EventFieldRules.FutureTolerance)
        {
            throw new DomainValidationException(
                "A contract cannot have been added in the future.",
                "contract_created_in_future",
                nameof(UpdateContract.CreatedAtUtc));
        }

        return utc;
    }
}
