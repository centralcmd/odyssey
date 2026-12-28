using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using Odyssey.Context;
using Odyssey.Core.Finance;
using Odyssey.Dtos.Finance;
using Xunit;
using ContractPartyRole = Odyssey.Context.ContractPartyRole;

namespace Odyssey.Core.Tests.ContractSchedules;

/// <summary>Who may assign Scheduled and Overdue, and that neither counts as money anywhere (issue #776 §5.4, §8.5, §8.6).</summary>
public class UnpaidTransactionTests
{
    private static readonly DateTime Now = new(2027, 6, 15, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Today = Now.Date;

    /// <summary>One account, one tag, one contact and one real 100 EUR income that every read below counts.</summary>
    private sealed class Ledger : IDisposable
    {
        public Ledger()
        {
            Db.Accounts.Add(new Account { AccountId = AccountId, Name = "Checking", Description = "", AccountType = Odyssey.Context.AccountType.CheckingAccount, CurrencyCode = "EUR", Opened = Today.AddYears(-3) });
            Db.TransactionTags.Add(new TransactionTag { TransactionTagId = TagId, Name = "Pay" });
            Db.Contacts.Add(new Contact { ContactId = ContactId, DisplayName = "Employer", NormalizedName = "EMPLOYER", ExternalUid = "u" });
            Db.Budgets.Add(new Budget
            {
                BudgetId = BudgetId,
                Name = "2027",
                StartDate = new DateTime(2027, 1, 1),
                EndDate = new DateTime(2027, 12, 31),
                BaseCurrencyCode = "EUR",
                BudgetItems = [new BudgetItem { BudgetId = BudgetId, TransactionTagId = TagId, PlannedAmount = 1m, CategoryType = Odyssey.Context.BudgetCategoryType.Income }],
            });
            Db.TaxStatements.Add(new TaxStatement
            {
                TaxStatementId = StatementId,
                Name = "2027",
                FiscalYear = 2027,
                StartDate = new DateTime(2027, 1, 1),
                EndDate = new DateTime(2027, 12, 31),
                SettlementStartDate = new DateTime(2027, 1, 1),
                SettlementEndDate = new DateTime(2027, 12, 31),
                BaseCurrencyCode = "EUR",
                CreatedAtUtc = Now,
                TaxStatementTags = [new TaxStatementTag { TaxStatementId = StatementId, TransactionTagId = TagId, Role = TaxStatementTagRole.Income }],
            });
            Db.Contracts.Add(new Contract
            {
                ContractId = ContractId,
                Name = "Job",
                CreatedAtUtc = Now,
                Parties = [new ContractParty { ContractId = ContractId, ContactId = ContactId, Role = ContractPartyRole.Employer }],
                SmartTags = [new ContractSmartTag { ContractId = ContractId, TransactionTagId = TagId }],
            });
            Add(TransactionStatus.New, 100m);
        }

        public OdysseyContext Db { get; } = TestContextFactory.Create();
        public Guid AccountId { get; } = Guid.NewGuid();
        public Guid TagId { get; } = Guid.NewGuid();
        public Guid ContactId { get; } = Guid.NewGuid();
        public Guid BudgetId { get; } = Guid.NewGuid();
        public Guid StatementId { get; } = Guid.NewGuid();
        public Guid ContractId { get; } = Guid.NewGuid();
        public FakeTimeProvider Clock { get; } = new(new DateTimeOffset(Now));

        public TransactionService Transactions(OdysseyContext db) => new(db, TestContextFactory.ContactLookup(db), Clock);

        /// <summary>A row that carries everything the real one does. Dated yesterday, so only its status can exclude it.</summary>
        public Guid Add(TransactionStatus status, decimal amount, DateTime? date = null)
        {
            var id = Guid.NewGuid();
            using var db = TestContextFactory.Reopen(Db);
            Db.SaveChanges();
            db.Transactions.Add(new Transaction
            {
                TransactionId = id,
                Description = "Salary",
                Amount = amount,
                TimeStamp = date ?? Today.AddDays(-1),
                AccountId = AccountId,
                ContactId = ContactId,
                CurrencyCode = "EUR",
                Status = status,
                TransactionTagLinks = [new TransactionTagLink { TransactionId = id, TransactionTagId = TagId }],
            });
            db.SaveChanges();
            return id;
        }

        public void SetStatus(Guid id, TransactionStatus status)
        {
            using var db = TestContextFactory.Reopen(Db);
            db.Transactions.Single(t => t.TransactionId == id).Status = status;
            db.SaveChanges();
        }

        public void Dispose() => Db.Dispose();
    }

    private sealed record Read(object Response, decimal Figure);

    private static readonly Dictionary<string, Func<Ledger, OdysseyContext, Task<Read>>> Reads = new()
    {
        ["account list"] = async (l, db) =>
        {
            var page = await Accounts(l, db).ListAsync(new AccountsQueryParams { SortBy = AccountSortBy.Balance });
            return new Read(page, page.Items[0].Balance);
        },
        ["account count"] = async (l, db) =>
        {
            var page = await Accounts(l, db).ListAsync(new AccountsQueryParams { SortBy = AccountSortBy.TxnCount });
            return new Read(page, page.Items[0].TransactionCount * 40m);
        },
        ["account"] = async (l, db) =>
        {
            var account = (await Accounts(l, db).Get(l.AccountId))!;
            return new Read(account, account.Balance);
        },
        ["account summary"] = async (l, db) =>
        {
            var summary = await Accounts(l, db).GetSummary();
            return new Read(summary, summary.CombinedValue);
        },
        ["net worth"] = async (l, db) =>
        {
            var totals = await new AccountTotalsService(db, new CurrencyConversionService(db, l.Clock), l.Clock).ComputeAsync("EUR", includeProperties: false);
            return new Read(totals, totals.NetWorth);
        },
        ["net worth history, monthly"] = (l, db) => HistoryAsync(l, db, NetWorthInterval.Monthly),
        ["net worth history, daily"] = (l, db) => HistoryAsync(l, db, NetWorthInterval.Daily),
        ["budget list count"] = async (l, db) =>
        {
            var page = await Budgets(l, db).ListAsync(new BudgetsQueryParams());
            return new Read(page, page.Items[0].TransactionCount * 40m);
        },
        ["budget report"] = async (l, db) =>
        {
            var report = (await Budgets(l, db).GetTransactions(l.BudgetId))!;
            return new Read(report, report.ExistingTransactionReport[0].Sum);
        },
        ["budget totals"] = async (l, db) =>
        {
            var totals = (await new BudgetTotalsService(db, new CurrencyConversionService(db, l.Clock)).GetAsync(l.BudgetId, null))!;
            return new Read(totals, totals.ActualIncome);
        },
        ["tax income"] = async (l, db) =>
        {
            var report = (await new TaxStatementService(db, l.Clock).GetReport(l.StatementId))!;
            return new Read(report, report.Derived.ActualIncome);
        },
        ["tax balances"] = async (l, db) =>
        {
            var report = (await new TaxStatementService(db, l.Clock).GetReport(l.StatementId))!;
            return new Read(report, report.Derived.NetWorth!.Value);
        },
        ["tax settlement"] = async (l, db) =>
        {
            foreach (var tag in db.TaxStatementTags)
            {
                tag.Role = TaxStatementTagRole.Settlement;
            }

            await db.SaveChangesAsync();
            var report = (await new TaxStatementService(db, l.Clock).GetReport(l.StatementId))!;
            return new Read(report, Math.Abs(report.Derived.SettlementPaid));
        },
        ["smart-tag summary and page"] = async (l, db) =>
        {
            var result = (await new ContractSmartTagTransactionService(db, l.Transactions(db)).ListAsync(l.ContractId, new ContractSmartTagTransactionsQueryParams()))!;
            Assert.Equal(result.Summary.TransactionCount, result.Page.TotalCount);
            return new Read(result, result.Page.Items.Sum(t => t.Amount));
        },
        ["transaction summary"] = async (l, db) =>
        {
            var summary = await l.Transactions(db).GetSummary();
            var counts = summary.CountsByStatus;
            Assert.Equal(summary.TotalTransactions, counts.New + counts.Approved + counts.Flagged);
            return new Read(new { summary.TotalTransactions, summary.IncomeCount, summary.ExpenseCount, summary.TotalIn, summary.TotalOut, counts.New }, summary.TotalIn);
        },
    };

    public static TheoryData<string> ReadNames => [.. Reads.Keys];

    private static AccountService Accounts(Ledger l, OdysseyContext db) => new(db, TestContextFactory.ContactLookup(db), l.Clock);

    private static BudgetService Budgets(Ledger l, OdysseyContext db) => new(db, TestContextFactory.ContactLookup(db), l.Clock);

    private static async Task<Read> HistoryAsync(Ledger l, OdysseyContext db, NetWorthInterval interval)
    {
        var history = await new NetWorthHistoryService(db, new CurrencyConversionService(db, l.Clock), l.Clock).ComputeAsync(
            new NetWorthHistoryQuery { MainCurrency = "EUR", Interval = interval, From = new DateOnly(2027, 5, 20), To = new DateOnly(2027, 6, 15) }, includeProperties: false);
        return new Read(history, history.Points[^1].NetWorth);
    }

    /// <summary>
    /// Criteria 31 and 32: unpaid rows that match a read in every other respect leave its response unchanged, and making
    /// one real moves it by exactly that row. The count reads scale by the row's 40 so one assertion covers both.
    /// </summary>
    [Theory]
    [MemberData(nameof(ReadNames))]
    public async Task Unpaid_rows_change_no_figure_until_they_are_made_real(string name)
    {
        using var ledger = new Ledger();
        async Task<(string Json, decimal Figure)> ReadAsync()
        {
            await using var db = TestContextFactory.Reopen(ledger.Db);
            var read = await Reads[name](ledger, db);
            return (JsonSerializer.Serialize(read.Response), read.Figure);
        }

        var before = await ReadAsync();
        Assert.NotEqual(0m, before.Figure);

        var scheduled = ledger.Add(TransactionStatus.Scheduled, 40m);
        ledger.Add(TransactionStatus.Overdue, 7m);
        Assert.Equal(before, await ReadAsync());

        ledger.SetStatus(scheduled, TransactionStatus.New);
        Assert.Equal(before.Figure + 40m, (await ReadAsync()).Figure);
    }

    [Fact]
    public async Task The_status_breakdown_and_the_list_include_unpaid_rows()
    {
        using var ledger = new Ledger();
        ledger.Add(TransactionStatus.Scheduled, 40m);
        ledger.Add(TransactionStatus.Overdue, 7m);
        ledger.Add(TransactionStatus.Overdue, 7m);

        var service = ledger.Transactions(ledger.Db);
        var counts = (await service.GetSummary()).CountsByStatus;

        Assert.Equal((1, 1, 2), (counts.New, counts.Scheduled, counts.Overdue));
        Assert.Equal(4, (await service.ListAsync(new TransactionsQueryParams())).TotalCount);
        Assert.Equal(1, (await service.ListAsync(new TransactionsQueryParams { Statuses = [.. TransactionStatusRules.Posted] })).TotalCount);
    }

    // ── Assigning the two statuses ───────────────────────────────────────────────────────────────

    private static NewTransaction Request(Ledger l, TransactionStatus status, DateTime? date = null) => new()
    {
        Description = "Salary",
        Amount = 40m,
        AccountId = l.AccountId,
        CurrencyCode = "EUR",
        Status = status,
        TimeStamp = date,
    };

    [Theory]
    [InlineData(TransactionStatus.Scheduled)]
    [InlineData(TransactionStatus.Overdue)]
    public async Task A_caller_cannot_give_a_new_or_real_transaction_an_unpaid_status(TransactionStatus status)
    {
        using var ledger = new Ledger();
        var service = ledger.Transactions(ledger.Db);
        var real = ledger.Add(TransactionStatus.Approved, 40m);

        var created = await Assert.ThrowsAsync<DomainValidationException>(() => service.Create(Request(ledger, status)));
        var updated = await Assert.ThrowsAsync<DomainValidationException>(() => service.Update(real, Request(ledger, status)));

        Assert.All([created, updated], refused =>
        {
            Assert.Equal("transaction_status_reserved", refused.Code);
            Assert.True(refused.Errors!.ContainsKey("status"));
        });
    }

    [Theory]
    [InlineData(TransactionStatus.Scheduled, TransactionStatus.New)]
    [InlineData(TransactionStatus.Overdue, TransactionStatus.Approved)]
    [InlineData(TransactionStatus.Overdue, TransactionStatus.Flagged)]
    public async Task An_unpaid_row_can_be_made_real(TransactionStatus stored, TransactionStatus requested)
    {
        using var ledger = new Ledger();
        var id = ledger.Add(stored, 40m);

        Assert.Equal(requested, (await ledger.Transactions(ledger.Db).Update(id, Request(ledger, requested)))!.Status);
    }

    /// <summary>Whichever unpaid value the form sends, the saved date decides — on the UTC day's boundary.</summary>
    [Theory]
    [InlineData(TransactionStatus.Overdue, TransactionStatus.Overdue, 0, TransactionStatus.Scheduled)]
    [InlineData(TransactionStatus.Overdue, TransactionStatus.Overdue, 30, TransactionStatus.Scheduled)]
    [InlineData(TransactionStatus.Scheduled, TransactionStatus.Scheduled, -1, TransactionStatus.Overdue)]
    [InlineData(TransactionStatus.Overdue, TransactionStatus.Scheduled, -1, TransactionStatus.Overdue)]
    [InlineData(TransactionStatus.Scheduled, TransactionStatus.Overdue, 1, TransactionStatus.Scheduled)]
    public async Task An_unpaid_row_kept_unpaid_follows_its_edited_date(
        TransactionStatus stored, TransactionStatus requested, int daysFromToday, TransactionStatus expected)
    {
        using var ledger = new Ledger();
        var id = ledger.Add(stored, 40m);

        var saved = await ledger.Transactions(ledger.Db).Update(id, Request(ledger, requested, Today.AddDays(daysFromToday)));

        Assert.Equal(expected, saved!.Status);
    }

    [Fact]
    public async Task An_omitted_date_keeps_the_stored_one_and_its_status()
    {
        using var ledger = new Ledger();
        var id = ledger.Add(TransactionStatus.Overdue, 40m);

        Assert.Equal(TransactionStatus.Overdue, (await ledger.Transactions(ledger.Db).Update(id, Request(ledger, TransactionStatus.Scheduled)))!.Status);
    }

    [Fact]
    public async Task A_status_changed_between_load_and_save_is_a_conflict_on_update_and_delete()
    {
        using var ledger = new Ledger();
        var id = ledger.Add(TransactionStatus.Scheduled, 40m);
        await using var stale = TestContextFactory.Reopen(ledger.Db);
        _ = stale.Transactions.Single(t => t.TransactionId == id); // tracked: the service's own load returns this copy
        ledger.SetStatus(id, TransactionStatus.New);

        var service = ledger.Transactions(stale);
        await Assert.ThrowsAsync<DomainConflictException>(() => service.Update(id, Request(ledger, TransactionStatus.Scheduled, Today.AddDays(9))));
        await Assert.ThrowsAsync<DomainConflictException>(() => service.Delete(id));

        await using var db = TestContextFactory.Reopen(ledger.Db);
        Assert.Equal((TransactionStatus.New, Today.AddDays(-1)), (db.Transactions.Single(t => t.TransactionId == id).Status, db.Transactions.Single(t => t.TransactionId == id).TimeStamp));
    }
}
