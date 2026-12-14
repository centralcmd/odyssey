using System.Globalization;
using System.Text.RegularExpressions;
using Odyssey.Dtos.Finance;
using Odyssey.Testing;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// The client-wide residue of the net-worth defects the dashboard removed, which no render of one page can see:
/// the fabricated growth curve's identifiers anywhere in the client, and a point cap copied into the page instead
/// of named from <c>NetWorthHistoryQuery</c> (the root CLAUDE.md rule on client copies of server caps). One
/// ordering rule stays here too: the currency is resolved before <c>OnInitializedAsync</c> fans out, and that
/// method returns before this code off the browser (<c>OperatingSystem.IsBrowser()</c>), so bUnit never runs the
/// ordering it pins. The page's behaviour is rendered in <see cref="DashboardNetWorthTests"/>.
/// </summary>
[Trait("Category", "SourceLint")]
public class DashboardNetWorthSourceTests
{
    private static string CodeBehind() =>
        File.ReadAllText(Path.Combine(ClientSource.Root, "Pages", "Finance", "FinanceDashboard.razor.cs"));

    private static string Markup() =>
        File.ReadAllText(Path.Combine(ClientSource.Root, "Pages", "Finance", "FinanceDashboard.razor"));

    // ── AC1 — the fabricated series is gone, and cannot come back ──────────────────────────────
    //
    // The chart used to resample an 11-element constant across the user's account span and scale it
    // so the last point landed on today's real figure. Every point but the last was invented and the
    // curve was monotonic, so it rose for everyone (issue #88). These name the residue by the exact
    // identifiers it went by, because a half-removal — the constant deleted but the caption kept, or
    // the reverse — reads as intentional.

    [Theory]
    [InlineData("GrowthCurve")]
    [InlineData("SampleCurve")]
    [InlineData("_chartStartYear")]
    public void TheSyntheticGrowthCurve_IsGoneFromTheClient(string identifier)
    {
        var offenders = ClientSource.SourceFiles()
            .Where(file => File.ReadAllText(file).Contains(identifier, StringComparison.Ordinal))
            .Select(ClientSource.Relative)
            .ToList();

        Assert.True(offenders.Count == 0,
            $"'{identifier}' is part of the fabricated net-worth curve issue #88 removed. "
            + "The series comes from GET /api/accounts/net-worth-history now, and there is no "
            + "fallback series: when the data is not there, the chart is not there. Found in: "
            + string.Join(", ", offenders));
    }

    /// <summary>
    /// The currency's decimals are resolved before the accounts load fans out, so a totals failure cannot leave
    /// the chart rendering in the wrong precision. Since issue #452 it is resolved once in OnInitializedAsync,
    /// ahead of the accounts load, because the Watchlist card prices in the same currency.
    /// </summary>
    [Fact]
    public void The_currency_is_resolved_before_the_initialiser_fans_out()
    {
        var init = Between(CodeBehind(), "protected override async Task OnInitializedAsync()", "protected override void OnAfterRender");
        var resolvedAt = init.IndexOf("ResolveMainCurrencyMinorUnitsAsync", StringComparison.Ordinal);
        var fannedOutAt = init.IndexOf("LoadAccountsAsync()", StringComparison.Ordinal);

        Assert.True(resolvedAt >= 0 && fannedOutAt > resolvedAt,
            "The currency has to be resolved before the accounts load fans out: a totals failure must not be able "
            + "to leave the chart's figures rendering in the wrong precision.");
    }

    // ── AC37 — no client-side copy of a server cap ────────────────────────────────────────────

    /// <summary>
    /// AC37. The point caps are server-side, and <c>NetWorthHistoryQuery</c> lives in
    /// <c>Odyssey.Dtos</c> — which the WASM client can reference — so the client SHARES the constants
    /// rather than copying them. A copy is the defect CLAUDE.md already forbids for admin-editable
    /// caps: lowering the server's would let the page ask for a window the server refuses, and raising
    /// it would make the extra range unusable.
    ///
    /// <para>
    /// The dashboard currently names no cap at all — it sends no window and takes the server's
    /// defaults, which is the strongest form of the same property. This fires if that changes and the
    /// number is written in rather than referenced.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData(NetWorthHistoryQuery.MaxPoints)]
    [InlineData(NetWorthHistoryQuery.MaxDailyPoints)]
    [InlineData(NetWorthHistoryQuery.MaxWeeklyPoints)]
    [InlineData(NetWorthHistoryQuery.DefaultPoints)]
    public void ThePointCaps_AreNeverWrittenIntoThePage(int cap)
    {
        var text = CodeBehind() + Markup();
        var literal = cap.ToString(System.Globalization.CultureInfo.InvariantCulture);

        var match = Regex.Match(text, $@"(?<![\w.]){literal}(?![\w])");
        Assert.False(match.Success,
            $"FinanceDashboard.razor.cs:{SourceLint.LineAt(text, match.Index)} writes {literal} in. The point caps "
            + "and the default window live on NetWorthHistoryQuery in Odyssey.Dtos, which the client can "
            + "reference — name the constant rather than copying the number.");
    }

    private static string Between(string source, string start, string end)
    {
        var from = source.IndexOf(start, StringComparison.Ordinal);
        Assert.True(from >= 0, $"FinanceDashboard.razor.cs no longer contains '{start}'.");
        var to = source.IndexOf(end, from, StringComparison.Ordinal);
        return to < 0 ? source[from..] : source[from..to];
    }
}
