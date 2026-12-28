using Microsoft.EntityFrameworkCore;
using Odyssey.Context;
using Odyssey.Core.Finance;
using Odyssey.Core.Finance.ContractSchedules;
using Odyssey.Dtos.Finance;
using Xunit;
using static Odyssey.Core.Tests.ContractSchedules.ContractScheduleFixture;
using Interval = Odyssey.Context.Interval;
using TermDirection = Odyssey.Context.TermDirection;
using TermValueUnit = Odyssey.Context.TermValueUnit;

namespace Odyssey.Core.Tests.ContractSchedules;

/// <summary>
/// What one pass over a contract creates (issue #776 §8.1–§8.4, §12). Races, rollbacks and foreign keys need a real engine
/// and live in <c>Odyssey.IntegrationTests</c>.
/// </summary>
public class ScheduledTransactionGeneratorTests
{
    [Fact]
    public async Task A_contract_without_opt_in_generates_nothing()
    {
        using var f = new ContractScheduleFixture();
        f.AddTerm();

        Assert.Equal(ContractPassOutcome.NotDue, (await f.RunAsync()).Outcome);
        Assert.Empty(f.Transactions());
    }

    [Fact]
    public async Task A_monthly_term_gets_every_due_date_from_today_to_the_end_of_the_window_both_included()
    {
        using var f = new ContractScheduleFixture();
        f.AddTerm(anchor: Day(2025, 1, 10));
        await f.SaveAsync(aheadDays: 90); // through 2027-04-10

        var result = await f.RunAsync();

        Assert.Equal(new ContractPassResult(ContractPassOutcome.Completed, 4), result);
        Assert.Equal(["2027-01-10", "2027-02-10", "2027-03-10", "2027-04-10"], f.Dates());
        Assert.All(f.Transactions(), t => Assert.Equal(TransactionStatus.Scheduled, t.Status));
        Assert.Equal(new DateOnly(2027, 4, 10), (await f.ReadAsync()).GeneratedThrough);
    }

    [Theory]
    [InlineData(90, 60)]
    [InlineData(180, 0)]
    public async Task A_yearly_term_appears_once_it_is_within_the_window(int aheadDays, int daysUntilItAppears)
    {
        using var f = new ContractScheduleFixture();
        f.AddTerm(anchor: Day(2027, 1, 10).AddDays(150).AddYears(-1), interval: Interval.Annually);
        await f.SaveAsync(aheadDays: aheadDays);
        await f.RunAsync();
        if (daysUntilItAppears > 0)
        {
            Assert.Empty(f.Transactions());
            await f.NextDayAsync(daysUntilItAppears - 1);
            Assert.Empty(f.Transactions());
            await f.NextDayAsync();
        }

        Assert.Single(f.Transactions());
        f.EditSchedule(s => s.NextRunAtUtc = f.Clock.GetUtcNow().UtcDateTime);
        Assert.Equal(new ContractPassResult(ContractPassOutcome.Completed), await f.RunAsync());
        Assert.Single(f.Transactions());
    }

    [Fact]
    public async Task Terms_of_different_cadences_share_one_date_and_the_next_day_adds_only_what_follows_it()
    {
        using var f = new ContractScheduleFixture();
        f.AddTerm(label: "Weekly", anchor: Day(2027, 1, 11), interval: Interval.Weekly);
        f.AddTerm(label: "Monthly", anchor: Day(2025, 1, 15));
        f.AddTerm(label: "Quarterly", anchor: Day(2025, 1, 20), count: 3);
        await f.SaveAsync(aheadDays: 14); // through 2027-01-24

        await f.RunAsync();

        Assert.Equal(["2027-01-11", "2027-01-18"], f.Dates("Weekly"));
        Assert.Equal(["2027-01-15"], f.Dates("Monthly"));
        Assert.Equal(["2027-01-20"], f.Dates("Quarterly"));

        Assert.Equal(1, (await f.NextDayAsync()).TransactionsScheduled); // the 25th
        Assert.Equal(["2027-01-11", "2027-01-18", "2027-01-25"], f.Dates("Weekly"));
        Assert.Equal(0, (await f.NextDayAsync()).TransactionsScheduled);
        Assert.Equal(new DateOnly(2027, 1, 26), (await f.ReadAsync()).GeneratedThrough);
    }

