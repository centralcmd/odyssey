using System.Net;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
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
/// The dashboard's exchange-rate history card (Odyssey Design System · Dashboard.jsx ExchangeRateHistoryCard):
/// no request before Home resolves the main currency, nothing plotted until the reader picks, the picker's
/// list and order, the kept selection, period and resolution, the request's window and cap, the info note, the axis
/// unit, and the error state.
/// </summary>
public class ExchangeRateHistoryCardTests
{
    static ExchangeRateHistoryCardTests() => BunitContext.DefaultWaitTimeout = TimeSpan.FromSeconds(10);

    private static readonly DateOnly Today = new(2026, 11, 9);

    private static ExchangeRateHistory History(params (string Code, decimal Rate)[] available) => new()
    {
        MainCurrencyCode = "NOK",
        From = Today.AddMonths(-12),
        To = Today,
        Interval = ExchangeRateHistoryInterval.Weekly,
        Available = [.. available.Select(a => new ExchangeRateHistoryAvailable { CurrencyCode = a.Code, LatestRate = a.Rate })],
        Attribution = "Norges Bank (NLOD 2.0)",
    };

    private static ExchangeRateHistorySeries Sampled(string code, params decimal[] rates) => new()
    {
        CurrencyCode = code,
        Points = [.. rates.Select((rate, i) => new ExchangeRateHistoryPoint { Date = Today.AddDays(-7 * (rates.Length - 1 - i)), Rate = rate })],
    };

    private sealed record Harness(BunitContext Ctx, Mock<IExchangeRatesApiClient> Api, Mock<IPageStateService> State);

