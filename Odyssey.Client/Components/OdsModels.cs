using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.Components.Web;

namespace Odyssey.Client.Components;

// ─────────────────────────────────────────────────────────────────────────────
//  Shared option / data types for the Odyssey design-system component library
//  (the Ods* components) that do not belong to a larger family: the chart point
//  and slice records, the option shapes the form controls take, and the upload /
//  breakdown records. Each type mirrors the matching design-system contract in
//  the Odyssey Design System's components/<Name>/<Name>.d.ts.
//
//  The larger families live beside this file — OdsEnums.cs, OdsTableModels.cs,
//  OdsSortHelpers.cs, OdsPagerMath.cs and OdsTypeRegistries.cs.
// ─────────────────────────────────────────────────────────────────────────────

/// <summary>
/// Why an <see cref="OdsLinePoint"/>'s value is what it is (mirrors the DS
/// <c>LineChartPointKind</c>). Shape and stroke carry the distinction — never fill colour, so the
/// marking survives a chart palette that does not meet 3:1 against the card.
///
/// <para>
/// A kind, not a <c>bool</c>: sharing one marker between the last two would make "this figure is
/// understated" indistinguishable from "this figure stepped because of a revaluation", which are
/// opposites — one withholds the delta and the other does not.
/// </para>
/// </summary>
public enum OdsLinePointKind
{
    /// <summary>Fully measured from stored data. Filled dot, solid segments.</summary>
    Normal = 0,

    /// <summary>
    /// <b>Understated</b> — a contributing account had no exchange rate as of this point, so it
    /// contributed 0. Hollow dot, dashed adjoining segments. As an endpoint it suppresses the delta.
    /// </summary>
    Partial = 1,

    /// <summary>
    /// <b>A real movement</b> — an estimate took effect in this period, so the step is disclosed
    /// rather than smoothed. Filled dot with a vertical tick. Does not suppress the delta.
    /// </summary>
    Revalued = 2,
}

/// <summary>
/// One point of an <see cref="OdsLineChart"/> series — a category-axis label, its y value (which may
/// be negative) and why that value is what it is. Order the series oldest → newest; points with a
/// null <see cref="Value"/> are skipped (mirrors the DS <c>LineChartPoint</c>).
/// </summary>
public sealed record OdsLinePoint(string Label, decimal? Value, OdsLinePointKind Kind = OdsLinePointKind.Normal);

/// <summary>
/// One dated entry of an <see cref="OdsStepChart"/> (mirrors the DS <c>StepChartPoint</c>): the value
/// that holds from <see cref="Date"/> until the next entry. May be negative; a null
/// <see cref="Value"/> is skipped.
/// </summary>
public sealed record OdsStepPoint(DateOnly Date, decimal? Value)
{
    /// <summary>
    /// The wall-clock time on <see cref="Date"/> the value takes effect (an hour of air quality, DS
    /// <c>YYYY-MM-DDTHH:mm</c>): it plots at that time, and the readout and the tables say it. Null: the day.
    /// </summary>
    public TimeOnly? Time { get; init; }

    /// <summary>
    /// The UTC offset of <see cref="Time"/> (null: unknown). It tells apart the two entries of the hour repeated when
    /// clocks go back, which share a date and a wall-clock time: they plot at their own instants, and the readout
    /// and the tables add the offset to that hour.
    /// </summary>
    public TimeSpan? Offset { get; init; }

    /// <summary>Stable key for the dot; falls back to the index.</summary>
    public string? Id { get; init; }

    public string? Note { get; init; }

    /// <summary>
    /// The bottom of the range the value sits in (a day's low around its mean temperature). With <see cref="High"/> it
    /// draws a shaded band behind the line, and the readout and the tables state both. Null: no band at this entry.
    /// </summary>
    public decimal? Low { get; init; }

    /// <summary>The top of the band; see <see cref="Low"/>.</summary>
    public decimal? High { get; init; }
}

/// <summary>
/// One history in an <see cref="OdsStepChart"/> comparison (mirrors the DS <c>StepChartLine</c>).
/// Give overlaid lines DISTINCT colours — two red expense lines are two unidentifiable lines.
/// </summary>
public sealed record OdsStepLine
{
    public required string Id { get; init; }

    /// <summary>Legend name.</summary>
    public required string Label { get; init; }

    /// <summary>This line's colour; falls back to the chart's <c>Color</c>.</summary>
    public string? Color { get; init; }

    public required IReadOnlyList<OdsStepPoint> Points { get; init; }
}

