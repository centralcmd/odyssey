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
        if (_list.Count == 0)
        {
            _active = [];
            _picked = [];
            _lines = [];
            _options = [];
            return;
        }

        var cap = Math.Max(1, Palette.Count);
        var chosen = SeedGroup(Valid(_sel ?? DefaultSelected)).Take(cap).ToList();
        _active = chosen.Count > 0 || AllowEmpty ? chosen : [_list[0].Key];
        _picked = _active
            .Select(k => _list.First(x => x.Key == k))
            .Take(cap)
            .ToList();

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
                IconColor = _active.Contains(x.Key) ? ColorOf(x) : null,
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

    private async Task OnPick(IReadOnlyCollection<string> next)
    {
        _sel = NextSelection(_active, next, _list, Math.Max(1, Palette.Count), AllowEmpty);
        Resolve();
        await SelectedChanged.InvokeAsync(_sel);
    }

    private void OnScale(string value)
    {
        _scale = value == IndexedValue ? OdsStepScale.Indexed : OdsStepScale.Absolute;
    }
}
