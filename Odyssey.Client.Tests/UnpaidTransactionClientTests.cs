using System.Net;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Moq;
using MudBlazor;
using Odyssey.ApiClient;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Components;
using Odyssey.Client.Pages.Finance;
using Odyssey.Client.Services;
using Odyssey.Dtos;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Finance;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// Scheduled and overdue rows in the transaction lists and dialog (issue #777 §3.5–§3.7): how they are settled, what an
/// old copy of one may not do, and how a list hides them.
/// </summary>
public sealed class UnpaidTransactionClientTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid AccountId = Guid.NewGuid();
    private static readonly Guid TransactionId = Guid.NewGuid();
    private const string Estimated = "Estimated from 9.99 USD.";

    private readonly BunitContext ctx = PageTestContext.Create(
        PermissionClaims.TransactionsRead, PermissionClaims.TransactionsUpdate, PermissionClaims.TransactionsDelete);
    private readonly Mock<ITransactionsApiClient> client = new() { DefaultValueProvider = new PageTestContext.EmptySuccess() };
    private readonly List<NewTransaction> saves = [];

    static UnpaidTransactionClientTests() => BunitContext.DefaultWaitTimeout = TimeSpan.FromSeconds(10);

    public UnpaidTransactionClientTests()
    {
        ctx.Services.AddSingleton(client.Object);
        ctx.Services.AddSingleton<TimeProvider>(new FakeTimeProvider(Now));
        var accounts = new Mock<IAccountsApiClient> { DefaultValueProvider = new PageTestContext.EmptySuccess() };
        accounts.Setup(a => a.ListAllAsync(It.IsAny<string?>(), It.IsAny<IReadOnlyCollection<string>?>(), It.IsAny<IReadOnlyCollection<string>?>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<List<ExistingAccount>>.Success(
                [new ExistingAccount { AccountId = AccountId, Name = "Everyday Checking", Description = "", Opened = DateTime.UnixEpoch, CurrencyCode = "NOK" }],
                HttpStatusCode.OK));
        ctx.Services.AddSingleton(accounts.Object);
        UpdateReturns(ApiResult.Success(HttpStatusCode.NoContent));
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await ctx.DisposeAsync();

    private static ExistingTransaction Row(
        TransactionStatus status = TransactionStatus.Scheduled, decimal amount = -101.25m, string? comment = Estimated, int daysAhead = 5) => new()
        {
            TransactionId = TransactionId,
            AccountId = AccountId,
            Description = "Apartment Lease — Rent",
            Amount = amount,
            TimeStamp = Now.UtcDateTime.Date.AddDays(daysAhead),
            CurrencyCode = "NOK",
            Status = status,
            StatusComment = comment,
        };

    private void Latest(params ExistingTransaction?[] answers)
    {
        var queue = new Queue<ExistingTransaction?>(answers);
        client.Setup(c => c.GetAsync(TransactionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => queue.Count > 1 ? queue.Dequeue() : queue.Peek());
    }

    private void UpdateReturns(ApiResult result) =>
        client.Setup(c => c.UpdateAsync(TransactionId, It.IsAny<NewTransaction>(), It.IsAny<CancellationToken>()))
            .Callback((Guid _, NewTransaction body, CancellationToken _) => saves.Add(body))
            .ReturnsAsync(result);

    private (IRenderedComponent<DialogProvidersHost> Cut, List<string> Raised) RenderDialog(ExistingTransaction row, bool settle = false)
    {
        var raised = new List<string>();
        var cut = ctx.Render<DialogProvidersHost>(p => p.AddChildContent<CreateTransactionDialog>(d => d
            .Add(x => x.Transaction, row)
            .Add(x => x.Open, true)
            .Add(x => x.Settle, settle)
            .Add(x => x.OpenChanged, open => raised.Add(open ? "open" : "closed"))
            .Add(x => x.OnSaved, () => raised.Add("saved"))
            .Add(x => x.OnStale, () => raised.Add("stale"))));
        cut.WaitForAssertion(() => Assert.Equal("Apartment Lease — Rent",
            cut.FindComponents<OdsTextInputField>().Single(f => f.Instance.Label == "Description").Instance.Value));
        return (cut, raised);
    }

    private static AngleSharp.Dom.IElement Button(IRenderedComponent<DialogProvidersHost> cut, string label) =>
        cut.FindAll(".ods-modal button").Single(b => b.TextContent.Trim().EndsWith(label, StringComparison.Ordinal));

    private static IReadOnlyList<(string Label, bool Checked)> Statuses(IRenderedComponent<DialogProvidersHost> cut) =>
        [.. cut.FindAll(".atm-status-row [role='radio']").Select(r => (
            r.TextContent.Replace(r.QuerySelector(".material-icons")?.TextContent ?? "\0", "", StringComparison.Ordinal).Trim(),
            r.GetAttribute("aria-checked") == "true"))];

    private static string? Comment(IRenderedComponent<DialogProvidersHost> cut) =>
        cut.FindComponents<OdsTextInputField>().Single(f => f.Instance.Label == "Status comment").Instance.Value;

    // ── The dialog ──────────────────────────────────────────────────────────────

    [Fact]
    public void Editing_an_unpaid_row_leads_with_its_own_status()
    {
        var (unpaid, _) = RenderDialog(Row());
        Assert.Equal([("Scheduled", true), ("New", false), ("Approved", false), ("Flagged", false)], Statuses(unpaid));
        Assert.NotNull(unpaid.Find(".atm-status-row").GetAttribute("aria-describedby"));
    }

    [Fact]
    public void A_real_row_is_never_offered_an_unpaid_status()
    {
        var (posted, _) = RenderDialog(Row(TransactionStatus.Approved));

        Assert.Equal([("New", false), ("Approved", true), ("Flagged", false)], Statuses(posted));
        Assert.Null(posted.Find(".atm-status-row").GetAttribute("aria-describedby"));
    }

    /// <summary>Scheduled or Overdue is a fact about the date, so it follows the one in the form.</summary>
    [Fact]
    public async Task Moving_the_date_into_the_past_turns_scheduled_into_overdue()
    {
        var (cut, _) = RenderDialog(Row());
        var date = cut.FindComponents<OdsDateField>().Single(f => f.Instance.Label == "Date").Instance;

        await cut.InvokeAsync(() => date.ValueChanged.InvokeAsync(Now.UtcDateTime.Date.AddDays(-1)));

        cut.WaitForAssertion(() => Assert.Equal(("Overdue", true), Statuses(cut)[0]));
    }

    [Theory]
    [InlineData(-101.25, "Mark as paid")]
    [InlineData(101.25, "Mark as received")]
    public void Settling_opens_with_New_chosen_and_the_estimate_note_gone(double amount, string label)
    {
        Latest(Row(amount: (decimal)amount));
        var (cut, raised) = RenderDialog(Row(amount: (decimal)amount), settle: true);

        Assert.Equal([("New", true), ("Approved", false), ("Flagged", false)], Statuses(cut));
        Assert.True(string.IsNullOrEmpty(Comment(cut)));

        Button(cut, label).Click();

        cut.WaitForAssertion(() => Assert.Contains("saved", raised));
        var body = Assert.Single(saves);
        Assert.Equal(TransactionStatus.New, body.Status);
        Assert.Null(body.StatusComment);
        Assert.Equal((decimal)amount, body.Amount);
    }

    /// <summary>Focus lands, and is read out, while the pickers still load: the dialog is complete about the row by then.</summary>
    [Fact]
    public void Mark_as_paid_is_named_described_and_filled_before_the_lists_have_loaded()
    {
        Mock.Get(ctx.Services.GetRequiredService<IAccountsApiClient>())
            .Setup(a => a.ListAllAsync(It.IsAny<string?>(), It.IsAny<IReadOnlyCollection<string>?>(), It.IsAny<IReadOnlyCollection<string>?>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Returns(new TaskCompletionSource<ApiResult<List<ExistingAccount>>>().Task);

        var (cut, _) = RenderDialog(Row(), settle: true);

        var modal = cut.FindComponents<OdsModal>().Single(m => m.Instance.Class?.Contains("atm-dialog", StringComparison.Ordinal) == true).Instance;
        Assert.NotNull(cut.Find($"#{modal.DescribedById}"));
        Assert.DoesNotContain("Edit transaction", cut.Markup, StringComparison.Ordinal);
        Assert.Equal("101.25", cut.FindComponent<OdsMoneyField>().Instance.Value);
    }

    [Fact]
    public void Leaving_the_unpaid_status_empties_an_untouched_comment_and_going_back_restores_it()
    {
        var (cut, _) = RenderDialog(Row());
        Assert.Equal(Estimated, Comment(cut));

        cut.FindAll(".atm-status-row [role='radio']")[1].Click();
        cut.WaitForAssertion(() => Assert.True(string.IsNullOrEmpty(Comment(cut))));

        cut.FindAll(".atm-status-row [role='radio']")[0].Click();
        cut.WaitForAssertion(() => Assert.Equal(Estimated, Comment(cut)));
    }

    /// <summary>
    /// The save replaces every field, so a row that someone else has changed is never written over: nothing is sent, the
    /// input stays, and reloading is offered.
    /// </summary>
    [Fact]
    public void A_row_that_changed_meanwhile_is_not_overwritten_and_can_be_reloaded()
    {
        Latest(Row(TransactionStatus.New, amount: -110m, comment: null));
        var (cut, raised) = RenderDialog(Row(), settle: true);

        Button(cut, "Mark as paid").Click();

        cut.WaitForAssertion(() => Assert.Contains("stale", raised));
        Assert.Empty(saves);
        Assert.DoesNotContain("closed", raised);
        Assert.Single(cut.FindAll(".atm-dialog .mud-alert[role='alert']"));

        Button(cut, "Reload").Click();
        cut.WaitForAssertion(() => Assert.Contains(cut.FindAll(".ods-modal"), m => m.QuerySelector(".odc-confirm-body") is not null));
        cut.FindAll(".ods-modal").Single(m => m.QuerySelector(".odc-confirm-body") is not null)
            .QuerySelectorAll("button").Last().Click();

        cut.WaitForAssertion(() => Assert.Equal("110", cut.FindComponent<OdsMoneyField>().Instance.Value));
        Assert.Empty(cut.FindAll(".atm-dialog .mud-alert[role='alert']"));
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict, null)]
    [InlineData(HttpStatusCode.BadRequest, TransactionStatusRules.ReservedCode)]
    public void A_refusal_that_means_the_row_changed_ends_in_the_same_state(HttpStatusCode status, string? code)
    {
        Latest(Row());
        UpdateReturns(ApiResult.Failure(status, new ApiProblem { Title = "Changed", Status = (int)status, Code = code }));
        var (cut, raised) = RenderDialog(Row());

        Button(cut, "Save changes").Click();

        cut.WaitForAssertion(() => Assert.Contains("stale", raised));
        Assert.DoesNotContain("closed", raised);
        Assert.Single(cut.FindAll(".atm-dialog .mud-alert[role='alert']"));
    }

    [Fact]
    public void A_row_that_cannot_be_read_again_is_not_saved()
    {
        Latest((ExistingTransaction?)null);
        var (cut, raised) = RenderDialog(Row());

        Button(cut, "Save changes").Click();

        cut.WaitForAssertion(() => Assert.Contains(CreateTransactionDialog.NotLoadedMessage, cut.Markup, StringComparison.Ordinal));
        Assert.Empty(saves);
        Assert.DoesNotContain("closed", raised);
    }

    // ── Opening it from a list ──────────────────────────────────────────────────

    private (IRenderedComponent<DialogProvidersHost> Cut, TransactionEditHost Host, Func<int> Reloads) RenderHost()
    {
        var reloads = 0;
        var cut = ctx.Render<DialogProvidersHost>(p => p.AddChildContent<TransactionEditHost>(d => d
            .Add(x => x.ListId, "the-list")
            .Add(x => x.OnSaved, () => reloads++)));
        return (cut, cut.FindComponent<TransactionEditHost>().Instance, () => reloads);
    }

    [Fact]
    public async Task An_unpaid_row_is_read_again_before_the_dialog_opens()
    {
        Latest(Row(amount: -110m));
        var (cut, host, _) = RenderHost();

        await cut.InvokeAsync(() => host.SettleAsync(Row(), "the-menu"));

        var dialog = cut.FindComponent<CreateTransactionDialog>().Instance;
        Assert.Equal(-110m, dialog.Transaction!.Amount);
        Assert.True(dialog.Settle);
        Assert.Equal("the-menu the-list", dialog.ReturnFocusToId);
    }

    [Fact]
    public async Task A_real_row_opens_without_another_read()
    {
        var (cut, host, _) = RenderHost();

        await cut.InvokeAsync(() => host.EditAsync(Row(TransactionStatus.New), "the-menu"));

        Assert.Single(cut.FindComponents<CreateTransactionDialog>());
        client.Verify(c => c.GetAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(-1, "This transaction is already marked as paid.")]
    [InlineData(1, "This transaction is already marked as received.")]
    public async Task A_row_someone_else_settled_says_so_and_reloads_the_list(int sign, string message)
    {
        Latest(Row(TransactionStatus.New, amount: sign));
        var (cut, host, reloads) = RenderHost();

        await cut.InvokeAsync(() => host.SettleAsync(Row(amount: sign), "the-menu"));

        Assert.Empty(cut.FindComponents<CreateTransactionDialog>());
        cut.WaitForAssertion(() => Assert.Contains(message, cut.Markup, StringComparison.Ordinal));
        Assert.Equal(1, reloads());
        // No dialog opened, so nothing else returns focus from the row that left.
        Assert.Equal("the-list", Assert.Single(ctx.JSInterop.Invocations["odsFocusIfNowhere"]).Arguments[0]);
    }

    [Fact]
    public async Task A_row_that_is_gone_says_so_and_reloads_the_list()
    {
        Latest((ExistingTransaction?)null);
        var (cut, host, reloads) = RenderHost();

        await cut.InvokeAsync(() => host.SettleAsync(Row(), "the-menu"));

        Assert.Empty(cut.FindComponents<CreateTransactionDialog>());
        cut.WaitForAssertion(() => Assert.Contains(CreateTransactionDialog.NotLoadedMessage, cut.Markup, StringComparison.Ordinal));
        Assert.Equal(1, reloads());
        // No dialog opened, so nothing else returns focus from the row that left.
        Assert.Equal("the-list", Assert.Single(ctx.JSInterop.Invocations["odsFocusIfNowhere"]).Arguments[0]);
    }

    // ── What a row says ─────────────────────────────────────────────────────────

    /// <summary>The kind is what tells the two apart on a machine that runs on UTC.</summary>
    [Fact]
    public void An_expected_payment_is_due_on_its_utc_day_and_a_real_row_happened_on_a_local_one()
    {
        Assert.Equal(DateTimeKind.Utc, TransactionStatusVisuals.Day(Row()).Kind);
        Assert.Equal(DateTimeKind.Local, TransactionStatusVisuals.Day(Row(TransactionStatus.New)).Kind);
    }

    [Theory]
    [InlineData(TransactionStatus.Scheduled, true)]
    [InlineData(TransactionStatus.Overdue, true)]
    [InlineData(TransactionStatus.Approved, false)]
    public void Deleting_an_expected_payment_says_it_does_not_come_back(TransactionStatus status, bool expected) =>
        Assert.Equal(expected, TransactionStatusVisuals.DeletedMessage(Row(status)).Contains("won't be created again", StringComparison.Ordinal));

    // ── Lists under a figure ────────────────────────────────────────────────────

    /// <summary>Each of these lists sums its rows or sits under a count of real transactions, so it never asks for others.</summary>
    [Theory]
    [InlineData("dashboard")]
    [InlineData("budget")]
    [InlineData("account smart tags")]
    [InlineData("property smart tags")]
    public async Task A_list_under_a_figure_asks_for_real_transactions_only(string surface)
    {
        ctx.Services.AddSingleton(Mock.Of<IAccountLimitsCache>(l => l.GetAsync(It.IsAny<CancellationToken>()) == Task.FromResult(AccountLimitsCache.Fallback)));
        var tag = new ExistingTransactionTag { TransactionTagId = Guid.NewGuid(), Name = "Rent", Archived = null };
        var tags = Task.FromResult(ApiResult<List<ExistingTransactionTag>>.Success([tag], HttpStatusCode.OK));
        Mock.Get(ctx.Services.GetRequiredService<IAccountsApiClient>()).Setup(a => a.ListSmartTagsAsync(AccountId, It.IsAny<CancellationToken>())).Returns(tags);
        Mock.Get(ctx.Services.GetRequiredService<IPropertiesApiClient>()).Setup(a => a.ListSmartTagsAsync(AccountId, It.IsAny<CancellationToken>())).Returns(tags);
        switch (surface)
        {
            case "dashboard":
                ctx.Render<RecentTransactionsWidget>();
                break;
            case "budget":
                ctx.Render<BudgetTransactionsSection>(p => p
                    .Add(s => s.StartDate, Now.UtcDateTime).Add(s => s.EndDate, Now.UtcDateTime).Add(s => s.TagIds, [tag.TransactionTagId]));
                break;
            default:
                var cut = ctx.Render<AccountSmartTagsSection>(p => p
                    .Add(s => s.Host, surface.StartsWith("account", StringComparison.Ordinal) ? SmartTagHost.Account : SmartTagHost.Property)
                    .Add(s => s.SubjectId, AccountId)
                    .Add(s => s.Chrome, false)
                    .Add(s => s.FormatMoney, (decimal v, string? _) => v.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)));
                await cut.InvokeAsync(() => cut.Instance.ReloadAsync());
                break;
        }

        SpinWait.SpinUntil(() => client.Invocations.Any(i => i.Method.Name == nameof(ITransactionsApiClient.ListAllAsync)), TimeSpan.FromSeconds(10));
        var calls = client.Invocations.Where(i => i.Method.Name == nameof(ITransactionsApiClient.ListAllAsync)).ToList();
        Assert.NotEmpty(calls);
        var position = calls[0].Method.GetParameters().Single(p => p.Name == "statuses").Position;
        Assert.All(calls, c => Assert.Equal(["New", "Approved", "Flagged"], Assert.IsAssignableFrom<IEnumerable<string>>(c.Arguments[position])));
    }

    // ── The pages ───────────────────────────────────────────────────────────────

    [Fact]
    public void The_transactions_header_names_and_breaks_down_the_unpaid_rows()
    {
        client.Setup(c => c.GetSummaryAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new TransactionSummary
        {
            TotalTransactions = 60,
            CountsByStatus = new TransactionStatusCounts { New = 10, Approved = 20, Flagged = 30, Scheduled = 4, Overdue = 5 },
        });

        var cut = ctx.Render<TransactionsPage>();

        cut.WaitForAssertion(() => Assert.Contains("60 transactions", cut.Markup, StringComparison.Ordinal));
        Assert.Contains("· 4 scheduled · 5 overdue", cut.Markup, StringComparison.Ordinal);
        var rows = ComponentState.Property<IReadOnlyList<OdsBreakdownRow>>(cut.Instance, "StatusRows");
        Assert.Equal([("New", 10), ("Approved", 20), ("Flagged", 30), ("Scheduled", 4), ("Overdue", 5)], rows.Select(r => (r.Label, Convert.ToInt32(r.Count, System.Globalization.CultureInfo.InvariantCulture))));
    }

    /// <summary>The account's own count leaves the unpaid rows out, so the divider names them beside it.</summary>
    [Fact]
    public async Task The_accounts_divider_names_the_unpaid_rows_and_the_switch_survives_a_reload()
    {
        var pageState = new Mock<IPageStateService>();
        ctx.Services.AddSingleton(pageState.Object);
        ctx.UseInteractivity(false);
        var account = new ExistingAccount { AccountId = AccountId, Name = "Everyday Checking", Description = "", CurrencyCode = "NOK", Opened = DateTime.UnixEpoch, TransactionCount = 7 };
        var page = ctx.Render<AccountsPage>();
        Assert.Equal("7 transactions", ComponentState.Invoke(page.Instance, "TransactionsMeta", account));

        ComponentState.Get<Dictionary<Guid, (int, int)>>(page.Instance, "_unpaidCounts")[AccountId] = (3, 1);
        Assert.Equal("7 transactions · 3 scheduled · 1 overdue", ComponentState.Invoke(page.Instance, "TransactionsMeta", account));

        await page.InvokeAsync(() => ComponentState.Invoke(page.Instance, "OnShowUnpaidChanged", false));
        var saved = pageState.Invocations.Last(i => i.Method.Name == nameof(IPageStateService.QueueSave)).Arguments[1]!;

        var reloaded = ctx.Render<AccountsPage>();
        Assert.True(ComponentState.Get<bool>(reloaded.Instance, "_showUnpaid"));
        await reloaded.InvokeAsync(() => ComponentState.Invoke(reloaded.Instance, "ApplyPageState", saved));
        Assert.False(ComponentState.Get<bool>(reloaded.Instance, "_showUnpaid"));
    }

    // ── The embedded list ───────────────────────────────────────────────────────

    /// <summary>
    /// The list hosts the dialog that may settle its last row, so the row's leaving must not take the dialog with it.
    /// </summary>
    [Fact]
    public async Task An_emptied_list_keeps_its_dialog_mounted_and_shows_the_hosts_empty_state()
    {
        Latest(Row());
        var cut = ctx.Render<TransactionListView>(p => p
            .Add(v => v.Rows, (IReadOnlyList<ExistingTransaction>)[Row()])
            .Add(v => v.EmptyContent, "Nothing left."));
        var host = cut.FindComponent<TransactionEditHost>().Instance;
        await cut.InvokeAsync(() => host.SettleAsync(Row(), "the-menu"));
        var dialog = cut.FindComponent<CreateTransactionDialog>().Instance;

        cut.Render(p => p.Add(v => v.Rows, (IReadOnlyList<ExistingTransaction>)[]));

        Assert.Same(dialog, cut.FindComponent<CreateTransactionDialog>().Instance);
        Assert.Contains("Nothing left.", cut.Markup, StringComparison.Ordinal);
        Assert.Empty(cut.FindAll("table"));
    }

    // ── The account section ─────────────────────────────────────────────────────

    private IRenderedComponent<AccountTransactionsSection> RenderAccount(params TransactionStatus[] statuses)
    {
        var accounts = ctx.Services.GetRequiredService<IAccountsApiClient>();
        var rows = statuses.Select(s =>
        {
            var row = Row(s);
            row.TransactionId = Guid.NewGuid();
            return row;
        }).ToList();
        client.SetReturnsDefault(Task.FromResult(ApiResult<List<ExistingTransaction>>.Success(rows, HttpStatusCode.OK)));
        client.SetReturnsDefault(Task.FromResult(ApiResult<PagedResult<ExistingTransaction>>.Success(
            new PagedResult<ExistingTransaction> { Items = rows, TotalCount = rows.Count, Limit = 50 }, HttpStatusCode.OK)));
        Mock.Get(accounts).SetReturnsDefault(Task.FromResult(ApiResult<List<ExistingTransaction>>.Success(rows, HttpStatusCode.OK)));

        return ctx.Render<AccountTransactionsSection>(p => p.Add(s => s.AccountId, AccountId).Add(s => s.Chrome, false));
    }

    [Fact]
    public async Task The_account_switch_counts_the_unpaid_rows_hides_them_and_says_how_many_are_left()
    {
        var cut = RenderAccount(TransactionStatus.New, TransactionStatus.Scheduled, TransactionStatus.Overdue);
        cut.WaitForAssertion(() => Assert.Equal(3, cut.FindComponent<TransactionListView>().Instance.Rows.Count));
        var toggle = cut.FindComponent<OdsSwitch>().Instance;
        Assert.True(toggle.Checked);
        Assert.Contains("(2)", toggle.Label, StringComparison.Ordinal);

        await cut.InvokeAsync(() => toggle.CheckedChanged.InvokeAsync(false));

        cut.WaitForAssertion(() => Assert.Single(cut.FindComponent<TransactionListView>().Instance.Rows));
        cut.WaitForAssertion(() => Assert.Contains("Showing 1 transaction.", cut.Markup, StringComparison.Ordinal));
    }

    [Fact]
    public void An_account_with_only_real_rows_has_no_switch()
    {
        var cut = RenderAccount(TransactionStatus.New, TransactionStatus.Approved);

        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindComponent<TransactionListView>().Instance.Rows.Count));
        Assert.Empty(cut.FindComponents<OdsSwitch>());
    }
}
