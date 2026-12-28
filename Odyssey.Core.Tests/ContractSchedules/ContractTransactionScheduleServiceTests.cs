using Odyssey.Context;
using Odyssey.Core.Finance.ContractSchedules;
using Odyssey.Dtos.Finance;
using Xunit;
using static Odyssey.Core.Tests.ContractSchedules.ContractScheduleFixture;
using TermValueUnit = Odyssey.Context.TermValueUnit;

namespace Odyssey.Core.Tests.ContractSchedules;

/// <summary>Reading and changing a contract's transaction schedule (issue #776 §5.1–§5.3, §9).</summary>
public class ContractTransactionScheduleServiceTests
{
    [Fact]
    public async Task A_contract_that_never_opted_in_reads_as_disabled_with_the_starting_window()
    {
        using var f = new ContractScheduleFixture();
        f.AddTerm();

        var schedule = await f.ReadAsync();

        Assert.False(schedule.Enabled);
        Assert.Equal((ContractScheduleRules.DefaultAheadDays, null, null, ContractScheduleHoldReason.None),
            (schedule.AheadDays, schedule.Version, schedule.GeneratedThrough, schedule.HoldReason));
        Assert.Null(schedule.Account);
        Assert.Equal(new DateOnly(2027, 2, 1), Assert.Single(schedule.Series).NextDueDate);
    }

    [Fact]
    public async Task An_unknown_contract_reads_and_writes_as_absent()
    {
        using var f = new ContractScheduleFixture();
        var service = f.Service(f.Open());

        Assert.Null(await service.GetAsync(Guid.NewGuid()));
        Assert.Null(await service.UpdateAsync(Guid.NewGuid(), new() { AheadDays = 90 }, UserId));
        Assert.Null(await service.MoveBackAsync(Guid.NewGuid(), new() { GeneratedThrough = f.Today }, UserId));
    }

    [Fact]
    public async Task Opting_in_makes_the_contract_due_at_once_and_returns_the_minimised_account()
    {
        using var f = new ContractScheduleFixture();

        var saved = await f.SaveAsync(aheadDays: 180);

        Assert.True(saved.Enabled);
        Assert.Equal((180, f.AccountId, "Checking"), (saved.AheadDays, saved.Account!.AccountId, saved.Account.Name));
        Assert.Equal(f.Clock.GetUtcNow().UtcDateTime, saved.NextRunAtUtc);
        Assert.NotNull(saved.Version);
        using var db = f.Open();
        Assert.Single(ScheduledTransactionGenerator.Due(db, f.Clock.GetUtcNow().UtcDateTime));
    }

    [Fact]
    public async Task Opting_out_keeps_the_account_the_window_and_the_date_and_is_never_due()
    {
        using var f = new ContractScheduleFixture();
        f.AddTerm();
        await f.SaveAsync(aheadDays: 30);
        await f.RunAsync();

        var saved = await f.SaveAsync(enabled: false, aheadDays: 30);

        Assert.Equal((false, 30, f.AccountId, new DateOnly(2027, 2, 9)), (saved.Enabled, saved.AheadDays, saved.Account!.AccountId, saved.GeneratedThrough));
        Assert.Equal(ContractScheduleHoldReason.None, saved.HoldReason);
        Assert.Equal(ContractPassOutcome.NotDue, (await f.NextDayAsync()).Outcome);
        Assert.Single(f.Transactions());
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(367)]
    public async Task A_window_outside_the_bounds_is_refused_on_its_field(int? aheadDays)
    {
        using var f = new ContractScheduleFixture();

        var refused = await Assert.ThrowsAsync<DomainValidationException>(() =>
            f.Service(f.Open()).UpdateAsync(f.ContractId, new() { AheadDays = aheadDays }, UserId));

        Assert.True(refused.Errors!.ContainsKey("aheadDays"));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("unknown")]
    [InlineData("closed")]
    [InlineData("archived")]
    [InlineData("currency archived")]
    public async Task Opting_in_needs_a_usable_account(string account)
    {
        using var f = new ContractScheduleFixture();
        f.Change(db =>
        {
            db.Accounts.Single().Closed = account == "closed" ? Day(2027, 1, 1) : null;
            db.Accounts.Single().Archived = account == "archived" ? Day(2027, 1, 1) : null;
            db.Currencies.Single(c => c.CurrencyCode == "EUR").Archived = account == "currency archived" ? Day(2027, 1, 1) : null;
        });
        Guid? accountId = account switch
        {
            "missing" => null,
            "unknown" => Guid.NewGuid(),
            _ => f.AccountId,
        };

        var refused = await Assert.ThrowsAsync<DomainValidationException>(() =>
            f.Service(f.Open()).UpdateAsync(f.ContractId, new() { Enabled = true, AccountId = accountId, AheadDays = 90 }, UserId));

        Assert.True(refused.Errors!.ContainsKey("accountId"));
        Assert.Null((await f.ReadAsync()).Version);
    }