/// <summary>
/// Which entity a file is attached to — selects the document-type vocabulary of
/// <c>OdsFileTypeSelect</c> / <c>OdsFileTypeMultiSelect</c> (mirrors the DS <c>FileTypeKind</c>).
/// </summary>
public enum OdsFileTypeKind
{
    /// <summary><c>AccountFileType</c>.</summary>
    Account = 0,

    /// <summary><c>TransactionFileType</c>.</summary>
    Transaction = 1,

    /// <summary><c>TaxStatementFileType</c>.</summary>
    TaxStatement = 2,

    /// <summary><c>PropertyFileType</c>.</summary>
    Property = 3,
}

/// <summary>
/// How an <see cref="OdsStepChart"/> plots its y-axis (mirrors the DS <c>scale</c>). Persisted by number in the
/// dashboard exchange-rate card's page state: never renumber a member.
/// </summary>
public enum OdsStepScale
{
    /// <summary>Indexes a comparison of several lines, shows real figures for one.</summary>
    Auto = 0,

    /// <summary>Every series as its percentage move from its own first entry.</summary>
    Indexed = 1,

    /// <summary>The real figures on one shared axis.</summary>
    Absolute = 2,
}

/// <summary>
/// What a chart card shows (mirrors the DS <c>ChartView</c>): the plot, a table of its values, or both. Persisted by
/// number in the dashboard cards' page state: never renumber a member.
/// </summary>
public enum OdsChartView
{
    /// <summary>The values over time as lines.</summary>
    Chart = 0,

    /// <summary>A row per period, a column per line, in the plot's place.</summary>
    Table = 1,

    /// <summary>The table under the chart, inside the same card.</summary>
    Both = 2,
}

/// <summary>
/// How an <c>OdsStepChart</c> joins its entries (mirrors the DS <c>StepChart</c> <c>curve</c>).
/// </summary>
/// <remarks>
/// A price does not drift — it holds until the day it changes — so <see cref="Step"/> is the default.
/// The other two are for data that DOES move between readings, such as an estimated value. Whichever is
/// chosen, the last entry holds flat to the edge: nothing is known past it.
/// </remarks>
public enum OdsStepCurve
{
    /// <summary>A staircase: the value holds, then jumps on the day it changes.</summary>
    Step = 0,

    /// <summary>Straight segments from entry to entry.</summary>
    Linear = 1,

    /// <summary>
    /// A monotone cubic through the entries. It never overshoots one, so it invents no peak or dip the
    /// data does not have.
    /// </summary>
    Smooth = 2,
}

/// <summary>How a chart's head delta is coloured (mirrors the DS <c>deltaTone</c>).</summary>
public enum OdsDeltaTone
{
    /// <summary>Income-green / expense-red by sign.</summary>
    Signed = 0,

    /// <summary>Secondary grey — for a head whose figure already carries the colour meaning.</summary>
    Neutral = 1,
}

/// <summary>
/// One history an <see cref="OdsTermHistoryChart"/> reader can plot — plain data, already resolved
/// (mirrors the DS <c>TermHistorySeries</c>).
/// </summary>
public sealed record OdsTermHistorySeries
{
    /// <summary>Stable key. Colour leases are held against it for the life of the view.</summary>
    public required string Key { get; init; }

    /// <summary>Display name, e.g. "Monthly rent". Names the legend row and the option.</summary>
    public required string Label { get; init; }

    /// <summary>The value in force, already formatted ("2,250.00 USD", "9.25%").</summary>
    public string? Value { get; init; }

    /// <summary>Direction word, stated after the value in the option.</summary>
    public string? ToneLabel { get; init; }

    /// <summary>Colour of the value in the option — normally the direction hue.</summary>
    public string? ToneColor { get; init; }

    /// <summary>Preferred line hue. Used unless another line on screen already holds it.</summary>
    public string? Color { get; init; }

    /// <summary>
    /// Axis-compatibility key (unit + currency). Series in different groups never share an axis:
    /// picking one replaces the selection.
    /// </summary>
    public string? Group { get; init; }

    public required IReadOnlyList<OdsStepPoint> Points { get; init; }

    /// <summary>Value formatter (legend, text table). Taken from the first selected series.</summary>
    public Func<decimal, string>? Format { get; init; }

    /// <summary>Tick formatter for the absolute axis.</summary>
    public Func<decimal, string>? AxisFormat { get; init; }

