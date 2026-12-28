using System.Data.Common;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Odyssey.Context;
using Odyssey.Core;
using Odyssey.Core.Finance;
using Odyssey.Core.Finance.ContractSchedules;
using Odyssey.Core.Jobs;
using Odyssey.Core.Journal;
using Odyssey.Dtos.Application;
using Odyssey.Dtos.Finance;
using Odyssey.TestData;
using Xunit;
using ContractType = Odyssey.Context.ContractType;
using Interval = Odyssey.Context.Interval;
using TermValueUnit = Odyssey.Context.TermValueUnit;

namespace Odyssey.IntegrationTests;

/// <summary>
/// The half of issue #776 that needs a real engine: the one-save fence of a pass, the overdue pass's conditional
/// <c>UPDATE</c>, the foreign keys, the index and the migration. EF InMemory has none of them.
/// </summary>
[Collection(MariaDbCollection.Name)]
public class ScheduledTransactionsRelationalTests(MariaDbFixture fixture)
{
    private const string Database = "odyssey_scheduled_transactions";
    private const string Migration = "_AddContractScheduledTransactions";
    private const string PreviousMigration = "_AddHourlyWeatherObservations";

    private static readonly DateTime Now = new(2027, 1, 10, 9, 30, 0, DateTimeKind.Utc);

    private readonly FakeTimeProvider clock = new(new DateTimeOffset(Now));
    private readonly Guid accountId = Guid.NewGuid();
    private readonly Guid contractId = Guid.NewGuid();

    // ── The fence of one pass ────────────────────────────────────────────────────────────────────

