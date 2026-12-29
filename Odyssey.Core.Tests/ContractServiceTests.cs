using Microsoft.Extensions.Time.Testing;
using Odyssey.Core;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Odyssey.Dtos;
using Microsoft.Extensions.Options;
using Odyssey.Context;
using Odyssey.Dtos.Finance;
using Odyssey.Testing.Logging;
using Xunit;
using DtoContractType = Odyssey.Dtos.Finance.ContractType;
// Both halves of the aligned pair are in scope (Odyssey.Context for the seed, Odyssey.Dtos.Finance for
// the request), so the wire one is named explicitly.
using ContractPartyRole = Odyssey.Dtos.Finance.ContractPartyRole;
using Odyssey.Core.Finance;
using Context = Odyssey.Context;

namespace Odyssey.Core.Tests;

/// <summary>
/// Unit coverage for the derived-status ordering and the XOR / target-existence / duplicate party
/// branches that <c>ContractsApiTests</c> only reaches over HTTP (issue #240 H2).
/// </summary>
public class ContractServiceTests
{
    // Fixed UTC "today" so DeriveStatus is deterministic.
    private static readonly DateTime FixedToday = new(2026, 6, 15, 0, 0, 0, DateTimeKind.Utc);

    // One journal per test backs both the seeded contact and the
    // IContactLookup the service resolves through (xUnit creates a fresh test-class instance per test).
    private readonly OdysseyContext journal = TestContextFactory.CreateJournal();

    /// <summary>
    /// The contract caps are settings rows (issue #421), so the service takes a settings lookup.
    /// </summary>
    private ContractService CreateService(
        OdysseyContext context, ISystemSettingsLookup? caps = null, ILogger<ContractService>? logger = null) =>
        new(context, TestContextFactory.ContactLookup(journal), new FakeTimeProvider(FixedToday),
            logger ?? NullLogger<ContractService>.Instance);

    private ContractPartyService Parties(
        OdysseyContext context, ISystemSettingsLookup? caps = null, ILogger<ContractService>? logger = null) =>
        new(context, TestContextFactory.ContactLookup(journal), new FakeTimeProvider(FixedToday),
            caps ?? new StubFinanceCaps(), (logger is null ? NullLogger<ContractPartyService>.Instance : new ForwardingLogger<ContractPartyService>(logger)));

    private ContractFileService Files(
        OdysseyContext context, ISystemSettingsLookup? caps = null, ILogger<ContractService>? logger = null) =>
        new(context, TestContextFactory.ContactLookup(journal), new FakeTimeProvider(FixedToday),
            caps ?? new StubFinanceCaps());

    private ContractSummaryService Summaries(
        OdysseyContext context, ISystemSettingsLookup? caps = null, ILogger<ContractService>? logger = null) =>
        new(context, new FakeTimeProvider(FixedToday), caps ?? new StubFinanceCaps());

    /// <summary>The acting user every party write is attributed to in its log line (issue #121 §7.7).</summary>
    private const string TestUserId = "test-user";

    /// <summary>Shipped cap values; literals because this project cannot reference the key catalogue.</summary>
    private sealed class StubFinanceCaps : ISystemSettingsLookup
    {
        public FinanceRequestCaps Caps { get; set; } = new(25, 50, 500, 1000);


        public Task<FinanceRequestCaps> GetRequestCapsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Caps);

        /// <summary>The summary windows: a 45-day ending window, a 45-day charge window, six rows.</summary>
        public ContractSummarySettings ContractSummary { get; set; } = new(45, 45, 6);