    /// <summary>
    /// The unit a table column names in its header after the label ("Precipitation (mm)"), so its cells can hold the
    /// number alone. Null: no unit in the header.
    /// </summary>
    public string? Unit { get; init; }

    /// <summary>The table column's name when it differs from <see cref="Label"/> (a currency's code alone); null uses the label.</summary>
    public string? TableLabel { get; init; }

    /// <summary>The table cell's formatter — the number alone, the unit being in the header; null uses <see cref="Format"/>.</summary>
    public Func<decimal, string>? TableFormat { get; init; }
}

/// <summary>A single slice of a <see cref="OdsDonut"/> / <see cref="OdsDonutLegend"/>.</summary>
public sealed record OdsDonutSlice
{
    /// <summary>Slice / legend-row name.</summary>
    public required string Label { get; init; }

    /// <summary>Slice value. The ring and legend draw positive values only; zero and negative ones are dropped.</summary>
    public required decimal Value { get; init; }

    /// <summary>Override the auto-assigned <c>--chart-*</c> color for this slice.</summary>
    public string? Color { get; init; }

    /// <summary>
    /// Optional per-slice payload available to the donut's <c>Format</c> callback — e.g. the
    /// source record so the legend can render a signed amount in the slice's own currency.
    /// </summary>
    public object? Tag { get; init; }
}

/// <summary>
/// Shared helpers for the donut charts — the default categorical palette plus
/// the slice-filter / color-assignment rules both OdsDonut and OdsDonutLegend
/// apply so swatch colors line up by order.
/// </summary>
public static class OdsDonutPalette
{
    /// <summary>The categorical chart palette (tide → sea → mint → violet → coral → amber).</summary>
    public static readonly IReadOnlyList<string> Default =
    [
        "var(--chart-1)", "var(--chart-2)", "var(--chart-3)",
        "var(--chart-4)", "var(--chart-5)", "var(--chart-6)",
    ];

    /// <summary>Drops zero / negative slices, preserving caller order.</summary>
    public static IReadOnlyList<OdsDonutSlice> Filter(IReadOnlyList<OdsDonutSlice> data) =>
        data.Where(d => d.Value > 0).ToList();

    /// <summary>The color for a slice — its explicit override, else the palette stop at its index.</summary>
    public static string ColorFor(OdsDonutSlice slice, int index, IReadOnlyList<string>? colors)
    {
        if (!string.IsNullOrEmpty(slice.Color))
        {
            return slice.Color;
        }

        var palette = colors is { Count: > 0 } ? colors : Default;
        return palette[index % palette.Count];
    }
}

/// <summary>A {value,label} option used by Select, Combobox, MultiSelect and RadioGroup.</summary>
public sealed record OdsOption(string Value, string Label)
{
    /// <summary>Convenience for plain-string option lists.</summary>
    public static OdsOption From(string s) => new(s, s);

    /// <summary>Optional leading Material Icons ligature shown on the option row (and the Select trigger).</summary>
    public string? Icon { get; init; }

    /// <summary>Color for the leading <see cref="Icon"/> (any CSS color, e.g. a category oklch). Inherits otherwise.</summary>
    public string? IconColor { get; init; }

    /// <summary>
    /// Secondary text after the label on an option row — a type ("Person", "Property"), an account
    /// number. What tells two same-named records apart in a picker, which is the whole job of an
    /// entity picker. Rendered by <c>OdsTagMultiSelect</c>; ignored elsewhere.
    /// </summary>
    public string? Sub { get; init; }

    /// <summary>
    /// Muted trailing text on the row — a reason or a qualifier, never colour or an icon alone
    /// (e.g. "in use" on a transaction tag another budget item already plans for). Rendered by
    /// <c>OdsCombobox</c>, and by <c>OdsInlineSelect</c> in its list only (DS Select <c>options[].hint</c>,
    /// e.g. "Household default").
    /// </summary>
    public string? Note { get; init; }

    /// <summary>
    /// Further text a local <c>OdsCombobox</c> search matches besides <see cref="Label"/> (issue #520 v3 §I) — a time
    /// zone's city, so "new york" finds <c>America/New_York</c>. Never shown.
    /// </summary>
    public string? SearchKey { get; init; }

    /// <summary>
    /// Renders the row as unselectable. Always pair it with <see cref="Note"/> saying why: a row that
    /// cannot be picked must say so in words. Honoured by <c>OdsCombobox</c>.
    /// </summary>
    public bool Disabled { get; init; }