    [Fact]
    public async Task A_completed_pass_makes_the_contract_due_again_at_the_next_utc_midnight()
    {
        using var f = new ContractScheduleFixture();
        f.AddTerm();
        await f.SaveAsync();

        await f.RunAsync();

        var schedule = await f.ReadAsync();
        Assert.Equal(Day(2027, 1, 11), schedule.NextRunAtUtc);
        Assert.Equal(f.Clock.GetUtcNow().UtcDateTime, schedule.LastRunAtUtc);
        Assert.Equal(ContractPassOutcome.NotDue, (await f.RunAsync()).Outcome);
    }

    [Fact]
    public async Task Opting_in_a_contract_whose_terms_started_years_ago_generates_no_past_date()
    {
        using var f = new ContractScheduleFixture();
        f.AddTerm(anchor: Day(2025, 1, 9));
        await f.SaveAsync(aheadDays: 40);

        await f.RunAsync();

        Assert.Equal(["2027-02-09"], f.Dates());
    }

    [Fact]
    public async Task A_price_change_entered_before_the_run_applies_from_its_date_and_one_entered_after_changes_no_row()
    {
        using var f = new ContractScheduleFixture();
        f.AddTerm(1000m);
        f.AddTerm(1100m, from: Day(2027, 3, 1));
        await f.SaveAsync(aheadDays: 90);
        await f.RunAsync();
        Assert.Equal([-1000m, -1100m, -1100m], f.Transactions().Select(t => t.Amount));

        f.AddTerm(1200m, from: Day(2027, 2, 1), createdAt: Day(2027, 1, 10));
        await f.NextDayAsync();

        Assert.Equal([-1000m, -1100m, -1100m], f.Transactions().Select(t => t.Amount));
    }

    [Fact]
    public async Task A_new_entry_and_a_rename_create_no_second_transaction_for_a_date_already_generated()
    {
        using var f = new ContractScheduleFixture();
        var first = f.AddTerm();
        await f.SaveAsync();
        await f.RunAsync();
        var before = f.Dates();

        f.AddTerm(1100m, from: Day(2027, 1, 20), createdAt: Day(2027, 1, 10).AddHours(12));
        await f.NextDayAsync();
        Assert.Equal(before, f.Dates());

        f.Change(db =>
        {
            foreach (var term in db.Terms)
            {
                (term.Label, term.LabelKey) = ("House rent", TermLabel.Key("House rent"));
            }
        });
        await f.NextDayAsync();
        Assert.Equal(before, f.Dates());

        // One entry of the series deleted and entered again: another a pass has seen remains.
        f.RemoveTerm(first);
        f.AddTerm(label: "House rent", createdAt: Day(2027, 1, 12).AddHours(1));
        await f.NextDayAsync();
        Assert.Equal(before, f.Dates());
    }

    [Fact]
    public async Task Deleting_every_entry_a_pass_has_seen_makes_the_series_new_and_creates_its_payments_again()
    {
        using var f = new ContractScheduleFixture();
        var term = f.AddTerm();
        await f.SaveAsync(aheadDays: 30);
        await f.RunAsync();

        f.RemoveTerm(term);
        f.AddTerm(createdAt: Day(2027, 1, 10).AddHours(12));
        await f.NextDayAsync();

        Assert.Equal(["2027-02-01", "2027-02-01"], f.Dates());
    }

    [Fact]
    public async Task Existing_transactions_are_untouched_by_later_term_edits_and_deletes()
    {
        using var f = new ContractScheduleFixture();
        var term = f.AddTerm();
        await f.SaveAsync();
        await f.RunAsync();
        var before = f.Transactions();

        f.Change(db => db.Terms.Single().Value = 5m);
        await f.NextDayAsync();
        f.AddTerm(label: "Rent", unit: TermValueUnit.Text, interval: null, from: Day(2027, 1, 12), createdAt: Day(2027, 1, 11));
        await f.NextDayAsync();
        f.RemoveTerm(term);
        await f.NextDayAsync();

        Assert.Equivalent(before, f.Transactions(), strict: true);
    }

    [Fact]
    public async Task Nothing_falls_outside_the_contract_and_extending_it_continues_after_the_old_end()
    {
        using var f = new ContractScheduleFixture(c => (c.StartDate, c.EndDate) = (Day(2027, 2, 1), Day(2027, 3, 1)));
        f.AddTerm();
        await f.SaveAsync(aheadDays: 120);
        await f.RunAsync();
        Assert.Equal(["2027-02-01", "2027-03-01"], f.Dates());
        Assert.Equal(new DateOnly(2027, 3, 1), (await f.ReadAsync()).GeneratedThrough);

        f.Edit(c => c.EndDate = Day(2027, 4, 15));
        await f.NextDayAsync();

        Assert.Equal(["2027-02-01", "2027-03-01", "2027-04-01"], f.Dates());
    }

