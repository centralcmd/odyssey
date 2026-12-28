using System.Net;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Moq;
using MudBlazor;
using Odyssey.ApiClient;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Components;
using Odyssey.Client.Pages.Finance;
using Odyssey.Client.Services;
using Odyssey.Dtos.Finance;
using Xunit;
using Result = Odyssey.ApiClient.ApiResult<Odyssey.Dtos.Finance.ExistingContractTransactionSchedule>;

namespace Odyssey.Client.Tests;

/// <summary>The two schedule dialogs and the contract's delete confirmation (issue #777 §3.2, §3.3, §3.9, §5, §8).</summary>
public sealed class ContractScheduleDialogTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 23, 30, 0, TimeSpan.Zero);
    private static readonly Guid ContractId = Guid.NewGuid();
    private static readonly Guid CheckingId = Guid.NewGuid();
    private static readonly Guid SavingsId = Guid.NewGuid();
    private static readonly Guid ClosedId = Guid.NewGuid();

    private readonly BunitContext ctx = PageTestContext.Create();
    private readonly Mock<IContractsApiClient> client = new();
    private readonly List<UpdateContractTransactionSchedule> saves = [];
    private readonly List<UpdateGeneratedThrough> moves = [];
    private readonly List<ExistingContractTransactionSchedule> applied = [];
    private bool open = true;
    private bool gone;

    static ContractScheduleDialogTests() => BunitContext.DefaultWaitTimeout = TimeSpan.FromSeconds(10);

    public ContractScheduleDialogTests()
    {
        ctx.Services.AddSingleton(client.Object);
        ctx.Services.AddSingleton<TimeProvider>(new FakeTimeProvider(Now));

        var accounts = new Mock<IAccountsApiClient>();
        accounts.Setup(a => a.ListAllAsync(It.IsAny<string?>(), It.IsAny<IReadOnlyCollection<string>?>(), It.IsAny<IReadOnlyCollection<string>?>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<List<ExistingAccount>>.Success(
                [Account(CheckingId, "Everyday Checking"), Account(SavingsId, "Holiday Savings"), Account(ClosedId, "Old Account", closed: true)],
                HttpStatusCode.OK));
        ctx.Services.AddSingleton(accounts.Object);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await ctx.DisposeAsync();

    private static ExistingAccount Account(Guid id, string name, bool closed = false) => new()
    {
        AccountId = id,
        Name = name,
        Description = "",
        CurrencyCode = "USD",
        Opened = Now.UtcDateTime.AddYears(-1),
        Closed = closed ? Now.UtcDateTime.AddDays(-1) : null,
    };

    private static ExistingContractTransactionSchedule Schedule(
        bool enabled = false, Guid? account = null, int days = 90, DateOnly? through = null, string? accountName = null) => new()
        {
            ContractId = ContractId,
            Enabled = enabled,
            Account = account is { } id ? new ContractAccountReference { AccountId = id, Name = accountName ?? "Everyday Checking" } : null,
            AheadDays = days,
            GeneratedThrough = through,
            Version = Guid.NewGuid(),
        };

    private static Result Ok(ExistingContractTransactionSchedule schedule) => Result.Success(schedule, HttpStatusCode.OK);

    private static Result Fails(HttpStatusCode status, string? field = null, string message = "Refused.") =>
        Result.Failure(status, new ApiProblem
        {
            Title = message,
            Status = (int)status,
            Errors = field is null ? new Dictionary<string, string[]>() : new Dictionary<string, string[]> { [field] = [message] },
        });

    private void Reads(params Result[] answers)
    {
        var queue = new Queue<Result>(answers);
        client.Setup(c => c.GetTransactionScheduleAsync(ContractId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => queue.Count > 1 ? queue.Dequeue() : queue.Peek());
    }

    private void Saves(params Result[] answers)
    {
        var queue = new Queue<Result>(answers);
        client.Setup(c => c.UpdateTransactionScheduleAsync(ContractId, It.IsAny<UpdateContractTransactionSchedule>(), It.IsAny<CancellationToken>()))
            .Callback((Guid _, UpdateContractTransactionSchedule body, CancellationToken _) => saves.Add(body))
            .ReturnsAsync(() => queue.Count > 1 ? queue.Dequeue() : queue.Peek());
    }

    private void Moves(params Result[] answers)
    {
        var queue = new Queue<Result>(answers);
        client.Setup(c => c.UpdateGeneratedThroughAsync(ContractId, It.IsAny<UpdateGeneratedThrough>(), It.IsAny<CancellationToken>()))
            .Callback((Guid _, UpdateGeneratedThrough body, CancellationToken _) => moves.Add(body))
            .ReturnsAsync(() => queue.Count > 1 ? queue.Dequeue() : queue.Peek());
    }

    private IRenderedComponent<DialogProvidersHost> RenderSchedule(bool canReadAccounts = true) =>
        ctx.Render<DialogProvidersHost>(p => p.AddChildContent<ContractScheduleDialog>(d => d
            .Add(x => x.ContractId, ContractId)
            .Add(x => x.Open, true)
            .Add(x => x.OpenChanged, value => open = value)
            .Add(x => x.CanReadAccounts, canReadAccounts)
            .Add(x => x.OnApplied, applied.Add)
            .Add(x => x.OnContractGone, () => gone = true)));

    private IRenderedComponent<DialogProvidersHost> RenderAgain() =>
        ctx.Render<DialogProvidersHost>(p => p.AddChildContent<RecreatePaymentsDialog>(d => d
            .Add(x => x.ContractId, ContractId)
            .Add(x => x.ContractName, "Apartment Lease")
            .Add(x => x.Open, true)
            .Add(x => x.OpenChanged, value => open = value)
            .Add(x => x.OnApplied, applied.Add)
            .Add(x => x.OnContractGone, () => gone = true)));

    private static AngleSharp.Dom.IElement Button(IRenderedComponent<DialogProvidersHost> cut, string label) =>
        cut.FindAll(".ods-modal button").Single(b => b.TextContent.Contains(label, StringComparison.Ordinal));

    private static void Set<T>(IRenderedComponent<DialogProvidersHost> cut, EventCallback<T> callback, T value) =>
        cut.InvokeAsync(() => callback.InvokeAsync(value)).GetAwaiter().GetResult();

    private static OdsSwitch Switch(IRenderedComponent<DialogProvidersHost> cut) => cut.FindComponent<OdsSwitch>().Instance;

    private static OdsAccountPicker Picker(IRenderedComponent<DialogProvidersHost> cut) => cut.FindComponent<OdsAccountPicker>().Instance;

    private static OdsNumberField Ahead(IRenderedComponent<DialogProvidersHost> cut) => cut.FindComponent<OdsNumberField>().Instance;

    private static OdsDateField Date(IRenderedComponent<DialogProvidersHost> cut) => cut.FindComponent<OdsDateField>().Instance;

    private static void Ready(IRenderedComponent<DialogProvidersHost> cut) =>
        cut.WaitForAssertion(() => Assert.True(
            cut.FindComponents<OdsSwitch>().Count + cut.FindComponents<OdsDateField>().Count > 0));

    // ── Scheduled transactions ──────────────────────────────────────────────────

    [Fact]
    public async Task While_it_reads_it_says_so_and_cannot_be_saved()
    {
        var pending = new TaskCompletionSource<Result>();
        client.Setup(c => c.GetTransactionScheduleAsync(ContractId, It.IsAny<CancellationToken>())).Returns(pending.Task);

        var cut = RenderSchedule();

        cut.WaitForAssertion(() => Assert.Contains("Loading scheduled transactions…",
            cut.FindAll(".ods-modal [role='status']").Select(s => s.TextContent)));
        Assert.True(Button(cut, "Save changes").HasAttribute("disabled"));

        await cut.InvokeAsync(() => pending.SetResult(Ok(Schedule())));
        Ready(cut);
        Assert.DoesNotContain("Loading scheduled transactions…", cut.Markup, StringComparison.Ordinal);
        // The body was a skeleton when the dialog placed focus.
        Assert.NotEmpty(ctx.JSInterop.Invocations["odsFocusFirstIn"]);
    }

    [Fact]
    public void A_failed_read_can_be_tried_again()
    {
        Reads(Fails(HttpStatusCode.ServiceUnavailable), Ok(Schedule()));
        var cut = RenderSchedule();
        cut.WaitForAssertion(() => Assert.Contains("Couldn't load scheduled transactions", cut.Markup, StringComparison.Ordinal));

        Button(cut, "Try again").Click();

        Ready(cut);
        Assert.False(Switch(cut).Checked);
    }

    [Fact]
    public void A_first_opt_in_starts_at_90_days_offers_open_accounts_and_sends_the_version_it_read()
    {
        var stored = Schedule();
        Reads(Ok(stored));
        Saves(Ok(Schedule(enabled: true)));
        var cut = RenderSchedule();
        Ready(cut);

        Assert.Equal(90, Ahead(cut).Value);
        Assert.Equal(["Everyday Checking", "Holiday Savings"], Picker(cut).Accounts.Select(a => a.Name));
        Assert.True(Button(cut, "Save changes").HasAttribute("disabled"));

        Set(cut, Switch(cut).CheckedChanged, true);
        Set(cut, Picker(cut).SelectedChanged, Picker(cut).Accounts[1]);
        Set(cut, Ahead(cut).ValueChanged, 365m);
        Button(cut, "Save changes").Click();

        cut.WaitForAssertion(() => Assert.False(open));
        var body = Assert.Single(saves);
        Assert.True(body.Enabled);
        Assert.Equal(SavingsId, body.AccountId);
        Assert.Equal(365, body.AheadDays);
        Assert.Equal(stored.Version, body.Version);
        Assert.Single(applied);
        cut.WaitForAssertion(() => Assert.Contains("Scheduled transactions turned on.", cut.Markup, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0d)]
    [InlineData(367d)]
    [InlineData(1.5)]
    public void Turning_it_on_needs_an_account_and_a_whole_number_of_days_in_range(double? days)
    {
        Reads(Ok(Schedule()));
        var cut = RenderSchedule();
        Ready(cut);

        Set(cut, Switch(cut).CheckedChanged, true);
        Set(cut, Ahead(cut).ValueChanged, (decimal?)days);
        Button(cut, "Save changes").Click();

        cut.WaitForAssertion(() => Assert.Equal("Choose which account the payments belong to.", Picker(cut).Error));
        Assert.Equal("Enter a whole number of days from 1 to 366.", Ahead(cut).Error);
        Assert.Empty(saves);
        Assert.Equal(Picker(cut).Id, ctx.JSInterop.Invocations["odsFocusById"].Last().Arguments[0]);
    }

    /// <summary>A closed account is often why the schedule is turned off, so it must not stand in the way of that.</summary>
    [Fact]
    public void Turning_it_off_ignores_a_closed_account_and_an_unusable_number_of_days()
    {
        Reads(Ok(Schedule(enabled: true, account: ClosedId, days: 30, accountName: "Old Account")));
        Saves(Ok(Schedule()));
        var cut = RenderSchedule();
        Ready(cut);
        Assert.Equal("Old Account", Picker(cut).Selected?.Name);
        Assert.Contains("Old Account", Picker(cut).Accounts.Select(a => a.Name));
        Assert.DoesNotContain("Transactions already created stay", cut.Markup, StringComparison.Ordinal);

        Set(cut, Ahead(cut).ValueChanged, (decimal?)null);
        Set(cut, Switch(cut).CheckedChanged, false);
        cut.WaitForAssertion(() => Assert.Contains("Transactions already created stay. Delete the ones you don't want.",
            cut.Find($"#{Switch(cut).AriaDescribedBy}").TextContent, StringComparison.Ordinal));
        Button(cut, "Save changes").Click();

        cut.WaitForAssertion(() => Assert.False(open));
        var body = Assert.Single(saves);
        Assert.False(body.Enabled);
        Assert.Equal(ClosedId, body.AccountId);
        Assert.Equal(30, body.AheadDays);
    }

    [Fact]
    public void A_closed_account_cannot_be_saved_while_the_switch_is_on()
    {
        Reads(Ok(Schedule(enabled: true, account: ClosedId, accountName: "Old Account")));
        var cut = RenderSchedule();
        Ready(cut);

        Set(cut, Ahead(cut).ValueChanged, 30m);
        Button(cut, "Save changes").Click();

        cut.WaitForAssertion(() => Assert.Equal("Old Account is closed. Choose an account that is open.", Picker(cut).Error));
        Assert.Empty(saves);
    }

    /// <summary>Without <c>accounts.read</c> no account can be chosen, so opting out is all that can be saved.</summary>
    [Fact]
    public void Without_access_to_accounts_only_opting_out_can_be_saved()
    {
        Reads(Ok(Schedule(enabled: true, account: CheckingId)));
        Saves(Ok(Schedule()));
        var cut = RenderSchedule(canReadAccounts: false);
        Ready(cut);

        Assert.Empty(cut.FindComponents<OdsAccountPicker>());
        Assert.Contains("You need access to accounts to choose one.", cut.Markup, StringComparison.Ordinal);
        Set(cut, Ahead(cut).ValueChanged, 30m);
        Assert.True(Button(cut, "Save changes").HasAttribute("disabled"));

        Set(cut, Switch(cut).CheckedChanged, false);
        Button(cut, "Save changes").Click();

        cut.WaitForAssertion(() => Assert.Equal(CheckingId, Assert.Single(saves).AccountId));
    }

    [Fact]
    public void A_409_caused_by_the_worker_alone_is_retried_once_unseen()
    {
        var opened = Schedule(enabled: true, account: CheckingId, through: new DateOnly(2027, 3, 1));
        var afterRun = Schedule(enabled: true, account: CheckingId, through: new DateOnly(2027, 3, 28));
        Reads(Ok(opened), Ok(afterRun));
        Saves(Fails(HttpStatusCode.Conflict), Ok(afterRun));
        var cut = RenderSchedule();
        Ready(cut);

        Set(cut, Ahead(cut).ValueChanged, 30m);
        Button(cut, "Save changes").Click();

        cut.WaitForAssertion(() => Assert.False(open));
        Assert.Equal([opened.Version, afterRun.Version], saves.Select(s => s.Version));
        Assert.DoesNotContain("Someone changed this", cut.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void A_409_caused_by_a_person_keeps_the_input_shows_theirs_and_the_next_save_replaces_it()
    {
        var theirs = Schedule(enabled: true, account: SavingsId, days: 14, accountName: "Holiday Savings");
        Reads(Ok(Schedule(enabled: true, account: CheckingId)), Ok(theirs));
        Saves(Fails(HttpStatusCode.Conflict), Ok(theirs));
        var cut = RenderSchedule();
        Ready(cut);

        Set(cut, Ahead(cut).ValueChanged, 30m);
        Button(cut, "Save changes").Click();

        cut.WaitForAssertion(() => Assert.Contains(
            "Someone changed this while you were editing. Now saved: on, Holiday Savings, 14 days. Save again to replace it.",
            cut.Markup, StringComparison.Ordinal));
        Assert.True(open);
        Assert.Single(saves);
        Assert.Equal(30, Ahead(cut).Value);

        Button(cut, "Save changes").Click();
        cut.WaitForAssertion(() => Assert.False(open));
        Assert.Equal(theirs.Version, saves[^1].Version);
        Assert.Equal(30, saves[^1].AheadDays);
    }

    [Fact]
    public void A_field_the_server_refuses_shows_its_message_there_and_takes_focus()
    {
        Reads(Ok(Schedule(enabled: true, account: CheckingId)));
        Saves(Fails(HttpStatusCode.BadRequest, "aheadDays", "Too far."));
        var cut = RenderSchedule();
        Ready(cut);

        Set(cut, Ahead(cut).ValueChanged, 30m);
        Button(cut, "Save changes").Click();

        cut.WaitForAssertion(() => Assert.Equal("Too far.", Ahead(cut).Error));
        Assert.True(open);
        Assert.Equal(Ahead(cut).Id, ctx.JSInterop.Invocations["odsFocusById"].Last().Arguments[0]);
    }

    [Fact]
    public void A_contract_that_is_gone_closes_the_dialog_and_says_so()
    {
        Reads(Fails(HttpStatusCode.NotFound));

        var cut = RenderSchedule();

        cut.WaitForAssertion(() => Assert.False(open));
        Assert.True(gone);
        cut.WaitForAssertion(() => Assert.Contains("This contract no longer exists.", cut.Markup, StringComparison.Ordinal));
    }

    // ── Create payments again ───────────────────────────────────────────────────

    private static readonly DateOnly Through = new(2027, 3, 28);

    [Fact]
    public void It_takes_a_date_from_the_utc_today_to_the_day_before_created_through_and_warns_of_duplicates()
    {
        Reads(Ok(Schedule(enabled: true, account: CheckingId, through: Through)));
        var cut = RenderAgain();
        Ready(cut);

        Assert.Equal(new DateTime(2026, 12, 28), Date(cut).Min);
        Assert.Equal(new DateTime(2027, 3, 27), Date(cut).Max);
        Assert.Contains("you will get duplicates for every term", cut.Find($"#{Date(cut).DescribedBy}").TextContent, StringComparison.Ordinal);
        Assert.Contains("Apartment Lease", cut.Find(".ods-modal").TextContent, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, "Pick the date to start after.")]
    [InlineData("2026-12-27", "Pick today or a later date.")]
    [InlineData("2027-03-28", "Pick a date before")]
    public void An_unusable_date_is_refused_on_the_field(string? date, string expected)
    {
        Reads(Ok(Schedule(enabled: true, account: CheckingId, through: Through)));
        var cut = RenderAgain();
        Ready(cut);

        Set(cut, Date(cut).ValueChanged, date is null ? null : DateTime.Parse(date, System.Globalization.CultureInfo.InvariantCulture));
        Button(cut, "Create again").Click();

        cut.WaitForAssertion(() => Assert.StartsWith(expected, Date(cut).Error, StringComparison.Ordinal));
        Assert.Empty(moves);
        Assert.Equal(Date(cut).Id, ctx.JSInterop.Invocations["odsFocusById"].Last().Arguments[0]);
    }

    /// <summary>The worker only moves the date forward, so a later one with the same choices is its doing.</summary>
    [Fact]
    public void A_409_after_the_worker_moved_on_is_retried_and_the_date_is_sent()
    {
        var opened = Schedule(enabled: true, account: CheckingId, through: Through);
        var later = Schedule(enabled: true, account: CheckingId, through: Through.AddDays(1));
        Reads(Ok(opened), Ok(later));
        Moves(Fails(HttpStatusCode.Conflict), Ok(later));
        var cut = RenderAgain();
        Ready(cut);

        Set(cut, Date(cut).ValueChanged, new DateTime(2027, 1, 31));
        Button(cut, "Create again").Click();

        cut.WaitForAssertion(() => Assert.False(open));
        Assert.Equal([opened.Version, later.Version], moves.Select(m => m.Version));
        Assert.All(moves, m => Assert.Equal(new DateOnly(2027, 1, 31), m.GeneratedThrough));
        Assert.Single(applied);
    }

    [Fact]
    public void An_earlier_date_means_a_person_moved_it_and_the_limits_follow()
    {
        var theirs = Schedule(enabled: true, account: CheckingId, through: new DateOnly(2027, 1, 15));
        Reads(Ok(Schedule(enabled: true, account: CheckingId, through: Through)), Ok(theirs));
        Moves(Fails(HttpStatusCode.Conflict));
        var cut = RenderAgain();
        Ready(cut);

        Set(cut, Date(cut).ValueChanged, new DateTime(2027, 1, 31));
        Button(cut, "Create again").Click();

        cut.WaitForAssertion(() => Assert.Contains(
            $"created through {OdsDates.Long(new DateOnly(2027, 1, 15))}. Save again to replace it.", cut.Markup, StringComparison.Ordinal));
        Assert.Single(moves);
        Assert.Equal(new DateTime(2027, 1, 14), Date(cut).Max);
        Assert.True(open);
    }

    // ── Delete contract ─────────────────────────────────────────────────────────

    private IRenderedComponent<DialogProvidersHost> RenderDelete(ContractListItem contract, Func<Task<bool>> onDelete, bool canArchive = false) =>
        ctx.Render<DialogProvidersHost>(p => p.AddChildContent<DeleteContractDialog>(d => d
            .Add(x => x.Contract, contract)
            .Add(x => x.Open, true)
            .Add(x => x.OpenChanged, value => open = value)
            .Add(x => x.CanArchive, canArchive)
            .Add(x => x.OnDelete, onDelete)));

    [Fact]
    public void Deleting_names_what_goes_and_what_the_contract_leaves_behind()
    {
        var full = RenderDelete(
            new ContractListItem { ContractId = ContractId, Name = "Apartment Lease", PartyCount = 1, TermCount = 2, EventCount = 1, SmartTagCount = 3, FileCount = 1 },
            () => Task.FromResult(true));

        var text = full.Find(".ods-modal").TextContent;
        foreach (var expected in new[]
                 {
                     "Delete Apartment Lease?", "1 party link — the accounts, contacts and properties stay", "2 terms and 1 event",
                     "3 smart-tag links", "1 document link — the files stay in Files",
                     "Transactions it created are kept with this contract's name, and stay visible to everyone who can see transactions.",
                 })
        {
            Assert.Contains(expected, text, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("Archive instead", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Deleting_a_bare_contract_says_none_and_offers_archiving_where_allowed()
    {
        var cut = RenderDelete(new ContractListItem { ContractId = ContractId, Name = "Bare" }, () => Task.FromResult(true), canArchive: true);

        var text = cut.Find(".ods-modal").TextContent;
        foreach (var expected in new[] { "No parties", "No terms and no events", "No smart tags", "No documents", "Archive instead" })
        {
            Assert.Contains(expected, text, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_dialog_closes_only_when_the_contract_was_deleted(bool deleted)
    {
        var calls = 0;
        var cut = RenderDelete(new ContractListItem { ContractId = ContractId, Name = "Bare" }, () =>
        {
            calls++;
            return Task.FromResult(deleted);
        });

        Button(cut, "Delete contract").Click();

        cut.WaitForAssertion(() => Assert.Equal(!deleted, open));
        Assert.Equal(1, calls);
    }

    [Fact]
    public void Cancel_deletes_nothing()
    {
        var cut = RenderDelete(new ContractListItem { ContractId = ContractId, Name = "Bare" },
            () => throw new InvalidOperationException("Cancel must not delete."));

        Button(cut, "Cancel").Click();

        cut.WaitForAssertion(() => Assert.False(open));
    }
}
