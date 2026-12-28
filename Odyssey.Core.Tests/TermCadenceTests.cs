using Odyssey.Context;
using Odyssey.Core.Finance;
using Xunit;

namespace Odyssey.Core.Tests;

public class TermCadenceTests
{
    /// <summary>
    /// A term's date has no lower bound, so a series can hold two entries on the first day there is. One such series must
    /// not take the contracts overview down for everyone.
    /// </summary>
    [Fact]
    public void Two_entries_on_the_first_day_of_the_calendar_resolve()
    {
        var entries = TermCadence.Resolve([Monthly(DateTime.MinValue, 10m), Monthly(DateTime.MinValue.AddHours(1), 20m)]);

        Assert.Equal([10m, 20m], entries.Select(e => e.Term.Value));
        Assert.Equal(DateTime.MinValue, entries[0].Through);
        Assert.Equal(DateTime.MaxValue.Date, entries[1].Through);
    }

    [Fact]
    public void An_entry_is_in_force_through_the_day_before_the_next_one()
    {
        var entries = TermCadence.Resolve([Monthly(new DateTime(2026, 6, 1), 20m), Monthly(new DateTime(2026, 1, 15), 10m)]);

        Assert.Equal([10m, 20m], entries.Select(e => e.Term.Value));
        Assert.Equal(new DateTime(2026, 5, 31), entries[0].Through);
        // A price change without its own first billing date keeps the payment day.
        Assert.Equal(new DateTime(2026, 1, 15), entries[1].Anchor);
    }

    private static Term Monthly(DateTime from, decimal value) => new()
    {
        ValueUnit = TermValueUnit.Amount,
        Value = value,
        CurrencyCode = "NOK",
        Interval = Interval.Monthly,
        IntervalCount = 1,
        EffectiveFrom = from,
        CreatedAtUtc = new DateTime(2026, 1, 1).AddHours((double)value),
    };
}
