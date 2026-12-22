using System.Net;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Odyssey.Client.Pages.Dashboards;
using Odyssey.ApiClient;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Components;
using Odyssey.Client.Pages.Finance;
using Odyssey.Client.Services;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Finance;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// The dashboard budget card (Dashboard.jsx · BudgetCard): which budget it shows, the quiet picker that is its
/// heading, the picks kept in the user's page state, the currency setting, and every state.
/// </summary>
public class DashboardBudgetCardTests
{
    static DashboardBudgetCardTests() => BunitContext.DefaultWaitTimeout = TimeSpan.FromSeconds(10);

    private static readonly DateTime Today = new(2026, 6, 15);

    private static ExistingBudget Budget(string name, DateTime start, DateTime end, bool archived = false) => new()
    {
        BudgetId = Guid.NewGuid(),
        Name = name,
        StartDate = start,
        EndDate = end,
        Archived = archived ? start : null,
        BaseCurrencyCode = "NOK",
    };

    private static readonly ExistingBudget June = Budget("June", new DateTime(2026, 6, 1), new DateTime(2026, 6, 30));
    private static readonly ExistingBudget Year = Budget("2026", new DateTime(2026, 1, 1), new DateTime(2026, 12, 31));
    private static readonly ExistingBudget July = Budget("July", new DateTime(2026, 7, 1), new DateTime(2026, 7, 31));
    private static readonly ExistingBudget Old = Budget("2025", new DateTime(2025, 1, 1), new DateTime(2025, 12, 31), archived: true);

    private static BudgetTotals Totals(ExistingBudget budget, Action<BudgetTotals>? shape = null)
    {
        var totals = new BudgetTotals
        {
            BudgetId = budget.BudgetId,
            BaseCurrencyCode = "NOK",
            CurrencyCode = "NOK",
            ItemCount = 3,
            PlannedIncome = 1000,
            ActualIncome = 900,
            PlannedExpenses = 800,
            ActualExpenses = 200,
        };
        shape?.Invoke(totals);
        return totals;
    }

    private sealed record Harness(BunitContext Ctx, Mock<IBudgetsApiClient> Api, Mock<IPageStateService> State);

