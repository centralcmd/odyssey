using System.Globalization;
using Microsoft.AspNetCore.Components;

namespace Odyssey.Client.Components;

/// <summary>
/// The selection, colour-lease and axis rules behind <c>OdsTermHistoryChart.razor</c> (Odyssey Design
/// System · components/TermHistoryChart). See the markup file's header for the four rules.
/// </summary>
public partial class OdsTermHistoryChart
{
    /// <summary>
    /// The DS default palette: chart-1/2/4/6 — it excludes the hues equal to income/expense, so a
    /// fallback never asserts the opposite direction. Its length is the comparison cap.
    /// </summary>
    public static readonly IReadOnlyList<string> DefaultPalette =
        ["var(--chart-1)", "var(--chart-2)", "var(--chart-4)", "var(--chart-6)"];

    /// <summary>Ordered histories; the FIRST is the default selection. Series without points are ignored.</summary>
    [Parameter, EditorRequired] public IReadOnlyList<OdsTermHistorySeries> Series { get; set; } = [];

    /// <summary>Picker label, standing in for the card title.</summary>
    [Parameter] public string PickerLabel { get; set; } = "Terms";

    /// <summary>The picker's search field label; null keeps the select's own.</summary>
    [Parameter] public string? SearchLabel { get; set; }

    /// <summary>What the picker says when its search matches nothing.</summary>
    [Parameter] public string EmptyText { get; set; } = "No matches";

    /// <summary>How each line joins its entries — passed straight to the plot.</summary>
    [Parameter] public OdsStepCurve Curve { get; set; } = OdsStepCurve.Step;

    /// <summary>Picker glyph — a typeset mark the icon font has no ligature for.</summary>
    [Parameter] public string Glyph { get; set; } = "§";

    /// <summary>Fallback hues for a line whose own colour is taken; its length is also the cap.</summary>
    [Parameter] public IReadOnlyList<string> Palette { get; set; } = DefaultPalette;

    /// <summary>Header of the date column in the text-equivalent table.</summary>
    [Parameter] public string TextEquivalentLabel { get; set; } = "Effective from";

    /// <summary>
    /// Seeds the selection for a host that keeps it between visits. Applied while the reader has not
    /// picked; the rules still hold (unknown keys dropped, one group, the cap).
    /// </summary>
    [Parameter] public IReadOnlyList<string>? DefaultSelected { get; set; }

    /// <summary>Every selection the reader makes, after the rules are applied.</summary>
    [Parameter] public EventCallback<IReadOnlyList<string>> SelectedChanged { get; set; }

    /// <summary>
    /// Nothing is picked until the reader picks and the last line can be removed; the card then stays
    /// with <see cref="EmptyLabel"/> in the plot (also when there is no series at all).
    /// </summary>
    [Parameter] public bool AllowEmpty { get; set; }

    /// <summary>The plot's text when nothing is plotted (else the chart's own).</summary>
    [Parameter] public string? EmptyLabel { get; set; }

    /// <summary>The host's own controls, after the axis toggle (e.g. a range button).</summary>
    [Parameter] public RenderFragment? Actions { get; set; }

    /// <summary>
    /// How the plot reads, chosen by the host. When set it wins over the head's Change / Value toggle;
    /// null leaves the toggle to decide, starting at <see cref="OdsStepScale.Auto"/>.
    /// </summary>
    [Parameter] public OdsStepScale? Scale { get; set; }

    /// <summary>
    /// Show the Change / Value toggle in the head. False for a host that offers the choice in its own
    /// settings and passes <see cref="Scale"/>.
    /// </summary>
    [Parameter] public bool ScaleToggle { get; set; } = true;

    /// <summary>The value axis's unit over its ticks, forwarded to <see cref="OdsStepChart.AxisUnit"/>.</summary>
    [Parameter] public string? AxisUnit { get; set; }

    /// <summary>
    /// What the card draws: the plot (default), a table of the values in its place, or the table under the legend. The
    /// head and the picker stay in every view. With a table the picker takes any mix of groups, up to
    /// <see cref="TableCap"/> (unless <see cref="TableAnyMix"/> is off).
    /// </summary>
    [Parameter] public OdsChartView View { get; set; } = OdsChartView.Chart;

