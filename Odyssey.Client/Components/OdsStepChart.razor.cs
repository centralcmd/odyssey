using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace Odyssey.Client.Components;

/// <summary>
/// The parameter surface and plot geometry behind <c>OdsStepChart.razor</c> (Odyssey Design System ·
/// components/StepChart). See the markup file's header for what the card is and why it differs from
/// <see cref="OdsLineChart"/>.
/// </summary>
public partial class OdsStepChart : IAsyncDisposable
{
    /// <summary>The entries, any order — sorted by date internally. Null values are skipped.</summary>
    [Parameter] public IReadOnlyList<OdsStepPoint> Series { get; set; } = [];

    /// <summary>
    /// Compare several histories (supersedes <see cref="Series"/>). Plotted as <b>indexed change</b> by
    /// default — see <see cref="Scale"/>. Only overlay series sharing a unit and a currency: the
    /// component cannot know that, and the legend's figures would mix.
    /// </summary>
    [Parameter] public IReadOnlyList<OdsStepLine>? Lines { get; set; }

    /// <summary>
    /// How the y-axis is plotted. <see cref="OdsStepScale.Auto"/> indexes a comparison and shows real
    /// figures for a single series.
    /// </summary>
    [Parameter] public OdsStepScale Scale { get; set; } = OdsStepScale.Auto;

    /// <summary>How the entries are joined. A staircase unless the data drifts between readings.</summary>
    [Parameter] public OdsStepCurve Curve { get; set; } = OdsStepCurve.Step;

    /// <summary>Line + area + dot colour for the single-series form. Default <c>var(--chart-1)</c>.</summary>
    [Parameter] public string Color { get; set; } = "var(--chart-1)";

    [Parameter] public string? Title { get; set; }

    /// <summary>The sub-line under the title — a node, so a consumer can pass disclosures.</summary>
    [Parameter] public RenderFragment? Sub { get; set; }

    /// <summary>Formats the headline figure, the delta, the legend and (absent <see cref="AxisFormat"/>) the ticks.</summary>
    [Parameter]
    public Func<decimal, string> Format { get; set; } =
        static n => n.ToString("#,##0.##", CultureInfo.InvariantCulture);

    /// <summary>Compact y-axis tick formatter for an absolute axis; falls back to <see cref="Format"/>.</summary>
    [Parameter] public Func<decimal, string>? AxisFormat { get; set; }

    /// <summary>
    /// Show the change beside the figure — the in-force entry vs <b>the one before it</b>, not vs the
    /// first. Withheld where nothing has changed yet, and when several lines are plotted.
    /// </summary>
    [Parameter] public bool ShowDelta { get; set; }

    /// <summary>Show the head's figure + delta at all. Default true.</summary>
    [Parameter] public bool ShowFigure { get; set; } = true;

    /// <summary>Trailing text on the delta, e.g. "vs Mar ’26".</summary>
    [Parameter] public string? DeltaSuffix { get; set; }

    /// <summary>Signed (by sign) or Neutral (grey) — Neutral whenever the figure carries a colour of its own.</summary>
    [Parameter] public OdsDeltaTone DeltaTone { get; set; } = OdsDeltaTone.Signed;

    /// <summary>Override the headline figure (else the value IN FORCE, via <see cref="Format"/>).</summary>
    [Parameter] public string? Figure { get; set; }

    /// <summary>Colour for the headline figure — a hue the product already assigns (a direction, a kind).</summary>
    [Parameter] public string? FigureColor { get; set; }

    /// <summary>Fill under the in-force part of the line. Single-series only. Default true.</summary>
    [Parameter] public bool Area { get; set; } = true;

    /// <summary>The chart's own controls, in the title's place (a series picker).</summary>
    [Parameter] public RenderFragment? Controls { get; set; }

    /// <summary>A control that changes how the chart reads (an axis toggle), at the head's right.</summary>
    [Parameter] public RenderFragment? ControlsEnd { get; set; }

    /// <summary>Text on the present-day marker.</summary>
    [Parameter] public string NowLabel { get; set; } = "Today";

    /// <summary>
    /// The value axis's unit (a currency code), drawn over its tick labels and right-aligned with them. Only while
    /// the axis carries real figures: an indexed axis already says % on every tick.
    /// </summary>
    [Parameter] public string? AxisUnit { get; set; }

    /// <summary>Visually-hidden table of every entry, its value and its state. Opt-in.</summary>
    [Parameter] public bool TextEquivalent { get; set; }

    [Parameter] public string TextEquivalentLabel { get; set; } = "Effective from";

    /// <summary>
    /// A dense line's text equivalent states the count instead of listing every entry; this follows it and says where
    /// to read them ("The table under the chart lists them.") — DS <c>textEquivalentDense</c>.
    /// </summary>
    [Parameter] public string? TextEquivalentDense { get; set; }

    [Parameter] public string? AriaLabel { get; set; }

    [Parameter] public string? Class { get; set; }

