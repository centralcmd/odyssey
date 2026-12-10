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
using Odyssey.Client.Pages.Finance.Instruments;
using Odyssey.Client.Services;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Finance;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// The dashboard's instrument-price card (Odyssey Design System · Dashboard.jsx InstrumentPriceHistoryCard, on
/// HistoryChartCard.jsx): no request before Home resolves the main currency, nothing plotted until the reader
/// picks, the picker's order and its leaving out an unconvertible instrument (counted in the info note), the
/// kept selection and its cap, the settings' instrument wording, a new base, and the error state.
/// </summary>
public class InstrumentPriceHistoryCardTests
{
    static InstrumentPriceHistoryCardTests() => BunitContext.DefaultWaitTimeout = TimeSpan.FromSeconds(10);

    private static readonly DateOnly Today = new(2026, 11, 9);
    private static readonly Guid Equinor = Guid.Parse("00000000-0000-0000-0000-0000000000a1");
    private static readonly Guid Apple = Guid.Parse("00000000-0000-0000-0000-0000000000a2");
    private static readonly Guid Yen = Guid.Parse("00000000-0000-0000-0000-0000000000a3");

    private static InstrumentPriceHistoryAvailable Available(Guid id, string symbol, string name, string currency, decimal? close, bool unconvertible = false) => new()
    {
        InstrumentId = id,
        Symbol = symbol,
        Name = name,
        NativeCurrencyCode = currency,
        LatestTradingDate = Today,
        LatestClose = close,
        Unconvertible = unconvertible,
    };

    private static InstrumentPriceHistory History(params InstrumentPriceHistoryAvailable[] available) => new()
    {
        MainCurrencyCode = "NOK",
        From = Today.AddMonths(-12),
        To = Today,
        Interval = ExchangeRateHistoryInterval.Weekly,
        Available = [.. available],
        Attributions = ["Tiingo"],
        IncludesManual = true,
    };

    private static InstrumentPriceHistorySeries Sampled(Guid id, params decimal[] closes) => new()
    {
        InstrumentId = id,
        Points = [.. closes.Select((c, i) => new InstrumentPriceHistoryPoint { Date = Today.AddDays(-7 * (closes.Length - 1 - i)), Close = c })],
    };

    private static InstrumentPriceHistory Default => History(
        Available(Equinor, "EQNR", "Equinor", "NOK", 270m),
        Available(Apple, "AAPL", "Apple", "USD", 2_300m),
        Available(Yen, "7203", "Toyota", "JPY", null, unconvertible: true));

    private sealed record Harness(BunitContext Ctx, Mock<IInstrumentsApiClient> Api, Mock<IPageStateService> State);

