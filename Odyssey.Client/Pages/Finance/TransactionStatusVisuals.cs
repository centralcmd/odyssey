using Odyssey.Client.Components;
using Odyssey.Client.Theme;
using Odyssey.Dtos.Finance;

namespace Odyssey.Client.Pages.Finance;

/// <summary>
/// How each <see cref="TransactionStatus"/> reads and looks: the one definition behind the ledger, the detail panel, the
/// dashboard widget, the status filter and the transaction dialog (issue #777).
/// </summary>
public static class TransactionStatusVisuals
{
    /// <summary>
    /// One status. <see cref="Ground"/>, <see cref="Ink"/> and <see cref="Border"/> dress the <b>selected</b> chip of the
    /// transaction dialog; a list chip is an <c>OdsChip</c> in <see cref="Tone"/>.
    /// </summary>
    public sealed record Visual(string Label, OdsChipTone Tone, string Icon, string Ground, string Ink, string Border = "transparent")
    {
        /// <summary>The selected chip's inline style, tokens only.</summary>
        public string SelectedStyle => $"background:{Ground};color:{Ink};border-color:{Border};";
    }

    /// <summary>Every status, in the order the filter and the breakdown list them.</summary>
    public static readonly IReadOnlyList<TransactionStatus> Order =
        [.. TransactionStatusRules.Posted, TransactionStatus.Scheduled, TransactionStatus.Overdue];

    private static readonly Visual New = new("New", OdsChipTone.Info, "fiber_new",
        "color-mix(in srgb, var(--mud-palette-info) 16%, transparent)", OdsGlyphInk.Text("var(--mud-palette-info)"));

    private static readonly Visual Approved = new("Approved", OdsChipTone.Income, "check_circle",
        "var(--finance-income-soft)", OdsGlyphInk.Text("var(--finance-income)"));

    private static readonly Visual Flagged = new("Flagged", OdsChipTone.Expense, "flag",
        "var(--finance-expense-soft)", OdsGlyphInk.Text("var(--finance-expense)"));

    // A chip that is not selected is also unfilled with a divider border, so a selected Scheduled one carries a ground, a
    // stronger border and primary text.
    private static readonly Visual Scheduled = new("Scheduled", OdsChipTone.Outline, "event_repeat",
        "color-mix(in srgb, var(--mud-palette-text-secondary) var(--tint-soft), transparent)",
        "var(--mud-palette-text-primary)", "var(--mud-palette-text-secondary)");

    private static readonly Visual Overdue = new("Overdue", OdsChipTone.Warning, "schedule",
        "var(--finance-pending-soft)", "var(--warning-text)");

    public static Visual Info(TransactionStatus status) => status switch
    {
        TransactionStatus.Approved => Approved,
        TransactionStatus.Flagged => Flagged,
        TransactionStatus.Scheduled => Scheduled,
        TransactionStatus.Overdue => Overdue,
        _ => New,
    };

    /// <summary>The same registry as the overview tile and the Status filter take it.</summary>
    public static OdsBreakdownDef<TransactionStatus>[] BreakdownDefs =>
        [.. Order.Select(s => new OdsBreakdownDef<TransactionStatus>(s, Info(s).Label, Info(s).Tone.ToString().ToLowerInvariant(), Info(s).Icon))];

    /// <summary>The wire values of the posted statuses, for a list that shows only real transactions.</summary>
    public static readonly IReadOnlyCollection<string> PostedValues =
        [.. TransactionStatusRules.Posted.Select(s => s.ToString())];

    /// <summary>
    /// The day a row happened, or is due. An expected payment is due on a UTC calendar day, stored as UTC midnight, which
    /// local time would show as the day before west of Greenwich.
    /// </summary>
    public static DateTime Day(ExistingTransaction transaction) =>
        TransactionStatusRules.IsUnpaid(transaction.Status) ? transaction.TimeStamp : transaction.TimeStamp.ToLocalTime();

    /// <summary>"3 scheduled · 1 overdue", or <c>null</c> when there are none.</summary>
    public static string? UnpaidText(int scheduled, int overdue)
    {
        var parts = new List<string>(2);
        if (scheduled > 0)
        {
            parts.Add($"{scheduled} scheduled");
        }

        if (overdue > 0)
        {
            parts.Add($"{overdue} overdue");
        }

        return parts.Count == 0 ? null : string.Join(" · ", parts);
    }

    public static string DeletedMessage(ExistingTransaction transaction) =>
        TransactionStatusRules.IsUnpaid(transaction.Status)
            ? "Transaction deleted. It won't be created again unless you ask for it on the contract."
            : "Transaction deleted.";
}