    /// <summary>Writes a period's date in the table's first column; null writes "3 Nov 2026".</summary>
    [Parameter] public Func<DateOnly, string>? PeriodFormat { get; set; }

    /// <summary>
    /// Where a screen-reader user reads a line too dense to list in the chart's text equivalent (more than
    /// <see cref="OdsStepChart.DenseThreshold"/> points) — forwarded as <see cref="OdsStepChart.TextEquivalentDense"/>.
    /// </summary>
    [Parameter] public string? DenseNote { get; set; }

    /// <summary>The table pager's rows-per-page presets.</summary>
    [Parameter] public IReadOnlyList<int> PageSizeOptions { get; set; } = OdsPageSizes.Default;

    /// <summary>
    /// With a table, any mix of groups and no palette cap: each column carries its own unit. False keeps the chart's
    /// rules in every view, for a host whose server read takes no more than the chart draws.
    /// </summary>
    [Parameter] public bool TableAnyMix { get; set; } = true;

    /// <summary>
    /// With a table, the most picks — the server read's own cap (the exchange-rate and instrument-price cards pass
    /// theirs). Null: every series.
    /// </summary>
    [Parameter] public int? TableCap { get; set; }

    [Parameter] public string? Class { get; set; }

    /// <summary>The present, forwarded to the chart. Tests pin it.</summary>
    [Parameter] public DateTime? Now { get; set; }

    private const string IndexedValue = "indexed";
    private const string AbsoluteValue = "absolute";

    private static readonly IReadOnlyList<OdsSegmentedOption> ScaleOptions =
    [
        new() { Value = IndexedValue, Label = "Change" },
        new() { Value = AbsoluteValue, Label = "Value" },
    ];

    private static string DefaultFormat(decimal n) => n.ToString("#,##0.##", CultureInfo.InvariantCulture);

    // Null until the reader chooses: the chart's Auto then indexes a comparison and shows real figures
    // for one line. A choice sticks.
    private List<string>? _sel;
    private OdsStepScale? _scale;

    // Colour leases, keyed by series key, for the life of the view.
    private readonly Dictionary<string, string?> _leases = new(StringComparer.Ordinal);

    private List<OdsTermHistorySeries> _list = [];
    private List<string> _active = [];
    private List<OdsTermHistorySeries> _picked = [];
    private List<OdsStepLine> _lines = [];
    private List<OdsOption> _options = [];

    // The table view: the picks in series order (each a column), those the chart leaves out in Chart and table, and
    // the table's own sort and page, newest first, 25 a page. A new pick or a new series set returns to page 1.
    private List<OdsTermHistorySeries> _tabled = [];
    private List<OdsTermHistorySeries> _tableOnly = [];
    private OdsTableSort _sort = new(DateKey, OdsSortDirection.Desc);
    private int _page = 1;
    private int _pageSize = OdsPageSizes.Default[0];
    private string? _seriesKey;

    /// <summary>The period column's key: not a currency code, an id or a measure, so no series key collides with it.</summary>
    internal const string DateKey = "_period";

    private OdsChartView EffectiveView => Enum.IsDefined(View) ? View : OdsChartView.Chart;

    /// <summary>With a table the picker's rules relax: any mix of groups, up to the table cap.</summary>
    private bool Free => EffectiveView != OdsChartView.Chart && TableAnyMix;

    private int EffectiveTableCap => Math.Max(1, TableCap ?? int.MaxValue);

    private OdsStepScale EffectiveScale => Scale ?? _scale ?? OdsStepScale.Auto;

    private string ScaleValue => EffectiveScale switch
    {
        OdsStepScale.Indexed => IndexedValue,
        OdsStepScale.Absolute => AbsoluteValue,
        _ => _picked.Count > 1 ? IndexedValue : AbsoluteValue,
    };

    protected override void OnParametersSet() => Resolve();

    private List<string> Valid(IEnumerable<string>? keys) =>
        (keys ?? []).Where(k => _list.Any(x => x.Key == k)).ToList();

