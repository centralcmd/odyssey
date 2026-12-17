using Microsoft.AspNetCore.Components;
using Odyssey.Client.Pages.Finance;
using Odyssey.Dtos.Finance;

namespace Odyssey.Client.Components;

public partial class OdsChartSettingsDialog
{
    /// <summary>The dialog's title, naming the chart it sets.</summary>
    [Parameter, EditorRequired] public string Title { get; set; } = "";

    [Parameter] public bool Open { get; set; }
    [Parameter] public EventCallback<bool> OpenChanged { get; set; }

    /// <summary>The range in force; the dialog edits a copy and hands back the new one on Apply.</summary>
    [Parameter, EditorRequired] public NetWorthRange Value { get; set; } = NetWorthRange.Default;

    [Parameter] public EventCallback<NetWorthRange> OnApply { get; set; }

    /// <summary>How the chart reads, when the chart offers that choice; null hides the Show group.</summary>
    [Parameter] public OdsStepScale? Scale { get; set; }

    /// <summary>The Show choice on Apply, before <see cref="OnApply"/>. Only raised when <see cref="Scale"/> is set.</summary>
    [Parameter] public EventCallback<OdsStepScale> OnApplyScale { get; set; }

    /// <summary>The currency the chart is drawn in, when the reader may change it; null hides the select.</summary>
    [Parameter] public string? BaseCurrency { get; set; }

    /// <summary>The currencies the base may be (the active ones).</summary>
    [Parameter] public IReadOnlyList<OdsOption> BaseCurrencyOptions { get; set; } = [];

    /// <summary>The reader's main currency, named in the select's help as the default.</summary>
    [Parameter] public string? MainCurrencyCode { get; set; }

    /// <summary>What the base currency denominates, the Base currency select's help before its default.</summary>
    [Parameter] public string BaseCurrencyHelp { get; set; } = "Rates are shown in this currency.";

    /// <summary>The base on Apply, before <see cref="OnApplyScale"/> and <see cref="OnApply"/>. Only raised when <see cref="BaseCurrency"/> is set.</summary>
    [Parameter] public EventCallback<string> OnApplyBaseCurrency { get; set; }

    /// <summary>How the chart is sampled, when the reader may choose; null hides the Resolution group.</summary>
    [Parameter] public OdsChartInterval? Interval { get; set; }

    /// <summary>
    /// The Resolution on Apply, after <see cref="OnApplyBaseCurrency"/> and before <see cref="OnApplyScale"/> and
    /// <see cref="OnApply"/>. Only raised when <see cref="Interval"/> is set.
    /// </summary>
    [Parameter] public EventCallback<OdsChartInterval> OnApplyInterval { get; set; }

    /// <summary>
    /// What the chart is of when that is not a currency (a weather point's id); null hides the Subject select, which
    /// leads the dialog when present.
    /// </summary>
    [Parameter] public string? Subject { get; set; }

    /// <summary>The Subject select's label ("Weather point").</summary>
    [Parameter] public string SubjectLabel { get; set; } = "";

    /// <summary>The Subject's noun in the subtitle ("weather point"); empty reads "subject".</summary>
    [Parameter] public string SubjectNoun { get; set; } = "";

    [Parameter] public IReadOnlyList<OdsOption> SubjectOptions { get; set; } = [];

    [Parameter] public string? SubjectHelp { get; set; }

    /// <summary>
    /// The Subject is fixed by where the chart sits (a weather point's own record): the select still shows it, disabled,
    /// and the subtitle leaves it out, since the dialog no longer changes it.
    /// </summary>
    [Parameter] public bool SubjectDisabled { get; set; }

    /// <summary>The Subject on Apply, first of all. Only raised when <see cref="Subject"/> is set.</summary>
    [Parameter] public EventCallback<string> OnApplySubject { get; set; }

    /// <summary>What the card shows (chart, table or both); null hides the View group.</summary>
    [Parameter] public OdsChartView? View { get; set; }

    /// <summary>The View on Apply, after the resolution and before Show. Only raised when <see cref="View"/> is set.</summary>
    [Parameter] public EventCallback<OdsChartView> OnApplyView { get; set; }

    /// <summary>The View group's options; null keeps <see cref="DefaultViewOptions"/>.</summary>
    [Parameter] public IReadOnlyList<OdsRadioOption>? ViewOptions { get; set; }

    /// <summary>The earliest date From may take (the earliest data); null leaves it open.</summary>
    [Parameter] public DateTime? MinDate { get; set; }

    /// <summary>The latest date either end may take — today (UTC), which the server accepts.</summary>
    [Parameter, EditorRequired] public DateTime MaxDate { get; set; }

    private static readonly IReadOnlyList<OdsRadioOption> PresetOptions =
        [.. NetWorthRange.Options.Select(o => new OdsRadioOption(o.Preset.ToString(), o.Label))];

    /// <summary>The Show group's wording for a card of currencies, the default.</summary>
    public static readonly IReadOnlyList<OdsRadioOption> DefaultScaleOptions =
    [
        new(nameof(OdsStepScale.Auto), "Automatic") { Description = "Value for one currency, change when comparing several" },
        new(nameof(OdsStepScale.Absolute), "Value") { Description = "What one unit is worth in your main currency" },
        new(nameof(OdsStepScale.Indexed), "Change") { Description = "The move in % since the start of the period" },
    ];

    /// <summary>The Resolution group's wording for a card of currencies, the default.</summary>
    public static readonly IReadOnlyList<OdsRadioOption> DefaultIntervalOptions =
    [
        new(nameof(OdsChartInterval.Daily), "Daily") { Description = "A point per business day" },
        new(nameof(OdsChartInterval.Weekly), "Weekly") { Description = "A point per week" },
        new(nameof(OdsChartInterval.Monthly), "Monthly") { Description = "A point per month" },
        new(nameof(OdsChartInterval.Yearly), "Yearly") { Description = "A point per year" },
    ];

