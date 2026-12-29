using Mapster;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Odyssey.Context;
using ContextContractType = Odyssey.Context.ContractType;
using ContextContractFileType = Odyssey.Context.ContractFileType;
using DtoAccountType = Odyssey.Dtos.Finance.AccountType;
using DtoContractType = Odyssey.Dtos.Finance.ContractType;
using DtoContractFileType = Odyssey.Dtos.Finance.ContractFileType;
using Odyssey.Dtos.Finance;
using Odyssey.Core.Pagination;
using Odyssey.Dtos;
using Microsoft.Extensions.Logging;
using ContextInterval = Odyssey.Context.Interval;
using ContextTermValueUnit = Odyssey.Context.TermValueUnit;
using ContextTermDirection = Odyssey.Context.TermDirection;
using DtoInterval = Odyssey.Dtos.Finance.Interval;
using DtoContractPartyRole = Odyssey.Dtos.Finance.ContractPartyRole;

namespace Odyssey.Core.Finance;

public partial class ContractService
{
    // ── Stamp transitions: detection, recording and the log safety net (issue #154) ───

    /// <summary>
    /// A contract's four lifecycle stamps as one value, so "before" and "after" are one thing each
    /// rather than eight loose locals threaded through three methods.
    /// </summary>
    private sealed record ContractStamps(DateTime? Paused, DateTime? Archived, DateTime? Ready, DateTime? Signed)
    {
        /// <summary>
        /// The all-null "before" a <c>POST</c> is judged against — a contract that did not exist held
        /// none of the four stamps.
        /// </summary>
        public static readonly ContractStamps None = new(null, null, null, null);
    }

    /// <summary>
    /// Compares the four stamps as they stood against the four as the request leaves them and emits one
    /// descriptor per changed stamp — at most four (issue #154 §8.1).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>It fires on the CHANGE, never on the value</b>, and three failure modes follow from that.
    /// A replayed or idempotent <c>PUT</c> writes nothing, because <c>Paused</c> and <c>Archived</c>
    /// preserve their original stamp on a repeated write and so compare equal. A <b>re-date</b> —
    /// non-null to a <em>different</em> non-null, which only the two caller-supplied stamps can
    /// express — is a correction to the record rather than a signing, and writes nothing either.
    /// And several transitions in one request each write their own event.
    /// </para>
    /// <para>
    /// <b>The moment is resolved per transition</b> (§8.4). A server-generated stamp
    /// (<c>Paused</c>, <c>Archived</c>) carries its own value, which <em>is</em> the server clock at
    /// that write. A caller-supplied one (<c>Ready</c>, <c>Signed</c>) is clamped to
    /// <c>min(stamp, now)</c>: the stamp is validated at <b>date</b> granularity, so a contract signed
    /// "today" may carry an instant hours ahead of the server clock, and writing it raw would produce
    /// an event that <c>ContractEventService</c>'s own instant-plus-tolerance bound would reject.
    /// Taking <c>now</c> unconditionally is not the fix — a contract signed last March must date its
    /// event last March. Every <b>cleared</b> stamp takes the server clock; there is no stamp left to
    /// read.
    /// </para>
    /// </remarks>
    private static IReadOnlyList<TransitionDescriptor> DetectStampTransitions(
        ContractStamps before, ContractStamps after, DateTime nowUtc)
    {
        var descriptors = new List<TransitionDescriptor>(4);

        Detect(ContractStamp.Paused, before.Paused, after.Paused);
        Detect(ContractStamp.Archived, before.Archived, after.Archived);
        Detect(ContractStamp.Ready, before.Ready, after.Ready);
        Detect(ContractStamp.Signed, before.Signed, after.Signed);

        return descriptors;

        void Detect(ContractStamp stamp, DateTime? was, DateTime? now)
        {
            if (was is null && now is { } set)
            {
                descriptors.Add(ContractEventCatalogue.Stamp(stamp, set: true, OccurredAtForSet(stamp, set, nowUtc)));
            }
            else if (was is not null && now is null)
            {
                descriptors.Add(ContractEventCatalogue.Stamp(stamp, set: false, nowUtc));
            }
        }
    }

    private static DateTime OccurredAtForSet(ContractStamp stamp, DateTime stampValue, DateTime nowUtc) =>
        stamp switch
        {
            ContractStamp.Paused or ContractStamp.Archived => stampValue,
            _ => stampValue < nowUtc ? stampValue : nowUtc,
        };