    private void Resolve()
    {
        _list = Series.Where(s => s is { Points.Count: > 0 }).ToList();
        var seriesKey = string.Join("|", _list.Select(x => $"{x.Key}:{x.Points.Count}:{x.Points[0].Date:yyyy-MM-dd}"));
        if (seriesKey != _seriesKey)
        {
            _seriesKey = seriesKey;
            _page = 1;
        }

        if (_list.Count == 0)
        {
            _active = [];
            _picked = [];
            _lines = [];
            _options = [];
            _tabled = [];
            _tableOnly = [];
            return;
        }

        var cap = Math.Max(1, Palette.Count);
        // A table has a column per unit, so a view with one lifts both rules: any mix, up to the table cap. The chart
        // then draws the picks that share the FIRST pick's group, up to the palette; the rest are in the table only.
        var chosen = Free
            ? Valid(_sel ?? DefaultSelected).Distinct().Take(EffectiveTableCap).ToList()
            : SeedGroup(Valid(_sel ?? DefaultSelected)).Take(cap).ToList();
        _active = chosen.Count > 0 || AllowEmpty ? chosen : [_list[0].Key];
        _picked = SeedGroup(_active)
            .Select(k => _list.First(x => x.Key == k))
            .Take(cap)
            .ToList();
        _tabled = _list.Where(x => _active.Contains(x.Key)).ToList();
        _tableOnly = EffectiveView == OdsChartView.Both ? _tabled.Where(x => !_picked.Contains(x)).ToList() : [];

        // Renew held leases in selection order, then give newcomers their own hue if free, else the
        // first free palette colour.
        var taken = new HashSet<string>(StringComparer.Ordinal);
        foreach (var x in _picked)
        {
            if (_leases.GetValueOrDefault(x.Key) is not { } held)
            {
                continue;
            }

            if (!taken.Add(held))
            {
                _leases[x.Key] = null;
            }
        }
        var fallback = Palette.Count > 0 ? Palette[0] : "var(--chart-1)";
        foreach (var x in _picked)
        {
            if (_leases.GetValueOrDefault(x.Key) is not null)
            {
                continue;
            }

            var own = x.Color ?? fallback;
            var hue = !taken.Contains(own) ? own : (Palette.FirstOrDefault(h => !taken.Contains(h)) ?? fallback);
            _leases[x.Key] = hue;
            taken.Add(hue);
        }

        _lines = _picked
            .Select(x => new OdsStepLine { Id = x.Key, Label = x.Label, Color = ColorOf(x), Points = x.Points })
            .ToList();

        // The dash means "this is the line", so only a selected row carries its colour.
        _options = _list
            .Select(x => new OdsOption(x.Key, string.Join(" ", new[] { x.Label, x.Value, x.ToneLabel }.Where(t => !string.IsNullOrEmpty(t))))
            {
                Icon = "remove",
                IconColor = EffectiveView != OdsChartView.Table && _picked.Contains(x) ? ColorOf(x) : null,
            })
            .ToList();
    }

    // A seeded selection obeys the group rule a picked one does: the group of its first valid key.
    private List<string> SeedGroup(List<string> keys)
    {
        if (keys.Count == 0)
        {
            return keys;
        }

        var group = _list.First(x => x.Key == keys[0]).Group ?? "";
        return keys.Where(k => (_list.First(x => x.Key == k).Group ?? "") == group).ToList();
    }

    private string ColorOf(OdsTermHistorySeries x) =>
        _leases.GetValueOrDefault(x.Key) ?? x.Color ?? (Palette.Count > 0 ? Palette[0] : "var(--chart-1)");

    /// <summary>
    /// The picker's rules, applied to what the checkbox list proposes: a removal is honoured unless it
    /// empties the plot; an addition from another group replaces the selection; an addition past the
    /// cap is refused. With <paramref name="allowEmpty"/> the last line can be removed too.
    /// </summary>
    internal static List<string> NextSelection(
        IReadOnlyList<string> current,
        IReadOnlyCollection<string> proposed,
        IReadOnlyList<OdsTermHistorySeries> list,
        int cap,
        bool allowEmpty = false)
    {
        var added = proposed.Where(k => !current.Contains(k)).ToList();
        if (added.Count == 0)
        {
            return proposed.Count > 0 || allowEmpty ? current.Where(proposed.Contains).ToList() : current.Take(1).ToList();
        }

        var x = list.First(y => y.Key == added[^1]);
        if (current.Count == 0)
        {
            return [x.Key];
        }

        var first = list.First(y => y.Key == current[0]);
        if ((x.Group ?? "") != (first.Group ?? ""))
        {
            return [x.Key];
        }

        if (current.Count >= cap)
        {
            return [.. current];
        }

        return [.. current, x.Key];
    }