    [Fact]
    public async Task Opting_out_succeeds_on_an_account_that_can_no_longer_be_opted_in()
    {
        using var f = new ContractScheduleFixture();
        await f.SaveAsync();
        f.Change(db => (db.Accounts.Single().Closed, db.Accounts.Single().Archived) = (Day(2027, 1, 9), Day(2027, 1, 9)));

        Assert.False((await f.SaveAsync(enabled: false)).Enabled);
        await Assert.ThrowsAsync<DomainValidationException>(() => f.SaveAsync());
        await Assert.ThrowsAsync<DomainValidationException>(() => f.SaveAsync(enabled: false, accountId: Guid.NewGuid()));
    }

    [Fact]
    public async Task A_stale_version_is_a_conflict_that_changes_nothing()
    {
        using var f = new ContractScheduleFixture();
        f.AddTerm();
        await Assert.ThrowsAsync<DomainConflictException>(() =>
            f.Service(f.Open()).UpdateAsync(f.ContractId, new() { AheadDays = 90, Version = Guid.NewGuid() }, UserId));

        var read = (await f.SaveAsync()).Version;
        await f.RunAsync(); // the worker's own pass rotates it too
        var before = await f.ReadAsync();
        foreach (var stale in new[] { read, null })
        {
            await Assert.ThrowsAsync<DomainConflictException>(() =>
                f.Service(f.Open()).UpdateAsync(f.ContractId, new() { AheadDays = 5, Version = stale }, UserId));
            await Assert.ThrowsAsync<DomainConflictException>(() =>
                f.Service(f.Open()).MoveBackAsync(f.ContractId, new() { GeneratedThrough = f.Today, Version = stale }, UserId));
        }

        Assert.Equivalent(before, await f.ReadAsync(), strict: true);
    }

    [Fact]
    public async Task The_date_moves_back_only_to_a_day_between_today_and_the_current_one()
    {
        using var f = new ContractScheduleFixture();
        f.AddTerm();
        await f.SaveAsync(aheadDays: 30);
        await Assert.ThrowsAsync<DomainUnprocessableException>(() => f.MoveBackAsync(f.Today));
        await f.RunAsync(); // through 9 February

        var past = await Assert.ThrowsAsync<DomainValidationException>(() => f.MoveBackAsync(f.Today.AddDays(-1)));
        var later = await Assert.ThrowsAsync<DomainUnprocessableException>(() => f.MoveBackAsync(new DateOnly(2027, 2, 10)));
        Assert.All([past.Errors!, later.Errors!], errors => Assert.True(errors.ContainsKey("generatedThrough")));

        var moved = await f.MoveBackAsync(f.Today);
        Assert.Equal((f.Today, f.Clock.GetUtcNow().UtcDateTime), (moved.GeneratedThrough, moved.NextRunAtUtc));
    }

    [Fact]
    public async Task A_date_moved_back_while_opted_out_applies_once_generation_resumes()
    {
        using var f = new ContractScheduleFixture();
        f.AddTerm();
        await f.SaveAsync(aheadDays: 30);
        await f.RunAsync();
        await f.SaveAsync(enabled: false, aheadDays: 30);

        await f.MoveBackAsync(f.Today);
        Assert.Equal(ContractPassOutcome.NotDue, (await f.RunAsync()).Outcome);
        await f.SaveAsync(aheadDays: 30);
        await f.RunAsync();

        Assert.Equal(["2027-02-01", "2027-02-01"], f.Dates());
    }

    [Fact]
    public async Task The_series_name_the_entry_in_force_today_or_the_next_one()
    {
        using var f = new ContractScheduleFixture();
        f.AddTerm(label: "Rent", from: Day(2025, 1, 1));
        var current = f.AddTerm(1100m, "Rent", from: Day(2026, 1, 1));
        f.AddTerm(1200m, "Rent", from: Day(2028, 1, 1));
        var upcoming = f.AddTerm(label: "Parking", from: Day(2027, 6, 1));
        f.AddTerm(label: "Deposit", unit: TermValueUnit.Text, interval: null);
        f.AddTerm(label: "Fee", interval: Odyssey.Context.Interval.PerUnit);

        var series = (await f.ReadAsync()).Series;

        Assert.Equal([("Parking", upcoming, new DateOnly(2027, 6, 1)), ("Rent", current, new DateOnly(2027, 2, 1))],
            series.Select(s => (s.Label!, s.TermId, s.NextDueDate!.Value)));
    }

    [Fact]
    public async Task Deleting_the_contract_removes_its_schedule_and_keeps_the_transactions()
    {
        using var f = new ContractScheduleFixture();
        f.AddTerm();
        await f.SaveAsync();
        await f.RunAsync();
        var before = f.Transactions();

        await using (var db = f.Open())
        {
            Assert.True(await new Odyssey.Core.Finance.ContractService(db, TestContextFactory.EmptyContactLookup(), f.Clock,
                Microsoft.Extensions.Logging.Abstractions.NullLogger<Odyssey.Core.Finance.ContractService>.Instance).Delete(f.ContractId));
        }

        using var after = f.Open();
        Assert.Empty(after.ContractTransactionSchedules);
        Assert.Equivalent(before, f.Transactions(), strict: true);
    }
}