    private static Harness NewContext(ApiResult<InstrumentPriceHistory> answer, InstrumentPriceHistoryPageState? kept = null)
    {
        var ctx = PageTestContext.Create(PermissionClaims.InstrumentPricesRead);
        var api = new Mock<IInstrumentsApiClient>();
        api.Setup(a => a.GetHistoryAsync(It.IsAny<string>(), It.IsAny<IReadOnlyCollection<Guid>>(),
                It.IsAny<DateOnly?>(), It.IsAny<DateOnly?>(), It.IsAny<ExchangeRateHistoryInterval?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(answer);
        var state = new Mock<IPageStateService>();
        state.Setup(s => s.LoadAsync<InstrumentPriceHistoryPageState>(DashboardPageState.Key(DashboardKind.Finance, InstrumentPriceHistoryCard.Widget))).ReturnsAsync(kept);
        var reference = new Mock<IReferenceDataCache>();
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

    private static ApiResult<InstrumentPriceHistory> Ok(InstrumentPriceHistory history) =>
        ApiResult<InstrumentPriceHistory>.Success(history, HttpStatusCode.OK);

    private static IRenderedComponent<InstrumentPriceHistoryCard> Render(BunitContext ctx, string? main = "NOK") =>
        ctx.Render<InstrumentPriceHistoryCard>(p => p.Add(c => c.MainCurrencyCode, main));

    private sealed class PopoverHost : Microsoft.AspNetCore.Components.ComponentBase
    {
        protected override void BuildRenderTree(Microsoft.AspNetCore.Components.Rendering.RenderTreeBuilder builder)
        {
            builder.OpenComponent<MudBlazor.MudPopoverProvider>(0);
            builder.CloseComponent();
            builder.OpenComponent<MudBlazor.MudDialogProvider>(1);
            builder.CloseComponent();
            builder.OpenComponent<InstrumentPriceHistoryCard>(2);
            builder.AddComponentParameter(3, nameof(InstrumentPriceHistoryCard.MainCurrencyCode), "NOK");
            builder.CloseComponent();
        }
    }

    private static void VerifyRequested(Harness h, string currency, Func<IReadOnlyCollection<Guid>, bool> ids,
        ExchangeRateHistoryInterval? interval = null) =>
        h.Api.Verify(a => a.GetHistoryAsync(currency, It.Is<IReadOnlyCollection<Guid>>(c => ids(c)),
            It.IsAny<DateOnly?>(), It.IsAny<DateOnly?>(), It.Is<ExchangeRateHistoryInterval?>(i => interval == null || i == interval),
            It.IsAny<CancellationToken>()), Times.Once);

    [Fact]
    public async Task No_request_is_made_until_the_main_currency_is_resolved()
    {
        var h = NewContext(Ok(Default));
        await using var _ = h.Ctx;

        var cut = Render(h.Ctx, main: null);
        Assert.NotEmpty(cut.FindAll(".odc-skeleton"));
        h.Api.Verify(a => a.GetHistoryAsync(It.IsAny<string>(), It.IsAny<IReadOnlyCollection<Guid>>(),
            It.IsAny<DateOnly?>(), It.IsAny<DateOnly?>(), It.IsAny<ExchangeRateHistoryInterval?>(), It.IsAny<CancellationToken>()), Times.Never);

        cut.Render(p => p.Add(c => c.MainCurrencyCode, "NOK"));
        cut.WaitForAssertion(() => Assert.Contains("Choose one or more instruments", cut.Markup));
    }

    [Fact]
    public async Task The_first_request_asks_twelve_weekly_months_of_nothing_and_the_note_counts_the_left_out()
    {
        var h = NewContext(Ok(Default));
        await using var _ = h.Ctx;

        var cut = Render(h.Ctx);

        cut.WaitForAssertion(() => Assert.Contains("Choose one or more instruments to see what each has been worth in NOK over time.", cut.Markup));
        Assert.Empty(cut.FindAll(".odc-sc-leg"));
        Assert.Equal(
            "NOK per 1 unit · weekly · last 12 months. Closing prices, converted at each day’s exchange rate. "
            + "Prices from Tiingo and entered by hand. 1 instrument has no exchange rate into NOK and isn’t listed.",
            cut.Find("[id^='hcc-about-']").TextContent);
        h.Api.Verify(a => a.GetHistoryAsync("NOK", It.Is<IReadOnlyCollection<Guid>>(c => c.Count == 0),
            Today.AddMonths(-12), null, ExchangeRateHistoryInterval.Weekly, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task With_no_priced_instrument_the_card_stays_and_says_so()
    {
        var h = NewContext(Ok(History() with { Attributions = [], IncludesManual = false }));
        await using var _ = h.Ctx;

        var cut = Render(h.Ctx);

        cut.WaitForAssertion(() => Assert.Contains("No instrument has a price that can be shown in NOK yet.", cut.Markup));
    }

    [Fact]
    public void The_picker_keeps_the_servers_order_leaves_out_the_unconvertible_and_names_by_symbol()
    {
        var history = Default with { Series = [Sampled(Apple, 2_100m, 2_300m)] };

        var series = InstrumentPriceHistoryCard.BuildSeries(history);

        Assert.Equal([Equinor.ToString(), Apple.ToString()], series.Select(s => s.Key));
        Assert.Equal("EQNR · Equinor", series[0].Label);
        Assert.Equal("270.00 NOK", series[0].Value);
        Assert.Single(series[0].Points);
        Assert.Equal(2, series[1].Points.Count);
        Assert.All(series, s => Assert.Equal("price:NOK", s.Group));
    }

    [Fact]
    public async Task A_kept_selection_is_requested_and_plotted_and_past_the_cap_only_the_first_four_are_asked()
    {
        var kept = new InstrumentPriceHistoryPageState
        {
            Ids = [Apple, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()],
            Range = new NetWorthRange(NetWorthRangePreset.SixMonths),
        };
        var h = NewContext(Ok(Default with { Series = [Sampled(Apple, 2_100m, 2_300m)] }), kept);
        await using var _ = h.Ctx;

        var cut = Render(h.Ctx);

        cut.WaitForAssertion(() => Assert.Contains("AAPL · Apple", cut.Find(".odc-sc-leg").TextContent));
        h.Api.Verify(a => a.GetHistoryAsync("NOK",
            It.Is<IReadOnlyCollection<Guid>>(c => c.Count == InstrumentPriceHistoryQuery.MaxInstruments && c.First() == Apple),
            Today.AddMonths(-6), null, ExchangeRateHistoryInterval.Weekly, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task A_pick_is_kept_and_fetches_its_history()
    {
        var h = NewContext(Ok(Default));
        await using var _ = h.Ctx;
        var card = h.Ctx.Render<PopoverHost>();

        card.WaitForAssertion(() => card.Find(".odc-ms-trigger"));
        card.Find(".odc-ms-trigger").Click();
        card.Find(".odc-ms-opt input").Change(true);

        h.State.Verify(s => s.QueueSave(DashboardPageState.Key(DashboardKind.Finance, InstrumentPriceHistoryCard.Widget),
            It.Is<InstrumentPriceHistoryPageState>(k => k.Ids!.SequenceEqual(new[] { Equinor }))), Times.Once);
        VerifyRequested(h, "NOK", c => c.SequenceEqual(new[] { Equinor }));
    }

    [Fact]
    public async Task The_settings_speak_of_instruments_and_a_new_base_refetches_in_it_and_is_kept()
    {
        var h = NewContext(Ok(Default));
        await using var _ = h.Ctx;
        var card = h.Ctx.Render<PopoverHost>();
        card.WaitForAssertion(() => card.Find("[aria-label='Instrument prices chart settings']"));

        card.Find("[aria-label='Instrument prices chart settings']").Click();
        Assert.Contains("Instrument prices chart", card.Markup);
        Assert.Contains("Prices are shown in this currency. Defaults to your main currency (NOK).", card.Markup);
        Assert.Contains("A point per trading day", card.Markup);
        Assert.Contains("Value for one instrument, change when comparing several", card.Markup);
        Assert.DoesNotContain("A point per business day", card.Markup);

        h.Api.Setup(a => a.GetHistoryAsync(It.IsAny<string>(), It.IsAny<IReadOnlyCollection<Guid>>(),
                It.IsAny<DateOnly?>(), It.IsAny<DateOnly?>(), It.IsAny<ExchangeRateHistoryInterval?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(Default with { MainCurrencyCode = "USD" }));
        var monthly = card.FindAll("fieldset.odc-radiofield").Single(f => f.QuerySelector("legend")!.TextContent.Trim() == "Resolution")
            .QuerySelectorAll("input[type=radio]").Single(r => r.GetAttribute("value") == nameof(ExchangeRateHistoryInterval.Monthly));
        monthly.Change(nameof(ExchangeRateHistoryInterval.Monthly));
        await card.InvokeAsync(() => card.FindComponent<OdsCurrencySelect>().Instance.ValueChanged.InvokeAsync("USD"));
        card.FindAll("button").First(b => b.TextContent.Trim().EndsWith("Apply", StringComparison.Ordinal)).Click();

        card.WaitForAssertion(() => VerifyRequested(h, "USD", _ => true, ExchangeRateHistoryInterval.Monthly));
        h.State.Verify(s => s.QueueSave(DashboardPageState.Key(DashboardKind.Finance, InstrumentPriceHistoryCard.Widget),
            It.Is<InstrumentPriceHistoryPageState>(k => k.BaseCurrencyCode == "USD" && k.Interval == ExchangeRateHistoryInterval.Monthly)), Times.Once);
    }

    [Fact]
    public async Task A_failed_load_offers_a_retry()
    {
        var h = NewContext(ApiResult<InstrumentPriceHistory>.Failure(new HttpRequestException("down")));
        await using var _ = h.Ctx;

        var cut = Render(h.Ctx);

        cut.WaitForAssertion(() => Assert.Contains("Couldn’t load the instrument-price history.", cut.Find("[role=alert]").TextContent));
        h.Api.Setup(a => a.GetHistoryAsync(It.IsAny<string>(), It.IsAny<IReadOnlyCollection<Guid>>(),
                It.IsAny<DateOnly?>(), It.IsAny<DateOnly?>(), It.IsAny<ExchangeRateHistoryInterval?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(Default));
        cut.Find("[role=alert] button").Click();
        cut.WaitForAssertion(() => Assert.Contains("Choose one or more instruments", cut.Markup));
    }

    [Theory]
    [InlineData(true, true, "Prices from Tiingo and entered by hand")]
    [InlineData(true, false, "Prices from Tiingo")]
    [InlineData(false, true, "Prices entered by hand")]
    [InlineData(false, false, null)]
    public void The_sources_line_names_what_is_in_play(bool fetched, bool manual, string? expected)
    {
        var history = History() with { Attributions = fetched ? ["Tiingo"] : [], IncludesManual = manual };

        Assert.Equal(expected, InstrumentPriceHistoryCard.SourcesLine(history));
    }
}