    [Fact]
    public async Task A_contract_not_in_force_is_held_and_resuming_it_generates_future_dates_only()
    {
        using var f = new ContractScheduleFixture(c => c.Paused = Day(2027, 1, 5));
        f.AddTerm(anchor: Day(2025, 1, 12));
        await f.SaveAsync(aheadDays: 40);

        Assert.Equal(new ContractPassResult(ContractPassOutcome.Completed), await f.RunAsync());
        var held = await f.ReadAsync();
        Assert.Equal(ContractScheduleHoldReason.ContractNotInForce, held.HoldReason);
        Assert.Null(held.GeneratedThrough);
        Assert.NotNull(held.LastRunAtUtc);

        await f.NextDayAsync(4); // the 14th: the payment of the 12th passed during the pause
        f.Edit(c => c.Paused = null);
        await f.NextDayAsync();

        Assert.Equal(["2027-02-12"], f.Dates());
        Assert.Equal(ContractScheduleHoldReason.None, (await f.ReadAsync()).HoldReason);
    }

    [Theory]
    [InlineData("draft")]
    [InlineData("ready")]
    [InlineData("expired")]
    [InlineData("archived")]
    public async Task Every_state_but_active_and_upcoming_holds(string state)
    {
        using var f = new ContractScheduleFixture(c =>
        {
            switch (state)
            {
                case "draft":
                    (c.Ready, c.Signed) = (null, null);
                    break;
                case "ready":
                    c.Signed = null;
                    break;
                case "expired":
                    c.EndDate = Day(2027, 1, 9);
                    break;
                default:
                    c.Archived = Day(2027, 1, 9);
                    break;
            }
        });
        f.AddTerm();
        await f.SaveAsync();

        await f.RunAsync();

        Assert.Empty(f.Transactions());
        Assert.Equal(ContractScheduleHoldReason.ContractNotInForce, (await f.ReadAsync()).HoldReason);
    }

    [Fact]
    public async Task A_transaction_carries_the_sign_description_account_and_utc_midnight_date()
    {
        using var f = new ContractScheduleFixture();
        f.AddTerm(1000m, "Rent");
        f.AddTerm(50m, "Refund", direction: TermDirection.Incoming);
        f.AddTerm(7m, null);
        await f.SaveAsync(aheadDays: 30);

        await f.RunAsync();

        var rows = f.Transactions();
        Assert.Equal([("Flat", -7m), ("Flat · Refund", 50m), ("Flat · Rent", -1000m)], rows.Select(t => (t.Description, t.Amount)));
        Assert.All(rows, t =>
        {
            Assert.Equal((f.AccountId, "EUR", Day(2027, 2, 1), (string?)null), (t.AccountId, t.CurrencyCode, t.TimeStamp, t.StatusComment));
            Assert.Null(t.ContactId);
        });
    }

    [Fact]
    public async Task A_long_name_is_cut_to_the_description_column()
    {
        using var f = new ContractScheduleFixture(c => c.Name = new string('n', 255));
        f.AddTerm();
        await f.SaveAsync(aheadDays: 30);

        await f.RunAsync();

        Assert.Equal(256, f.Transactions().Single().Description.Length);
    }

    [Fact]
    public async Task A_foreign_amount_is_converted_rounded_and_keeps_the_original_in_the_comment()
    {
        using var f = new ContractScheduleFixture();
        f.AddTerm(9.99m, "Music", currency: "USD");
        f.AddRate("USD", 0.905m);
        await f.SaveAsync(aheadDays: 30);

        await f.RunAsync();

        var row = f.Transactions().Single();
        Assert.Equal(-9.04m, row.Amount); // 9.04095
        Assert.Equal("Estimated from 9.99 USD", row.StatusComment);
    }

    [Fact]
    public async Task One_term_without_a_rate_holds_every_term_and_all_of_them_catch_up_once_a_rate_exists()
    {
        using var f = new ContractScheduleFixture();
        f.AddTerm(label: "Rent");
        f.AddTerm(9.99m, "Music", currency: "USD", anchor: Day(2025, 1, 20));
        await f.SaveAsync(aheadDays: 30);
        await f.RunAsync();
        Assert.Empty(f.Transactions());
        var held = await f.ReadAsync();
        Assert.Equal(ContractScheduleHoldReason.NoExchangeRate, held.HoldReason);
        Assert.Equal([("Music", true), ("Rent", false)], held.Series.Select(s => (s.Label!, s.BlocksSchedule)));
        Assert.Null(held.GeneratedThrough);

        f.AddRate("USD", 1m);
        await f.NextDayAsync(2);

        Assert.Equal(["2027-01-20"], f.Dates("Music"));
        Assert.Equal(["2027-02-01"], f.Dates("Rent"));
    }