    /// <summary>
    /// The picker's rules while a table is shown: any mix of groups; an addition past <paramref name="tableCap"/> is
    /// refused; a removal is honoured unless it empties the card (with <paramref name="allowEmpty"/> it may). Kept picks
    /// keep their order, additions follow.
    /// </summary>
    internal static List<string> NextFreeSelection(
        IReadOnlyList<string> current,
        IReadOnlyCollection<string> proposed,
        int tableCap,
        bool allowEmpty = false)
    {
        if (proposed.Count > tableCap)
        {
            return [.. current];
        }

        var next = current.Where(proposed.Contains).Concat(proposed.Where(k => !current.Contains(k))).ToList();
        return next.Count > 0 || allowEmpty ? next : current.Take(1).ToList();
    }

    private async Task OnPick(IReadOnlyCollection<string> next)
    {
        _sel = Free
            ? NextFreeSelection(_active, next, EffectiveTableCap, AllowEmpty)
            : NextSelection(_active, next, _list, Math.Max(1, Palette.Count), AllowEmpty);
        _page = 1;
        Resolve();
        await SelectedChanged.InvokeAsync(_sel);
    }

    private void OnScale(string value)
    {
        _scale = value == IndexedValue ? OdsStepScale.Indexed : OdsStepScale.Absolute;
    }

    /// <summary>One row of the table view: a period and each picked line's value at it.</summary>
    internal sealed record TableRow(DateOnly Date, IReadOnlyDictionary<string, decimal> Values)
    {
        /// <summary>The period's time on <see cref="Date"/>, for a timed point (an hour); null for a day or longer.</summary>
        public TimeOnly? Time { get; init; }

        /// <summary>The UTC offset of <see cref="Time"/>; null when unknown.</summary>
        public TimeSpan? Offset { get; init; }

        /// <summary>The same date and time also has a row at another offset (the hour repeated when clocks go back).</summary>
        public bool Repeated { get; init; }

        /// <summary>A banded line's low and high at this period, by series key; the cell states them after the value.</summary>
        public IReadOnlyDictionary<string, (decimal Low, decimal High)> Bands { get; init; } =
            new Dictionary<string, (decimal Low, decimal High)>();

        /// <summary>The sort key: the instant when the offset is known, so a repeated hour sorts in its real order.</summary>
        internal DateTime At => Offset is { } o && Time is not null
            ? new DateTimeOffset(Date.ToDateTime(Time.Value), o).UtcDateTime
            : Date.ToDateTime(Time ?? TimeOnly.MinValue);
    }