    /// <summary>
    /// The option's full accessible name when the visible rows abbreviate it (Odyssey Design System ·
    /// Combobox <c>ariaLabel</c>) — a place reads <c>‹name›, ‹address›, no coordinates, archived</c>.
    /// <c>OdsCombobox</c> speaks it in place of the visible label and second line.
    /// </summary>
    public string? AriaLabel { get; init; }

    /// <summary>
    /// The synthetic "Create …" row an <c>OdsCombobox</c> appends for an unmatched query (issue #383 §4).
    /// Its <see cref="Sub"/> is a disclosure, so it is also part of the row's accessible name.
    /// </summary>
    public bool IsCreate { get; init; }

    /// <summary>
    /// The key of the <see cref="OdsOptionGroup"/> this row is listed under (Odyssey Design System · Combobox
    /// <c>group</c>, issue #383 v5). Rows without one come first.
    /// </summary>
    public string? Group { get; init; }

    /// <summary>
    /// A group's NOTE rather than a row to pick — a sentence shown in its group even when the group has no rows,
    /// and read on the status line (Combobox <c>notes</c>: <i>Address search is unavailable — enter the address by
    /// hand</i>). <c>OdsCombobox</c> never lets it be selected.
    /// </summary>
    public bool IsNote { get; init; }
}

/// <summary>
/// One labelled group of <see cref="OdsCombobox"/> rows (Odyssey Design System · <c>ComboboxGroup</c>, issue #383
/// v5): the address picker's <i>Saved places</i> and <i>Addresses from Kartverket</i>.
/// </summary>
/// <param name="Key">What an option's <see cref="OdsOption.Group"/> names.</param>
/// <param name="Label">The visible heading, and the name the group is announced by.</param>
public sealed record OdsOptionGroup(string Key, string Label);

/// <summary>
/// The one final row of an <see cref="OdsCombobox"/>, after a rule, present whenever the list is open (Odyssey
/// Design System · <c>ComboboxFooterOption</c>, issue #383 v5): the address picker's <i>Enter an address by
/// hand…</i>. It is a real option — reachable with ↓, picked with Enter — and choosing it calls
/// <see cref="OnSelect"/> with the typed text without changing the value.
/// </summary>
public sealed record OdsComboboxFooter(string Label, Func<string, Task> OnSelect)
{
    /// <summary>Leading decorative glyph. Default <c>edit</c>.</summary>
    public string Icon { get; init; } = "edit";

    /// <summary>The full accessible name when the label abbreviates it.</summary>
    public string? AriaLabel { get; init; }
}

/// <summary>
/// One inline-<b>create</b> row offered by <see cref="OdsCombobox"/> / <see cref="OdsTagMultiSelect"/>
/// (Odyssey Design System · <c>ComboboxCreateKind</c>).
///
/// <para>
/// A record whose <i>type</i> has to be chosen at creation — a contact is a person <b>or</b> a
/// company — gets one create row per kind rather than one unqualified row, so the reviewer states
/// the type up front instead of the picker guessing it after the fact. The row reads
/// <c>Add "‹query›"</c> with <see cref="Label"/> and <see cref="Icon"/> as a muted trailing caption,
/// and <see cref="Key"/> is what the picker hands back to its <c>OnCreate</c>.
/// </para>
///
/// <para>A field only ever offers the vocabulary it searches — a journal-tag field cannot mint a
/// transaction tag — so the kinds are the caller's, not the component's.</para>
/// </summary>
public sealed record OdsCreateKind(string Key, string Label)
{
    /// <summary>Muted trailing Material Icons ligature naming the type being created.</summary>
    public string? Icon { get; init; }
}

/// <summary>One option in a <see cref="OdsRadioGroup"/>.</summary>
public sealed record OdsRadioOption(string Value, string Label)
{
    public bool Disabled { get; init; }

    /// <summary>
    /// A visible second line under the label, wired as that radio's <c>aria-describedby</c> (issue #383 §6.2):
    /// the consequence of the choice. The radio's accessible NAME stays its short label.
    /// </summary>
    public string? Description { get; init; }
}

/// <summary>One option in a <see cref="OdsSegmentedControl"/>.</summary>
public sealed record OdsSegmentedOption
{
    public required string Value { get; init; }
    public required string Label { get; init; }
    /// <summary>Leading Material Icons ligature.</summary>
    public string? Icon { get; init; }
    /// <summary>Tints the option when selected — income (mint) / expense (coral).</summary>
    public OdsChipTone? Tone { get; init; }
    public bool Disabled { get; init; }
}