    /// <summary>The last two hold reasons apply only when the pass has something to create.</summary>
    [Fact]
    public async Task A_missing_rate_beyond_the_window_does_not_hold()
    {
        using var f = new ContractScheduleFixture();
        f.AddTerm(label: "Rent");
        f.AddTerm(99m, "Domain", currency: "USD", anchor: Day(2026, 11, 1), interval: Interval.Annually);
        await f.SaveAsync(aheadDays: 30);

        await f.RunAsync();

        Assert.Equal(["2027-02-01"], f.Dates());
        Assert.Equal(ContractScheduleHoldReason.None, (await f.ReadAsync()).HoldReason);
    }

    [Fact]
    public async Task An_amount_the_column_cannot_hold_holds_the_contract()
    {
        using var f = new ContractScheduleFixture();
        f.AddTerm(999_999_999_999m, "Rent", currency: "USD");
        f.AddRate("USD", 2m);
        await f.SaveAsync();

        await f.RunAsync();

        Assert.Empty(f.Transactions());
        var held = await f.ReadAsync();
        Assert.Equal(ContractScheduleHoldReason.AmountOutOfRange, held.HoldReason);
        Assert.True(Assert.Single(held.Series).BlocksSchedule);
    }

    [Fact]
    public async Task An_account_that_went_away_or_closed_holds_the_contract()
    {
        using var f = new ContractScheduleFixture();
        f.AddTerm();
        await f.SaveAsync();
        f.Change(db => db.Accounts.Single().Closed = Day(2027, 1, 9));
        await f.RunAsync();
        Assert.Equal(ContractScheduleHoldReason.AccountUnavailable, (await f.ReadAsync()).HoldReason);

        f.Change(db => db.Accounts.Single().Closed = null);
        f.Change(db => db.Currencies.Single(c => c.CurrencyCode == "EUR").Archived = Day(2027, 1, 9));
        Assert.Equal(ContractScheduleHoldReason.AccountUnavailable, (await f.ReadAsync()).HoldReason);

        f.Change(db => db.Accounts.Remove(db.Accounts.Single()));
        Assert.Equal(ContractScheduleHoldReason.AccountMissing, (await f.ReadAsync()).HoldReason);
        await f.NextDayAsync();
        Assert.Empty(f.Transactions());
    }

    [Fact]
    public async Task The_contact_is_set_only_when_exactly_one_is_in_a_role_that_day()
    {
        using var f = new ContractScheduleFixture();
        f.AddTerm();
        var landlord = f.AddContact("Landlord");
        f.AddContact("Gone", archived: true);
        f.AddContact("Agent", from: Day(2027, 3, 1), to: Day(2027, 3, 1));
        await f.SaveAsync();

        await f.RunAsync();

        Assert.Equal([landlord, null, landlord], f.Transactions().Select(t => t.ContactId));
    }

    [Fact]
    public async Task Every_smart_tag_that_is_not_archived_is_copied()
    {
        using var f = new ContractScheduleFixture();
        f.AddTerm();
        var tags = new[] { f.AddSmartTag("Rent"), f.AddSmartTag("Home") };
        f.AddSmartTag("Old", archived: true);
        await f.SaveAsync(aheadDays: 30);

        await f.RunAsync();

        using var db = f.Open();
        Assert.Equivalent(tags, db.TransactionTagLinks.Select(l => l.TransactionTagId).ToList(), strict: true);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("2025-03-31")]
    public async Task The_first_due_date_is_the_overviews_next_charge(string? anchor)
    {
        using var f = new ContractScheduleFixture();
        f.AddTerm(anchor: anchor is null ? null : DateTime.SpecifyKind(DateTime.Parse(anchor), DateTimeKind.Utc));
        await f.SaveAsync(aheadDays: 90);
        await f.RunAsync();

        var overview = await new ContractSummaryService(f.Open(), f.Clock, new FakeSystemSettingsLookup()).GetSummary("EUR");

        Assert.Equal(f.Transactions()[0].TimeStamp, Assert.Single(overview.UpcomingCharges).ChargeDate);
        Assert.Equal(DateOnly.FromDateTime(f.Transactions()[0].TimeStamp), (await f.ReadAsync()).Series.Single().NextDueDate);
    }