    /// <summary>Shown when the series has no plottable entries. State the cause.</summary>
    [Parameter] public string EmptyLabel { get; set; } = "No entries yet.";

    /// <summary>
    /// Draw the plot, the legend and the hidden text equivalent. False keeps only the head and
    /// <see cref="ChildContent"/> — a host's table view (DS <c>showPlot</c>).
    /// </summary>
    [Parameter] public bool ShowPlot { get; set; } = true;

    /// <summary>Rendered inside the card under the plot and its legend — a host's table of the values (DS <c>children</c>).</summary>
    [Parameter] public RenderFragment? ChildContent { get; set; }

    /// <summary>The present, for the today marker and the in-force split. Defaults to now (UTC); tests pin it.</summary>
    [Parameter] public DateTime? Now { get; set; }

    // The plot box inside the W × 252 viewBox — LineChart's, so the two cards read as one. The left
    // edge widens with the y labels exactly as LineChart's does (OdsLineChart.AxisGutter), and W is
    // the plot's measured pixel width, as LineChart's is (issue #274).
    private const double YTop = 28, YBot = 212;
    private double X0 => _x0;
    private double X1 => _vbW - OdsLineChart.PlotRightInset;
    private double _x0 = OdsLineChart.DefaultX0;
    private double _vbW = OdsLineChart.DefaultViewBoxWidth;

    [Inject] private IJSRuntime JS { get; set; } = default!;

    private ElementReference _plotRef;
    private PlotWidthObserver? _widthObserver;