    [SkippableFact]
    public async Task Repeated_and_concurrent_jobs_create_every_payment_once()
    {
        await SeedAsync();
        await SaveScheduleAsync();
        await using var provider = JobServices();

        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => JobOn(provider).RunOnceAsync(default)));
        await JobOn(provider).RunOnceAsync(default);

        Assert.Equal(["2027-02-01", "2027-03-01", "2027-04-01"], await DatesAsync());
        await using var db = NewContext();
        var runs = await db.JobRuns.OfType<ScheduledTransactionsJobRun>().AsNoTracking().ToListAsync();
        Assert.Equal((1, 3, 0), (runs.Sum(r => r.ContractsProcessed), runs.Sum(r => r.TransactionsScheduled), runs.Sum(r => r.ContractsFailed)));
        Assert.All(runs, run => Assert.Equal(JobRunStatus.Succeeded, run.Status));
    }

    [SkippableFact]
    public async Task A_save_that_fails_halfway_leaves_nothing_and_only_delays_the_contract()
    {
        await SeedAsync();
        await SaveScheduleAsync();
        await SqlAsync("""
            CREATE TRIGGER fail_third BEFORE INSERT ON `Transactions` FOR EACH ROW
            BEGIN
                IF NEW.`TimeStamp` >= '2027-04-01' THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'injected'; END IF;
            END
            """);

        await using (var provider = JobServices())
        {
            await JobOn(provider).RunOnceAsync(default);
        }

        Assert.Empty(await DatesAsync());
        await using (var db = NewContext())
        {
            var run = await db.JobRuns.OfType<ScheduledTransactionsJobRun>().AsNoTracking().SingleAsync();
            Assert.Equal((0, 1, 0, JobRunStatus.Failed), (run.ContractsProcessed, run.ContractsFailed, run.TransactionsScheduled, run.Status));
        }

        var schedule = await ScheduleAsync();
        Assert.Null(schedule.GeneratedThrough);
        Assert.Equal(Now + ScheduledTransactionGenerator.RetryDelay, schedule.NextRunAtUtc);

        await SqlAsync("DROP TRIGGER fail_third");
        Assert.Equal(ContractPassOutcome.NotDue, (await PassAsync()).Outcome);
        clock.Advance(ScheduledTransactionGenerator.RetryDelay);
        Assert.Equal(3, (await PassAsync()).TransactionsScheduled);
    }

    /// <summary>Criterion 22: whatever is saved while a pass runs wins, and the next pass follows the new state.</summary>
    [SkippableTheory]
    [InlineData("opt-out")]
    [InlineData("shorter window")]
    [InlineData("move back")]
    [InlineData("contract deleted")]
    public async Task A_change_saved_during_a_pass_wins(string change)
    {
        await SeedAsync();
        await SaveScheduleAsync();
        if (change == "move back")
        {
            await PassAsync();
            clock.Advance(TimeSpan.FromDays(1));
        }

        var before = await DatesAsync();
        var result = await PassAsync(async () =>
        {
            await using var db = NewContext();
            switch (change)
            {
                case "opt-out":
                    await SaveScheduleAsync(enabled: false);
                    break;
                case "shorter window":
                    await SaveScheduleAsync(aheadDays: 30);
                    break;
                case "move back":
                    await ScheduleService(db).MoveBackAsync(contractId,
                        new UpdateGeneratedThrough { GeneratedThrough = new DateOnly(2027, 2, 1), Version = (await ScheduleAsync()).Version }, "u");
                    break;
                default:
                    Assert.True(await ContractServiceOn(db).Delete(contractId));
                    break;
            }
        });

        Assert.Equal(new ContractPassResult(ContractPassOutcome.LostRace), result);
        Assert.Equal(before, await DatesAsync());

        await PassAsync();
        string[] expected = change switch
        {
            "shorter window" => ["2027-02-01"],
            "move back" => ["2027-02-01", "2027-03-01", "2027-03-01", "2027-04-01", "2027-04-01"],
            _ => [],
        };
        Assert.Equal(expected, await DatesAsync());
    }

    [SkippableFact]
    public async Task A_term_added_during_a_pass_is_generated_by_the_next_one()
    {
        await SeedAsync();
        await SaveScheduleAsync(aheadDays: 30);

        var result = await PassAsync(() => AddTermAsync("Parking", createdAt: Now));
        Assert.Equal(new ContractPassResult(ContractPassOutcome.Completed, 1), result);

        clock.Advance(TimeSpan.FromDays(1));
        await PassAsync();

        Assert.Equal(["2027-02-01", "2027-02-01"], await DatesAsync());
    }

    // ── Overdue ──────────────────────────────────────────────────────────────────────────────────

    [SkippableTheory]
    [InlineData("opted in")]
    [InlineData("opted out")]
    [InlineData("deleted")]
    public async Task A_scheduled_payment_is_overdue_on_the_first_tick_after_its_day(string contract)
    {
        await SeedAsync();
        await SaveScheduleAsync(aheadDays: 30);
        await PassAsync();
        if (contract == "opted out")
        {
            await SaveScheduleAsync(enabled: false);
        }
        else if (contract == "deleted")
        {
            await using var db = NewContext();
            await ContractServiceOn(db).Delete(contractId);
        }

        await using var provider = JobServices();
        clock.SetUtcNow(new DateTimeOffset(2027, 2, 1, 23, 59, 59, TimeSpan.Zero));
        await JobOn(provider).RunOnceAsync(default);
        Assert.Equal(TransactionStatus.Scheduled, (await FirstTransactionAsync()).Status);

        clock.SetUtcNow(new DateTimeOffset(2027, 2, 2, 0, 0, 0, TimeSpan.Zero));
        await JobOn(provider).RunOnceAsync(default);

        var overdue = await FirstTransactionAsync();
        Assert.Equal((TransactionStatus.Overdue, clock.GetUtcNow().UtcDateTime), (overdue.Status, overdue.StatusChangedAt));
        await using var verify = NewContext();
        Assert.Equal(1, await verify.JobRuns.OfType<ScheduledTransactionsJobRun>().SumAsync(r => r.TransactionsMarkedOverdue));
    }

    /// <summary>
    /// Criteria 29.1 and 29.2, the user's save first: it holds the row's lock while the overdue pass reaches it, so the
    /// pass waits and must judge the row as the user left it.
    /// </summary>
    [SkippableTheory]
    [InlineData(TransactionStatus.New, 0)]
    [InlineData(TransactionStatus.Scheduled, 40)]
    public async Task The_overdue_pass_respects_a_save_it_had_to_wait_for(TransactionStatus status, int daysForward)
    {
        await SeedAsync();
        var id = await AddTransactionAsync(TransactionStatus.Scheduled, Now.Date.AddDays(-1));
        await using var provider = JobServices();
        Task job;

        await using (var user = NewContext())
        {
            await using var transaction = await user.Database.BeginTransactionAsync();
            await TransactionServiceOn(user).Update(id, Request(status, Now.Date.AddDays(-1 + daysForward)));
            job = JobOn(provider).RunOnceAsync(default);
            await WaitForLockAsync();
            await transaction.CommitAsync();
        }

        await job;
        Assert.Equal(status, (await FirstTransactionAsync()).Status);
    }

    /// <summary>The same races the other way round: the pass commits between the user's load and save.</summary>
    [SkippableTheory]
    [InlineData(TransactionStatus.New, 0)]
    [InlineData(TransactionStatus.Scheduled, 40)]
    public async Task A_save_that_the_overdue_pass_overtook_is_a_conflict(TransactionStatus status, int daysForward)
    {
        await SeedAsync();
        var id = await AddTransactionAsync(TransactionStatus.Scheduled, Now.Date.AddDays(-1));
        await using var provider = JobServices();

        await using var user = NewContext(new BeforeSave(() => JobOn(provider).RunOnceAsync(default)));
        await Assert.ThrowsAsync<DomainConflictException>(() =>
            TransactionServiceOn(user).Update(id, Request(status, Now.Date.AddDays(-1 + daysForward))));

        var row = await FirstTransactionAsync();
        Assert.Equal((TransactionStatus.Overdue, Now.Date.AddDays(-1)), (row.Status, row.TimeStamp));
    }

    /// <summary>Criterion 29.3: a stale form that keeps the row unpaid cannot undo a payment someone just marked real.</summary>
    [SkippableFact]
    public async Task A_stale_unpaid_edit_after_another_user_made_the_row_real_is_a_conflict()
    {
        await SeedAsync();
        var id = await AddTransactionAsync(TransactionStatus.Overdue, Now.Date.AddDays(-1));

        await using var late = NewContext(new BeforeSave(async () =>
        {
            await using var first = NewContext();
            await TransactionServiceOn(first).Update(id, Request(TransactionStatus.New, null));
        }));
        await Assert.ThrowsAsync<DomainConflictException>(() =>
            TransactionServiceOn(late).Update(id, Request(TransactionStatus.Scheduled, Now.Date.AddDays(9), amount: -5m)));

        var row = await FirstTransactionAsync();
        Assert.Equal((TransactionStatus.New, -1000m), (row.Status, row.Amount));
    }

    // ── Keys ─────────────────────────────────────────────────────────────────────────────────────

    [SkippableFact]
    public async Task Deleting_the_contract_keeps_its_transactions_and_removes_its_schedule()
    {
        await SeedAsync();
        await SaveScheduleAsync();
        await PassAsync();
        var before = await TransactionsJsonAsync();

        // Raw, so the foreign keys do it rather than the service's Include.
        await SqlAsync($"DELETE FROM `Contracts` WHERE `ContractId` = '{contractId}'");

        await using var db = NewContext();
        Assert.False(await db.ContractTransactionSchedules.AnyAsync());
        Assert.False(await db.Terms.AnyAsync());
        Assert.Equal(before, await TransactionsJsonAsync());
    }

    /// <summary>The worker rotates the schedule's version at every run, which must not make a contract undeletable.</summary>
    [SkippableFact]
    public async Task A_run_between_load_and_save_does_not_stop_the_contract_from_being_deleted()
    {
        await SeedAsync();
        await SaveScheduleAsync();

        await using (var db = NewContext(new BeforeSave(() => SaveScheduleAsync(aheadDays: 30))))
        {
            Assert.True(await new ContractService(db, new ContactLookup(db), clock, NullLogger<ContractService>.Instance).Delete(contractId));
        }

        await using var read = NewContext();
        Assert.False(await read.Contracts.AnyAsync());
        Assert.False(await read.ContractTransactionSchedules.AnyAsync());
    }

    [SkippableFact]
    public async Task Deleting_the_account_holds_the_schedule()
    {
        await SeedAsync();
        await SaveScheduleAsync();

        await using (var db = NewContext())
        {
            await new AccountService(db, new ContactLookup(db)).Delete(accountId);
        }

        await using var read = NewContext();
        var schedule = (await ScheduleService(read).GetAsync(contractId))!;
        Assert.Equal((true, ContractScheduleHoldReason.AccountMissing), (schedule.Enabled, schedule.HoldReason));
        Assert.Null(schedule.Account);
        Assert.Equal(new ContractPassResult(ContractPassOutcome.Completed), await PassAsync());
    }

    /// <summary>The balance reads stay index-only with the status filter, which is why the index carries the status.</summary>
    [SkippableFact]
    public async Task The_balance_sum_is_answered_from_the_index_alone()
    {
        await SeedAsync();
        await using var db = NewContext();
        db.Transactions.AddRange(Enumerable.Range(0, 2000).Select(day => Row(TransactionStatus.New, Now.AddDays(-day))));
        await db.SaveChangesAsync();
        await SqlAsync("ANALYZE TABLE `Transactions`");

        var sql = db.Transactions.WherePosted()
            .Where(t => t.AccountId == accountId && t.TimeStamp < Now)
            .GroupBy(t => t.AccountId)
            .Select(g => g.Sum(t => t.Amount))
            .ToQueryString();
        // ToQueryString prefixes the parameters as SET statements, which EXPLAIN has to follow.
        var select = sql.IndexOf("SELECT", StringComparison.Ordinal);
        await db.Database.OpenConnectionAsync();
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = $"{sql[..select]} EXPLAIN {sql[select..]}";
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.Equal("IX_Transactions_AccountId_TimeStamp_Amount_Status", reader["key"]);
        Assert.Contains("Using index", reader["Extra"].ToString(), StringComparison.Ordinal);
    }

    // ── Migration ────────────────────────────────────────────────────────────────────────────────

    [SkippableFact]
    public async Task The_migration_leaves_every_total_of_the_demo_data_unchanged()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        await fixture.CreateDatabaseAtMigrationAsync(Database, PreviousMigration);
        var data = DemoDataSet.Build();
        await using (var db = NewContext())
        {
            // Without the contacts: they are not part of any total, and their own seed step is not under test.
            foreach (var account in data.Accounts)
            {
                account.CustodianId = null;
            }

            foreach (var transaction in data.Transactions)
            {
                transaction.ContactId = null;
            }

            db.AddRange(data.Tags);
            db.AddRange(data.ExchangeRates);
            db.AddRange(data.Accounts);
            db.AddRange(data.Transactions);
            db.AddRange(data.TransactionTagLinks);
            await db.SaveChangesAsync();
        }

        var before = await TotalsAsync();
        await using (var db = NewContext())
        {
            await MigrationSeam.MigrateToAsync(db, Migration);
        }

        Assert.Equal(before, await TotalsAsync());

        // And back: a downgrade drops the job's rows, which the older CHECKs refuse, but keeps the ledger.
        await using (var provider = JobServices())
        {
            await JobOn(provider).RunOnceAsync(default);
        }

        await using (var db = NewContext())
        {
            await MigrationSeam.MigrateToAsync(db, PreviousMigration);
            Assert.False(await db.JobHeartbeats.AnyAsync());
        }

        Assert.Equal(before, await TotalsAsync());
    }

    private async Task<string> TotalsAsync()
    {
        await using var db = NewContext();
        var conversion = new CurrencyConversionService(db, clock);
        var summary = await TransactionServiceOn(db).GetSummary();
        return JsonSerializer.Serialize(new object[]
        {
            await new AccountTotalsService(db, conversion, clock).ComputeAsync("EUR", includeProperties: false),
            await new NetWorthHistoryService(db, conversion, clock).ComputeAsync(new NetWorthHistoryQuery { MainCurrency = "EUR" }, includeProperties: false),
            summary,
        });
    }

    // ── Helpers ──────────────────────────────────────────────────────────────────────────────────

    /// <summary>Runs one action just before this context's first save reaches the database: the window of a race.</summary>
    private sealed class BeforeSave(Func<Task> action) : SaveChangesInterceptor
    {
        private bool done;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (!done)
            {
                done = true;
                await action();
            }

            return result;
        }
    }

    private async Task SeedAsync()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        await fixture.CreateMigratedDatabaseAsync(Database);
        await using (var db = NewContext())
        {
            db.Accounts.Add(new Account { AccountId = accountId, Name = "Checking", Description = "", AccountType = Odyssey.Context.AccountType.CheckingAccount, CurrencyCode = "EUR", Opened = Now.AddYears(-9) });
            db.Contracts.Add(new Contract
            {
                ContractId = contractId,
                Name = "Flat",
                Type = ContractType.Rental,
                StartDate = Now.Date.AddYears(-2),
                Ready = Now.AddYears(-2),
                Signed = Now.AddYears(-2),
                CreatedAtUtc = Now.AddYears(-2),
            });
            await db.SaveChangesAsync();
        }

        await AddTermAsync("Rent", Now.AddYears(-2));
    }

    private async Task AddTermAsync(string label, DateTime createdAt)
    {
        await using var db = NewContext();
        db.Terms.Add(new Term
        {
            TermId = Guid.NewGuid(),
            ContractId = contractId,
            Label = label,
            LabelKey = TermLabel.Key(label),
            ValueUnit = TermValueUnit.Amount,
            Value = 1000m,
            CurrencyCode = "EUR",
            Interval = Interval.Monthly,
            IntervalCount = 1,
            EffectiveFrom = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            CreatedAtUtc = createdAt,
        });
        await db.SaveChangesAsync();
    }

    private Transaction Row(TransactionStatus status, DateTime date) => new()
    {
        Description = "Flat · Rent",
        Amount = -1000m,
        TimeStamp = date,
        AccountId = accountId,
        CurrencyCode = "EUR",
        Status = status,
        StatusChangedAt = date,
    };

    private async Task<Guid> AddTransactionAsync(TransactionStatus status, DateTime date)
    {
        await using var db = NewContext();
        var row = Row(status, date);
        db.Transactions.Add(row);
        await db.SaveChangesAsync();
        return row.TransactionId;
    }

    private NewTransaction Request(TransactionStatus status, DateTime? date, decimal amount = -1000m) => new()
    {
        Description = "Flat · Rent",
        Amount = amount,
        AccountId = accountId,
        CurrencyCode = "EUR",
        Status = status,
        TimeStamp = date,
    };

    private async Task SaveScheduleAsync(bool enabled = true, int aheadDays = 90)
    {
        await using var db = NewContext();
        var version = (await db.ContractTransactionSchedules.AsNoTracking().SingleOrDefaultAsync())?.Version;
        await ScheduleService(db).UpdateAsync(contractId,
            new UpdateContractTransactionSchedule { Enabled = enabled, AccountId = accountId, AheadDays = aheadDays, Version = version }, "u");
    }

    private async Task<ContractPassResult> PassAsync(Func<Task>? beforeSave = null)
    {
        await using var db = beforeSave is null ? NewContext() : NewContext(new BeforeSave(beforeSave));
        return await new ScheduledTransactionGenerator(db, Planner(db), clock, NullLogger<ScheduledTransactionGenerator>.Instance).RunAsync(contractId, default);
    }

    private ContractSchedulePlanner Planner(OdysseyContext db) => new(db, new CurrencyConversionService(db, clock));

    private ContractTransactionScheduleService ScheduleService(OdysseyContext db) =>
        new(db, Planner(db), clock, NullLogger<ContractTransactionScheduleService>.Instance);

    private TransactionService TransactionServiceOn(OdysseyContext db) => new(db, new ContactLookup(db), clock);

    private ContractService ContractServiceOn(OdysseyContext db) =>
        new(db, new ContactLookup(db), clock, NullLogger<ContractService>.Instance);

    private ServiceProvider JobServices() => new ServiceCollection()
        .AddLogging()
        .AddMemoryCache()
        .AddSingleton<TimeProvider>(clock)
        .AddScoped(_ => NewContext())
        .AddJobRunRecording()
        .AddScheduledTransactions()
        .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });

    private ScheduledTransactionsJob JobOn(ServiceProvider provider) =>
        new(provider.GetRequiredService<IServiceScopeFactory>(), clock, NullLogger<ScheduledTransactionsJob>.Instance);

    private async Task<ContractTransactionSchedule> ScheduleAsync()
    {
        await using var db = NewContext();
        return await db.ContractTransactionSchedules.AsNoTracking().SingleAsync();
    }

    private async Task<Transaction> FirstTransactionAsync()
    {
        await using var db = NewContext();
        return await db.Transactions.AsNoTracking().OrderBy(t => t.TimeStamp).FirstAsync();
    }

    private async Task<string[]> DatesAsync()
    {
        await using var db = NewContext();
        return [.. (await db.Transactions.OrderBy(t => t.TimeStamp).Select(t => t.TimeStamp).ToListAsync()).Select(t => t.ToString("yyyy-MM-dd"))];
    }

    private async Task<string> TransactionsJsonAsync()
    {
        await using var db = NewContext();
        return JsonSerializer.Serialize(await db.Transactions.AsNoTracking().OrderBy(t => t.TransactionId).ToListAsync());
    }

    private async Task SqlAsync(string sql)
    {
        await using var db = NewContext();
        await db.Database.OpenConnectionAsync();
        await using DbCommand command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>
    /// Until the overdue UPDATE waits for the row lock: the same statement is still running on two looks 50 ms apart. The
    /// test's own user sees only its own threads, which is enough, and not the server's lock tables.
    /// </summary>
    private async Task WaitForLockAsync()
    {
        await using var db = NewContext();
        var seen = 0;
        for (var attempt = 0; attempt < 200 && seen < 2; attempt++)
        {
            seen += (int)await MigrationSeam.CountAsync(db, $"""
                SELECT COUNT(*) FROM information_schema.PROCESSLIST
                WHERE DB = '{Database}' AND COMMAND = 'Query' AND INFO LIKE 'UPDATE `Transactions`%'
                """);
            await Task.Delay(50);
        }

        Assert.True(seen >= 2, "The overdue pass never reached the locked row.");
    }

    private OdysseyContext NewContext(params IInterceptor[] interceptors) =>
        new(new DbContextOptionsBuilder<OdysseyContext>()
            .UseMySql(fixture.ConnectionStringFor(Database), OdysseyDatabase.ServerVersion)
            .AddInterceptors(interceptors)
            .Options);
}