    /// <summary>A price change effective mid-month carries no billing date of its own, so both keep the 1st.</summary>
    [Fact]
    public async Task After_a_price_change_the_overview_and_the_schedule_keep_the_payment_day()
    {
        using var f = new ContractScheduleFixture();
        f.AddTerm(1000m);
        f.AddTerm(1100m, from: Day(2027, 1, 5), createdAt: Day(2027, 1, 5));
        await f.SaveAsync(aheadDays: 60);
        await f.RunAsync();

        var overview = await new ContractSummaryService(f.Open(), f.Clock, new FakeSystemSettingsLookup()).GetSummary("EUR");

        var charge = Assert.Single(overview.UpcomingCharges);
        Assert.Equal((Day(2027, 2, 1), 1100m), (charge.ChargeDate, charge.Amount));
        Assert.Equal(charge.ChargeDate, f.Transactions()[0].TimeStamp);
    }

    [Theory]
    [InlineData("running")]
    [InlineData("on hold")]
    [InlineData("opted out")]
    public async Task A_term_added_after_a_run_catches_up_with_the_contracts_date_once(string meanwhile)
    {
        using var f = new ContractScheduleFixture();
        f.AddTerm(label: "Rent");
        await f.SaveAsync(aheadDays: 60);
        await f.RunAsync();
        var rent = f.Dates("Rent");

        if (meanwhile == "on hold")
        {
            f.Edit(c => c.Paused = Day(2027, 1, 10));
        }
        else if (meanwhile == "opted out")
        {
            await f.SaveAsync(enabled: false, aheadDays: 60);
        }

        // The API's clock runs behind the worker's: the term is still newer than any the pass saw.
        f.AddTerm(20m, "Parking", createdAt: Day(2027, 1, 10).AddHours(9), anchor: Day(2027, 1, 5));
        await f.NextDayAsync();
        if (meanwhile == "on hold")
        {
            f.Edit(c => c.Paused = null);
        }
        else if (meanwhile == "opted out")
        {
            await f.SaveAsync(aheadDays: 60);
        }

        await f.NextDayAsync();
        await f.NextDayAsync();

        Assert.Equal(["2027-02-05", "2027-03-05"], f.Dates("Parking"));
        Assert.Equal(rent, f.Dates("Rent"));
    }

    [Fact]
    public async Task A_contract_without_terms_at_its_first_run_generates_a_later_term_in_full()
    {
        using var f = new ContractScheduleFixture();
        await f.SaveAsync(aheadDays: 60);
        await f.RunAsync();
        Assert.Null(f.Db.ContractTransactionSchedules.AsNoTracking().Single().NewestTermSeenAtUtc);

        f.AddTerm(createdAt: Day(2020, 1, 1));
        await f.NextDayAsync();

        Assert.Equal(["2027-02-01", "2027-03-01"], f.Dates());
    }

    [Fact]
    public async Task A_term_added_after_the_window_was_shortened_still_reaches_the_contracts_old_date()
    {
        using var f = new ContractScheduleFixture();
        f.AddTerm(label: "Rent");
        await f.SaveAsync(aheadDays: 365);
        await f.RunAsync();
        await f.SaveAsync(aheadDays: 90);
        var rent = f.Dates("Rent");

        f.AddTerm(20m, "Parking", createdAt: Day(2027, 1, 10).AddHours(12), anchor: Day(2025, 1, 5));
        f.AddTerm(99m, "Insurance", createdAt: Day(2027, 1, 10).AddHours(12), anchor: Day(2026, 1, 11).AddDays(240), interval: Interval.Annually);
        await f.NextDayAsync();

        Assert.Equal(12, f.Dates("Parking").Count); // February 2027 through 5 January 2028
        Assert.Single(f.Dates("Insurance"));
        Assert.Equal(rent, f.Dates("Rent"));
        Assert.Equal(new DateOnly(2028, 1, 10), (await f.ReadAsync()).GeneratedThrough);
    }

    [Fact]
    public async Task A_daily_term_with_the_largest_window_generates_in_one_pass_without_gaps()
    {
        using var f = new ContractScheduleFixture();
        f.AddTerm(interval: Interval.Daily);
        await f.SaveAsync(aheadDays: ContractScheduleRules.MaxAheadDays);

        await f.RunAsync();

        var expected = Enumerable.Range(0, 367).Select(day => Day(2027, 1, 10).AddDays(day).ToString("yyyy-MM-dd"));
        Assert.Equal(expected, f.Dates());
    }