/// <summary>One card in a <see cref="OdsCardSelect"/>.</summary>
public sealed record OdsCardSelectOption
{
    public required string Value { get; init; }
    public required string Label { get; init; }
    /// <summary>Material Icons ligature shown above the label.</summary>
    public string? Icon { get; init; }
    /// <summary>Caption under the label.</summary>
    public string? Sub { get; init; }
    /// <summary>Per-option accent (icon, and the border unless <see cref="Line"/> is set) — overrides the group accent.</summary>
    public string? Color { get; init; }
    /// <summary>Per-option border colour when selected / hovered — defaults to <see cref="Color"/>.</summary>
    public string? Line { get; init; }
    /// <summary>Per-option soft tint used as the selected background.</summary>
    public string? Soft { get; init; }
    public bool Disabled { get; init; }
}

/// <summary>One tab in a <see cref="OdsTabs"/> strip.</summary>
public sealed record OdsTabItem(string Value, string Label);

/// <summary>One item in a <see cref="OdsMenu"/> — a normal item, a divider, or a group header.</summary>
public sealed class OdsMenuItem
{
    /// <summary>
    /// The "Copy ID" row every record menu ends with (Odyssey Design System · ActionMenu): the
    /// fingerprint glyph, the label and the trailing <c>content_copy</c> affordance. The caller
    /// supplies what copying does.
    /// </summary>
    public static OdsMenuItem CopyId(EventCallback onClick, string? ariaLabel = null) => new()
    {
        Icon = "fingerprint",
        TrailingIcon = "content_copy",
        Label = "Copy ID",
        AriaLabel = ariaLabel,
        OnClick = onClick,
    };

    /// <summary>Visible label. Omitted for dividers / headers.</summary>
    public string? Label { get; set; }

    /// <summary>
    /// The item's accessible name when the visible label alone would not say which record it acts on
    /// (Odyssey Design System · ActionMenu, issue #383): <c>Delete Hytta</c>. It must START with the
    /// visible label (WCAG 2.5.3 label in name).
    /// </summary>
    public string? AriaLabel { get; set; }

    /// <summary>Leading Material Icons ligature name.</summary>
    public string? Icon { get; set; }

    /// <summary>Right-aligned Material Icons ligature revealed on row hover/focus — the
    /// <c>content_copy</c> affordance on a "Copy ID" item (Odyssey Design System · ActionMenu).</summary>
    public string? TrailingIcon { get; set; }

    /// <summary>Invoked when the item is chosen.</summary>
    public EventCallback OnClick { get; set; }

    /// <summary>Destructive action — renders in the error color.</summary>
    public bool Danger { get; set; }

    /// <summary>
    /// The action cannot be taken on this record — so the item is <b>not rendered at all</b>
    /// (Odyssey Design System · components/Menu), and any divider or header the omission orphans
    /// is dropped with it.
    ///
    /// <para>
    /// An item that dims with a reason under it was the earlier treatment; the reason belongs to
    /// the record rather than to a menu row that has to be opened to find it, so where the user
    /// needs to know WHY a capability is missing the surface says so in its own copy — an
    /// <c>OdsRecordSection</c> notice or a helper line.
    /// </para>
    /// </summary>
    public bool Disabled { get; set; }

    /// <summary>Renders a hairline separator instead of an item.</summary>
    public bool Divider { get; set; }

    /// <summary>Renders an uppercase group label instead of an item.</summary>
    public string? Header { get; set; }

}

/// <summary>
/// One button in an <see cref="OdsRowActions"/> cluster (Odyssey Design System · <c>RowAction</c>).
///
/// <para>
/// <see cref="Label"/> is the button's accessible name and is REQUIRED — a row action shows no
/// visible text, so without it the control is an unnamed glyph to a screen reader.
/// </para>
/// </summary>
public sealed record OdsRowAction
{
    /// <summary>
    /// An <c>Icons.Material.Filled.*</c> SVG constant. NOT a Material ligature: the button is a
    /// MudIconButton, which draws nothing for a string like <c>"edit"</c> while staying clickable.
    /// </summary>
    public required string Icon { get; init; }

    /// <summary>Accessible name — REQUIRED, the button has no visible text.</summary>
    public required string Label { get; init; }

    public EventCallback<MouseEventArgs> OnClick { get; init; }

    /// <summary>Tint for destructive actions (delete / detach).</summary>
    public bool Danger { get; init; }

    public bool Disabled { get; init; }

