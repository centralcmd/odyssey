using System.Net;
using Bunit;
using Moq;
using Odyssey.ApiClient;
using Odyssey.Client.Components;
using Odyssey.Client.Pages.Finance;
using Odyssey.Dtos.Finance;
using Xunit;
using static Odyssey.Client.Tests.FinanceDashboardHarness;

namespace Odyssey.Client.Tests;

/// <summary>
/// The dashboard's net worth must come from <c>GET /api/accounts/totals</c>, never from a
/// client-side aggregate over the accounts list, and its chart from <c>GET /api/accounts/net-worth-history</c>
/// alone.
///
/// <para>
/// The page was transcribed from the design specimen (<c>Odyssey Design System ·
/// Dashboard.jsx</c>), whose mock data was single-currency and had no value estimates, so its
/// <c>accounts.reduce((s, a) =&gt; s + a.balance, 0)</c> was correct there. Carried into the real
/// contracts it was not: it added unlike currencies as bare numbers, ignored the in-force estimate
/// replace policy (issue #182 §9), counted <c>AccountType.Unknown</c>, and could not know which
/// accounts had no rate to the main currency. The page is rendered through <see cref="FinanceDashboardHarness"/>
/// against a faked API; the series rules are tested on <see cref="DashboardFigures"/> directly.
/// </para>
/// </summary>
public class DashboardNetWorthTests
{
    private static readonly Guid Savings = Guid.Parse("33333333-3333-3333-3333-333333333333");

    [Fact]
    public async Task The_figure_is_the_servers_total_in_the_main_currency_never_a_sum_of_balances()
    {
        await using var harness = new Harness();
        harness.AnswerAccounts(Account("Checking", 100m, "NOK"), Account("Savings", 200m, "EUR"));
        harness.AnswerTotals(new AccountTotals { MainCurrencyCode = "NOK", NetWorth = 48_260m, TotalAssets = 48_260m, TotalLiabilities = 0m });

        var page = await harness.LoadAsync();

        harness.Accounts.Verify(a => a.GetTotalsAsync("NOK", It.IsAny<CancellationToken>()), Times.Once);
        var header = page.FindComponent<PageHeader>().Markup;
        Assert.Contains($"Net worth {OdsMoney.Format(48_260m, "NOK", 2)} across 2 accounts", header, StringComparison.Ordinal);
        Assert.DoesNotContain(OdsMoney.Format(300m, "NOK", 2), header, StringComparison.Ordinal);
        Assert.DoesNotContain("$", header, StringComparison.Ordinal);
    }