        public Task<ContractSummarySettings> GetContractSummarySettingsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(ContractSummary);
    }

    // SIGNED by default (issue #145): the signature layer sits ABOVE the date chain, so an unsigned
    // contract derives as Draft/Ready whatever its dates say. Everything these two builders feed is a
    // test of the DATE chain, so the fixture has to clear that layer first. The signature layer has
    // its own file, ContractSignatureTests.
    private static readonly DateTime SignedOn = FixedToday.AddDays(-200);

    private static NewContract NewContract(DateTime start, DateTime? end = null) => new()
    {
        Name = "Agreement",
        Type = DtoContractType.Service,
        StartDate = start,
        EndDate = end,
        Ready = SignedOn.AddDays(-1),
        Signed = SignedOn,
    };

    private static NewContract OneOffContract(DateTime completion) => new()
    {
        Name = "One-off agreement",
        Type = DtoContractType.Service,
        CompletionDate = completion,
        Ready = SignedOn.AddDays(-1),
        Signed = SignedOn,
    };

    // ── Who added the contract ───────────────────────────────────────────────────

    [Fact]
    public async Task Create_StampsTheActingUserAsTheAuthor()
    {
        await using var context = TestContextFactory.Create();
        var service = CreateService(context);

        var created = await service.Create(NewContract(FixedToday), userId: "author-user-id");

        Assert.Equal("author-user-id", await service.CreatedByUserIdOf(created.ContractId));
        Assert.Equal("author-user-id", context.Contracts.Single().CreatedByUserId);
    }

    /// <summary>
    /// A blank id is no author, stored as NULL — never as an empty string, which the foreign key would
    /// refuse on a real engine and the read path would resolve to "Unknown user".
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Create_WithNoActingUser_RecordsNoAuthor(string? userId)
    {
        await using var context = TestContextFactory.Create();
        var service = CreateService(context);

        var created = await service.Create(NewContract(FixedToday), userId);

        Assert.Null(await service.CreatedByUserIdOf(created.ContractId));
    }

    [Fact]
    public async Task CreatedByUserIdOf_AnUnknownContract_IsNull()
    {
        await using var context = TestContextFactory.Create();

        Assert.Null(await CreateService(context).CreatedByUserIdOf(Guid.NewGuid()));
    }

    // ── Derived status ordering & boundaries (§6) ───────────────────────────────

    [Fact]
    public async Task Create_StartInPast_NoEnd_IsActive()
    {
        await using var context = TestContextFactory.Create();
        var service = CreateService(context);

        var created = await service.Create(NewContract(FixedToday.AddDays(-10)), userId: null);

        Assert.Equal(ContractStatus.Active, created.Status);
    }

    [Fact]
    public async Task Create_StartEqualsToday_IsActive_NotUpcoming()
    {
        await using var context = TestContextFactory.Create();
        var service = CreateService(context);

        // Boundary: startDate.Date > today is false when start == today.
        var created = await service.Create(NewContract(FixedToday), userId: null);

        Assert.Equal(ContractStatus.Active, created.Status);
    }

    [Fact]
    public async Task Create_StartTomorrow_IsUpcoming()
    {
        await using var context = TestContextFactory.Create();
        var service = CreateService(context);

        var created = await service.Create(NewContract(FixedToday.AddDays(1)), userId: null);

        Assert.Equal(ContractStatus.Upcoming, created.Status);
    }

    [Fact]
    public async Task Create_EndEqualsToday_IsActive_NotExpired()
    {
        await using var context = TestContextFactory.Create();
        var service = CreateService(context);

        // Boundary: endDate.Date < today is false when end == today.
        var created = await service.Create(NewContract(FixedToday.AddDays(-10), FixedToday), userId: null);

        Assert.Equal(ContractStatus.Active, created.Status);
    }

    [Fact]
    public async Task Create_EndYesterday_IsExpired()
    {
        await using var context = TestContextFactory.Create();
        var service = CreateService(context);

        var created = await service.Create(NewContract(FixedToday.AddDays(-100), FixedToday.AddDays(-1)), userId: null);

        Assert.Equal(ContractStatus.Expired, created.Status);
    }

    // ── One-off (completion date) contracts ─────────────────────────────────────

    [Fact]
    public async Task Create_TermStartOmitted_IsActive()
    {
        await using var context = TestContextFactory.Create();
        var service = CreateService(context);

        // A term contract may be open-started (no start date) — that is Active, not Upcoming.
        var created = await service.Create(
            new NewContract
            {
                Name = "Open",
                Type = DtoContractType.Service,
                // Signed, so the date chain is what decides — see the note on NewContract above.
                Ready = SignedOn.AddDays(-1),
                Signed = SignedOn,
            },
            userId: null);

        Assert.Null(created.StartDate);
        Assert.Equal(ContractStatus.Active, created.Status);
    }

    [Fact]
    public async Task Create_OneOff_ClearsTermDates_AndPersistsCompletion()
    {
        await using var context = TestContextFactory.Create();
        var service = CreateService(context);

        // Even if a caller sends stray term dates, a one-off (completion set) clears them.
        var request = OneOffContract(FixedToday.AddDays(-5));
        request.StartDate = FixedToday.AddDays(-30);
        request.EndDate = FixedToday.AddDays(30);

        var created = await service.Create(request, userId: null);

        Assert.Null(created.StartDate);
        Assert.Null(created.EndDate);
        Assert.Equal(FixedToday.AddDays(-5), created.CompletionDate);
    }

    [Fact]
    public async Task Create_OneOff_CompletionInPast_IsActive()
    {
        await using var context = TestContextFactory.Create();
        var service = CreateService(context);

        var created = await service.Create(OneOffContract(FixedToday.AddDays(-1)), userId: null);

        Assert.Equal(ContractStatus.Active, created.Status);
    }

    [Fact]
    public async Task Create_OneOff_CompletionInFuture_IsUpcoming()
    {
        await using var context = TestContextFactory.Create();
        var service = CreateService(context);

        var created = await service.Create(OneOffContract(FixedToday.AddDays(1)), userId: null);

        Assert.Equal(ContractStatus.Upcoming, created.Status);
    }

    [Fact]
    public async Task Update_Archived_OverridesDateDerivedStatus()
    {
        await using var context = TestContextFactory.Create();
        var service = CreateService(context);

        // Archiving requires an ended term, so the contract that gets archived is a lapsed one — and
        // the point of the test survives: Archived outranks the status the dates would derive.
        var created = await service.Create(NewContract(FixedToday.AddDays(-100), FixedToday.AddDays(-1)), userId: null);
        Assert.Equal(ContractStatus.Expired, created.Status);

        var archived = await service.Update(created.ContractId, new UpdateContract
        {
            Name = created.Name,
            Type = created.Type,
            StartDate = created.StartDate,
            EndDate = created.EndDate,
            IsArchived = true,
            // Carried forward (issue #145): PUT is a full replacement, so omitting these clears both
            // stamps and flips the contract to Draft.
            Ready = created.Ready,
            Signed = created.Signed,
        }, userId: null);

        Assert.Equal(ContractStatus.Archived, archived!.Status);
    }

    [Fact]
    public async Task Update_Archive_RequiresAnEndedContract()
    {
        await using var context = TestContextFactory.Create();
        var service = CreateService(context);
        var created = await service.Create(NewContract(FixedToday.AddDays(-10), FixedToday.AddDays(10)), userId: null);

        UpdateContract Request(DateTime? end, DateTime? completion = null) => new()
        {
            Name = created.Name,
            Type = created.Type,
            StartDate = completion is null ? created.StartDate : null,
            EndDate = end,
            CompletionDate = completion,
            IsArchived = true,
            // Kept SIGNED on purpose: issue #145 widened EnsureArchivable so an UNSIGNED contract is
            // archivable whatever its dates. Clearing these would make the two refusals below
            // unreachable and the test vacuous. The widened branch has its own test.
            Ready = created.Ready,
            Signed = created.Signed,
        };

        // Running: refused — the lifecycle is ordered, so Archived implies ended.
        await Assert.ThrowsAsync<DomainValidationException>(() => service.Update(created.ContractId, Request(FixedToday.AddDays(10)), userId: null));

        // Today is not "ended" either: DeriveStatus calls a term Expired only once end < today.
        await Assert.ThrowsAsync<DomainValidationException>(() => service.Update(created.ContractId, Request(FixedToday), userId: null));

        // One PUT may end and archive together — the check reads the request's dates.
        var archived = await service.Update(created.ContractId, Request(FixedToday.AddDays(-1)), userId: null);
        Assert.NotNull(archived!.Archived);
        Assert.Equal(ContractStatus.Archived, archived.Status);
    }

    [Fact]
    public async Task Update_Archive_AcceptsASettledOneOff()
    {
        await using var context = TestContextFactory.Create();
        var service = CreateService(context);

        // A delivered one-off is over, but its derived status is Active, not Expired — it is a settled
        // record rather than a lapsed term. The gate has to accept it, which is why it checks the
        // dates rather than comparing against ContractStatus.Expired.
        var created = await service.Create(OneOffContract(FixedToday), userId: null);
        Assert.Equal(ContractStatus.Active, created.Status);

        var archived = await service.Update(created.ContractId, new UpdateContract
        {
            Name = created.Name,
            Type = created.Type,
            CompletionDate = FixedToday,
            IsArchived = true,
            // Carried forward (issue #145): PUT is a full replacement, so omitting these clears both
            // stamps and flips the contract to Draft.
            Ready = created.Ready,
            Signed = created.Signed,
        }, userId: null);

        Assert.NotNull(archived!.Archived);
    }

    [Fact]
    public async Task Update_ArchivedContract_StaysEditableAndRestorable()
    {
        await using var context = TestContextFactory.Create();
        var service = CreateService(context);
        var created = await service.Create(NewContract(FixedToday.AddDays(-100), FixedToday.AddDays(-1)), userId: null);
        await service.Update(created.ContractId, new UpdateContract
        {
            Name = created.Name,
            Type = created.Type,
            StartDate = created.StartDate,
            EndDate = created.EndDate,
            IsArchived = true,
            Ready = created.Ready,
            Signed = created.Signed,
        }, userId: null);

        // Only the TRANSITION into archived is gated. Re-saving an already-archived row must not
        // re-validate, or a row archived before this rule existed could never be edited or restored.
        UpdateContract Running(bool isArchived) => new()
        {
            Name = created.Name,
            Type = created.Type,
            StartDate = FixedToday.AddDays(-10),
            EndDate = FixedToday.AddDays(10),
            IsArchived = isArchived,
            Ready = created.Ready,
            Signed = created.Signed,
        };

        Assert.NotNull((await service.Update(created.ContractId, Running(isArchived: true), userId: null))!.Archived);
        Assert.Null((await service.Update(created.ContractId, Running(isArchived: false), userId: null))!.Archived);
    }

    // ── One-off / term update transitions & boundaries ──────────────────────────

    [Fact]
    public async Task Update_TermToOneOff_ClearsTermDates_AndSetsCompletion()
    {
        await using var context = TestContextFactory.Create();
        var service = CreateService(context);

        var created = await service.Create(NewContract(FixedToday.AddDays(-10), FixedToday.AddDays(10)), userId: null);
        Assert.NotNull(created.StartDate);

        var updated = await service.Update(created.ContractId, new UpdateContract
        {
            Name = created.Name,
            Type = created.Type,
            CompletionDate = FixedToday.AddDays(-2),
            Ready = created.Ready,
            Signed = created.Signed,
        }, userId: null);

        Assert.NotNull(updated);
        Assert.Null(updated!.StartDate);
        Assert.Null(updated.EndDate);
        Assert.Equal(FixedToday.AddDays(-2), updated.CompletionDate);
        Assert.Equal(ContractStatus.Active, updated.Status);
    }

    [Fact]
    public async Task Update_OneOffToTerm_ClearsCompletion()
    {
        await using var context = TestContextFactory.Create();
        var service = CreateService(context);

        var created = await service.Create(OneOffContract(FixedToday.AddDays(-2)), userId: null);
        Assert.NotNull(created.CompletionDate);

        var updated = await service.Update(created.ContractId, new UpdateContract
        {
            Name = created.Name,
            Type = created.Type,
            StartDate = FixedToday.AddDays(-5),
            EndDate = FixedToday.AddDays(5),
            Ready = created.Ready,
            Signed = created.Signed,
        }, userId: null);

        Assert.NotNull(updated);
        Assert.Null(updated!.CompletionDate);
        Assert.Equal(FixedToday.AddDays(-5), updated.StartDate);
        Assert.Equal(FixedToday.AddDays(5), updated.EndDate);
        Assert.Equal(ContractStatus.Active, updated.Status);
    }

    [Fact]
    public async Task Create_OneOff_CompletionEqualsToday_IsActive_NotUpcoming()
    {
        await using var context = TestContextFactory.Create();
        var service = CreateService(context);

        // Boundary: completion.Date > today is false when completion == today (mirrors the term boundaries).
        var created = await service.Create(OneOffContract(FixedToday), userId: null);

        Assert.Equal(ContractStatus.Active, created.Status);
    }

    [Fact]
    public async Task Create_TermEndOnly_StartOmitted_IsAllowed_AndDerivesFromEnd()
    {
        await using var context = TestContextFactory.Create();
        var service = CreateService(context);

        // A term may be open-started: an end with no start is valid (the end≥start check only applies
        // when both are present) and derives its status from the end date alone.
        var created = await service.Create(new NewContract
        {
            Name = "Open-started",
            Type = DtoContractType.Service,
            EndDate = FixedToday.AddDays(-1),
            // Signed, so the date chain is what decides — see the note on NewContract above.
            Ready = SignedOn.AddDays(-1),
            Signed = SignedOn,
        }, userId: null);

        Assert.Null(created.StartDate);
        Assert.Equal(FixedToday.AddDays(-1), created.EndDate);
        Assert.Equal(ContractStatus.Expired, created.Status);
    }

    [Fact]
    public async Task GetSummary_CountsOneOffByDerivedStatus()
    {
        await using var context = TestContextFactory.Create();
        var service = CreateService(context);

        await service.Create(OneOffContract(FixedToday.AddDays(5)), userId: null); // Upcoming
        await service.Create(NewContract(FixedToday.AddDays(-3)), userId: null);   // Active term

        var summary = await Summaries(context).GetSummary(baseCurrency: null);

        Assert.Equal(1, summary.CountsByStatus.Upcoming);
        Assert.Equal(1, summary.CountsByStatus.Active);
    }

    [Fact]
    public async Task SearchFor_CarriesCompletionDate_ForOneOff()
    {
        await using var context = TestContextFactory.Create();
        var service = CreateService(context);

        await service.Create(OneOffContract(FixedToday.AddDays(3)), userId: null);

        var items = (await service.ListAsync(new ContractsQueryParams())).Items;

        var item = Assert.Single(items);
        Assert.Equal(FixedToday.AddDays(3), item.CompletionDate);
        Assert.Null(item.StartDate);
    }

    // ── XOR party invariant: setCount 0/1/2 ─────────────────────────────────────

    [Fact]
    public async Task AddParty_ZeroTargets_Throws()
    {
        await using var context = TestContextFactory.Create();
        var service = CreateService(context);
        var contract = await service.Create(NewContract(FixedToday), userId: null);

        await Assert.ThrowsAsync<DomainValidationException>(() =>
            Parties(context).AddParty(contract.ContractId, new ContractPartyRequest(), TestUserId));
    }

    [Fact]
    public async Task AddParty_TwoTargets_Throws()
    {
        await using var context = TestContextFactory.Create();
        var service = CreateService(context);
        var (accountId, contactId) = await SeedTargets(context);
        var contract = await service.Create(NewContract(FixedToday), userId: null);

        await Assert.ThrowsAsync<DomainValidationException>(() =>
            Parties(context).AddParty(contract.ContractId,
                new ContractPartyRequest { AccountId = accountId, ContactId = contactId }, TestUserId));
    }

    [Fact]
    public async Task AddParty_ExactlyOneTarget_Succeeds()
    {
        await using var context = TestContextFactory.Create();
        var service = CreateService(context);
        var (accountId, _) = await SeedTargets(context);
        var contract = await service.Create(NewContract(FixedToday), userId: null);

        var party = await Parties(context).AddParty(contract.ContractId,
            new ContractPartyRequest { AccountId = accountId, Role = ContractPartyRole.Seller }, TestUserId);

        Assert.NotNull(party);
        Assert.Equal(ContractPartyKind.Account, party!.Kind);
        Assert.Equal(accountId, party.Account!.AccountId);
    }

    // ── Target existence & duplicate branches ───────────────────────────────────

    [Fact]
    public async Task AddParty_UnknownAccount_ThrowsNotFound()
    {
        await using var context = TestContextFactory.Create();
        var service = CreateService(context);
        var contract = await service.Create(NewContract(FixedToday), userId: null);

        await Assert.ThrowsAsync<DomainNotFoundException>(() =>
            Parties(context).AddParty(contract.ContractId, new ContractPartyRequest { AccountId = Guid.NewGuid(), Role = ContractPartyRole.Seller }, TestUserId));
    }

    [Fact]
    public async Task AddParty_UnknownContact_ThrowsNotFound()
    {
        await using var context = TestContextFactory.Create();
        var service = CreateService(context);
        var contract = await service.Create(NewContract(FixedToday), userId: null);

        await Assert.ThrowsAsync<DomainNotFoundException>(() =>
            Parties(context).AddParty(contract.ContractId, new ContractPartyRequest { ContactId = Guid.NewGuid(), Role = ContractPartyRole.Seller }, TestUserId));
    }

    [Fact]
    public async Task AddParty_DuplicateTarget_ThrowsConflict()
    {
        await using var context = TestContextFactory.Create();
        var service = CreateService(context);
        var (accountId, _) = await SeedTargets(context);
        var contract = await service.Create(NewContract(FixedToday), userId: null);

        await Parties(context).AddParty(contract.ContractId, new ContractPartyRequest { AccountId = accountId, Role = ContractPartyRole.Seller }, TestUserId);

        await Assert.ThrowsAsync<DomainConflictException>(() =>
            Parties(context).AddParty(contract.ContractId, new ContractPartyRequest { AccountId = accountId, Role = ContractPartyRole.Seller }, TestUserId));
    }

    /// <summary>
    /// <b>Archiving does not lock a contract.</b> Parties are added and changed on an archived
    /// contract exactly as on a live one — archival hides it from the default list, it does not
    /// freeze it, and recording who the agreement was with is as valid after it ended as before.
    /// </summary>
    [Fact]
    public async Task AddParty_OnArchivedContract_Succeeds()
    {
        await using var context = TestContextFactory.Create();
        var service = CreateService(context);
        var (accountId, _) = await SeedTargets(context);
        var contract = await service.Create(NewContract(FixedToday.AddDays(-100), FixedToday.AddDays(-1)), userId: null);
        await service.Update(contract.ContractId, new UpdateContract
        {
            Name = contract.Name,
            Type = contract.Type,
            StartDate = contract.StartDate,
            EndDate = contract.EndDate,
            IsArchived = true,
            Ready = contract.Ready,
            Signed = contract.Signed,
        }, userId: null);

        var party = await Parties(context).AddParty(
            contract.ContractId, new ContractPartyRequest { AccountId = accountId, Role = ContractPartyRole.Seller }, TestUserId);

        Assert.NotNull(party);
        Assert.Equal(accountId, party.Account?.AccountId);
        Assert.NotNull((await service.Get(contract.ContractId))!.Archived);
    }

    private async Task<(Guid AccountId, Guid ContactId)> SeedTargets(OdysseyContext context)
    {
        var account = new Account
        {
            Name = "Salary account",
            Description = "Primary",
            Opened = DateTime.UtcNow,
            AccountType = Context.AccountType.CheckingAccount,
            CurrencyCode = "USD",
        };
        context.Accounts.Add(account);

        var contact = new Contact
        {
            ExternalUid = $"urn:uuid:{Guid.NewGuid()}",
            NormalizedName = "acme corp",
            Type = ContactType.Organization,
            OrganizationDetails = new() { LegalName = "Acme Corp" },
        };
        journal.Contacts.Add(contact);
        await journal.SaveChangesAsync();
        await context.SaveChangesAsync();

        return (account.AccountId, contact.ContactId);
    }

    // ── Party write logging (issue #121 §7.7, AC 18) ────────────────────────────

    /// <summary>
    /// AC 18 — every party write emits exactly ONE line carrying the contract id, the party id, the
    /// target id, the role before and after, and the acting user. The PUT that omits <c>role</c> and
    /// thereby RESETS it is the case the line exists for: without it an accidental
    /// employment-relationship downgrade would leave no trace anywhere.
    /// </summary>
    [Fact]
    public async Task PartyWrites_EachEmitExactlyOneLine_NamingTheRoleBeforeAndAfter()
    {
        await using var context = TestContextFactory.Create();
        var log = new RecordingLogger<ContractService>();
        var service = CreateService(context, logger: log);
        var (accountId, _) = await SeedTargets(context);
        var contract = await service.Create(NewContract(FixedToday), userId: null);
        // Creating a SIGNED contract emits the two signature-transition lines (issue #145 §7.7);
        // clear them so what follows measures the PARTY lines alone.
        log.Clear();

        var party = await Parties(context, logger: log).AddParty(contract.ContractId,
            new ContractPartyRequest { AccountId = accountId, Role = ContractPartyRole.Buyer }, TestUserId);

        var added = Assert.Single(log.Messages);
        Assert.Contains(contract.ContractId.ToString(), added);
        Assert.Contains(party!.ContractPartyId.ToString(), added);
        Assert.Contains(accountId.ToString(), added);
        Assert.Contains(TestUserId, added);
        // An ADD has no role before it, and must not borrow one to say so: substituting Other would
        // assert a role the party never held (issue #157 §8.3).
        Assert.Contains("(none) -> Buyer", added);
        Assert.DoesNotContain("Unspecified", added);

        log.Clear();

        // A full replacement changing the role: Buyer -> Seller, visible in the line.
        await Parties(context, logger: log).UpdateParty(contract.ContractId, party.ContractPartyId,
            new ContractPartyRequest { AccountId = accountId, Role = ContractPartyRole.Seller }, TestUserId);

        var updated = Assert.Single(log.Messages);
        Assert.Contains("Buyer -> Seller", updated);
        Assert.Contains(party.ContractPartyId.ToString(), updated);

        log.Clear();

        await Parties(context, logger: log).DeleteParty(contract.ContractId, party.ContractPartyId, TestUserId);

        var detached = Assert.Single(log.Messages);
        Assert.Contains("detached", detached);
        Assert.Contains(party.ContractPartyId.ToString(), detached);
        Assert.Contains(TestUserId, detached);

        // A detach has NO role after it, and the "(none)" slot says exactly that — the same word the
        // add's "before" slot uses, since both describe a role that does not exist rather than one
        // nobody stated.
        Assert.Contains("-> (none)", detached);
        Assert.DoesNotContain("Unspecified", detached);
    }

    /// <summary>
    /// A refused write logs NOTHING: the line records what happened to the row, and a rejection
    /// changed no row. A line emitted before the save would make the trail claim a role change that
    /// the 409 prevented.
    /// </summary>
    [Fact]
    public async Task RefusedPartyWrite_LogsNothing()
    {
        await using var context = TestContextFactory.Create();
        var log = new RecordingLogger<ContractService>();
        var service = CreateService(context, logger: log);
        var (accountId, _) = await SeedTargets(context);
        var contract = await service.Create(NewContract(FixedToday), userId: null);

        await Parties(context, logger: log).AddParty(contract.ContractId,
            new ContractPartyRequest { AccountId = accountId, Role = ContractPartyRole.Seller }, TestUserId);
        log.Clear();

        await Assert.ThrowsAsync<DomainConflictException>(() =>
            Parties(context, logger: log).AddParty(contract.ContractId,
                new ContractPartyRequest { AccountId = accountId, Role = ContractPartyRole.Seller }, TestUserId));

        Assert.Empty(log.Messages);
    }

    // ── Roles and terms (issue #121 §8) ─────────────────────────────────────────

    /// <summary>
    /// The duplicate pre-check is widened to <i>(contract, target, role)</i>. This is the ONLY
    /// implementation the EF InMemory tiers see — that provider enforces no indexes — so the rule's
    /// fast-tier coverage lives here; the real index is proved in <c>Odyssey.IntegrationTests</c>.
    /// </summary>
    [Fact]
    public async Task AddParty_SameTargetDifferentRoles_IsNotADuplicate()
    {
        await using var context = TestContextFactory.Create();
        var service = CreateService(context);
        var (accountId, _) = await SeedTargets(context);
        var contract = await service.Create(NewContract(FixedToday), userId: null);

        await Parties(context).AddParty(contract.ContractId,
            new ContractPartyRequest { AccountId = accountId, Role = ContractPartyRole.Buyer }, TestUserId);
        var second = await Parties(context).AddParty(contract.ContractId,
            new ContractPartyRequest { AccountId = accountId, Role = ContractPartyRole.Seller }, TestUserId);

        Assert.Equal(ContractPartyRole.Seller, second!.Role);
        await Assert.ThrowsAsync<DomainConflictException>(() =>
            Parties(context).AddParty(contract.ContractId,
                new ContractPartyRequest { AccountId = accountId, Role = ContractPartyRole.Buyer }, TestUserId));
    }

    /// <summary>
    /// A client-supplied date arrives with <c>Unspecified</c> or <c>Local</c> kind; every service that
    /// writes one funnels through <c>DateTimeNormalization</c>, so the stored term is UTC.
    /// </summary>
    [Fact]
    public async Task AddParty_NormalizesTermDatesToUtc()
    {
        await using var context = TestContextFactory.Create();
        var service = CreateService(context);
        var (accountId, _) = await SeedTargets(context);
        var contract = await service.Create(NewContract(FixedToday), userId: null);

        var party = await Parties(context).AddParty(contract.ContractId, new ContractPartyRequest
        {
            AccountId = accountId,
            Role = ContractPartyRole.Seller,
            FromDate = new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Unspecified),
        }, TestUserId);

        Assert.Equal(DateTimeKind.Utc, party!.FromDate!.Value.Kind);
    }

    /// <summary>
    /// Editing the contract's own <c>StartDate</c> later neither re-validates nor re-dates its
    /// parties: a party's term is the party's own fact, checked at party-write time only. This mirrors
    /// insurance, where a renewal never re-dates a party.
    /// </summary>
    [Fact]
    public async Task MovingTheContractStartLater_LeavesExistingPartyTermsAlone()
    {
        await using var context = TestContextFactory.Create();
        var service = CreateService(context);
        var (accountId, _) = await SeedTargets(context);
        var contract = await service.Create(NewContract(FixedToday.AddDays(-60)), userId: null);

        var from = FixedToday.AddDays(-50);
        var party = await Parties(context).AddParty(contract.ContractId,
            new ContractPartyRequest { AccountId = accountId, Role = ContractPartyRole.Seller, FromDate = from }, TestUserId);

        await service.Update(contract.ContractId, new UpdateContract
        {
            Name = contract.Name,
            Type = contract.Type,
            StartDate = FixedToday.AddDays(-10),
            Ready = contract.Ready,
            Signed = contract.Signed,
        }, userId: null);

        var reloaded = await service.Get(contract.ContractId);
        var stored = Assert.Single(reloaded!.Parties);
        Assert.Equal(party!.ContractPartyId, stored.ContractPartyId);
        Assert.Equal(from.Date, stored.FromDate!.Value.Date);
    }

    // ── Reference number (issue #181) ────────────────────────────────────────

    /// <summary>
    /// The trim and blank-to-null normalisation, exercised separately on EACH write path (AC 6) —
    /// the service is also reachable by non-HTTP callers, so it cannot lean on model validation.
    /// </summary>
    [Theory]
    [InlineData("  REF-1  ", "REF-1")]
    [InlineData("REF 1 / 2", "REF 1 / 2")]
    [InlineData("   ", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public async Task Reference_number_is_normalised_on_create_and_on_update(string? submitted, string? expected)
    {
        await using var context = TestContextFactory.Create();
        var service = CreateService(context);

        var created = await service.Create(new NewContract
        {
            Name = "Lease",
            Type = DtoContractType.Rental,
            ReferenceNumber = submitted,
        }, TestUserId);
        Assert.Equal(expected, created.ReferenceNumber);

        await service.Update(created.ContractId, new UpdateContract
        {
            Name = "Lease",
            Type = DtoContractType.Rental,
            ReferenceNumber = "OTHER",
        }, TestUserId);

        var updated = await service.Update(created.ContractId, new UpdateContract
        {
            Name = "Lease",
            Type = DtoContractType.Rental,
            ReferenceNumber = submitted,
        }, TestUserId);
        Assert.Equal(expected, updated!.ReferenceNumber);
        Assert.Equal(expected, (await context.Contracts.FindAsync(created.ContractId))!.ReferenceNumber);
    }

    /// <summary>Neither write path writes the value into a log line (AC 20).</summary>
    [Fact]
    public async Task Reference_number_never_reaches_a_log_line()
    {
        const string Probe = "LOGPROBE-5508217";
        await using var context = TestContextFactory.Create();
        var logger = new RecordingLogger<ContractService>();
        var service = CreateService(context, logger: logger);

        var created = await service.Create(new NewContract
        {
            Name = "Lease",
            Type = DtoContractType.Rental,
            ReferenceNumber = Probe,
            Ready = FixedToday.AddDays(-2),
            Signed = FixedToday.AddDays(-1),
        }, TestUserId);
        await service.Update(created.ContractId, new UpdateContract
        {
            Name = "Lease",
            Type = DtoContractType.Rental,
            ReferenceNumber = Probe + "-2",
        }, TestUserId);

        // The signature transitions above guarantee the service DID log, so an empty capture cannot
        // pass this vacuously.
        Assert.NotEmpty(logger.Messages);
        Assert.DoesNotContain(logger.Messages, line => line.Contains("LOGPROBE", StringComparison.Ordinal));
    }

    // ── The creation time ────────────────────────────────────────────────────────

    private static UpdateContract Rename(DateTime? createdAt) =>
        new() { Name = "Renamed", Type = DtoContractType.Service, CreatedAtUtc = createdAt };

    [Fact]
    public async Task Update_MovesTheCreationTime_AsUtc_AndLogsBothValues()
    {
        await using var context = TestContextFactory.Create();
        var log = new RecordingLogger<ContractService>();
        var service = CreateService(context, logger: log);
        var created = await service.Create(NewContract(FixedToday), userId: null);
        log.Clear();

        var moved = new DateTime(2024, 1, 15, 9, 30, 0, DateTimeKind.Unspecified);
        // Signature stamps are cleared by this body, so only the creation-time line is read back.
        var updated = await service.Update(created.ContractId, Rename(moved), TestUserId);

        Assert.Equal(moved, updated!.CreatedAtUtc);
        Assert.Equal(DateTimeKind.Utc, updated.CreatedAtUtc.Kind);
        var line = Assert.Single(log.Messages, m => m.Contains("creation time", StringComparison.Ordinal));
        Assert.Contains(created.ContractId.ToString(), line);
        Assert.Contains($"{created.CreatedAtUtc:O} -> 2024-01-15T09:30:00.0000000Z", line);
        Assert.Contains(TestUserId, line);
    }

    /// <summary>Every other field is replaced; this one is kept, or an Archive or Pause write would reset it.</summary>
    [Fact]
    public async Task Update_WithoutACreationTime_KeepsTheStoredOne_AndLogsNothingAboutIt()
    {
        await using var context = TestContextFactory.Create();
        var log = new RecordingLogger<ContractService>();
        var service = CreateService(context, logger: log);
        var created = await service.Create(NewContract(FixedToday), userId: null);

        var updated = await service.Update(created.ContractId, Rename(null), TestUserId);

        Assert.Equal(created.CreatedAtUtc, updated!.CreatedAtUtc);
        Assert.DoesNotContain(log.Messages, m => m.Contains("creation time", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(60, true)]
    [InlineData(61, false)]
    public async Task Update_AllowsACreationTime_UpToAMinuteAhead(int secondsAhead, bool allowed)
    {
        await using var context = TestContextFactory.Create();
        var service = CreateService(context);
        var created = await service.Create(NewContract(FixedToday), userId: null);
        var request = Rename(created.CreatedAtUtc.AddSeconds(secondsAhead));

        if (allowed)
        {
            Assert.Equal(request.CreatedAtUtc, (await service.Update(created.ContractId, request, TestUserId))!.CreatedAtUtc);
            return;
        }

        var refused = await Assert.ThrowsAsync<DomainValidationException>(
            () => service.Update(created.ContractId, request, TestUserId));
        Assert.Equal("contract_created_in_future", refused.Code);
        Assert.Equal(created.Name, (await service.Get(created.ContractId))!.Name);
    }
}
