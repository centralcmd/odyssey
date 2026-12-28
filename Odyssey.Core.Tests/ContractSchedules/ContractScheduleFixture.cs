using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Odyssey.Context;
using Odyssey.Core.Finance;
using Odyssey.Core.Finance.ContractSchedules;
using Odyssey.Dtos.Finance;
using ContractPartyRole = Odyssey.Context.ContractPartyRole;
using ContractType = Odyssey.Context.ContractType;
using Interval = Odyssey.Context.Interval;
using TermDirection = Odyssey.Context.TermDirection;
using TermValueUnit = Odyssey.Context.TermValueUnit;

namespace Odyssey.Core.Tests.ContractSchedules;

/// <summary>
/// A signed, open-ended contract on an EUR account, over one InMemory store. Every pass and every service call gets a
/// fresh context, as in the worker and the API. The clock starts on 2027-01-10, mid-morning.
/// </summary>
internal sealed class ContractScheduleFixture : IDisposable
{
    public const string UserId = "user-1";

    public ContractScheduleFixture(Action<Contract>? shape = null)
    {
        var account = new Account { Name = "Checking", AccountType = Odyssey.Context.AccountType.CheckingAccount, Description = "Everyday", CurrencyCode = "EUR", Opened = Clock.GetUtcNow().UtcDateTime.AddYears(-5) };
        Db.Accounts.Add(account);
        var contract = new Contract
        {
            Name = "Flat",
            Type = ContractType.Rental,
            StartDate = Day(2025, 1, 1),
            Ready = Day(2024, 12, 1),
            Signed = Day(2024, 12, 1),
            CreatedAtUtc = Day(2024, 12, 1),
        };
        shape?.Invoke(contract);
        Db.Contracts.Add(contract);
        Db.SaveChanges();
        (AccountId, ContractId) = (account.AccountId, contract.ContractId);
    }

    public FakeTimeProvider Clock { get; } = new(new DateTimeOffset(2027, 1, 10, 9, 30, 0, TimeSpan.Zero));

    /// <summary>For seeding and asserting; never the context a pass runs on.</summary>
    public OdysseyContext Db { get; } = TestContextFactory.Create();

    public Guid AccountId { get; }

    public Guid ContractId { get; }

    public DateOnly Today => DateOnly.FromDateTime(Clock.GetUtcNow().UtcDateTime);

    public static DateTime Day(int year, int month, int day) => new(year, month, day, 0, 0, 0, DateTimeKind.Utc);

    public Guid AddTerm(
        decimal? value = 1000m, string? label = "Rent", DateTime? from = null, DateTime? anchor = null,
        Interval? interval = Interval.Monthly, int count = 1, string? currency = "EUR", DateTime? createdAt = null,
        TermDirection direction = TermDirection.Outgoing, TermValueUnit unit = TermValueUnit.Amount)
    {
        var term = new Term
        {
            TermId = Guid.NewGuid(),
            ContractId = ContractId,
            Label = label,
            LabelKey = TermLabel.Key(label),
            ValueUnit = unit,
            Value = unit == TermValueUnit.Text ? null : value,
            TextValue = unit == TermValueUnit.Text ? "by agreement" : null,
            CurrencyCode = unit == TermValueUnit.Amount ? currency : null,
            Interval = interval,
            IntervalCount = interval is { } i && i.IsPeriodic() ? count : null,
            AnchorDate = anchor,
            EffectiveFrom = from ?? Day(2025, 1, 1),
            Direction = direction,
            CreatedAtUtc = createdAt ?? Day(2024, 12, 1),
        };
        Db.Terms.Add(term);
        Db.SaveChanges();
        return term.TermId;
    }

    public void RemoveTerm(Guid termId)
    {
        Db.Terms.Remove(Db.Terms.Single(t => t.TermId == termId));
        Db.SaveChanges();
    }