    private static Harness NewContext(ApiResult<ExchangeRateHistory> answer, ExchangeRateHistoryPageState? kept = null)
    {
        var ctx = PageTestContext.Create(PermissionClaims.ExchangeRatesRead);
        var api = new Mock<IExchangeRatesApiClient>();
        api.Setup(a => a.GetHistoryAsync(It.IsAny<string>(), It.IsAny<IReadOnlyCollection<string>>(),
                It.IsAny<DateOnly?>(), It.IsAny<DateOnly?>(), It.IsAny<ExchangeRateHistoryInterval?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(answer);
        var state = new Mock<IPageStateService>();
        state.Setup(s => s.LoadAsync<ExchangeRateHistoryPageState>(DashboardPageState.Key(DashboardKind.Finance, ExchangeRateHistoryCard.Widget))).ReturnsAsync(kept);
        var reference = new Mock<IReferenceDataCache>();
        reference.Setup(r => r.CurrenciesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(
        [
            new ExistingCurrency { CurrencyCode = "USD", Name = "US Dollar", Symbol = "$" },
            new ExistingCurrency { CurrencyCode = "EUR", Name = "Euro", Symbol = "€" },
        ]);
        reference.Setup(r => r.CurrencyOptionsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(
        [
            new OdsOption("NOK", "Norwegian krone"),
            new OdsOption("USD", "US Dollar"),
            new OdsOption("EUR", "Euro"),
        ]);
        ctx.Services.AddSingleton(api.Object);
        ctx.Services.AddSingleton(state.Object);
        ctx.Services.AddSingleton(reference.Object);
        ctx.Services.AddSingleton<TimeProvider>(new FakeTimeProvider(new DateTimeOffset(2026, 11, 9, 12, 0, 0, TimeSpan.Zero)));
        return new Harness(ctx, api, state);
    }

    private static ApiResult<ExchangeRateHistory> Ok(ExchangeRateHistory history) =>
        ApiResult<ExchangeRateHistory>.Success(history, HttpStatusCode.OK);

    /// <summary>What the info button says, as its description: the text the foot used to carry.</summary>
    private static string About<T>(IRenderedComponent<T> cut) where T : Microsoft.AspNetCore.Components.IComponent =>
        cut.Find("[id^='hcc-about-']").TextContent;

    private static IRenderedComponent<ExchangeRateHistoryCard> Render(BunitContext ctx, string? main = "NOK", IReadOnlyCollection<string>? held = null) =>
        ctx.Render<ExchangeRateHistoryCard>(p => p
            .Add(c => c.MainCurrencyCode, main)
            .Add(c => c.HeldCurrencyCodes, held ?? []));

    [Fact]
    public async Task No_request_is_made_until_the_main_currency_is_resolved()
    {
        var h = NewContext(Ok(History(("USD", 10m))));
        await using var _ = h.Ctx;

        var cut = Render(h.Ctx, main: null);
        Assert.NotEmpty(cut.FindAll(".odc-skeleton"));
        h.Api.Verify(a => a.GetHistoryAsync(It.IsAny<string>(), It.IsAny<IReadOnlyCollection<string>>(),
            It.IsAny<DateOnly?>(), It.IsAny<DateOnly?>(), It.IsAny<ExchangeRateHistoryInterval?>(), It.IsAny<CancellationToken>()), Times.Never);

        cut.Render(p => p.Add(c => c.MainCurrencyCode, "NOK"));
        cut.WaitForAssertion(() => Assert.Contains("Choose one or more currencies", cut.Markup));
    }

    [Fact]
    public async Task Nothing_is_plotted_until_the_reader_picks_and_the_first_request_asks_twelve_months_of_nothing()
    {
        var h = NewContext(Ok(History(("USD", 10m), ("EUR", 11.5m))));
        await using var _ = h.Ctx;

        var cut = Render(h.Ctx);

        cut.WaitForAssertion(() => Assert.Contains("Choose one or more currencies to see what each is worth in NOK over time.", cut.Markup));
        Assert.Empty(cut.FindAll(".odc-sc-leg"));
        Assert.Equal("NOK per 1 unit · weekly · last 12 months. Rates from Norges Bank (NLOD 2.0).", About(cut));
        h.Api.Verify(a => a.GetHistoryAsync("NOK", It.Is<IReadOnlyCollection<string>>(c => c.Count == 0),
            Today.AddMonths(-12), null, ExchangeRateHistoryInterval.Weekly, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task With_no_rate_against_the_main_currency_the_card_stays_and_says_so()
    {
        var h = NewContext(Ok(History() with { Attribution = null }));
        await using var _ = h.Ctx;

        var cut = Render(h.Ctx);

        cut.WaitForAssertion(() => Assert.Contains("No currency has an exchange rate against NOK yet.", cut.Markup));
        Assert.Equal("NOK per 1 unit · weekly · last 12 months", About(cut));
    }

    [Fact]
    public async Task A_kept_selection_and_period_are_requested_and_plotted()
    {
        var history = History(("USD", 10m), ("EUR", 11.5m)) with
        {
            Interval = ExchangeRateHistoryInterval.Daily,
            Series = [Sampled("EUR", 11.2m, 11.5m)],
        };
        var h = NewContext(Ok(history), new ExchangeRateHistoryPageState
        {
            Codes = ["EUR"],
            Range = new NetWorthRange(NetWorthRangePreset.SixMonths),
        });
        await using var _ = h.Ctx;

        var cut = Render(h.Ctx);

        cut.WaitForAssertion(() => Assert.Contains("EUR · Euro", cut.Find(".odc-sc-leg").TextContent));
        h.Api.Verify(a => a.GetHistoryAsync("NOK", It.Is<IReadOnlyCollection<string>>(c => c.SequenceEqual(new[] { "EUR" })),
            Today.AddMonths(-6), null, It.IsAny<ExchangeRateHistoryInterval?>(), It.IsAny<CancellationToken>()), Times.Once);
        Assert.Contains("NOK per 1 unit · daily · last 6 months", cut.Find("[id^='hcc-about-']").TextContent);
    }

    [Fact]
    public async Task A_pick_is_kept_and_fetches_its_history()
    {
        var h = NewContext(Ok(History(("USD", 10m))));
        await using var _ = h.Ctx;
        var card = h.Ctx.Render<PopoverHost>();

        card.WaitForAssertion(() => card.Find(".odc-ms-trigger"));
        card.Find(".odc-ms-trigger").Click();
        card.Find(".odc-ms-opt input").Change(true);

        h.State.Verify(s => s.QueueSave(DashboardPageState.Key(DashboardKind.Finance, ExchangeRateHistoryCard.Widget),
            It.Is<ExchangeRateHistoryPageState>(k => k.Codes!.SequenceEqual(new[] { "USD" }))), Times.Once);
        h.Api.Verify(a => a.GetHistoryAsync("NOK", It.Is<IReadOnlyCollection<string>>(c => c.SequenceEqual(new[] { "USD" })),
            It.IsAny<DateOnly?>(), It.IsAny<DateOnly?>(), It.IsAny<ExchangeRateHistoryInterval?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task The_head_has_no_glyph_and_no_axis_toggle_and_a_kept_show_choice_is_applied()
    {
        var history = History(("USD", 10m)) with { Series = [Sampled("USD", 10m, 10.5m)] };
        var h = NewContext(Ok(history), new ExchangeRateHistoryPageState { Codes = ["USD"], Scale = OdsStepScale.Indexed });
        await using var _ = h.Ctx;

        var cut = Render(h.Ctx);

        cut.WaitForAssertion(() => Assert.Contains("USD · US Dollar", cut.Find(".odc-sc-leg").TextContent));
        Assert.Empty(cut.FindAll(".odc-ms-glyph"));
        Assert.Empty(cut.FindAll("[aria-label='Y-axis']"));
        // One currency under Change reads as % rather than the rate.
        Assert.Contains(cut.FindAll(".odc-lc-axis text"), t => t.TextContent.EndsWith('%'));
    }

    [Fact]
    public async Task The_settings_dialog_sets_how_the_chart_reads_and_keeps_it_with_the_range()
    {
        var history = History(("USD", 10m)) with { Series = [Sampled("USD", 10m, 10.5m)] };
        var h = NewContext(Ok(history), new ExchangeRateHistoryPageState { Codes = ["USD"] });
        await using var _ = h.Ctx;
        var card = h.Ctx.Render<PopoverHost>();

        card.WaitForAssertion(() => card.Find("[aria-label='Exchange rates chart settings']"));
        card.Find("[aria-label='Exchange rates chart settings']").Click();
        var show = card.FindAll("fieldset.odc-radiofield").Single(f => f.QuerySelector("legend")!.TextContent.Trim() == "Show");
        Assert.Equal(nameof(OdsStepScale.Auto), show.QuerySelectorAll("input[type=radio]").Single(r => r.HasAttribute("checked")).GetAttribute("value"));
        show.QuerySelectorAll("input[type=radio]").Single(r => r.GetAttribute("value") == nameof(OdsStepScale.Indexed)).Change(nameof(OdsStepScale.Indexed));
        card.FindAll("button").First(b => b.TextContent.Trim().EndsWith("Apply", StringComparison.Ordinal)).Click();

        h.State.Verify(s => s.QueueSave(DashboardPageState.Key(DashboardKind.Finance, ExchangeRateHistoryCard.Widget),
            It.Is<ExchangeRateHistoryPageState>(k => k.Scale == OdsStepScale.Indexed && k.Codes!.SequenceEqual(new[] { "USD" }))), Times.AtLeastOnce);
        card.WaitForAssertion(() => Assert.Contains(card.FindAll(".odc-lc-axis text"), t => t.TextContent.EndsWith('%')));
    }

    [Fact]
    public async Task A_kept_resolution_is_requested_and_an_unknown_one_falls_back_to_weekly()
    {
        var h = NewContext(Ok(History(("USD", 10m))), new ExchangeRateHistoryPageState { Interval = ExchangeRateHistoryInterval.Daily });
        await using var _ = h.Ctx;

        var cut = Render(h.Ctx);

        cut.WaitForAssertion(() => h.Api.Verify(a => a.GetHistoryAsync("NOK", It.IsAny<IReadOnlyCollection<string>>(),
            It.IsAny<DateOnly?>(), It.IsAny<DateOnly?>(), ExchangeRateHistoryInterval.Daily, It.IsAny<CancellationToken>()), Times.Once));

        var g = NewContext(Ok(History(("USD", 10m))), new ExchangeRateHistoryPageState { Interval = (ExchangeRateHistoryInterval)99 });
        await using var __ = g.Ctx;

        Render(g.Ctx).WaitForAssertion(() => g.Api.Verify(a => a.GetHistoryAsync("NOK", It.IsAny<IReadOnlyCollection<string>>(),
            It.IsAny<DateOnly?>(), It.IsAny<DateOnly?>(), ExchangeRateHistoryInterval.Weekly, It.IsAny<CancellationToken>()), Times.Once));
    }

    [Fact]
    public async Task A_new_resolution_from_the_settings_refetches_at_it_and_is_kept()
    {
        var history = History(("USD", 10m)) with { Series = [Sampled("USD", 10m, 10.5m)] };
        var h = NewContext(Ok(history), new ExchangeRateHistoryPageState { Codes = ["USD"] });
        await using var _ = h.Ctx;
        var card = h.Ctx.Render<PopoverHost>();
        card.WaitForAssertion(() => card.Find("[aria-label='Exchange rates chart settings']"));
        h.Api.Setup(a => a.GetHistoryAsync(It.IsAny<string>(), It.IsAny<IReadOnlyCollection<string>>(),
                It.IsAny<DateOnly?>(), It.IsAny<DateOnly?>(), It.IsAny<ExchangeRateHistoryInterval?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(history with { Interval = ExchangeRateHistoryInterval.Monthly }));
        h.Api.Invocations.Clear();

        card.Find("[aria-label='Exchange rates chart settings']").Click();
        var resolution = card.FindAll("fieldset.odc-radiofield").Single(f => f.QuerySelector("legend")!.TextContent.Trim() == "Resolution");
        Assert.Equal(nameof(ExchangeRateHistoryInterval.Weekly),
            resolution.QuerySelectorAll("input[type=radio]").Single(r => r.HasAttribute("checked")).GetAttribute("value"));
        resolution.QuerySelectorAll("input[type=radio]").Single(r => r.GetAttribute("value") == nameof(ExchangeRateHistoryInterval.Monthly))
            .Change(nameof(ExchangeRateHistoryInterval.Monthly));
        card.FindAll("button").First(b => b.TextContent.Trim().EndsWith("Apply", StringComparison.Ordinal)).Click();

        card.WaitForAssertion(() => h.Api.Verify(a => a.GetHistoryAsync("NOK", It.IsAny<IReadOnlyCollection<string>>(),
            It.IsAny<DateOnly?>(), It.IsAny<DateOnly?>(), ExchangeRateHistoryInterval.Monthly, It.IsAny<CancellationToken>()), Times.Once));
        h.State.Verify(s => s.QueueSave(DashboardPageState.Key(DashboardKind.Finance, ExchangeRateHistoryCard.Widget),
            It.Is<ExchangeRateHistoryPageState>(k => k.Interval == ExchangeRateHistoryInterval.Monthly)), Times.Once);
        card.WaitForAssertion(() => Assert.Contains("NOK per 1 unit · monthly", card.Find("[id^='hcc-about-']").TextContent));
    }

    [Fact]
    public async Task The_info_button_sits_before_the_settings_and_carries_what_the_foot_did()
    {
        var history = History(("USD", 10m)) with { Series = [Sampled("USD", 10m, 10.5m)] };
        var h = NewContext(Ok(history), new ExchangeRateHistoryPageState { Codes = ["USD"] });
        await using var _ = h.Ctx;

        var cut = Render(h.Ctx);

        cut.WaitForAssertion(() => cut.Find("[aria-label='About these exchange rates']"));
        Assert.Empty(cut.FindAll(".odc-hcc-foot"));
        var buttons = cut.FindAll(".odc-thc-end button").Select(b => b.GetAttribute("aria-label")).ToList();
        Assert.Equal(["About these exchange rates", "Exchange rates chart settings"], buttons);
        var info = cut.Find("[aria-label='About these exchange rates']");
        var description = cut.Find($"#{info.GetAttribute("aria-describedby")}");
        Assert.Equal("NOK per 1 unit · weekly · last 12 months. Rates from Norges Bank (NLOD 2.0).", description.TextContent);
    }

    [Fact]
    public async Task The_value_axis_names_the_base_currency_and_a_change_axis_does_not()
    {
        var history = History(("USD", 0.94m)) with { MainCurrencyCode = "EUR", Series = [Sampled("USD", 0.92m, 0.94m)] };
        var h = NewContext(Ok(history), new ExchangeRateHistoryPageState { Codes = ["USD"], BaseCurrencyCode = "EUR" });
        await using var _ = h.Ctx;

        var cut = Render(h.Ctx);

        cut.WaitForAssertion(() => Assert.Equal("EUR", cut.Find(".odc-sc-unit").TextContent));

        var g = NewContext(Ok(history), new ExchangeRateHistoryPageState { Codes = ["USD"], Scale = OdsStepScale.Indexed });
        await using var __ = g.Ctx;
        var indexed = Render(g.Ctx);

        indexed.WaitForAssertion(() => Assert.Contains("USD · US Dollar", indexed.Find(".odc-sc-leg").TextContent));
        Assert.Empty(indexed.FindAll(".odc-sc-unit"));
    }

    [Fact]
    public async Task An_unknown_kept_show_choice_falls_back_to_automatic()
    {
        var history = History(("USD", 10m)) with { Series = [Sampled("USD", 10m, 10.5m)] };
        var h = NewContext(Ok(history), new ExchangeRateHistoryPageState { Codes = ["USD"], Scale = (OdsStepScale)99 });
        await using var _ = h.Ctx;

        var cut = Render(h.Ctx);

        cut.WaitForAssertion(() => Assert.Contains("USD · US Dollar", cut.Find(".odc-sc-leg").TextContent));
        // Automatic with one line reads Value: the axis carries rates, not %.
        Assert.DoesNotContain(cut.FindAll(".odc-lc-axis text"), t => t.TextContent.EndsWith('%'));
    }

    [Fact]
    public async Task A_kept_value_choice_plots_several_currencies_as_rates()
    {
        var history = History(("USD", 10m), ("EUR", 11.5m)) with
        {
            Series = [Sampled("USD", 10m, 10.5m), Sampled("EUR", 11.2m, 11.5m)],
        };
        var h = NewContext(Ok(history), new ExchangeRateHistoryPageState { Codes = ["USD", "EUR"], Scale = OdsStepScale.Absolute });
        await using var _ = h.Ctx;

        var cut = Render(h.Ctx);

        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".odc-sc-leg").Count));
        // Automatic would index a comparison; Value keeps the rates.
        Assert.DoesNotContain(cut.FindAll(".odc-lc-axis text"), t => t.TextContent.EndsWith('%'));
    }

    [Fact]
    public async Task A_show_only_change_redraws_without_a_request_and_announces_it()
    {
        var history = History(("USD", 10m)) with { Series = [Sampled("USD", 10m, 10.5m)] };
        var h = NewContext(Ok(history), new ExchangeRateHistoryPageState { Codes = ["USD"] });
        await using var _ = h.Ctx;
        var card = h.Ctx.Render<PopoverHost>();
        card.WaitForAssertion(() => card.Find("[aria-label='Exchange rates chart settings']"));
        h.Api.Invocations.Clear();
        h.State.Invocations.Clear();

        card.Find("[aria-label='Exchange rates chart settings']").Click();
        var show = card.FindAll("fieldset.odc-radiofield").Single(f => f.QuerySelector("legend")!.TextContent.Trim() == "Show");
        show.QuerySelectorAll("input[type=radio]").Single(r => r.GetAttribute("value") == nameof(OdsStepScale.Indexed)).Change(nameof(OdsStepScale.Indexed));
        card.FindAll("button").First(b => b.TextContent.Trim().EndsWith("Apply", StringComparison.Ordinal)).Click();

        card.WaitForAssertion(() => Assert.Equal("Exchange-rate chart updated", card.Find("[role=status]").TextContent));
        h.Api.Verify(a => a.GetHistoryAsync(It.IsAny<string>(), It.IsAny<IReadOnlyCollection<string>>(),
            It.IsAny<DateOnly?>(), It.IsAny<DateOnly?>(), It.IsAny<ExchangeRateHistoryInterval?>(), It.IsAny<CancellationToken>()), Times.Never);

        // Opening the settings again empties the region, so the next "updated" is a change and is read again.
        card.Find("[aria-label='Exchange rates chart settings']").Click();
        Assert.Equal("", card.Find("[role=status]").TextContent);
        h.State.Verify(s => s.QueueSave(DashboardPageState.Key(DashboardKind.Finance, ExchangeRateHistoryCard.Widget),
            It.Is<ExchangeRateHistoryPageState>(k => k.Scale == OdsStepScale.Indexed)), Times.Once);
    }

    [Fact]
    public async Task Re_applying_the_same_range_after_a_failed_redraw_asks_again()
    {
        var history = History(("USD", 10m)) with { Series = [Sampled("USD", 10m, 10.5m)] };
        var h = NewContext(Ok(history), new ExchangeRateHistoryPageState { Codes = ["USD"] });
        await using var _ = h.Ctx;
        var card = h.Ctx.Render<PopoverHost>();
        card.WaitForAssertion(() => card.Find("[aria-label='Exchange rates chart settings']"));

        // A pick whose redraw fails: the chart stays, with the inline alert.
        h.Api.Setup(a => a.GetHistoryAsync(It.IsAny<string>(), It.IsAny<IReadOnlyCollection<string>>(),
                It.IsAny<DateOnly?>(), It.IsAny<DateOnly?>(), It.IsAny<ExchangeRateHistoryInterval?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<ExchangeRateHistory>.Failure(new HttpRequestException("down")));
        card.Find(".odc-ms-trigger").Click();
        card.Find(".odc-ms-opt input").Change(false);
        card.WaitForAssertion(() => card.Find(".odc-hcc-refetch"));
        h.Api.Invocations.Clear();
        h.Api.Setup(a => a.GetHistoryAsync(It.IsAny<string>(), It.IsAny<IReadOnlyCollection<string>>(),
                It.IsAny<DateOnly?>(), It.IsAny<DateOnly?>(), It.IsAny<ExchangeRateHistoryInterval?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(history));

        card.Find("[aria-label='Exchange rates chart settings']").Click();
        card.FindAll("button").First(b => b.TextContent.Trim().EndsWith("Apply", StringComparison.Ordinal)).Click();

        card.WaitForAssertion(() => Assert.Empty(card.FindAll(".odc-hcc-refetch")));
        h.Api.Verify(a => a.GetHistoryAsync(It.IsAny<string>(), It.IsAny<IReadOnlyCollection<string>>(),
            It.IsAny<DateOnly?>(), It.IsAny<DateOnly?>(), It.IsAny<ExchangeRateHistoryInterval?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task A_kept_base_currency_is_requested_and_named_and_a_pick_equal_to_it_is_left_out()
    {
        var history = History(("USD", 0.94m)) with { MainCurrencyCode = "EUR", Series = [Sampled("USD", 0.92m, 0.94m)] };
        var h = NewContext(Ok(history), new ExchangeRateHistoryPageState { Codes = ["USD", "EUR"], BaseCurrencyCode = "EUR" });
        await using var _ = h.Ctx;

        var cut = Render(h.Ctx);

        cut.WaitForAssertion(() => Assert.Contains("USD · US Dollar", cut.Find(".odc-sc-leg").TextContent));
        h.Api.Verify(a => a.GetHistoryAsync("EUR", It.Is<IReadOnlyCollection<string>>(c => c.SequenceEqual(new[] { "USD" })),
            It.IsAny<DateOnly?>(), It.IsAny<DateOnly?>(), It.IsAny<ExchangeRateHistoryInterval?>(), It.IsAny<CancellationToken>()), Times.Once);
        Assert.Contains("EUR per 1 unit", cut.Find("[id^='hcc-about-']").TextContent);
    }

    [Fact]
    public async Task A_kept_base_currency_no_longer_active_falls_back_to_the_main_currency()
    {
        var h = NewContext(Ok(History(("USD", 10m))), new ExchangeRateHistoryPageState { BaseCurrencyCode = "XAU" });
        await using var _ = h.Ctx;

        var cut = Render(h.Ctx);

        cut.WaitForAssertion(() => Assert.Contains("Choose one or more currencies", cut.Markup));
        h.Api.Verify(a => a.GetHistoryAsync("NOK", It.IsAny<IReadOnlyCollection<string>>(),
            It.IsAny<DateOnly?>(), It.IsAny<DateOnly?>(), It.IsAny<ExchangeRateHistoryInterval?>(), It.IsAny<CancellationToken>()), Times.Once);
        h.Api.Verify(a => a.GetHistoryAsync("XAU", It.IsAny<IReadOnlyCollection<string>>(),
            It.IsAny<DateOnly?>(), It.IsAny<DateOnly?>(), It.IsAny<ExchangeRateHistoryInterval?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task A_new_base_from_the_settings_refetches_in_it_and_is_kept_and_the_main_currency_is_kept_as_none()
    {
        var h = NewContext(Ok(History(("USD", 10m))), new ExchangeRateHistoryPageState { Codes = ["USD"] });
        await using var _ = h.Ctx;
        var card = h.Ctx.Render<PopoverHost>();
        card.WaitForAssertion(() => card.Find("[aria-label='Exchange rates chart settings']"));

        card.Find("[aria-label='Exchange rates chart settings']").Click();
        var select = card.FindComponent<OdsCurrencySelect>();
        Assert.Equal("NOK", select.Instance.Value);
        await card.InvokeAsync(() => select.Instance.ValueChanged.InvokeAsync("EUR"));
        card.FindAll("button").First(b => b.TextContent.Trim().EndsWith("Apply", StringComparison.Ordinal)).Click();

        card.WaitForAssertion(() => h.Api.Verify(a => a.GetHistoryAsync("EUR", It.IsAny<IReadOnlyCollection<string>>(),
            It.IsAny<DateOnly?>(), It.IsAny<DateOnly?>(), It.IsAny<ExchangeRateHistoryInterval?>(), It.IsAny<CancellationToken>()), Times.Once));
        h.State.Verify(s => s.QueueSave(DashboardPageState.Key(DashboardKind.Finance, ExchangeRateHistoryCard.Widget),
            It.Is<ExchangeRateHistoryPageState>(k => k.BaseCurrencyCode == "EUR")), Times.Once);

        // Back to the main currency: kept as none, so a later change in Preferences carries through.
        card.Find("[aria-label='Exchange rates chart settings']").Click();
        select = card.FindComponent<OdsCurrencySelect>();
        await card.InvokeAsync(() => select.Instance.ValueChanged.InvokeAsync("NOK"));
        card.FindAll("button").First(b => b.TextContent.Trim().EndsWith("Apply", StringComparison.Ordinal)).Click();

        card.WaitForAssertion(() => h.State.Verify(s => s.QueueSave(DashboardPageState.Key(DashboardKind.Finance, ExchangeRateHistoryCard.Widget),
            It.Is<ExchangeRateHistoryPageState>(k => k.BaseCurrencyCode == null && k.Codes!.Count == 1)), Times.Once));
    }

    [Fact]
    public async Task A_kept_base_in_another_case_is_matched_to_the_active_code()
    {
        var h = NewContext(Ok(History(("USD", 0.94m)) with { MainCurrencyCode = "EUR" }), new ExchangeRateHistoryPageState { BaseCurrencyCode = "eur" });
        await using var _ = h.Ctx;

        var cut = Render(h.Ctx);

        cut.WaitForAssertion(() => h.Api.Verify(a => a.GetHistoryAsync("EUR", It.IsAny<IReadOnlyCollection<string>>(),
            It.IsAny<DateOnly?>(), It.IsAny<DateOnly?>(), It.IsAny<ExchangeRateHistoryInterval?>(), It.IsAny<CancellationToken>()), Times.Once));
    }

    [Fact]
    public async Task A_new_base_equal_to_the_only_pick_asks_for_no_codes()
    {
        var history = History(("EUR", 11.5m)) with { Series = [Sampled("EUR", 11.2m, 11.5m)] };
        var h = NewContext(Ok(history), new ExchangeRateHistoryPageState { Codes = ["EUR"] });
        await using var _ = h.Ctx;
        var card = h.Ctx.Render<PopoverHost>();
        card.WaitForAssertion(() => card.Find("[aria-label='Exchange rates chart settings']"));
        h.Api.Setup(a => a.GetHistoryAsync(It.IsAny<string>(), It.IsAny<IReadOnlyCollection<string>>(),
                It.IsAny<DateOnly?>(), It.IsAny<DateOnly?>(), It.IsAny<ExchangeRateHistoryInterval?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(History(("NOK", 0.087m)) with { MainCurrencyCode = "EUR" }));

        card.Find("[aria-label='Exchange rates chart settings']").Click();
        var select = card.FindComponent<OdsCurrencySelect>();
        await card.InvokeAsync(() => select.Instance.ValueChanged.InvokeAsync("EUR"));
        card.FindAll("button").First(b => b.TextContent.Trim().EndsWith("Apply", StringComparison.Ordinal)).Click();

        card.WaitForAssertion(() => h.Api.Verify(a => a.GetHistoryAsync("EUR", It.Is<IReadOnlyCollection<string>>(c => c.Count == 0),
            It.IsAny<DateOnly?>(), It.IsAny<DateOnly?>(), It.IsAny<ExchangeRateHistoryInterval?>(), It.IsAny<CancellationToken>()), Times.Once));
        card.WaitForAssertion(() => Assert.Contains("Choose one or more currencies to see what each is worth in EUR over time.", card.Markup));
    }

    [Fact]
    public async Task A_base_change_whose_redraw_fails_keeps_the_chart_and_retry_asks_in_the_new_base()
    {
        var history = History(("USD", 10m)) with { Series = [Sampled("USD", 10m, 10.5m)] };
        var h = NewContext(Ok(history), new ExchangeRateHistoryPageState { Codes = ["USD"] });
        await using var _ = h.Ctx;
        var card = h.Ctx.Render<PopoverHost>();
        card.WaitForAssertion(() => card.Find("[aria-label='Exchange rates chart settings']"));
        h.Api.Setup(a => a.GetHistoryAsync(It.IsAny<string>(), It.IsAny<IReadOnlyCollection<string>>(),
                It.IsAny<DateOnly?>(), It.IsAny<DateOnly?>(), It.IsAny<ExchangeRateHistoryInterval?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<ExchangeRateHistory>.Failure(new HttpRequestException("down")));

        card.Find("[aria-label='Exchange rates chart settings']").Click();
        var select = card.FindComponent<OdsCurrencySelect>();
        await card.InvokeAsync(() => select.Instance.ValueChanged.InvokeAsync("EUR"));
        card.FindAll("button").First(b => b.TextContent.Trim().EndsWith("Apply", StringComparison.Ordinal)).Click();

        // The chart the reader had stays, with the inline alert.
        card.WaitForAssertion(() => card.Find(".odc-hcc-refetch"));
        Assert.Contains("USD · US Dollar", card.Find(".odc-sc-leg").TextContent);

        h.Api.Invocations.Clear();
        h.Api.Setup(a => a.GetHistoryAsync(It.IsAny<string>(), It.IsAny<IReadOnlyCollection<string>>(),
                It.IsAny<DateOnly?>(), It.IsAny<DateOnly?>(), It.IsAny<ExchangeRateHistoryInterval?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(History(("USD", 0.94m)) with { MainCurrencyCode = "EUR", Series = [Sampled("USD", 0.92m, 0.94m)] }));
        card.Find(".odc-hcc-refetch button").Click();

        card.WaitForAssertion(() => Assert.Empty(card.FindAll(".odc-hcc-refetch")));
        h.Api.Verify(a => a.GetHistoryAsync("EUR", It.IsAny<IReadOnlyCollection<string>>(),
            It.IsAny<DateOnly?>(), It.IsAny<DateOnly?>(), It.IsAny<ExchangeRateHistoryInterval?>(), It.IsAny<CancellationToken>()), Times.Once);
        Assert.Contains("EUR per 1 unit", card.Find("[id^='hcc-about-']").TextContent);
    }

    private sealed class PopoverHost : Microsoft.AspNetCore.Components.ComponentBase
    {
        protected override void BuildRenderTree(Microsoft.AspNetCore.Components.Rendering.RenderTreeBuilder builder)
        {
            builder.OpenComponent<MudBlazor.MudPopoverProvider>(0);
            builder.CloseComponent();
            builder.OpenComponent<MudBlazor.MudDialogProvider>(3);
            builder.CloseComponent();
            builder.OpenComponent<ExchangeRateHistoryCard>(1);
            builder.AddComponentParameter(2, nameof(ExchangeRateHistoryCard.MainCurrencyCode), "NOK");
            builder.CloseComponent();
        }
    }

    [Fact]
    public async Task A_failed_load_offers_a_retry()
    {
        var h = NewContext(ApiResult<ExchangeRateHistory>.Failure(new HttpRequestException("down")));
        await using var _ = h.Ctx;

        var cut = Render(h.Ctx);

        cut.WaitForAssertion(() => Assert.Contains("Couldn’t load the exchange-rate history.", cut.Find("[role=alert]").TextContent));
        h.Api.Setup(a => a.GetHistoryAsync(It.IsAny<string>(), It.IsAny<IReadOnlyCollection<string>>(),
                It.IsAny<DateOnly?>(), It.IsAny<DateOnly?>(), It.IsAny<ExchangeRateHistoryInterval?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(History(("USD", 10m))));
        cut.Find("[role=alert] button").Click();
        cut.WaitForAssertion(() => Assert.Contains("Choose one or more currencies", cut.Markup));
    }

    [Fact]
    public async Task A_kept_selection_past_the_cap_requests_only_the_first_four_and_a_gone_code_is_not_plotted()
    {
        var h = NewContext(Ok(History(("USD", 10m), ("EUR", 11.5m))), new ExchangeRateHistoryPageState
        {
            Codes = ["GONE", "USD", "EUR", "SEK", "GBP"],
        });
        await using var _ = h.Ctx;

        var cut = Render(h.Ctx);

        cut.WaitForAssertion(() => Assert.Contains("USD", cut.Find(".odc-sc-legend").TextContent));
        h.Api.Verify(a => a.GetHistoryAsync("NOK",
            It.Is<IReadOnlyCollection<string>>(c => c.Count == OdsTermHistoryChart.DefaultPalette.Count && c.SequenceEqual(new[] { "GONE", "USD", "EUR", "SEK" })),
            It.IsAny<DateOnly?>(), It.IsAny<DateOnly?>(), It.IsAny<ExchangeRateHistoryInterval?>(), It.IsAny<CancellationToken>()), Times.Once);
        // USD and EUR are still offered and plotted; GONE is no longer offered, so it is dropped from the plot.
        Assert.DoesNotContain("GONE", cut.Markup);
    }

    [Fact]
    public async Task A_failed_redraw_keeps_the_chart_and_says_so_inline()
    {
        var h = NewContext(Ok(History(("USD", 10m))));
        await using var _ = h.Ctx;
        var card = h.Ctx.Render<PopoverHost>();
        card.WaitForAssertion(() => card.Find(".odc-ms-trigger"));
        h.Api.Setup(a => a.GetHistoryAsync(It.IsAny<string>(), It.IsAny<IReadOnlyCollection<string>>(),
                It.IsAny<DateOnly?>(), It.IsAny<DateOnly?>(), It.IsAny<ExchangeRateHistoryInterval?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<ExchangeRateHistory>.Failure(new HttpRequestException("down")));

        card.Find(".odc-ms-trigger").Click();
        card.Find(".odc-ms-opt input").Change(true);

        card.WaitForAssertion(() => Assert.Contains("Couldn’t update the chart.", card.Find(".odc-hcc-refetch[role=alert]").TextContent));
        Assert.NotEmpty(card.FindAll(".odc-ms-trigger"));
        Assert.Empty(card.FindAll(".odc-skeleton"));
    }

    [Fact]
    public async Task The_live_region_stays_and_announces_loading_then_the_redraw()
    {
        var h = NewContext(Ok(History(("USD", 10m))));
        await using var _ = h.Ctx;
        var slow = new TaskCompletionSource<ApiResult<ExchangeRateHistory>>();
        h.Api.Setup(a => a.GetHistoryAsync(It.IsAny<string>(), It.IsAny<IReadOnlyCollection<string>>(),
                It.IsAny<DateOnly?>(), It.IsAny<DateOnly?>(), It.IsAny<ExchangeRateHistoryInterval?>(), It.IsAny<CancellationToken>()))
            .Returns(slow.Task);

        var cut = Render(h.Ctx, main: null);
        var region = cut.Find("[role=status]");
        Assert.Equal("", region.TextContent);

        cut.Render(p => p.Add(c => c.MainCurrencyCode, "NOK"));
        cut.WaitForAssertion(() => Assert.Equal("Loading exchange rates", cut.Find("[role=status]").TextContent));
        slow.SetResult(Ok(History(("USD", 10m))));
        cut.WaitForAssertion(() => Assert.Equal("", cut.Find("[role=status]").TextContent));
    }

    [Fact]
    public void The_picker_offers_held_currencies_first_each_with_its_rate_now()
    {
        var history = History(("CHF", 12m), ("EUR", 11.5m), ("USD", 10.25m)) with { Series = [Sampled("USD", 10m, 10.25m)] };

        var series = ExchangeRateHistoryCard.BuildSeries(history, ["USD", "EUR"], new Dictionary<string, string> { ["USD"] = "US Dollar" });

        Assert.Equal(["EUR", "USD", "CHF"], series.Select(s => s.Key));
        var usd = series[1];
        Assert.Equal("USD · US Dollar", usd.Label);
        Assert.Equal("1 USD = 10.2500 NOK", usd.Value);
        Assert.Equal("rate:NOK", usd.Group);
        Assert.Equal([10m, 10.25m], usd.Points.Select(p => p.Value));
        // Not requested: only its rate now, enough for the picker's row.
        Assert.Equal([(Today, (decimal?)12m)], series[2].Points.Select(p => (p.Date, p.Value)));
    }

    [Theory]
    [InlineData(NetWorthRangePreset.SixMonths, "2026-05-09", null)]
    [InlineData(NetWorthRangePreset.TwelveMonths, "2025-11-09", null)]
    [InlineData(NetWorthRangePreset.All, null, null)]
    public void A_preset_sends_only_its_start(NetWorthRangePreset preset, string? from, string? to)
    {
        var window = ExchangeRateHistoryCard.RequestWindow(new NetWorthRange(preset), Today);

        Assert.Equal(from is null ? null : DateOnly.Parse(from), window.From);
        Assert.Equal(to is null ? null : DateOnly.Parse(to), window.To);
    }

    [Fact]
    public void A_custom_range_sends_its_ends_and_the_about_note_names_the_dates()
    {
        var range = new NetWorthRange(NetWorthRangePreset.Custom, new DateOnly(2025, 1, 1), new DateOnly(2025, 6, 30));

        Assert.Equal((range.From, range.To), ExchangeRateHistoryCard.RequestWindow(range, Today));
        var history = History() with { From = new DateOnly(2025, 1, 1), To = new DateOnly(2025, 6, 30), Interval = ExchangeRateHistoryInterval.Weekly };
        Assert.Equal("NOK per 1 unit · weekly · 2025-01-01 – 2025-06-30", ExchangeRateHistoryCard.AboutUnitFor(history, range));
    }

    [Theory]
    [InlineData(ExchangeRateHistoryInterval.Daily, "daily")]
    [InlineData(ExchangeRateHistoryInterval.Weekly, "weekly")]
    [InlineData(ExchangeRateHistoryInterval.Monthly, "monthly")]
    [InlineData(ExchangeRateHistoryInterval.Yearly, "yearly")]
    public void The_about_note_names_each_resolution(ExchangeRateHistoryInterval interval, string word)
    {
        var history = History() with { Interval = interval };

        Assert.Equal($"NOK per 1 unit · {word} · last 12 months",
            ExchangeRateHistoryCard.AboutUnitFor(history, new NetWorthRange(NetWorthRangePreset.TwelveMonths)));
    }

    [Theory]
    [InlineData(10.488, "10.5")]
    [InlineData(1.23456, "1.23")]
    [InlineData(0.0956123, "0.0956")]
    public void Axis_ticks_carry_fewer_decimals_the_larger_the_rate(double value, string expected) =>
        Assert.Equal(expected, ExchangeRateHistoryCard.AxisFormat((decimal)value));
}
