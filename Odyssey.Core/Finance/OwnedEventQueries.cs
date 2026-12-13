using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Odyssey.Context;
using Odyssey.Core.Pagination;
using DtoEventSource = Odyssey.Dtos.Finance.ContractEventSource;

namespace Odyssey.Core.Finance;

/// <summary>
/// The sort keys both event logs offer, in owner-neutral form. Each service maps its own wire enum
/// (<c>ContractEventSortBy</c>, <c>PropertyEventSortBy</c>) onto it explicitly.
/// </summary>
internal enum OwnedEventSortKey
{
    OccurredAt,
    Title,
    Type,
    CreatedAtUtc,
}

/// <summary>
/// The read-path pieces <see cref="ContractEventService"/> and <see cref="PropertyEventService"/> share
/// (issue #718 DU-3): the filters, the sort and the paged window over the columns of the TPH base
/// <see cref="OwnedEvent"/>, and the owner-scoped lookup of one row.
///
/// <para>
/// <b>Only what is genuinely common lives here.</b> The <c>Type</c> column is not on the base — each owner
/// has its own enum in its own ordinal band (<c>CK_Events_TypeMatchesOwner</c>) — so the type filter stays
/// in each service and the type sort key is passed in as a selector. The owner-specific write rules (the
/// property type matrix and system-only members, the contract log's <c>400</c> versus the property log's
/// <c>422</c> for a future <c>occurredAt</c>) stay in their services, where they are stated explicitly.
/// </para>
/// </summary>
internal static class OwnedEventQueries
{
    /// <summary>
    /// The source, date-range and search filters. <c>Search</c> spans <c>Title</c>, <c>Description</c>
    /// <b>and</b> <c>Notes</c>: all three sit behind one claim and are returned to the same callers.
    /// </summary>
    public static IQueryable<TEvent> WhereCommonFilters<TEvent>(
        this IQueryable<TEvent> q, DtoEventSource? source, DateTime? from, DateTime? to, string? search)
        where TEvent : OwnedEvent
    {
        if (source is { } requestedSource)
        {
            var sourceFilter = (ContractEventSource)requestedSource;
            q = q.Where(e => e.Source == sourceFilter);
        }

        if (from is { } fromValue)
        {
            var fromUtc = EventFieldRules.NormalizeToUtc(fromValue);
            q = q.Where(e => e.OccurredAt >= fromUtc);
        }

        if (to is { } toValue)
        {
            var toUtc = EventFieldRules.NormalizeToUtc(toValue);
            q = q.Where(e => e.OccurredAt <= toUtc);
        }

        var term = ListQuery.NormalizeSearch(search);
        if (term is not null)
        {
            var pattern = ListQuery.ContainsPattern(term);
            q = q.Where(e =>
                EF.Functions.Like(e.Title, pattern) ||
                (e.Description != null && EF.Functions.Like(e.Description, pattern)) ||
                (e.Notes != null && EF.Functions.Like(e.Notes, pattern)));
        }

        return q;
    }

    /// <summary>
    /// The sort. The two date keys read newest-first by default (this is a log); the two label-ish keys
    /// read A-Z. <c>EventId</c> is the tiebreaker, so a page boundary is stable across requests — two
    /// events recorded at the same instant would otherwise be free to swap between pages.
    /// </summary>
    /// <param name="type">The owner's own <c>Type</c> column, e.g. <c>e =&gt; e.Type</c>.</param>
    public static IQueryable<TEvent> OrderByEventKey<TEvent, TType>(
        this IQueryable<TEvent> q,
        OwnedEventSortKey key,
        Odyssey.Dtos.SortDirection? sortDir,
        Expression<Func<TEvent, TType>> type)
        where TEvent : OwnedEvent
    {
        var ascending = ListQuery.Ascending(
            sortDir, naturalDefaultAscending: key is OwnedEventSortKey.Title or OwnedEventSortKey.Type);

        return key switch
        {
            OwnedEventSortKey.Title => ascending
                ? q.OrderBy(e => e.Title).ThenBy(e => e.EventId)
                : q.OrderByDescending(e => e.Title).ThenBy(e => e.EventId),
            OwnedEventSortKey.Type => ascending
                ? q.OrderBy(type).ThenBy(e => e.EventId)
                : q.OrderByDescending(type).ThenBy(e => e.EventId),
            OwnedEventSortKey.CreatedAtUtc => ascending
                ? q.OrderBy(e => e.CreatedAtUtc).ThenBy(e => e.EventId)
                : q.OrderByDescending(e => e.CreatedAtUtc).ThenBy(e => e.EventId),
            _ => ascending
                ? q.OrderBy(e => e.OccurredAt).ThenBy(e => e.EventId)
                : q.OrderByDescending(e => e.OccurredAt).ThenBy(e => e.EventId),
        };
    }

    /// <summary>
    /// Counts the whole set and reads one clamped window of rows. Hand-materialised rather than
    /// <c>ListQuery.ToPagedResultAsync</c> for one reason: the author id has to come out of the SAME window
    /// read as the DTOs, so the caller maps the rows itself — a second query for the ids would be a
    /// per-page round trip the read does not need. The count and window are otherwise exactly the helper's.
    /// </summary>
    public static async Task<EventWindow<TEvent>> ReadWindowAsync<TEvent>(
        this IQueryable<TEvent> q, int offset, int limit, CancellationToken cancellationToken)
        where TEvent : OwnedEvent
    {
        var totalCount = await q.CountAsync(cancellationToken);
        var (safeOffset, safeLimit) = ListQuery.ResolveWindow(offset, limit);

        var rows = await q
            .Skip(safeOffset)
            .Take(safeLimit)
            .ToListAsync(cancellationToken);

        return new EventWindow<TEvent>(rows, safeOffset, safeLimit, totalCount);
    }

    /// <summary>
    /// One tracked event by id, <b>scoped to the route's owner</b>: an event on another owner (or of the
    /// other kind, which the discriminator-filtered set already excludes) reads as missing.
    /// </summary>
    /// <param name="ownerKey">The event's owner key, e.g. <c>e =&gt; e.ContractId</c>.</param>
    public static Task<TEvent?> FindOwnedAsync<TEvent>(
        this IQueryable<TEvent> events,
        Expression<Func<TEvent, Guid>> ownerKey,
        Guid ownerId,
        Guid eventId,
        CancellationToken cancellationToken)
        where TEvent : OwnedEvent =>
        events
            .Where(e => e.EventId == eventId)
            .Where(OwnerKeyPredicate.Is(ownerKey, ownerId))
            .FirstOrDefaultAsync(cancellationToken);
}

/// <summary>One window of an event log, with the clamped offset/limit and the unpaged total.</summary>
internal sealed record EventWindow<TEvent>(List<TEvent> Rows, int Offset, int Limit, int TotalCount)
    where TEvent : OwnedEvent;