    public Guid AddContact(string name, bool archived = false, DateTime? from = null, DateTime? to = null, bool asParty = true)
    {
        var contact = new Contact
        {
            DisplayName = name,
            NormalizedName = name.ToUpperInvariant(),
            ExternalUid = Guid.NewGuid().ToString(),
            Archived = archived ? Day(2026, 1, 1) : null,
        };
        Db.Contacts.Add(contact);
        if (asParty)
        {
            Db.ContractParties.Add(new ContractParty { ContractId = ContractId, ContactId = contact.ContactId, Role = ContractPartyRole.Landlord, FromDate = from, ToDate = to });
        }

        Db.SaveChanges();
        return contact.ContactId;
    }

    public Guid AddSmartTag(string name, bool archived = false)
    {
        var tag = new TransactionTag { Name = name, Archived = archived ? Day(2026, 1, 1) : null };
        Db.TransactionTags.Add(tag);
        Db.ContractSmartTags.Add(new ContractSmartTag { ContractId = ContractId, TransactionTagId = tag.TransactionTagId });
        Db.SaveChanges();
        return tag.TransactionTagId;
    }

    public void AddRate(string from, decimal rate)
    {
        Db.ExchangeRates.Add(new ExchangeRate { FromCurrencyCode = from, ToCurrencyCode = "EUR", Rate = rate, AsOf = Clock.GetUtcNow().UtcDateTime.AddDays(-1) });
        Db.SaveChanges();
    }

    public void Edit(Action<Contract> change) => Change(db => change(db.Contracts.Single(c => c.ContractId == ContractId)));

    public void EditSchedule(Action<ContractTransactionSchedule> change) => Change(db => change(db.ContractTransactionSchedules.Single()));

    public void Change(Action<OdysseyContext> change)
    {
        using var db = Open();
        change(db);
        db.SaveChanges();
    }

    /// <summary>Opts the contract in, or changes the schedule, with the version now stored.</summary>
    public async Task<ExistingContractTransactionSchedule> SaveAsync(bool enabled = true, int aheadDays = 90, Guid? accountId = null)
    {
        await using var db = Open();
        var service = Service(db);
        var version = (await service.GetAsync(ContractId))!.Version;
        return (await service.UpdateAsync(ContractId,
            new UpdateContractTransactionSchedule { Enabled = enabled, AccountId = accountId ?? AccountId, AheadDays = aheadDays, Version = version },
            UserId))!;
    }

    public async Task<ExistingContractTransactionSchedule> MoveBackAsync(DateOnly through)
    {
        await using var db = Open();
        var service = Service(db);
        var version = (await service.GetAsync(ContractId))!.Version;
        return (await service.MoveBackAsync(ContractId, new UpdateGeneratedThrough { GeneratedThrough = through, Version = version }, UserId))!;
    }

    public async Task<ExistingContractTransactionSchedule> ReadAsync()
    {
        await using var db = Open();
        return (await Service(db).GetAsync(ContractId))!;
    }

    public async Task<ContractPassResult> RunAsync()
    {
        await using var db = Open();
        return await new ScheduledTransactionGenerator(db, Planner(db), Clock, NullLogger<ScheduledTransactionGenerator>.Instance).RunAsync(ContractId, default);
    }

    /// <summary>Moves to the next UTC midnight and runs the pass that is due then.</summary>
    public async Task<ContractPassResult> NextDayAsync(int days = 1)
    {
        Clock.SetUtcNow(new DateTimeOffset(Clock.GetUtcNow().UtcDateTime.Date.AddDays(days), TimeSpan.Zero));
        return await RunAsync();
    }

    public List<Transaction> Transactions()
    {
        using var db = Open();
        return [.. db.Transactions.OrderBy(t => t.TimeStamp).ThenBy(t => t.Description)];
    }

    public List<string> Dates(string? label = null) =>
        [.. Transactions().Where(t => label is null || t.Description.EndsWith(label, StringComparison.Ordinal)).Select(t => t.TimeStamp.ToString("yyyy-MM-dd"))];

    public OdysseyContext Open() => TestContextFactory.Reopen(Db);

    public ContractTransactionScheduleService Service(OdysseyContext db) =>
        new(db, Planner(db), Clock, NullLogger<ContractTransactionScheduleService>.Instance);

    private ContractSchedulePlanner Planner(OdysseyContext db) => new(db, new CurrencyConversionService(db, Clock));

    public void Dispose() => Db.Dispose();
}