    private static Harness NewHarness(IEnumerable<ExistingBudget> budgets, DashboardBudgetPageState? kept = null, Func<Guid, string?, BudgetTotals?>? totals = null)
    {
        var ctx = PageTestContext.Create(PermissionClaims.BudgetsRead, PermissionClaims.TransactionsRead);
        var list = budgets.ToList();
        var api = new Mock<IBudgetsApiClient>();
        api.Setup(a => a.ListAllAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<List<ExistingBudget>>.Success(list, HttpStatusCode.OK));
        api.Setup(a => a.GetTotalsAsync(It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, string? currency, CancellationToken _) =>
            {
                var answer = totals is null ? Totals(list.First(b => b.BudgetId == id)) : totals(id, currency);
                return answer is null
                    ? ApiResult<BudgetTotals>.Failure(HttpStatusCode.InternalServerError, new ApiProblem { Title = "boom" })
                    : ApiResult<BudgetTotals>.Success(answer, HttpStatusCode.OK);
            });
        var state = new Mock<IPageStateService>();
        state.Setup(s => s.LoadAsync<DashboardBudgetPageState>(DashboardPageState.Key(DashboardKind.Finance, DashboardBudgetCard.Widget))).ReturnsAsync(kept);
        var reference = new Mock<IReferenceDataCache>();
        reference.Setup(r => r.CurrenciesAsync(It.IsAny<CancellationToken>())).ReturnsAsync([]);
        reference.Setup(r => r.CurrencyOptionsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([new OdsOption("NOK", "Norwegian Krone"), new OdsOption("EUR", "Euro")]);
        ctx.Services.AddSingleton(api.Object);
        ctx.Services.AddSingleton(state.Object);
        ctx.Services.AddSingleton(reference.Object);
        return new Harness(ctx, api, state);
    }

    private static IRenderedComponent<DashboardBudgetCard> Render(Harness h) =>
        h.Ctx.Render<DashboardBudgetCard>(p => p.Add(c => c.Today, Today));

    [Fact]
    public async Task With_no_pick_it_shows_the_active_budget_covering_today_that_started_last()
    {
        var h = NewHarness([Year, June, July, Old]);
        await using var _ = h.Ctx;

        var cut = Render(h);

        cut.WaitForAssertion(() => Assert.Contains("90 % of plan", cut.Markup));
        h.Api.Verify(a => a.GetTotalsAsync(June.BudgetId, null, It.IsAny<CancellationToken>()), Times.Once);
        var picker = cut.FindComponent<OdsInlineSelect>();
        Assert.Equal(DashboardBudget.DefaultValue, picker.Instance.Value);
        Assert.Equal("Budget", picker.Instance.Label);
        Assert.True(picker.Instance.Quiet);
        // The default first, named for the budget it resolves to; the archived budget is not offered.
        Assert.Equal(["June", "July", "2026"], picker.Instance.Options.Select(o => o.Label));
        Assert.Equal("Default", picker.Instance.Options[0].Note);
        Assert.Contains("25 % of plan", cut.Markup);
        Assert.Contains("<h2 class=\"odc-sr-only\"", cut.Markup);
    }

    [Fact]
    public async Task A_kept_pick_is_shown_and_an_archived_one_stays_listed()
    {
        var h = NewHarness([June, Old], new DashboardBudgetPageState { BudgetId = Old.BudgetId });
        await using var _ = h.Ctx;

        var cut = Render(h);

        cut.WaitForAssertion(() => h.Api.Verify(a => a.GetTotalsAsync(Old.BudgetId, null, It.IsAny<CancellationToken>()), Times.Once));
        var picker = cut.FindComponent<OdsInlineSelect>();
        Assert.Equal(Old.BudgetId.ToString(), picker.Instance.Value);
        Assert.Equal("Archived", picker.Instance.Options.Single(o => o.Value == Old.BudgetId.ToString()).Note);
    }

    [Fact]
    public async Task A_deleted_pick_falls_back_to_the_default()
    {
        var h = NewHarness([June], new DashboardBudgetPageState { BudgetId = Guid.NewGuid() });
        await using var _ = h.Ctx;

        var cut = Render(h);

        cut.WaitForAssertion(() => h.Api.Verify(a => a.GetTotalsAsync(June.BudgetId, null, It.IsAny<CancellationToken>()), Times.Once));
        // One budget to show: plain text, no picker.
        Assert.Empty(cut.FindComponents<OdsInlineSelect>());
        Assert.Contains("June", cut.Find(".bgd-title").TextContent);
    }

    [Fact]
    public async Task Choosing_a_budget_saves_it_announces_it_and_shows_it()
    {
        var h = NewHarness([June, July]);
        await using var _ = h.Ctx;
        var cut = Render(h);
        cut.WaitForAssertion(() => cut.FindComponent<OdsInlineSelect>());

        var picker = cut.FindComponent<OdsInlineSelect>();
        await cut.InvokeAsync(() => picker.Instance.ValueChanged.InvokeAsync(July.BudgetId.ToString()));

        h.State.Verify(s => s.QueueSave(DashboardPageState.Key(DashboardKind.Finance, DashboardBudgetCard.Widget),
            It.Is<DashboardBudgetPageState>(state => state.BudgetId == July.BudgetId && state.CurrencyCode == null)), Times.Once);
        h.Api.Verify(a => a.GetTotalsAsync(July.BudgetId, null, It.IsAny<CancellationToken>()), Times.Once);
        cut.WaitForAssertion(() => Assert.Contains("Budget card now shows July. This is saved for you only.", cut.Markup));

        await cut.InvokeAsync(() => cut.FindComponent<OdsInlineSelect>().Instance.ValueChanged.InvokeAsync(DashboardBudget.DefaultValue));
        h.State.Verify(s => s.QueueSave(DashboardPageState.Key(DashboardKind.Finance, DashboardBudgetCard.Widget),
            It.Is<DashboardBudgetPageState>(state => state.BudgetId == null)), Times.Once);
    }

    [Fact]
    public async Task The_head_links_to_the_budget_then_the_about_then_the_settings()
    {
        var h = NewHarness([June]);
        await using var _ = h.Ctx;

        var cut = Render(h);

        cut.WaitForAssertion(() => Assert.Contains("90 % of plan", cut.Markup));
        var buttons = cut.FindComponents<OdsIconButton>().Select(b => b.Instance).ToList();
        Assert.Equal(["Open June on the Budgets page", "About this budget", "Budget card settings"], buttons.Select(b => b.AriaLabel));
        Assert.Equal($"budgets?budget={June.BudgetId}", buttons[0].Href);
        Assert.Contains("Amounts in NOK, the budget's base currency", cut.Markup);
    }

    [Fact]
    public async Task A_kept_currency_is_requested_and_named_in_the_about()
    {
        var h = NewHarness([June], new DashboardBudgetPageState { CurrencyCode = "EUR" },
            (id, currency) => Totals(June, t => { t.CurrencyCode = currency ?? "NOK"; }));
        await using var _ = h.Ctx;

        var cut = Render(h);

        cut.WaitForAssertion(() => Assert.Contains("Amounts in EUR, converted from NOK at the latest rates", cut.Markup));
        h.Api.Verify(a => a.GetTotalsAsync(June.BudgetId, "EUR", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Applying_the_base_currency_follows_the_budget_again()
    {
        var h = NewHarness([June], new DashboardBudgetPageState { CurrencyCode = "EUR" });
        await using var _ = h.Ctx;
        var cut = Render(h);
        cut.WaitForAssertion(() => cut.FindComponent<CurrencySettingsDialog>());

        var dialog = cut.FindComponent<CurrencySettingsDialog>();
        Assert.Equal("EUR", dialog.Instance.Value);
        Assert.Equal("NOK", dialog.Instance.MainCurrencyCode);
        Assert.Equal("the budget's base currency", dialog.Instance.DefaultName);
        await cut.InvokeAsync(() => dialog.Instance.OnApply.InvokeAsync("NOK"));

        h.State.Verify(s => s.QueueSave(DashboardPageState.Key(DashboardKind.Finance, DashboardBudgetCard.Widget),
            It.Is<DashboardBudgetPageState>(state => state.CurrencyCode == null)), Times.Once);
        h.Api.Verify(a => a.GetTotalsAsync(June.BudgetId, null, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task A_currency_no_longer_active_is_not_requested()
    {
        var h = NewHarness([June], new DashboardBudgetPageState { CurrencyCode = "SEK" });
        await using var _ = h.Ctx;

        var cut = Render(h);

        cut.WaitForAssertion(() => h.Api.Verify(a => a.GetTotalsAsync(June.BudgetId, null, It.IsAny<CancellationToken>()), Times.Once));
    }

    [Fact]
    public async Task A_missing_rate_says_so_under_the_rows()
    {
        var h = NewHarness([June], new DashboardBudgetPageState { CurrencyCode = "EUR" },
            (id, currency) => Totals(June, t => t.RateMissing = true));
        await using var _ = h.Ctx;

        var cut = Render(h);

        cut.WaitForAssertion(() => Assert.Contains("No exchange rate from NOK to EUR. Showing NOK, the budget's base currency.", cut.Find(".bgd-note").TextContent));
    }

    [Fact]
    public async Task Overspent_expenses_say_by_how_much_and_the_bars_are_hidden_from_a_screen_reader()
    {
        var h = NewHarness([June], totals: (id, _) => Totals(June, t => t.ActualExpenses = 1000));
        await using var _ = h.Ctx;

        var cut = Render(h);

        cut.WaitForAssertion(() => Assert.Contains("Over by", cut.Find(".bgd-status.over").TextContent));
        Assert.All(cut.FindAll("[role=progressbar]"), bar => Assert.Equal("true", bar.ParentElement!.GetAttribute("aria-hidden")));
        Assert.Equal(2, cut.FindAll("[role=progressbar]").Count);
    }

    [Fact]
    public async Task No_active_budget_offers_to_create_one()
    {
        var h = NewHarness([Old]);
        await using var _ = h.Ctx;

        var cut = Render(h);

        cut.WaitForAssertion(() => Assert.Contains("There is no active budget yet.", cut.Markup));
        Assert.Contains("Create a budget", cut.Markup);
        h.Api.Verify(a => a.GetTotalsAsync(It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task A_budget_without_items_offers_to_add_them()
    {
        var h = NewHarness([June], totals: (id, _) => Totals(June, t => t.ItemCount = 0));
        await using var _ = h.Ctx;

        var cut = Render(h);

        cut.WaitForAssertion(() => Assert.Contains("This budget has no items yet.", cut.Markup));
        Assert.Contains("Add items", cut.Markup);
    }

    [Fact]
    public async Task A_failed_load_is_an_alert_with_retry()
    {
        var h = NewHarness([June], totals: (id, _) => null);
        await using var _ = h.Ctx;

        var cut = Render(h);

        cut.WaitForAssertion(() => Assert.Contains("Couldn’t load the budget.", cut.Find("[role=alert]").TextContent));
        Assert.Contains("Retry", cut.Find("[role=alert]").TextContent);
    }

    [Fact]
    public async Task Retry_reloads_the_list_so_a_pick_deleted_elsewhere_falls_back_to_the_default()
    {
        var h = NewHarness([June, July], new DashboardBudgetPageState { BudgetId = July.BudgetId },
            totals: (id, _) => id == July.BudgetId ? null : Totals(June));
        await using var _ = h.Ctx;
        var cut = Render(h);
        cut.WaitForAssertion(() => Assert.Contains("Retry", cut.Find("[role=alert]").TextContent));

        h.Api.Setup(a => a.ListAllAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<List<ExistingBudget>>.Success([June], HttpStatusCode.OK));
        await cut.Find("[role=alert] button").ClickAsync(new());

        cut.WaitForAssertion(() => Assert.Contains("90 % of plan", cut.Markup));
        h.Api.Verify(a => a.ListAllAsync(It.IsAny<CancellationToken>()), Times.Exactly(2));
        h.Api.Verify(a => a.GetTotalsAsync(June.BudgetId, null, It.IsAny<CancellationToken>()), Times.Once);
    }
}

/// <summary>The card's choices, without rendering it.</summary>
public class DashboardBudgetTests
{
    private static ExistingBudget Budget(string start, string end, bool archived = false) => new()
    {
        BudgetId = Guid.NewGuid(),
        Name = start,
        StartDate = DateTime.Parse(start, System.Globalization.CultureInfo.InvariantCulture),
        EndDate = DateTime.Parse(end, System.Globalization.CultureInfo.InvariantCulture),
        Archived = archived ? DateTime.UnixEpoch : null,
    };

    [Fact]
    public void Default_without_a_budget_covering_today_is_the_latest_starting_active_one()
    {
        var past = Budget("2025-01-01", "2025-12-31");
        var future = Budget("2027-01-01", "2027-12-31");
        var archived = Budget("2028-01-01", "2028-12-31", archived: true);

        Assert.Same(future, DashboardBudget.Default([past, future, archived], new DateTime(2026, 6, 1)));
    }

    [Fact]
    public void Default_counts_the_last_day_of_a_period()
    {
        var june = Budget("2026-06-01", "2026-06-30");
        var later = Budget("2026-08-01", "2026-08-31");

        Assert.Same(june, DashboardBudget.Default([june, later], new DateTime(2026, 6, 30, 22, 0, 0)));
    }

    [Fact]
    public void Default_is_null_with_no_active_budget() =>
        Assert.Null(DashboardBudget.Default([Budget("2026-01-01", "2026-12-31", archived: true)], new DateTime(2026, 6, 1)));

    [Theory]
    [InlineData(true, 0, 0, "Nothing planned")]
    [InlineData(true, 450, 1000, "45 % of plan")]
    [InlineData(true, 1200, 1000, "Above plan by 200")]
    [InlineData(false, 1200, 1000, "Over by 200")]
    [InlineData(false, 1000, 1000, "100 % of plan")]
    [InlineData(false, -150, 100, "Net income of 150")]
    [InlineData(true, -150, 100, "Net expense of 150")]
    [InlineData(false, -150, 0, "Net income of 150")]
    public void Status_says_everything_in_words(bool income, int actual, int planned, string expected) =>
        Assert.Equal(expected, DashboardBudget.Status(income, actual, planned, v => v.ToString("0", System.Globalization.CultureInfo.InvariantCulture)));

    [Theory]
    [InlineData(50, 100, 50)]
    [InlineData(150, 100, 100)]
    [InlineData(-5, 100, 0)]
    [InlineData(5, 0, 0)]
    public void Fill_is_the_share_of_plan_capped(int actual, int planned, double expected) =>
        Assert.Equal(expected, DashboardBudget.Fill(actual, planned));
}