    /// <summary>
    /// One structured <c>Information</c> line per stamp transition, all four stamps (issue #154 §8.8).
    /// A write that changes no stamp emits nothing.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>This is the safety net under an editable log.</b> Every system-recorded <c>ContractEvent</c>
    /// is editable and deletable by any <c>contracts.update</c> holder, so a row's presence is
    /// evidence that something happened and its absence is evidence of nothing. These lines go to the
    /// application log rather than the database, which no endpoint can edit or delete — so pausing a
    /// contract and then deleting the event that recorded it still leaves a trace.
    /// </para>
    /// <para>
    /// Neither signature field carries a <c>MarkedReadyByUserId</c> / <c>SignedRecordedByUserId</c>
    /// attribution COLUMN, deliberately: no contract field carries attribution today, and any holder of
    /// <c>contracts.update</c> can already rewrite the name, counterparty, dates and price history
    /// unattributed. The trigger to revisit is stated in issue #145 §7.7 — if contract mutations
    /// become audited, or if <c>Signed</c> is ever treated as evidence of a legal fact rather than a
    /// record-keeping convenience, BOTH fields take <c>SET NULL</c> FK columns in the same change.
    /// </para>
    /// <para>
    /// Every value is an opaque id, a fixed literal or a timestamp — never a contract name, a party
    /// name or any free text — so the line names rows a reader would still need <c>contracts.read</c>
    /// to resolve, exactly as the party line's does, and carries nothing a forged log line could use.
    /// </para>
    /// </remarks>
    private void LogStampWrites(Guid contractId, ContractStamps before, ContractStamps after, string? userId)
    {
        LogStampWrite(contractId, ContractStamp.Paused, before.Paused, after.Paused, userId);
        LogStampWrite(contractId, ContractStamp.Archived, before.Archived, after.Archived, userId);
        LogStampWrite(contractId, ContractStamp.Ready, before.Ready, after.Ready, userId);
        LogStampWrite(contractId, ContractStamp.Signed, before.Signed, after.Signed, userId);
    }

    private void LogStampWrite(
        Guid contractId, ContractStamp stamp, DateTime? before, DateTime? after, string? userId)
    {
        if (Nullable.Equals(before, after))
        {
            return;
        }

        logger.LogInformation(
            "Contract stamp {Stamp} {Action}: contract {ContractId}, {Before} -> {After}, by user {UserId}.",
            stamp,
            after is null ? "cleared" : "set",
            contractId,
            before?.ToString("O") ?? NoValue,
            after?.ToString("O") ?? NoValue,
            userId ?? "(unknown)");
    }

    /// <summary>
    /// The scope-change audit line (issue #308 §7.7): which bound(s) changed and who changed them,
    /// never the dates. A scope change records no contract event — like the smart-tag list, it is a
    /// view configuration and changes no money, term or party. Create does not log: the scope there
    /// is derived, not chosen.
    /// </summary>
    private void LogSmartTagScopeChange(Guid contractId, bool startChanged, bool endChanged, string? userId)
    {
        if (!startChanged && !endChanged)
        {
            return;
        }

        var bounds = startChanged && endChanged ? "start, end" : startChanged ? "start" : "end";
        logger.LogInformation(
            "Contract smart-tag scope changed: contract {ContractId}, bounds {ScopeBounds}, by user {UserId}.",
            contractId,
            bounds,
            userId ?? "(unknown)");
    }

    /// <summary>
    /// The creation-time audit line: the caller may move when the contract was added, and the origin
    /// marker then shows the new time beside the original author, so the old value survives only here.
    /// Records no contract event — nothing happened to the agreement.
    /// </summary>
    private void LogCreatedAtChange(Guid contractId, DateTime before, DateTime after, string? userId)
    {
        if (before == after)
        {
            return;
        }

        logger.LogInformation(
            "Contract creation time changed: contract {ContractId}, {Before} -> {After}, by user {UserId}.",
            contractId,
            before.ToString("O"),
            after.ToString("O"),
            userId ?? "(unknown)");
    }

    /// <summary>What a log slot reads when the stamp is absent on that side of the write.</summary>
    private const string NoValue = "(none)";
}