    private string ViewBox => $"0 0 {F(_vbW)} {F(OdsLineChart.ViewBoxHeight)}";

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        _widthObserver ??= new PlotWidthObserver(JS, OnPlotWidth);
        await _widthObserver.SyncAsync(_plots.Count > 0 && ShowPlot ? _plotRef : null);
    }

    // The paths are laid out once per parameter set, so a new width re-runs the layout. The hover is
    // kept: the entries are the same, only their x positions moved.
    private Task OnPlotWidth(double width) => InvokeAsync(() =>
    {
        var w = Math.Round(width);
        if (w <= 0 || w == _vbW)
        {
            return;
        }

        _vbW = w;
        Layout();
        StateHasChanged();
    });

    public async ValueTask DisposeAsync()
    {
        if (_widthObserver is not null)
        {
            await _widthObserver.DisposeAsync();
        }

        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// One plotted entry: its day, its time on that day (null: the day itself), the UTC offset of that time (null:
    /// unknown), its value, and the band around it (null: none).
    /// </summary>
    internal readonly record struct StepEntry(DateOnly Date, TimeOnly? Time, TimeSpan? Offset, double Value, string? PointId, string? Note)
    {
        public double? Low { get; init; }

        public double? High { get; init; }

        public bool HasBand => Low is not null && High is not null;
    }

    /// <summary>
    /// Past this many entries in one line (a year of hours) a disc per entry is neither readable nor cheap: the line
    /// draws only its in-force dot, the hover comes from strips over the plot, and the text equivalent counts the
    /// entries instead of listing them (DS <c>SC_DENSE</c>).
    /// </summary>
    internal const int DenseThreshold = 400;

    internal sealed record Plot(
        string Id,
        string Label,
        string Color,
        IReadOnlyList<StepEntry> Pts,
        int InForce,
        string Solid,
        string Dashed,
        string AreaPath,
        double Dodge,
        string Band = "");

    private readonly List<Plot> _plots = [];

    // The hovered entry: which plot, and which of its points. Null when the pointer is off the plot
    // and it is not focused.
    private (string PlotId, int Index)? _hover;

    // Whether the readout was opened from the keyboard, which is the only time the live region speaks.
    private bool _hoverByKey;

    private void ShowHover((string PlotId, int Index) entry, bool byKey)
    {
        _hover = entry;
        _hoverByKey = byKey;
    }

    private void ClearHover()
    {
        _hover = null;
        _hoverByKey = false;
    }

    // Every entry in keyboard order (by time, then by series, so Left / Right walk the time axis), its axis time, and
    // each entry's place in it. Built once per layout: a dense chart has thousands of entries and every key needs them.
    private List<(string PlotId, int Index)>? _keyOrder;
    private List<double> _keyT = [];
    private Dictionary<(string PlotId, int Index), int> _keyAt = [];

    private List<(string PlotId, int Index)> KeyOrder
    {
        get
        {
            if (_keyOrder is null)
            {
                var entries = _plots
                    .SelectMany((p, pi) => p.Pts.Select((pt, i) => (p.Id, i, T: Days(pt), pi)))
                    .OrderBy(e => e.T).ThenBy(e => e.pi)
                    .ToList();
                _keyOrder = [.. entries.Select(e => (e.Id, e.i))];
                _keyT = [.. entries.Select(e => e.T)];
                _keyAt = _keyOrder.Select((k, n) => (k, n)).ToDictionary(e => e.k, e => e.n);
            }

            return _keyOrder;
        }
    }

    /// <summary>How far Page Up / Page Down jump along the time axis: a day of hours, else a month of days.</summary>
    private double PageDays => _timed ? 1 : 30;

    private void OnPlotFocus()
    {
        if (_hover is not null || Primary is not { } p)
        {
            return;
        }

        ShowHover((p.Id, p.InForce), byKey: true);
    }

    /// <summary>Left / Right step the keyboard readout; Escape closes it (see OdsLineChart.OnPlotKey).</summary>
    private void OnPlotKey(Microsoft.AspNetCore.Components.Web.KeyboardEventArgs e)
    {
        if (e.Key == "Escape")
        {
            ClearHover();
            return;
        }
        if (e.Key is not ("ArrowLeft" or "ArrowRight" or "Home" or "End" or "PageUp" or "PageDown"))
        {
            return;
        }

        var order = KeyOrder;
        if (order.Count == 0)
        {
            return;
        }

        var last = order.Count - 1;
        var at = _hover is { } h && _keyAt.TryGetValue(h, out var found) ? found : last;
        var next = e.Key switch
        {
            "Home" => 0,
            "End" => last,
            "ArrowLeft" => at - 1,
            "ArrowRight" => at + 1,
            // At least one entry further, and then as far as the first entry a page away (time, not entries: hours
            // stay hours whether one line or three share the axis).
            "PageDown" => Math.Max(at + 1, FirstAtOrAfter(_keyT[at] + PageDays)),
            _ => Math.Min(at - 1, FirstAtOrAfter(_keyT[at] - PageDays + 1e-9) - 1),
        };

        ShowHover(order[Math.Clamp(next, 0, last)], byKey: true);
    }

    /// <summary>The first keyboard entry at or after axis time <paramref name="t"/>; the count past the end.</summary>
    private int FirstAtOrAfter(double t)
    {
        int lo = 0, hi = _keyT.Count;
        while (lo < hi)
        {
            var mid = (lo + hi) / 2;
            if (_keyT[mid] < t)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        return lo;
    }

    private string PlotKeyLabel =>
        $"{EffectiveAriaLabel}. Use Left and Right arrow keys to read each entry, Page Up and Page Down to jump {(_timed ? "a day" : "a month")}, Home and End for the first and last.";

    /// <summary>The change from the entry before, as the readout and the table state it; "—" for the first.</summary>
    private string ChangeText(Plot p, int i)
    {
        if (i == 0)
        {
            return "—";
        }

        var d = p.Pts[i].Value - p.Pts[i - 1].Value;
        return d == 0 ? "No change" : $"{(d > 0 ? "+" : "−")}{Format((decimal)Math.Abs(d))}";
    }

    /// <summary>The live region's sentence for the entry the keyboard is on.</summary>
    private string? TipText
    {
        get
        {
            if (_hover is not { } h || _plots.FirstOrDefault(q => q.Id == h.PlotId) is not { } p || h.Index >= p.Pts.Count)
            {
                return null;
            }

            var pt = p.Pts[h.Index];
            var change = OdsLineChart.SpokenChange(ChangeText(p, h.Index), h.Index);
            var note = string.IsNullOrEmpty(pt.Note) ? "" : $". {pt.Note}";
            var range = RangeText(pt) is { } r ? $", range {r}" : "";
            return $"{TipKey(p, pt)}: {Format((decimal)pt.Value)}{range}{change}{note}";
        }
    }

    /// <summary>The hover readout's key line: the series (when several share the axis), the date, and whether it is scheduled.</summary>
    private string TipKey(Plot p, StepEntry e) =>
        $"{(_multi && !string.IsNullOrEmpty(p.Label) ? $"{p.Label} · " : "")}"
        + OdsDates.LongUnpadded(e.Date)
        + (e.Time is { } t ? $", {ClockOf(e, t)}" : "")
        + (IsScheduled(e) ? " · Scheduled" : "");

    /// <summary>
    /// An entry's time, with its UTC offset when the same wall-clock time also occurs at another offset (the hour
    /// repeated when clocks go back), so the two read apart.
    /// </summary>
    private string ClockOf(StepEntry e, TimeOnly t) =>
        Clock(t) + (e.Offset is { } o && _repeated.Contains((e.Date, t)) ? $" ({OffsetText(o)})" : "");

    internal static string OffsetText(TimeSpan o) =>
        $"UTC{(o < TimeSpan.Zero ? "−" : "+")}{o.Duration().ToString(@"hh\:mm", CultureInfo.InvariantCulture)}";

    private static string Clock(TimeOnly t) => t.ToString("HH:mm", CultureInfo.InvariantCulture);

    /// <summary>The text equivalent's row header: the ISO date, and the time when the entry has one.</summary>
    private string RowDate(StepEntry e) =>
        e.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + (e.Time is { } t ? $" {ClockOf(e, t)}" : "");
    private bool _multi;
    private bool _indexed;
    private bool _dense;
    private bool _timed;
    private double _t0, _tMax, _now, _yMin, _yMax;
    private double[] _gridVals = [];
    private string _fillId = "";

    private bool HasData => _plots.Count > 0;
    private Plot? Primary => _plots.Count > 0 ? _plots[0] : null;

    private bool FigureShown => ShowFigure && !_multi && (Figure is not null || HasData);

    private (double Value, double? Prev)? Headline
    {
        get
        {
            if (Primary is not { } p)
            {
                return null;
            }

            var last = p.Pts[p.InForce].Value;
            return (last, p.InForce > 0 ? p.Pts[p.InForce - 1].Value : null);
        }
    }

    private static double Days(DateOnly d) => d.DayNumber;

    /// <summary>
    /// An entry's place on the time axis, in days. A timed entry with an offset is placed by its instant, shown in
    /// the chart's axis offset (the newest entry's), so the hour repeated when clocks go back takes its own place
    /// instead of landing on the first one, and the skipped hour leaves no gap.
    /// </summary>
    private double Days(StepEntry e) =>
        e.Date.DayNumber
        + (e.Time is { } t ? t.ToTimeSpan().TotalDays : 0)
        - (e.Time is not null && e.Offset is { } o && _axisOffset is { } a ? (o - a).TotalDays : 0);

    // The offset the axis reads in (the newest offset-bearing entry's), and the wall-clock times that occur at more
    // than one offset.
    private TimeSpan? _axisOffset;
    private HashSet<(DateOnly Date, TimeOnly Time)> _repeated = [];

    protected override void OnParametersSet()
    {
        ClearHover();
        _keyOrder = null;
        Layout();
    }

    private void Layout()
    {
        var now = Now ?? DateTime.UtcNow;
        // Fractional day: a point dated today is already in force, one dated tomorrow is not.
        _now = DateOnly.FromDateTime(now).DayNumber + now.TimeOfDay.TotalDays;

        // Lines says what to plot; the COUNT says how to read it — one line keeps a headline figure and
        // a real-value axis whether it arrived as Series or as a one-entry Lines.
        IEnumerable<OdsStepLine> source = Lines is { Count: > 0 }
            ? Lines
            : [new OdsStepLine { Id = "_", Label = Title ?? "", Color = Color, Points = Series }];
        var sets = source
            .Select((l, i) => (Id: string.IsNullOrEmpty(l.Id) ? $"l{i}" : l.Id, l.Label, Color: l.Color ?? Color, Pts: Sort(l.Points)))
            .Where(l => l.Pts.Count > 0)
            .ToList();

        _plots.Clear();
        _anyBand = false;
        _multi = sets.Count > 1;
        _dense = sets.Any(s => s.Pts.Count > DenseThreshold);
        _timed = sets.Any(s => s.Pts.Any(p => p.Time is not null));
        var withOffset = sets.SelectMany(s => s.Pts).Where(p => p.Time is not null && p.Offset is not null).ToList();
        _axisOffset = withOffset.Count == 0
            ? null
            : withOffset.MaxBy(p => p.Date.ToDateTime(p.Time!.Value) - p.Offset!.Value).Offset;
        _repeated = [.. withOffset
            .GroupBy(p => (p.Date, Time: p.Time!.Value))
            .Where(g => g.Select(p => p.Offset).Distinct().Count() > 1)
            .Select(g => g.Key)];
        if (sets.Count == 0)
        {
            return;
        }

        _indexed = Scale == OdsStepScale.Auto ? _multi : Scale == OdsStepScale.Indexed;

        var allDays = sets.SelectMany(s => s.Pts).Select(Days).ToList();
        _t0 = allDays.Min();
        // The axis runs to whichever is later: the present, or the furthest scheduled entry. One day
        // of span is the floor, so a history whose only entry is dated today still has a plot.
        _tMax = Math.Max(Math.Max(_now, allDays.Max()), _t0 + 1);

        // A band's edges are plotted values too, so the axis holds the whole range, not just the line through it.
        var vals = sets.SelectMany(s => s.Pts.SelectMany(p => new[] { p.Value, p.Low ?? p.Value, p.High ?? p.Value })
            .Select(v => Plotted(s.Pts, v))).ToList();
        double lo = vals.Min(), hi = vals.Max();
        if (lo == hi)
        {
            // A set that has never changed has no range, so the band is invented — in whatever unit is
            // being PLOTTED: indexed fractions need a visible band, a rate (a fraction) half a point, a
            // rent a proportional one rather than fake precision.
            var band = _indexed ? 0.02 : FlatBand(lo);
            lo -= band;
            hi += band;
        }
        var pad = (hi - lo) * 0.18;
        // No zero clamp for data that goes negative; an all-positive set is floored at zero rather than
        // padded into a negative region the value could never occupy.
        _yMin = lo >= 0 ? Math.Max(0, lo - pad) : lo - pad;
        _yMax = hi + pad;
        _gridVals = OdsLineChart.DistinctTicks(OdsLineChart.GridSets(_yMin, _yMax, straddles: false), Tick);
        // Before any Sx call: the paths below are laid out against this edge.
        _x0 = OdsLineChart.AxisGutter(_gridVals.Select(Tick));

        var nowX = Sx(_now);
        for (var i = 0; i < sets.Count; i++)
        {
            var s = sets[i];
            var walk = new List<(double X, double Y)>();
            for (var j = 0; j < s.Pts.Count; j++)
            {
                var px = Sx(Days(s.Pts[j]));
                var py = Sy(Plotted(s.Pts, s.Pts[j].Value));
                if (j == 0 || Curve != OdsStepCurve.Step)
                {
                    walk.Add((px, py));
                }
                else
                {
                    walk.Add((px, walk[^1].Y));
                    walk.Add((px, py));
                }
            }
            if (Curve == OdsStepCurve.Smooth)
            {
                walk = Monotone(walk);
            }

            walk.Add((Sx(_tMax), walk[^1].Y));

            var solid = Clip(walk, nowX, keepBelow: true);
            var dashed = Clip(walk, nowX, keepBelow: false);
            var area = solid.Count > 1
                ? $"{Path(solid)} L {F(solid[^1].X)} {F(YBot)} L {F(solid[0].X)} {F(YBot)} Z"
                : "";
            // Coincident strokes: indexed mode starts EVERY series at 0%, so shared spans are the
            // normal case. Every line is fanned by a constant hair — under the stroke width — so each
            // colour stays findable while no value the axis could read moves.
            var dodge = _multi ? (i - (sets.Count - 1) / 2.0) * 2.6 : 0;
            _plots.Add(new Plot(s.Id, s.Label, s.Color, s.Pts, InForceIndex(s.Pts), Path(solid), Path(dashed), area, dodge, BandPath(s.Pts)));
        }

        _anyBand = _plots.Any(p => !string.IsNullOrEmpty(p.Band));
        _fillId = $"odc-sc-fill-{Guid.NewGuid():N}";
        _strips = _dense ? Strips() : [];
    }

    /// <summary>A dense chart's hover surface: a cell of a vertical strip, standing for one line's entry.</summary>
    internal readonly record struct HoverCell(double X, double Y, double Width, double Height, string PlotId, int Index);

    private List<HoverCell> _strips = [];

    /// <summary>How wide one strip of a dense chart's hover surface is, in viewBox units (a viewBox unit is about one CSS pixel).</summary>
    internal const double StripWidth = 4;

    /// <summary>
    /// The dense chart's hover surface (DS <c>hoverNearest</c>), without script: the plot is cut into narrow strips,
    /// each standing for the entry nearest its middle on every line, and each strip is split between the lines at
    /// the midpoints of their heights, so the pointer finds the nearest entry of the nearest line.
    /// </summary>
    private List<HoverCell> Strips()
    {
        var cells = new List<HoverCell>();
        var width = X1 - X0;
        var count = Math.Max(1, (int)Math.Ceiling(width / StripWidth));
        var step = width / count;
        double top = YTop - 14, bottom = YBot;
        for (var k = 0; k < count; k++)
        {
            var x = X0 + k * step;
            var mid = x + step / 2;
            var near = _plots
                .Select(p => (p.Id, Index: Nearest(p, mid), Plot: p))
                .Select(e => (e.Id, e.Index, Y: Sy(Plotted(e.Plot.Pts, e.Plot.Pts[e.Index].Value)) + e.Plot.Dodge))
                .OrderBy(e => e.Y)
                .ToList();
            for (var j = 0; j < near.Count; j++)
            {
                var from = j == 0 ? top : (near[j - 1].Y + near[j].Y) / 2;
                var to = j == near.Count - 1 ? bottom : (near[j].Y + near[j + 1].Y) / 2;
                if (to > from)
                {
                    cells.Add(new HoverCell(x, from, step, to - from, near[j].Id, near[j].Index));
                }
            }
        }

        return cells;
    }

    /// <summary>The index of <paramref name="p"/>'s entry nearest the x position <paramref name="x"/>.</summary>
    private int Nearest(Plot p, double x)
    {
        int lo = 0, hi = p.Pts.Count - 1;
        while (lo < hi)
        {
            var mid = (lo + hi) / 2;
            if (Sx(Days(p.Pts[mid])) < x)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        return lo > 0 && Math.Abs(Sx(Days(p.Pts[lo - 1])) - x) <= Math.Abs(Sx(Days(p.Pts[lo])) - x) ? lo - 1 : lo;
    }

    /// <summary>The dense text equivalent: the count, then where to read the entries.</summary>
    private string DenseText =>
        $"{(string.IsNullOrEmpty(Title) ? "" : $"{Title}: ")}{_plots.Sum(p => p.Pts.Count).ToString("#,##0", CultureInfo.InvariantCulture)} entries, too many to list beside the chart."
        + (string.IsNullOrEmpty(TextEquivalentDense) ? "" : $" {TextEquivalentDense}");

    private static List<StepEntry> Sort(IReadOnlyList<OdsStepPoint>? points) =>
        (points ?? [])
            .Where(p => p?.Value is not null)
            // The same wall-clock time at a larger offset is the earlier instant (the first of a repeated hour).
            .OrderBy(p => p.Date).ThenBy(p => p.Time ?? TimeOnly.MinValue).ThenByDescending(p => p.Offset ?? TimeSpan.Zero)
            .Select(p => new StepEntry(p.Date, p.Time, p.Offset, (double)p.Value!.Value, p.Id, p.Note)
            {
                // A band needs both edges; one alone is no range.
                Low = p is { Low: { } lo, High: not null } ? (double)lo : null,
                High = p is { Low: not null, High: { } hi } ? (double)hi : null,
            })
            .ToList();

    /// <summary>
    /// The shaded range behind a line (a day's low to high around its mean), one closed shape per run of entries that
    /// carry both edges, joined as the line is (<see cref="Curve"/>). It breaks where an entry has no band, and a lone
    /// entry with one is a narrow bar, so a missing range never reads as a narrow one. Empty when no entry has a band.
    /// </summary>
    private string BandPath(IReadOnlyList<StepEntry> pts)
    {
        var sb = new StringBuilder();
        var run = new List<StepEntry>();
        foreach (var e in pts.Append(default))
        {
            if (e.HasBand)
            {
                run.Add(e);
                continue;
            }

            if (run.Count == 1)
            {
                var x = Sx(Days(run[0]));
                var top = Sy(Plotted(pts, run[0].High!.Value));
                var bottom = Math.Max(Sy(Plotted(pts, run[0].Low!.Value)), top + 1);
                sb.Append($"M {F(x - 3)} {F(top)} L {F(x + 3)} {F(top)} L {F(x + 3)} {F(bottom)} L {F(x - 3)} {F(bottom)} Z ");
            }
            else if (run.Count > 1)
            {
                var upper = Edge(run, pts, e2 => e2.High!.Value);
                var lower = Edge(run, pts, e2 => e2.Low!.Value);
                lower.Reverse();
                sb.Append(Path([.. upper, .. lower])).Append(" Z ");
            }

            run.Clear();
        }

        return sb.ToString().TrimEnd();
    }

    /// <summary>One edge of a band run, walked as the line is: stepped, straight or smoothed.</summary>
    private List<(double X, double Y)> Edge(List<StepEntry> run, IReadOnlyList<StepEntry> pts, Func<StepEntry, double> pick)
    {
        var walk = new List<(double X, double Y)>();
        foreach (var e in run)
        {
            var px = Sx(Days(e));
            var py = Sy(Plotted(pts, pick(e)));
            if (walk.Count > 0 && Curve == OdsStepCurve.Step)
            {
                walk.Add((px, walk[^1].Y));
            }

            walk.Add((px, py));
        }

        return Curve == OdsStepCurve.Smooth ? Monotone(walk) : walk;
    }

    /// <summary>An entry's band as the readout and the table state it: "−2.1 °C to 3.4 °C"; null without one.</summary>
    private string? RangeText(StepEntry e) =>
        e.HasBand ? $"{Format((decimal)e.Low!.Value)} to {Format((decimal)e.High!.Value)}" : null;

    // Set once per layout: the text equivalent reads it on every row, and a line without a band never short-circuits.
    private bool AnyBand => _anyBand;
    private bool _anyBand;

    /// <summary>
    /// The one answer to "what does this cost": the latest entry that has already taken effect. An
    /// entirely-future series is represented by its soonest entry.
    /// </summary>
    private int InForceIndex(IReadOnlyList<StepEntry> pts)
    {
        var i = pts.Count(p => Days(p) <= _now) - 1;
        return i < 0 ? 0 : i;
    }

    private bool IsScheduled(StepEntry e) => Days(e) > _now;

    /// <summary>A series' move from its own first entry — what indexed mode plots and every legend row states.</summary>
    private static double MoveOf(IReadOnlyList<StepEntry> pts, double v)
    {
        var baseValue = pts[0].Value;
        return baseValue != 0 ? (v - baseValue) / Math.Abs(baseValue) : 0;
    }

    // A zero first entry has no percentage change, so it is plotted absolutely — better than dividing by zero.
    private double Plotted(IReadOnlyList<StepEntry> pts, double v) =>
        !_indexed ? v : pts[0].Value != 0 ? MoveOf(pts, v) : v;

    /// <summary>
    /// The half-band invented around a never-changed ABSOLUTE value, which has no range of its own. It
    /// is proportional, because a fixed ±0.005 is half a point around a rate (right, since rates are
    /// stored as fractions below 1) and fake precision around a rent. Shared with the account rate
    /// chart so the two cannot drift.
    /// </summary>
    internal static double FlatBand(double value) =>
        Math.Abs(value) >= 1 ? Math.Abs(value) * 0.05 : 0.005;

    /// <summary>Signed whole percent; the sign comes from the ROUNDED magnitude, so a hair above zero never prints "+0%".</summary>
    internal static string FormatIndexed(double v)
    {
        var n = (int)Math.Round(Math.Abs(v) * 100, MidpointRounding.AwayFromZero);
        var sign = n == 0 ? "" : v > 0 ? "+" : "−";
        return $"{sign}{n}%";
    }

    private string Tick(double v) =>
        _indexed ? FormatIndexed(v) : (AxisFormat ?? Format)((decimal)(Math.Abs(_yMax) < 10 ? v : Math.Round(v)));

    private string LegendMove(Plot p)
    {
        if (p.Pts.Count < 2)
        {
            return "no changes yet";
        }

        var cur = p.Pts[p.InForce].Value;
        if (_indexed)
        {
            return FormatIndexed(MoveOf(p.Pts, cur));
        }

        var d = cur - p.Pts[0].Value;
        return $"{(d > 0 ? "+" : d < 0 ? "−" : "")}{Format((decimal)Math.Abs(d))}";
    }

    private string DeltaText(double d) =>
        $"{(d >= 0 ? "+" : "−")}{Format((decimal)Math.Abs(d))}{(string.IsNullOrEmpty(DeltaSuffix) ? "" : " " + DeltaSuffix)}";

    private string DeltaClass(double d) =>
        DeltaTone == OdsDeltaTone.Neutral ? "odc-lc-delta neutral" : d >= 0 ? "odc-lc-delta income" : "odc-lc-delta expense";

    private string StateOf(Plot p, int i) =>
        IsScheduled(p.Pts[i]) ? "Scheduled" : i == p.InForce ? "In force" : "Superseded";

    private string EffectiveAriaLabel =>
        !string.IsNullOrEmpty(AriaLabel) ? AriaLabel
        : _multi ? $"{string.Join(", ", _plots.Select(p => p.Label).Where(l => !string.IsNullOrEmpty(l)))} — values over time"
        : !string.IsNullOrEmpty(Title) ? $"{Title} — value over time"
        : "Value over time";

    private double Sx(double t) => X0 + (t - _t0) / (_tMax - _t0) * (X1 - X0);

    private double Sy(double v) => YBot - (v - _yMin) / (_yMax - _yMin != 0 ? _yMax - _yMin : 1) * (YBot - YTop);

    private double NowX => Sx(_now);

    internal static string F(double v) => v.ToString("0.#", CultureInfo.InvariantCulture);

    /// <summary>
    /// A monotone cubic (Fritsch–Carlson) through <paramref name="pts"/>, sampled into a polyline so the
    /// now-marker clip and the area fill work unchanged. It never overshoots an entry.
    /// </summary>
    internal static List<(double X, double Y)> Monotone(IReadOnlyList<(double X, double Y)> pts, int samples = 16)
    {
        if (pts.Count < 3)
        {
            return [.. pts];
        }

        var k = pts.Count;
        var d = new double[k - 1];
        var m = new double[k];
        for (var i = 0; i < k - 1; i++)
        {
            var dx = pts[i + 1].X - pts[i].X;
            d[i] = (pts[i + 1].Y - pts[i].Y) / (dx == 0 ? 1e-9 : dx);
        }

        m[0] = d[0];
        m[k - 1] = d[k - 2];
        for (var i = 1; i < k - 1; i++)
        {
            m[i] = d[i - 1] * d[i] <= 0 ? 0 : (d[i - 1] + d[i]) / 2;
        }

        for (var i = 0; i < k - 1; i++)
        {
            if (d[i] == 0)
            {
                m[i] = 0;
                m[i + 1] = 0;
                continue;
            }

            var a = m[i] / d[i];
            var b = m[i + 1] / d[i];
            var h = a * a + b * b;
            if (h > 9)
            {
                var t = 3 / Math.Sqrt(h);
                m[i] = t * a * d[i];
                m[i + 1] = t * b * d[i];
            }
        }

        var output = new List<(double X, double Y)> { pts[0] };
        for (var i = 0; i < k - 1; i++)
        {
            var (x0, y0) = pts[i];
            var (x1, y1) = pts[i + 1];
            var dx = x1 - x0;
            for (var j = 1; j <= samples; j++)
            {
                var t = (double)j / samples;
                var t2 = t * t;
                var t3 = t2 * t;
                output.Add((
                    x0 + dx * t,
                    ((2 * t3) - (3 * t2) + 1) * y0 + (t3 - (2 * t2) + t) * dx * m[i]
                    + ((-2 * t3) + (3 * t2)) * y1 + (t3 - t2) * dx * m[i + 1]));
            }
        }

        return output;
    }

    private static string Path(List<(double X, double Y)> pts) =>
        pts.Count == 0 ? "" : "M " + string.Join(" L ", pts.Select(p => $"{F(p.X)} {F(p.Y)}"));

    /// <summary>
    /// Clip an axis-aligned polyline to x ≤ bound (or x ≥ bound), interpolating the crossing so the
    /// solid/dashed split lands exactly on the now marker.
    /// </summary>
    internal static List<(double X, double Y)> Clip(IReadOnlyList<(double X, double Y)> pts, double bound, bool keepBelow)
    {
        var output = new List<(double X, double Y)>();
        for (var i = 0; i < pts.Count; i++)
        {
            var p = pts[i];
            var inside = keepBelow ? p.X <= bound : p.X >= bound;
            if (i > 0)
            {
                var prev = pts[i - 1];
                var prevInside = keepBelow ? prev.X <= bound : prev.X >= bound;
                if (inside != prevInside)
                {
                    output.Add(prev.X == p.X
                        ? (bound, inside ? prev.Y : p.Y)
                        : (bound, prev.Y + (p.Y - prev.Y) * ((bound - prev.X) / (p.X - prev.X))));
                }
            }
            if (inside)
            {
                output.Add(p);
            }
        }
        return output;
    }

    private static string Enc(string s) => System.Net.WebUtility.HtmlEncode(s);

    private static string MonY(DateOnly d) =>
        d.ToString("MMM", CultureInfo.InvariantCulture) + " ’" + (d.Year % 100).ToString("00", CultureInfo.InvariantCulture);

    // Razor reserves <text> as a control keyword, so the axis labels are emitted as raw SVG markup.
    private string YAxisMarkup => string.Concat(_gridVals.Select(v =>
        $"<text x=\"{F(X0 - OdsLineChart.AxisLabelGap)}\" y=\"{F(Sy(v) + 4)}\" text-anchor=\"end\">{Enc(Tick(v))}</text>"))
        + (string.IsNullOrEmpty(AxisUnit) || _indexed
            ? string.Empty
            : $"<text class=\"odc-sc-unit\" x=\"{F(X0 - OdsLineChart.AxisLabelGap)}\" y=\"{F(YTop - 18)}\" text-anchor=\"end\">{Enc(AxisUnit)}</text>");

    /// <summary>
    /// One label per change, dropped where two would collide or repeat the one before, never within reach of the now
    /// label. Dated entries name month and year; timed ones name days within 92 days and hours within 2.
    /// </summary>
    private string XAxisMarkup
    {
        get
        {
            var sb = new StringBuilder();
            var lastX = double.NegativeInfinity;
            string? lastLabel = null;
            var nowX = NowX;
            var span = _tMax - _t0;
            foreach (var e in _plots.SelectMany(p => p.Pts).DistinctBy(p => (p.Date, p.Time, p.Offset)).OrderBy(Days))
            {
                var px = Sx(Days(e));
                var label = XLabel(e, span);
                if (label == lastLabel || px - lastX < 64 || Math.Abs(px - nowX) < 48)
                {
                    continue;
                }

                sb.Append($"<text x=\"{F(px)}\" y=\"{F(YBot + 26)}\" text-anchor=\"middle\">{Enc(label)}</text>");
                lastX = px;
                lastLabel = label;
            }
            return sb.ToString();
        }
    }

    private string XLabel(StepEntry e, double spanDays) =>
        !_timed ? MonY(e.Date)
        : spanDays <= 2 ? Clock(e.Time ?? TimeOnly.MinValue)
        : spanDays <= 92 ? e.Date.ToString("d MMM", CultureInfo.InvariantCulture)
        : MonY(e.Date);

    private string NowMarkup
    {
        get
        {
            var nowX = NowX;
            var anchor = nowX > (X0 + X1) / 2 ? "end" : "start";
            return $"<text class=\"odc-lc-axis odc-sc-nowlabel\" x=\"{F(Math.Min(nowX + 6, X1))}\" y=\"{F(YTop - 18)}\" text-anchor=\"{anchor}\">{Enc(NowLabel)}</text>";
        }
    }

    private string DotsMarkup(Plot p)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < p.Pts.Count; i++)
        {
            if (_dense && i != p.InForce)
            {
                continue;
            }

            var cx = F(Sx(Days(p.Pts[i])));
            var cy = F(Sy(Plotted(p.Pts, p.Pts[i].Value)));
            var color = Enc(p.Color);
            if (IsScheduled(p.Pts[i]))
            {
                sb.Append($"<circle cx=\"{cx}\" cy=\"{cy}\" r=\"4\" fill=\"var(--mud-palette-surface)\" stroke=\"{color}\" stroke-width=\"1.8\"></circle>");
            }
            else
            {
                sb.Append($"<circle cx=\"{cx}\" cy=\"{cy}\" r=\"{(i == p.InForce ? 4 : 3)}\" fill=\"{color}\"></circle>");
            }
        }
        return sb.ToString();
    }

    private static string? DodgeTransform(Plot p) =>
        p.Dodge != 0 ? $"translate(0 {p.Dodge.ToString("0.00", CultureInfo.InvariantCulture)})" : null;
}