    /// <summary>Override the cluster's size for this one button.</summary>
    public OdsSize? Size { get; init; }

    /// <summary>Stable @@key for the button (falls back to <see cref="Icon"/>, then the index).</summary>
    public string? Key { get; init; }
}

/// <summary>
/// A stored file's kind derived from its content type (<see cref="OdsTypeRegistries.FileKindOf"/>): the label, the
/// glyph and its colours.
/// </summary>
public sealed record OdsFileKindInfo(string Label, string Icon, string Color, string Soft);

/// <summary>A file-kind descriptor for <see cref="OdsFileUpload"/> (Statement / Document / Receipt / Tax).</summary>
public sealed record OdsFileKind
{
    /// <summary>Stable key stored on each file's <see cref="OdsUploadFile.Kind"/>.</summary>
    public required string Key { get; init; }
    /// <summary>Visible label in the picker.</summary>
    public required string Label { get; init; }
    /// <summary>Material Icons ligature name.</summary>
    public required string Icon { get; init; }
    /// <summary>Icon foreground color (any CSS color).</summary>
    public required string Color { get; init; }
    /// <summary>Icon background tint (any CSS color).</summary>
    public required string Soft { get; init; }
}

/// <summary>
/// The default file-kind registry and helpers for <see cref="OdsFileUpload"/>,
/// mirroring the design system's FileUpload.KINDS / fmtSize / guessKind.
/// </summary>
public static class OdsFileUploadDefaults
{
    /// <summary>Statement / Document / Receipt / Tax — label + Material glyph + accent colors.</summary>
    public static readonly IReadOnlyList<OdsFileKind> Kinds =
    [
        new() { Key = "Statement", Label = "Statement", Icon = "description",       Color = "oklch(0.79 0.115 188)", Soft = "oklch(0.79 0.115 188 / 0.16)" },
        new() { Key = "Document",  Label = "Document",  Icon = "insert_drive_file", Color = "oklch(0.74 0.02 250)",  Soft = "oklch(0.74 0.02 250 / 0.16)" },
        new() { Key = "Receipt",   Label = "Receipt",   Icon = "receipt_long",      Color = "oklch(0.80 0.15 150)",  Soft = "oklch(0.80 0.15 150 / 0.16)" },
        new() { Key = "Tax",       Label = "Tax",       Icon = "request_quote",     Color = "oklch(0.75 0.16 330)",  Soft = "oklch(0.75 0.16 330 / 0.16)" },
    ];

    /// <summary>Format a byte count as "B / KB / MB". Null shows "—".</summary>
    public static string FmtSize(long? bytes)
    {
        if (bytes is null)
        {
            return "—";
        }

        var b = bytes.Value;
        if (b < 1024)
        {
            return $"{b} B";
        }

        if (b < 1024 * 1024)
        {
            var kb = b / 1024.0;
            return kb < 10 ? $"{kb:0.0} KB" : $"{Math.Round(kb)} KB";
        }
        return $"{b / (1024.0 * 1024.0):0.0} MB";
    }

    /// <summary>Guess a kind key from a filename extension.</summary>
    public static string GuessKind(string name)
    {
        var ext = (name.Contains('.') ? name[(name.LastIndexOf('.') + 1)..] : string.Empty).ToLowerInvariant();
        if (ext is "jpg" or "jpeg" or "png" or "heic" or "webp" or "gif" or "tiff")
        {
            return "Receipt";
        }

        if (ext == "pdf")
        {
            return "Statement";
        }

        return "Document";
    }
}

/// <summary>One ready file in a <see cref="OdsFileUpload"/> list.</summary>
public sealed class OdsUploadFile
{
    /// <summary>Stable unique id for the row.</summary>
    public required string Uid { get; set; }
    /// <summary>Editable display name.</summary>
    public required string Name { get; set; }
    /// <summary>File-kind key — matches an <see cref="OdsFileKind.Key"/>.</summary>
    public required string Kind { get; set; }
    /// <summary>Size in bytes; rendered human-readable. Null shows "—".</summary>
    public long? SizeBytes { get; set; }
    /// <summary>
    /// The underlying picked browser file, when this row came from a real file selection. Lets a host
    /// that performs an actual upload read the bytes (the design mock has no real file). Not serialized.
    /// </summary>
    public IBrowserFile? Source { get; set; }