    [Theory]
    [InlineData(null, Interval.Monthly, "2027-04-01")]
    [InlineData("2027-03-15", Interval.Monthly, "2027-03-15")]
    [InlineData(null, Interval.Weekly, "2027-03-15")]
    public async Task A_price_change_keeps_the_payment_day_unless_it_names_its_own_date_or_rhythm(string? anchor, Interval interval, string first)
    {
        using var f = new ContractScheduleFixture();
        f.AddTerm(1000m);
        f.AddTerm(1100m, from: Day(2027, 3, 15), interval: interval,
            anchor: anchor is null ? null : DateTime.SpecifyKind(DateTime.Parse(anchor), DateTimeKind.Utc));
        await f.SaveAsync(aheadDays: 90);

        await f.RunAsync();

        Assert.Equal(["2027-02-01", "2027-03-01"], f.Transactions().Where(t => t.Amount == -1000m).Select(t => t.TimeStamp.ToString("yyyy-MM-dd")));
        Assert.Equal(first, f.Transactions().First(t => t.Amount == -1100m).TimeStamp.ToString("yyyy-MM-dd"));
    }

    [Fact]
    public async Task A_one_off_contract_stops_on_its_completion_date()
    {
        using var f = new ContractScheduleFixture(c => (c.StartDate, c.CompletionDate) = (null, Day(2027, 3, 1)));
        f.AddTerm();
        await f.SaveAsync(aheadDays: 200);

        await f.RunAsync();
        await f.NextDayAsync(60); // past completion: the contract stays Active

        Assert.Equal(["2027-02-01", "2027-03-01"], f.Dates());
        Assert.Null((await f.ReadAsync()).Series.Single().NextDueDate);
    }

    [Fact]
    public async Task A_deleted_payment_stays_deleted_until_the_date_is_moved_back_which_repeats_every_later_one()
    {
        using var f = new ContractScheduleFixture();
        f.AddTerm(label: "Rent");
        f.AddTerm(label: "Parking");
        await f.SaveAsync(aheadDays: 60); // through 11 March: 1 February and 1 March
        await f.RunAsync();
        f.Change(db => db.Transactions.RemoveRange(db.Transactions.Where(t => t.TimeStamp == Day(2027, 2, 1))));
        await f.NextDayAsync();
        Assert.Equal(["2027-03-01"], f.Dates("Rent"));

        await f.MoveBackAsync(new DateOnly(2027, 1, 31));
        await f.RunAsync();
        Assert.Equal(["2027-02-01", "2027-03-01", "2027-03-01"], f.Dates("Rent"));
        Assert.Equal(f.Dates("Rent"), f.Dates("Parking"));

        // The chosen date itself is not generated, and nothing limits how often this can be done.
        await f.MoveBackAsync(new DateOnly(2027, 2, 1));
        await f.RunAsync();
        Assert.Equal(["2027-02-01", "2027-03-01", "2027-03-01", "2027-03-01"], f.Dates("Rent"));
    }

    [Fact]
    public async Task A_zero_amount_and_a_replaced_series_generate_nothing()
    {
        using var f = new ContractScheduleFixture();
        f.AddTerm(0m, "Free");
        f.AddTerm(10m, "Ended");
        f.AddTerm(label: "Ended", unit: TermValueUnit.Text, interval: null, from: Day(2027, 2, 15));
        f.AddTerm(5m, "Setup", interval: Interval.OneTime);
        await f.SaveAsync(aheadDays: 90);

        await f.RunAsync();

        Assert.Equal(["2027-02-01"], f.Dates());
        Assert.StartsWith("Flat · Ended", f.Transactions().Single().Description);
        Assert.Equal(["Ended", "Free"], (await f.ReadAsync()).Series.Select(s => s.Label));
    }

    /// <summary>A due date the anchor skips recovers its day-of-month: steps are measured from the anchor.</summary>
    [Fact]
    public async Task The_31st_recovers_after_february()
    {
        using var f = new ContractScheduleFixture();
        f.AddTerm(anchor: Day(2025, 1, 31));
        await f.SaveAsync(aheadDays: 90);

        await f.RunAsync();

        Assert.Equal(["2027-01-31", "2027-02-28", "2027-03-31"], f.Dates());
    }
}