    /// <summary>The View group's wording, the default (DS <c>CHART_VIEW_OPTIONS</c>).</summary>
    public static readonly IReadOnlyList<OdsRadioOption> DefaultViewOptions =
    [
        new(nameof(OdsChartView.Chart), "Chart") { Description = "The values over time as lines" },
        new(nameof(OdsChartView.Table), "Table") { Description = "A row per period, a column per line" },
        new(nameof(OdsChartView.Both), "Chart and table") { Description = "The table under the chart" },
    ];

    /// <summary>The Show group's options when the card's lines are not currencies; null keeps <see cref="DefaultScaleOptions"/>.</summary>
    [Parameter] public IReadOnlyList<OdsRadioOption>? ScaleOptions { get; set; }

    /// <summary>The Resolution group's options when the card's lines are not currencies; null keeps <see cref="DefaultIntervalOptions"/>.</summary>
    [Parameter] public IReadOnlyList<OdsRadioOption>? IntervalOptions { get; set; }

    private IReadOnlyList<OdsRadioOption> EffectiveScaleOptions => ScaleOptions ?? DefaultScaleOptions;

    private IReadOnlyList<OdsRadioOption> EffectiveIntervalOptions => IntervalOptions ?? DefaultIntervalOptions;

    private IReadOnlyList<OdsRadioOption> EffectiveViewOptions => ViewOptions ?? DefaultViewOptions;

    /// <summary>The subtitle names what the dialog holds, in the order it holds them.</summary>
    internal string Subtitle =>
        Subject is not null || View is not null ? ListOf(
        [
            Subject is not null && !SubjectDisabled ? $"the {(string.IsNullOrEmpty(SubjectNoun) ? "subject" : SubjectNoun)}" : null,
            BaseCurrency is not null ? "the currency" : null,
            "the period",
            Interval is not null ? "the resolution" : null,
            View is not null ? "what the card shows" : null,
            Scale is not null ? "how the chart reads" : null,
        ])
        : Interval is not null ? "Choose the currency, the period, the resolution and how the chart reads."
        : BaseCurrency is not null && Scale is not null ? "Choose the currency, the period and how the chart reads."
        : BaseCurrency is not null ? "Choose the currency and the period the chart covers."
        : Scale is not null ? "Choose the period the chart covers and how it reads."
        : "Choose the period the chart covers.";

    private static string ListOf(IEnumerable<string?> parts)
    {
        var p = parts.OfType<string>().ToList();
        return p.Count == 1 ? $"Choose {p[0]}." : $"Choose {string.Join(", ", p.Take(p.Count - 1))} and {p[^1]}.";
    }

    private string BaseHelp => string.IsNullOrEmpty(MainCurrencyCode)
        ? BaseCurrencyHelp
        : $"{BaseCurrencyHelp} Defaults to your main currency ({MainCurrencyCode}).";

    private string? _base;

    private OdsStepScale _scale;

    private OdsChartInterval _interval;

    private string? _subject;

    private OdsChartView _view;

    private NetWorthRangePreset _preset;
    private DateTime? _from;
    private DateTime? _to;
    private bool _tried;
    private bool _wasOpen;

    // Re-seeded each time the dialog opens, so Cancel discards the draft.
    protected override void OnParametersSet()
    {
        if (Open && !_wasOpen)
        {
            _preset = Value.Preset;
            _from = Value.From?.ToDateTime(TimeOnly.MinValue);
            _to = Value.To?.ToDateTime(TimeOnly.MinValue);
            _scale = Scale ?? OdsStepScale.Auto;
            _base = BaseCurrency;
            _interval = Interval ?? OdsChartInterval.Weekly;
            _subject = Subject;
            _view = View ?? OdsChartView.Chart;
            _tried = false;
        }
        _wasOpen = Open;
    }

    private NetWorthRange Draft => new(
        _preset,
        _from is { } f ? DateOnly.FromDateTime(f) : null,
        _to is { } t ? DateOnly.FromDateTime(t) : null);

    private void OnPresetChanged(string value)
    {
        if (Enum.TryParse<NetWorthRangePreset>(value, out var preset))
        {
            _preset = preset;
        }
    }

    private void OnScaleChanged(string value)
    {
        if (Enum.TryParse<OdsStepScale>(value, out var scale) && Enum.IsDefined(scale))
        {
            _scale = scale;
        }
    }

    private void OnViewChanged(string value)
    {
        if (Enum.TryParse<OdsChartView>(value, out var view) && Enum.IsDefined(view))
        {
            _view = view;
        }
    }

    private void OnIntervalChanged(string value)
    {
        if (Enum.TryParse<OdsChartInterval>(value, out var interval) && Enum.IsDefined(interval))
        {
            _interval = interval;
        }
    }

    private async Task Apply()
    {
        _tried = true;
        if (Draft.Error is not null)
        {
            return;
        }
        if (Subject is not null && _subject is not null)
        {
            await OnApplySubject.InvokeAsync(_subject);
        }
        if (BaseCurrency is not null && !string.IsNullOrEmpty(_base))
        {
            await OnApplyBaseCurrency.InvokeAsync(_base);
        }
        if (Interval is not null)
        {
            await OnApplyInterval.InvokeAsync(_interval);
        }
        if (View is not null)
        {
            await OnApplyView.InvokeAsync(_view);
        }
        if (Scale is not null)
        {
            await OnApplyScale.InvokeAsync(_scale);
        }
        await OnApply.InvokeAsync(Draft.Normalized);
        await Close();
    }

    private Task Close() => OpenChanged.InvokeAsync(false);
}