    // ── Optional per-file validity metadata, edited via OdsFileUpload.RenderFileExtra
    //    (the account upload's Valid-from/to · Issued · Issued-by editor). Carried through
    //    rename / retype so edits survive those operations.
    /// <summary>When the document takes effect. Optional.</summary>
    public DateTime? ValidFrom { get; set; }
    /// <summary>When the document expires. Optional.</summary>
    public DateTime? ValidTo { get; set; }
    /// <summary>Date the document was issued. Optional.</summary>
    public DateTime? IssuedAt { get; set; }
    /// <summary>Issuing party (opaque key, e.g. a contact id). Optional.</summary>
    public string? IssuedBy { get; set; }
}

/// <summary>Context passed to <see cref="OdsFileUpload"/>'s <c>RenderFileExtra</c> slot — the mutable
/// file row plus a callback to re-commit the list after editing its metadata.</summary>
/// <param name="File">The file being edited (mutate its metadata fields in place).</param>
/// <param name="Changed">Invoke after mutating <paramref name="File"/> to re-commit the list.</param>
public readonly record struct OdsUploadFileExtraContext(OdsUploadFile File, EventCallback Changed);

/// <summary>
/// One of the two states a money / amount field's LEAD flips between (Odyssey Design System ·
/// MoneyField <c>directionOptions</c>).
///
/// <para>
/// The lead is a <b>vocabulary, not a sign</b>. Where a record stores a DIRECTION rather than a sign
/// — a contract term's Outgoing / Incoming — the lead shows that vocabulary's own word where the
/// sign would be, and the stored amount stays positive: a sign glyph would be a second, contradictory
/// encoding of the same fact.
/// </para>
///
/// <para>
/// Prefer <see cref="Short"/> to <see cref="Icon"/> for an in/out vocabulary. A directional arrow
/// beside a figure reads as that figure rising or falling — against VALUE — before it reads as money
/// leaving the household, which is the opposite of what the word says.
/// </para>
/// </summary>
public sealed record OdsDirectionOption
{
    /// <summary>The stored value this state maps to ("Outgoing", "expense").</summary>
    public required string Value { get; set; }

    /// <summary>Spoken name, used in the lead button's accessible name and title.</summary>
    public required string Label { get; set; }

    /// <summary>Short word shown in the lead ("out", "in"). Preferred over <see cref="Icon"/>.</summary>
    public string? Short { get; set; }

    /// <summary>Material Icons ligature shown in the lead. Takes precedence over <see cref="Short"/>.</summary>
    public string? Icon { get; set; }

    /// <summary>Glyph shown when there is neither an icon nor a short word ("−", "+").</summary>
    public string? Sign { get; set; }

    /// <summary>"income" / "expense" — colors the lead and the value by the finance semantics.</summary>
    public string? Tone { get; set; }
}

/// <summary>One row of an <see cref="OdsBreakdownTile"/> — icon · label · count.</summary>
public sealed record OdsBreakdownRow
{
    /// <summary>Material Icons ligature name (optional).</summary>
    public string? Icon { get; set; }
    /// <summary>Icon foreground color (any CSS color / var).</summary>
    public string? IconColor { get; set; }
    /// <summary>Row label.</summary>
    public required string Label { get; set; }
    /// <summary>Right-aligned count (rendered in tabular mono).</summary>
    public required object Count { get; set; }
    /// <summary>Stable @key for the row (falls back to the row index).</summary>
    public object? Key { get; set; }
}

/// <summary>
/// One blocking problem listed by <see cref="OdsErrorSummary"/> — what is wrong, where it lives, and
/// the control to focus.
/// </summary>
/// <param name="Label">What is wrong, phrased as the row's own label plus the failure
/// (e.g. "Privacy notice URL — must be https://").</param>
/// <param name="Section">The section the row sits in, shown as a muted qualifier.</param>
/// <param name="TargetId">Id of the element to focus. It must belong to a RENDERED row — a
/// search-filtered or claim-disabled row is a dead end.</param>
public sealed record OdsErrorSummaryProblem(string Label, string? Section = null, string? TargetId = null);

/// <summary>
/// One sub-collection count on an <see cref="OdsRecordCard"/> header — the record's table of
/// contents (mirrors the DS <c>RecordCardCount</c>). Counts appear in the same order as the
/// body's sections, use the same glyphs, and stay live while the body edits them.
/// </summary>
/// <param name="Icon">Material Icons ligature ("receipt_long"), or a literal glyph such as "§".</param>
/// <param name="Value">The count itself, already formatted.</param>
/// <param name="Label">Accessible name / tooltip — "Transactions", "Files". The header is a
/// dense row of numbers; without this the count is a bare digit to a screen reader.</param>
public sealed record OdsRecordCount(string Icon, string Value, string? Label = null);