    /// <summary>
    /// A figure the server did not give us is withheld, not replaced. Substituting the old naive sum
    /// on a failed call would reintroduce the defect exactly when it is least visible — the reader
    /// would see a plausible number with nothing marking it as a fallback.
    /// </summary>
    [Fact]
    public async Task A_failed_totals_call_shows_no_figure_and_the_rollup_says_why()
    {
        await using var harness = new Harness();
        harness.AnswerAccounts(Account("Checking", 100m, "NOK"), Account("Savings", 200m, "NOK"));
        harness.AnswerTotals(null);

        var page = await harness.LoadAsync();

        var header = page.FindComponent<PageHeader>();
        Assert.Contains("2 accounts · net worth unavailable", header.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("Net worth " + OdsMoney.Format(300m, "NOK", 2), header.Markup, StringComparison.Ordinal);
        Assert.Contains(Problems(page), p => p.Message.StartsWith("Net worth could not be calculated", StringComparison.Ordinal));
    }

    /// <summary>
    /// Accounts with no rate to the main currency contribute 0, so the headline is understated.
    /// The server names them; the header has to pass them on rather than swallow them.
    /// </summary>
    [Fact]
    public async Task Unconverted_accounts_are_surfaced_in_the_problem_rollup()
    {
        await using var harness = new Harness();
        harness.AnswerTotals(new AccountTotals
        {
            MainCurrencyCode = "NOK",
            NetWorth = 0m,
            TotalAssets = 0m,
            TotalLiabilities = 0m,
            UnconvertedAccounts = [new UnconvertedAccount { AccountId = Savings, Name = "Euro savings", CurrencyCode = "EUR" }],
        });

        var page = await harness.LoadAsync();

        var row = Assert.Single(Problems(page), p => p.Lead == "Euro savings");
        Assert.Equal(DashboardFigures.UnconvertedMessage("EUR", "NOK"), row.Message);
    }

    /// <summary>
    /// The chart draws the history response's points, in order, with their state — and nothing when the call
    /// fails: there is no fallback series. Its caption never dates a window the series does not have ("Since
    /// {year}" described the fabricated curve's span).
    /// </summary>
    [Fact]
    public async Task The_chart_draws_the_history_responses_points_and_nothing_when_it_fails()
    {
        await using var harness = new Harness();
        harness.AnswerTotals(Totals("NOK"));
        harness.AnswerHistory(new NetWorthHistory
        {
            MainCurrencyCode = "NOK",
            Interval = NetWorthInterval.Monthly,
            From = new DateOnly(2024, 10, 1),
            To = new DateOnly(2025, 1, 15),
            Points =
            [
                Point(new DateOnly(2024, 11, 1), -827_700m),
                Point(new DateOnly(2024, 12, 1), -402_300m, unconverted: 1),
                Point(new DateOnly(2025, 1, 1), 2_801_755.50m),
            ],
        });

        var page = await harness.LoadAsync();

        harness.Accounts.Verify(a => a.GetNetWorthHistoryAsync("NOK", It.IsAny<NetWorthInterval?>(), It.IsAny<DateOnly?>(), It.IsAny<DateOnly?>(), It.IsAny<CancellationToken>()), Times.Once);
        var chart = page.FindComponent<OdsLineChart>().Instance;
        Assert.Equal([-827_700m, -402_300m, 2_801_755.50m], chart.Series.Select(point => point.Value));
        Assert.Equal(OdsLinePointKind.Partial, chart.Series[1].Kind);
        Assert.DoesNotContain("Since ", page.Markup, StringComparison.Ordinal);

        await using var failed = new Harness();
        failed.AnswerTotals(Totals("NOK"));
        var empty = await failed.LoadAsync();
        Assert.Empty(empty.FindComponent<OdsLineChart>().Instance.Series);
    }

    /// <summary>
    /// The currency's decimals come from the user's preference and the reference data, not from the totals
    /// response: a totals failure must not change how the chart's figures are written. (JPY-style zero decimals
    /// make the difference visible.)
    /// </summary>
    [Fact]
    public async Task A_totals_failure_does_not_change_the_charts_currency_format()
    {
        await using var harness = new Harness();
        harness.ReferenceData.Setup(r => r.CurrenciesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([new ExistingCurrency { CurrencyCode = "NOK", Name = "Norwegian krone", Symbol = "kr", MinorUnits = 0 }]);
        harness.AnswerTotals(null);

        var page = await harness.LoadAsync();

        Assert.Equal(OdsMoney.Format(1_234.56m, "NOK", 0), page.FindComponent<OdsLineChart>().Instance.Format(1_234.56m));
        Assert.DoesNotContain(Problems(page), p => p.Message.StartsWith("Currency details", StringComparison.Ordinal));
    }

    /// <summary>
    /// A failed currency lookup costs the decimals and nothing about the denomination: the header still names
    /// NOK (never a generic "$"), the chart region still renders, and the rollup says what was lost.
    /// </summary>
    [Fact]
    public async Task A_degraded_currency_format_still_names_the_currency_and_is_disclosed()
    {
        await using var harness = new Harness();
        harness.ReferenceData.Setup(r => r.CurrenciesAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("reference data down"));
        harness.AnswerTotals(new AccountTotals { MainCurrencyCode = "NOK", NetWorth = 48_260m, TotalAssets = 48_260m, TotalLiabilities = 0m });

        var page = await harness.LoadAsync();

        var header = page.FindComponent<PageHeader>().Markup;
        Assert.Contains($"Net worth {OdsMoney.Format(48_260m, "NOK", OdsMoney.DefaultMinorUnits)}", header, StringComparison.Ordinal);
        Assert.DoesNotContain("$", header, StringComparison.Ordinal);
        Assert.Contains(Problems(page), p => p.Message == "Currency details for NOK could not be loaded, so amounts "
            + "are shown with the currency code instead of its symbol.");
        Assert.NotNull(page.FindComponent<OdsLineChart>());
    }

    /// <summary>
    /// AC19 / AC11. A failed call yields no series at all — there is no fallback, and a
    /// plausible-looking line assembled client-side is exactly the defect issue #88 removed. An empty
    /// RESULT is a different thing: it comes back with a cause, and the copy names it.
    /// </summary>
    [Fact]
    public void A_failed_history_call_yields_no_series_and_its_own_copy()
    {
        Assert.Empty(DashboardFigures.BuildSeries(null));

        var loadFailed = DashboardFigures.ChartEmptyLabel(null, false, "NOK");
        var emptyResult = DashboardFigures.ChartEmptyLabel(NetWorthEmptyReason.NoAccounts, false, "NOK");
        Assert.NotEqual(loadFailed, emptyResult);
    }

    /// <summary>
    /// The points are carried across as they came, in order, with their state — never re-derived,
    /// re-scaled or smoothed.
    /// </summary>
    [Fact]
    public void The_series_is_the_responses_points_unaltered()
    {
        var history = new NetWorthHistory
        {
            MainCurrencyCode = "NOK",
            Interval = NetWorthInterval.Monthly,
            From = new DateOnly(2024, 10, 1),
            To = new DateOnly(2025, 1, 15),
            Points =
            [
                Point(new DateOnly(2024, 11, 1), -827_700m),
                Point(new DateOnly(2024, 12, 1), -402_300m, unconverted: 1),
                Point(new DateOnly(2025, 1, 1), 2_801_755.50m, revalued: 1),
            ],
        };

        var series = DashboardFigures.BuildSeries(history);

        Assert.Equal([-827_700m, -402_300m, 2_801_755.50m], series.Select(point => point.Value));
        Assert.Equal(
            [OdsLinePointKind.Normal, OdsLinePointKind.Partial, OdsLinePointKind.Revalued],
            series.Select(point => point.Kind));
    }

    /// <summary>
    /// An understated point is PLOTTED and marked, never dropped. Dropping one would move the first or
    /// last point, so the delta would silently span a shorter window than its own suffix claims.
    /// </summary>
    [Fact]
    public void An_understated_point_is_kept_in_the_series()
    {
        var history = new NetWorthHistory
        {
            MainCurrencyCode = "NOK",
            Interval = NetWorthInterval.Monthly,
            From = new DateOnly(2024, 10, 1),
            To = new DateOnly(2024, 12, 15),
            Points =
            [
                Point(new DateOnly(2024, 11, 1), 100m, unconverted: 1),
                Point(new DateOnly(2024, 12, 1), 200m),
            ],
        };

        var series = DashboardFigures.BuildSeries(history);

        Assert.Equal(2, series.Count);
        Assert.Equal(OdsLinePointKind.Partial, series[0].Kind);
        Assert.All(series, point => Assert.NotNull(point.Value));
    }

    /// <summary>
    /// A point that is somehow both understated and revalued reports the STRONGER caveat. Reporting
    /// the weaker one would let an understated endpoint keep a delta it cannot support.
    /// </summary>
    [Fact]
    public void A_point_that_is_both_understated_and_revalued_reports_the_stronger_caveat()
    {
        Assert.Equal(
            OdsLinePointKind.Partial,
            DashboardFigures.KindOf(Point(new DateOnly(2025, 1, 1), 1m, unconverted: 1, revalued: 1), included: false));
    }

    /// <summary>
    /// The denomination is the CODE, trailing the figure, whether or not the reference row resolved —
    /// so a missing row costs the currency's decimals and nothing about what the figure is in. The
    /// generic "$" this used to fall back to asserted USD about a NOK balance.
    /// </summary>
    [Fact]
    public void The_resolved_figure_never_falls_back_to_a_generic_dollar()
    {
        var known = OdsMoney.Format(48260m, "NOK",
            new ExistingCurrency { CurrencyCode = "NOK", Name = "Norwegian Krone", Symbol = "kr", MinorUnits = 2 });
        Assert.EndsWith(" NOK", known, StringComparison.Ordinal);
        Assert.DoesNotContain("$", known, StringComparison.Ordinal);

        var unknownRow = OdsMoney.Format(48260m, "NOK", currency: null);
        Assert.EndsWith(" NOK", unknownRow, StringComparison.Ordinal);
        Assert.DoesNotContain("$", unknownRow, StringComparison.Ordinal);
    }

    private static IReadOnlyCollection<PageHeaderProblem> Problems(IRenderedComponent<FinanceDashboard> page) =>
        page.FindComponent<PageHeader>().Instance.Problems ?? [];

    private static ExistingAccount Account(string name, decimal balance, string currency) => new()
    {
        AccountId = Guid.NewGuid(),
        Name = name,
        Description = "",
        Opened = new DateTime(2020, 1, 1),
        AccountType = AccountType.CheckingAccount,
        CurrencyCode = currency,
        Balance = balance,
    };

    private static NetWorthHistoryPoint Point(DateOnly date, decimal netWorth, int unconverted = 0, int revalued = 0) => new()
    {
        Date = date,
        TotalAssets = netWorth > 0 ? netWorth : 0m,
        TotalLiabilities = netWorth < 0 ? -netWorth : 0m,
        NetWorth = netWorth,
        UnconvertedAccountCount = unconverted,
        RevaluedAccountCount = revalued,
        ContributingAccountCount = 1,
    };
}