    /// <summary>
    /// The table's rows, a row per period any picked line has a value at, sorted by <paramref name="sort"/>: the period,
    /// or a line's value with the periods it has no value at last in either direction, ties newest first.
    /// </summary>
    internal static List<TableRow> TableRows(IReadOnlyList<OdsTermHistorySeries> tabled, OdsTableSort sort)
    {
        var byDate = new Dictionary<(DateOnly Date, TimeOnly? Time, TimeSpan? Offset), Dictionary<string, decimal>>();
        var bands = new Dictionary<(DateOnly Date, TimeOnly? Time, TimeSpan? Offset), Dictionary<string, (decimal Low, decimal High)>>();
        foreach (var x in tabled)
        {
            foreach (var p in x.Points)
            {
                if (p?.Value is not { } value)
                {
                    continue;
                }

                var at = (p.Date, p.Time, p.Time is null ? null : p.Offset);
                if (!byDate.TryGetValue(at, out var values))
                {
                    byDate[at] = values = new Dictionary<string, decimal>(StringComparer.Ordinal);
                }
                values[x.Key] = value;
                if (p is { Low: { } low, High: { } high })
                {
                    if (!bands.TryGetValue(at, out var range))
                    {
                        bands[at] = range = new Dictionary<string, (decimal Low, decimal High)>(StringComparer.Ordinal);
                    }
                    range[x.Key] = (low, high);
                }
            }
        }

        var key = sort.Key == DateKey || tabled.Any(x => x.Key == sort.Key) ? sort.Key : DateKey;
        var sign = sort.Dir == OdsSortDirection.Asc ? 1 : -1;
        var repeated = byDate.Keys
            .Where(k => k.Time is not null && k.Offset is not null)
            .GroupBy(k => (k.Date, k.Time))
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToHashSet();
        var rows = byDate
            .Select(kv => new TableRow(kv.Key.Date, kv.Value)
            {
                Time = kv.Key.Time,
                Offset = kv.Key.Offset,
                Repeated = repeated.Contains((kv.Key.Date, kv.Key.Time)),
                Bands = bands.TryGetValue(kv.Key, out var range) ? range : new Dictionary<string, (decimal Low, decimal High)>(),
            })
            .ToList();
        rows.Sort((a, b) =>
        {
            if (key == DateKey)
            {
                return a.At.CompareTo(b.At) * sign;
            }

            var hasA = a.Values.TryGetValue(key, out var av);
            var hasB = b.Values.TryGetValue(key, out var bv);
            if (!hasA || !hasB)
            {
                return hasA == hasB ? b.At.CompareTo(a.At) : hasA ? -1 : 1;
            }

            var byValue = av.CompareTo(bv) * sign;
            return byValue != 0 ? byValue : b.At.CompareTo(a.At);
        });
        return rows;
    }

    private bool WithTable => EffectiveView != OdsChartView.Chart && _tabled.Count > 0;

    /// <summary>The period column: the date through <see cref="PeriodFormat"/>, then the time for a timed period ("…, 14:00").</summary>
    private string PeriodText(TableRow row) =>
        (PeriodFormat?.Invoke(row.Date) ?? row.Date.ToString("d MMM yyyy", CultureInfo.InvariantCulture))
        + (row.Time is { } t ? $", {t.ToString("HH:mm", CultureInfo.InvariantCulture)}" : "")
        + (row.Repeated && row.Offset is { } o ? $" ({OdsStepChart.OffsetText(o)})" : "");

    /// <summary>The cell: the value, then a banded line's range at that period ("0.6 (−2.1 to 3.4)").</summary>
    internal static string CellText(OdsTermHistorySeries x, TableRow row, decimal value)
    {
        var format = x.TableFormat ?? x.Format ?? DefaultFormat;
        return row.Bands.TryGetValue(x.Key, out var band)
            ? $"{format(value)} ({format(band.Low)} to {format(band.High)})"
            : format(value);
    }

    private string TableCaption =>
        $"{string.Join(", ", _tabled.Select(x => x.Label))} by {TextEquivalentLabel.ToLowerInvariant()}";

    /// <summary>Why some picks are in the table only: another unit, or only the palette cap (same unit).</summary>
    internal string TableOnlyNote
    {
        get
        {
            if (_tableOnly.Count == 0)
            {
                return string.Empty;
            }

            var otherUnit = _tableOnly.Any(x => (x.Group ?? "") != (_picked.Count > 0 ? _picked[0].Group ?? "" : ""));
            var names = _tableOnly.Count > 1
                ? $"{string.Join(", ", _tableOnly.Take(_tableOnly.Count - 1).Select(x => x.Label))} and {_tableOnly[^1].Label}"
                : _tableOnly[0].Label;
            return $"{names} {(_tableOnly.Count > 1 ? "are" : "is")} in the table only: the chart draws "
                + $"{(otherUnit ? "one unit at a time, " : "")}up to {Math.Max(1, Palette.Count)} lines.";
        }
    }

    private void OnSort(string key)
    {
        _sort = _sort.Key == key
            ? _sort with { Dir = _sort.Dir == OdsSortDirection.Asc ? OdsSortDirection.Desc : OdsSortDirection.Asc }
            : new OdsTableSort(key, OdsSortDirection.Desc);
        _page = 1;
    }

    private void OnPageSize(int size)
    {
        _pageSize = size;
        _page = 1;
    }
}