/// <summary>
/// Builders for the one meta line of an <see cref="OdsRecordCard"/> header — the DS passes an array
/// of nodes joined with "·" separators, and these are the two shapes nearly every entry takes.
/// A feature with a richer entry (a linked-record pill chip) passes its own fragment instead; the
/// card aligns one wrapper level down so it keeps the meta baseline.
/// </summary>
public static class OdsRecordMeta
{
    /// <summary>A plain meta entry ("Nordea", "Car loan"). Null / blank returns null, which the
    /// card drops — an absent fact must not leave a stray separator.</summary>
    public static RenderFragment? Text(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : builder => builder.AddContent(0, value);

    /// <summary>A tabular meta entry — an account number, a rate, a date range. Mono per the DS,
    /// which sets the family inline rather than through a class.</summary>
    public static RenderFragment? Mono(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : builder =>
        {
            builder.OpenElement(0, "span");
            builder.AddAttribute(1, "style", "font-family:var(--font-mono)");
            builder.AddContent(2, value);
            builder.CloseElement();
        };
}

/// <summary>
/// One image in an <c>OdsImageCarousel</c> (issue #473 §6.1). <paramref name="Src"/> is the URL the page
/// was handed (for news, the article image endpoint), never a publisher URL; <c>null</c> shows the
/// "Image unavailable" slide. <paramref name="Alt"/> is the publisher's (sanitised) alt text.
/// <paramref name="Width"/>/<paramref name="Height"/> are the intrinsic size from the API; the first
/// image's set the carousel's frame ratio.
/// </summary>
public sealed record OdsCarouselImage(string? Id, string? Src, string? Alt = null, int? Width = null, int? Height = null);

/// <summary>A step's state in <see cref="OdsWizardSteps"/>: plain (upcoming or current), done (✓ disc) or has
/// errors (! disc, the status line reads the error text) — Odyssey Design System · WizardSteps <c>state</c>.</summary>
public enum OdsWizardStepState
{
    None,
    Done,
    Error,
}

/// <summary>
/// One step of a wizard dialog's path (Odyssey Design System · WizardSteps, version 1795477868-c9a2).
/// <paramref name="Label"/> names what the step holds ("Details", "Ingredients"); <paramref name="Meta"/> is an
/// optional status line, empty by default — use it only for what needs acting on ("84 of 100" near a cap).
/// </summary>
public sealed record OdsWizardStep(string Label, string? Meta = null, OdsWizardStepState State = OdsWizardStepState.None, string? Key = null);

/// <summary>One row handed to <see cref="OdsSortableList{TItem}"/>'s <c>RenderItem</c>: the item and its index.</summary>
public sealed record OdsSortableItem<TItem>(TItem Item, int Index);

/// <summary>A reorder from <see cref="OdsSortableList{TItem}"/>: move the row at <paramref name="From"/> to
/// <paramref name="To"/> (both indexes into the list before the move).</summary>
public sealed record OdsSortMove(int From, int To);

/// <summary>
/// A secondary pin on <see cref="OdsLocationMap"/> (issue #659; design system · components/LocationMap): the
/// consumer's extra points next to the main pin, which stays on the map's own position and name. Generic — it carries
/// no feature vocabulary; the consumer composes the pin's accessible name, the popup heading and its lines as text.
/// </summary>
public sealed record OdsMapMarker(string Id, decimal Latitude, decimal Longitude, string PinName, string Heading, IReadOnlyList<string> Lines)
{
    /// <summary>Value equality, the list included: a set rebuilt on a render with the same content is the same set.</summary>
    public bool Equals(OdsMapMarker? other) =>
        other is not null && Id == other.Id && Latitude == other.Latitude && Longitude == other.Longitude
        && PinName == other.PinName && Heading == other.Heading && Lines.SequenceEqual(other.Lines);

    public override int GetHashCode() => HashCode.Combine(Id, Latitude, Longitude, PinName, Heading, Lines.Count);
}

/// <summary>
/// The map's words for its secondary pins, in the Re-centre label and the announcements: "Re-centre on
/// <see cref="Main"/> and <see cref="Other"/>", "2 <see cref="Other"/>", "1 <see cref="One"/>".
/// </summary>
public sealed record OdsMapMarkerNoun(string One, string Other, string Main)
{
    public static readonly OdsMapMarkerNoun Pins = new("pin", "pins", "pin");
}
