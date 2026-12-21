using Odyssey.Client.Components;

namespace Odyssey.Client.Pages.Finance;

/// <summary>
/// How a budget's money reads on the record card.
///
/// <para>
/// <b>Two vocabularies, deliberately, and they differ at zero.</b> The record card's balances carry the
/// design system's two-branch rule: a plan is either under water (expense) or it is not (income), so a
/// balance of exactly zero — a plan that spends precisely what it takes in — reads as income, the
/// same as any plan that balances or better. The page header's <c>BalanceColor</c> is a THREE-branch
/// scale over the whole portfolio's planned balance, where zero is genuinely "nothing either way" and
/// takes the neutral ink. Pinned by tests on both sides so the divergence stays a decision rather than
/// a drift.
/// </para>
/// </summary>
public static class BudgetBalanceVisuals
{
    /// <summary>The collapsed header's Expected balance figure.</summary>
    public static OdsRecordFigureTone FigureTone(decimal value) =>
        value < 0 ? OdsRecordFigureTone.Expense : OdsRecordFigureTone.Income;

    /// <summary>The Expected / Actual balance tiles in the body's Details grid.</summary>
    public static OdsInfoTileTone TileTone(decimal value) =>
        value < 0 ? OdsInfoTileTone.Expense : OdsInfoTileTone.Income;

    /// <summary>
    /// The record card's accent, which follows the status chip: income while active, grey once
    /// archived. A budget has no type to take a hue from, and a colour picked by list position would
    /// repaint the card on every re-sort.
    /// </summary>
    public static string Accent(bool archived) =>
        archived ? "var(--mud-palette-text-secondary)" : "var(--finance-income)";

    /// <summary>The accent's 14% ground, for the header mark.</summary>
    public static string AccentSoft(bool archived) =>
        $"color-mix(in srgb, {Accent(archived)} 14%, transparent)";

    /// <summary>
    /// What a negative actual means, in words: an expense that took in more than it paid out is "net income of X",
    /// an income that paid out more than it took in "net expense of X".
    /// </summary>
    public static string NettedOtherWay(bool income, string amount) =>
        $"net {(income ? "expense" : "income")} of {amount}";

    /// <summary>
    /// "1 income line" / "3 income lines" — the count a planned tile's foot carries. The noun is
    /// passed singular; only a count of exactly one stays that way.
    /// </summary>
    public static string Lines(int count, string noun) =>
        $"{count} {noun}{(count == 1 ? "" : "s")}";
}
