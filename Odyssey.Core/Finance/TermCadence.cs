using Odyssey.Context;

namespace Odyssey.Core.Finance;

/// <summary>
/// How a series of terms steps through its due dates (issue #776 §8.1), shared by the contracts overview and the
/// scheduled-transaction generator so the two cannot date a payment differently.
/// </summary>
public static class TermCadence
{
    /// <summary>One entry of a series: the days it is in force, both inclusive, and the anchor its due dates step from.</summary>
    /// <remarks>An entry replaced on its own start date is never in force: its <c>Through</c> is before its <c>From</c>.</remarks>
    public sealed record Entry(Term Term, DateTime Anchor, DateTime From, DateTime Through)
    {
        /// <summary>Whether the entry prices a rhythm at all: an amount with a periodic interval.</summary>
        public bool IsPeriodicAmount =>
            Term.ValueUnit == TermValueUnit.Amount && Term.Value is not null
            && Term.Interval is { } interval && interval.IsPeriodic();
    }

    /// <summary>
    /// The entries of ONE series, oldest first. An entry's anchor is its own <see cref="Term.AnchorDate"/>, else the
    /// previous entry's anchor when that has the same rhythm (a price change keeps the payment day), else its
    /// <see cref="Term.EffectiveFrom"/>.
    /// </summary>
    public static List<Entry> Resolve(IEnumerable<Term> series)
    {
        var ordered = series.OrderBy(term => term.EffectiveFrom.Date).ThenBy(term => term.CreatedAtUtc).ToList();
        var entries = new List<Entry>(ordered.Count);
        for (var i = 0; i < ordered.Count; i++)
        {
            var term = ordered[i];
            var from = term.EffectiveFrom.Date;
            var through = i + 1 < ordered.Count ? DayBefore(ordered[i + 1].EffectiveFrom.Date) : DateTime.MaxValue.Date;
            var previous = i > 0 ? entries[i - 1] : null;
            var anchor = term.AnchorDate?.Date
                ?? (previous is not null && HasSameRhythm(previous.Term, term) ? previous.Anchor : from);
            entries.Add(new Entry(term, anchor, from, through));
        }

        return entries;
    }

    /// <summary>Every due date of the series from <paramref name="from"/> through <paramref name="through"/>, with the entry it falls under.</summary>
    public static IEnumerable<(Entry Entry, DateTime DueDate)> DueDates(IEnumerable<Entry> series, DateTime from, DateTime through)
    {
        foreach (var entry in series)
        {
            if (!entry.IsPeriodicAmount || entry.Term.Value <= 0m)
            {
                continue;
            }

            var last = entry.Through < through ? entry.Through : through;
            var next = entry.From > from ? entry.From : from;
            while (next <= last && NextOccurrence(entry.Anchor, entry.Term.Interval!.Value, entry.Term.IntervalCount ?? 1, next) is { } due
                && due <= last)
            {
                yield return (entry, due);
                next = due.AddDays(1);
            }
        }
    }

    /// <summary>
    /// The first occurrence of a periodic cadence on or after <paramref name="from"/>, stepped from the anchor;
    /// <c>null</c> for an interval that names an occasion rather than a rhythm.
    /// </summary>
    /// <remarks>
    /// Month and year steps are always measured from the ORIGINAL anchor rather than from a prior clamped result, so an
    /// anchor on the 31st recovers its day-of-month after a short February — the same rule
    /// <c>RecurrenceOccurrenceGenerator</c> follows on the journal side.
    /// </remarks>
    public static DateTime? NextOccurrence(DateTime anchor, Interval interval, int intervalCount, DateTime from)
    {
        if (!interval.IsPeriodic())
        {
            return null;
        }

        var start = anchor.Date;
        if (start >= from)
        {
            return start;
        }

        var count = Math.Max(1, intervalCount);
        if (interval is Interval.Daily or Interval.Weekly)
        {
            var stepDays = (interval == Interval.Weekly ? 7 : 1) * count;
            var steps = ((from.Date - start).Days + stepDays - 1) / stepDays;
            return start.AddDays((long)steps * stepDays);
        }

        // The last step landing in or before from's month; when that is still too early, the next one lands in a later month.
        var stepMonths = (interval == Interval.Annually ? 12 : 1) * count;
        var monthsBetween = ((from.Year - start.Year) * 12) + from.Month - start.Month;
        var step = monthsBetween / stepMonths;
        var occurrence = start.AddMonths(step * stepMonths);
        return occurrence >= from ? occurrence : start.AddMonths((step + 1) * stepMonths);
    }

    // A term's date has no lower bound, and the calendar has no day before its first.
    private static DateTime DayBefore(DateTime day) => day == DateTime.MinValue ? day : day.AddDays(-1);

    private static bool HasSameRhythm(Term previous, Term term) =>
        previous.Interval == term.Interval && previous.IntervalCount == term.IntervalCount;
}
