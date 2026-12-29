using System.Globalization;
using Odyssey.ApiClient;
using Odyssey.Dtos;

namespace Odyssey.Client.Pages.Finance;

/// <summary>What a track entry is: an event, a year boundary, or one of the two endpoint caps.</summary>
public enum EventTrackKind
{
    Event,
    Year,
    Now,
    Origin,
}

/// <summary>One entry on an event log's rail.</summary>
public sealed record EventTrackEntry<TEvent>(EventTrackKind Kind, TEvent? Event = null, int Year = 0)
    where TEvent : class;

/// <summary>
/// The presentation logic <see cref="ContractEventsSection"/> and <see cref="PropertyEventsSection"/>
/// share (issue #718 DU-3): the rail's track, the log's date format, the delete announcement and the
/// author label. Each section keeps its own markup, data loading and owner-specific copy; only these pure
/// pieces, which were character-for-character the same in both, live here once.
/// </summary>
public static class OwnedEventTrack
{
    /// <summary>
    /// What an unresolvable author reads as. The API resolves this itself and the field is non-null in
    /// practice; the fallback is for a response shaped by an older or partial server rather than for a
    /// deleted user, which the resolver already answers.
    /// </summary>
    public const string UnknownAuthor = "Unknown user";

    /// <summary>
    /// A FLAT track, not a stack of per-year lists: the line runs unbroken from the newest entry to the
    /// oldest, and a year is a marker sitting ON it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The top is anchored to TODAY on page 1 — newest-first means the top of the rail is the present, the
    /// log is live, and the next entry lands there. That cap already carries the current year, so a year
    /// marker repeating it one row later would say nothing and is suppressed.
    /// </para>
    /// <para>
    /// The foot is anchored to when the RECORD was added (<paramref name="addedAt"/>), placed
    /// CHRONOLOGICALLY rather than pinned to the bottom: an event may legitimately be backdated before the
    /// record was created — a history entered after the fact. Usually it is older than everything and
    /// lands at the foot anyway, which is the anchor this is for. It is appended only on the page that
    /// actually holds the end of the log, since a mid-log page has no end to anchor.
    /// </para>
    /// <para>
    /// It never lands UNDER an older year's marker: when the first event older than the record is the
    /// first of its year, the origin goes above that year's marker, since the record was added in a later
    /// year. This is the design system's own placement rule (ContractEvents.jsx, PropertyEvents.jsx).
    /// </para>
    /// </remarks>
    /// <param name="events">The page's events, newest first.</param>
    /// <param name="occurredAt">The event's <c>OccurredAt</c>.</param>
    /// <param name="newerOccurredAt">
    /// When the event just before this page occurred (<see cref="ReadPageAsync"/>), or null when there
    /// is none. The page alone cannot tell an origin that falls exactly between two pages from one already drawn
    /// on an earlier page.
    /// </param>
    public static IReadOnlyList<EventTrackEntry<TEvent>> Build<TEvent>(
        IReadOnlyList<TEvent> events,
        Func<TEvent, DateTime> occurredAt,
        DateTime today,
        DateTime addedAt,
        bool isFirstPage,
        bool isLastPage,
        DateTime? newerOccurredAt = null)
        where TEvent : class
    {
        var track = new List<EventTrackEntry<TEvent>>(events.Count + 3);
        if (isFirstPage)
        {
            track.Add(new EventTrackEntry<TEvent>(EventTrackKind.Now));
        }

        int? lastYear = isFirstPage ? today.Year : null;
        foreach (var ev in events)
        {
            var year = occurredAt(ev).Year;
            if (year != lastYear)
            {
                track.Add(new EventTrackEntry<TEvent>(EventTrackKind.Year, Year: year));
                lastYear = year;
            }

            track.Add(new EventTrackEntry<TEvent>(EventTrackKind.Event, ev));
        }

        if (newerOccurredAt < addedAt)
        {
            return track;
        }

        var origin = new EventTrackEntry<TEvent>(EventTrackKind.Origin);
        var at = track.FindIndex(x => x.Event is { } e && occurredAt(e) < addedAt);
        if (at > 0 && track[at - 1].Kind == EventTrackKind.Year && track[at - 1].Year != addedAt.Year)
        {
            at -= 1;
        }

        if (at != -1)
        {
            track.Insert(at, origin);
        }
        else if (isLastPage)
        {
            track.Add(origin);
        }

        return track;
    }

    /// <summary>
    /// Reads one page of the log and, past the first page, when the event just before it occurred — see
    /// <see cref="Build"/>. That event is the one-item page at the offset above, read alongside. If only that
    /// read fails nothing is reported: the origin then stands where the page alone would place it.
    /// </summary>
    /// <param name="read">Reads one page of the log: the page number, then the page size.</param>
    public static async Task<(ApiResult<PagedResult<TEvent>> Events, DateTime? NewerOccurredAt)> ReadPageAsync<TEvent>(
        int page, int pageSize, Func<int, int, Task<ApiResult<PagedResult<TEvent>>>> read, Func<TEvent, DateTime> occurredAt)
        where TEvent : class
    {
        var events = read(page, pageSize);
        if (page <= 1)
        {
            return (await events, null);
        }

        var newer = read((page - 1) * pageSize, 1);
        await Task.WhenAll(events, newer);
        return (await events, (await newer).Value?.Items.FirstOrDefault() is { } ev ? occurredAt(ev) : null);
    }

    /// <summary>
    /// The design system's log format — "14 Jun 2026", and "14 Jun 2026 · 09:31" where the time matters.
    /// Rendered as stored, which is UTC: an event's time is a fact about when it happened, and shifting it
    /// into the reader's zone would make two people describing the same entry disagree about its date.
    /// </summary>
    public static string FormatDate(DateTime value) =>
        value.ToString("d MMM yyyy", CultureInfo.CurrentCulture);

    /// <inheritdoc cref="FormatDate"/>
    public static string FormatDateTime(DateTime value) =>
        $"{FormatDate(value)} · {value.ToString("HH:mm", CultureInfo.CurrentCulture)}";

    /// <summary>The sentence a delete raises to the page's announcer, including the "0 entries" case.</summary>
    public static string DeletionAnnouncement(int remaining) =>
        $"Event deleted. {remaining} {(remaining == 1 ? "entry" : "entries")} in the log.";

    /// <summary>Whether the attribution names a resolved author, rather than the fallback.</summary>
    public static bool IsKnownAuthor(string? createdBy) =>
        !string.IsNullOrWhiteSpace(createdBy)
        && !string.Equals(createdBy, UnknownAuthor, StringComparison.Ordinal);

    /// <summary>The attribution's author, or <see cref="UnknownAuthor"/>.</summary>
    public static string AuthorLabel(string? createdBy) =>
        string.IsNullOrWhiteSpace(createdBy) ? UnknownAuthor : createdBy;
}
