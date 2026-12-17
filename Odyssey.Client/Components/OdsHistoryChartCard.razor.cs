using System.Globalization;
using Microsoft.AspNetCore.Components;
using Odyssey.Client.Pages.Finance;
using Odyssey.Dtos.Finance;

namespace Odyssey.Client.Components;

/// <summary>What a <see cref="OdsHistoryChartCard"/> is showing.</summary>
public enum OdsHistoryChartState
{
    Loading,
    Ready,
    Error,
}

/// <summary>
/// What the settings dialog applied, in one piece: the host keeps it and fetches when it must. <see cref="BaseCurrency"/>
/// is null on a card that is not in a currency; <see cref="Subject"/> is set only on a card that offers one, and
/// <see cref="View"/> is <see cref="OdsChartView.Chart"/> on a card without a table.
/// </summary>
public sealed record OdsHistoryChartSettings(
    NetWorthRange Range,
    OdsStepScale Scale,
    string? BaseCurrency,
    OdsChartInterval Interval,
    string? Subject = null,
    OdsChartView View = OdsChartView.Chart);

public partial class OdsHistoryChartCard
{
    [Parameter] public OdsHistoryChartState State { get; set; } = OdsHistoryChartState.Ready;

    /// <summary>The card's name: the error card's heading and the chart region's accessible name.</summary>
    [Parameter, EditorRequired] public string Title { get; set; } = "";

    /// <summary>The live region's text (loading, "updated"); the host sets it, the card announces a change.</summary>
    [Parameter] public string Status { get; set; } = "";

    [Parameter] public string ErrorText { get; set; } = "";

    [Parameter] public EventCallback OnRetry { get; set; }

    /// <summary>A retry is in flight: the error and refetch alerts say they are busy.</summary>
    [Parameter] public bool Busy { get; set; }

    /// <summary>A redraw failed: the chart stays and an alert with Retry follows it.</summary>
    [Parameter] public bool RefetchFailed { get; set; }

    [Parameter] public IReadOnlyList<OdsTermHistorySeries> Series { get; set; } = [];

    [Parameter] public string PickerLabel { get; set; } = "";

    [Parameter] public string? SearchLabel { get; set; }

    [Parameter] public string EmptyText { get; set; } = "No matches";

    /// <summary>What the card says with nothing picked, or nothing to pick.</summary>
    [Parameter] public string? EmptyLabel { get; set; }

    [Parameter] public OdsStepCurve Curve { get; set; } = OdsStepCurve.Linear;

    [Parameter] public IReadOnlyList<string>? DefaultSelected { get; set; }

    [Parameter] public EventCallback<IReadOnlyList<string>> SelectedChanged { get; set; }

    /// <summary>The info button's accessible name; the button shows only when <see cref="AboutLines"/> has any.</summary>
    [Parameter] public string AboutLabel { get; set; } = "";

    /// <summary>What the lines are, one fact a line (unit, sampling, period, source).</summary>
    [Parameter] public IReadOnlyList<string> AboutLines { get; set; } = [];

    [Parameter] public string SettingsLabel { get; set; } = "";

    [Parameter] public string SettingsTitle { get; set; } = "";

    /// <summary>The period in force.</summary>
    [Parameter] public NetWorthRange Range { get; set; } = NetWorthRange.Default;

    /// <summary>How the chart reads.</summary>
    [Parameter] public OdsStepScale Scale { get; set; } = OdsStepScale.Auto;

    /// <summary>
    /// The currency the card is drawn in: named over the value axis and offered in the dialog. Null on a card that is
    /// not in a currency (weather history): no Base currency select.
    /// </summary>
    [Parameter] public string? BaseCurrency { get; set; }

    /// <summary>The value axis's unit (°C, mm, local time); null names <see cref="BaseCurrency"/>.</summary>
    [Parameter] public string? AxisUnit { get; set; }

    /// <summary>The chart always reads this way and the dialog has no Show group (weather history: Absolute).</summary>
    [Parameter] public OdsStepScale? FixedScale { get; set; }

    /// <summary>
    /// What the card is of when that is not a currency (a weather point's id): the dialog leads with a Subject select.
    /// Null: no select.
    /// </summary>
    [Parameter] public string? Subject { get; set; }

    [Parameter] public string SubjectLabel { get; set; } = "";

    [Parameter] public string SubjectNoun { get; set; } = "";

    [Parameter] public IReadOnlyList<OdsOption> SubjectOptions { get; set; } = [];

    [Parameter] public string? SubjectHelp { get; set; }
    /// <summary>The Subject is fixed where the card sits: the dialog shows it disabled (<see cref="OdsChartSettingsDialog.SubjectDisabled"/>).</summary>
    [Parameter] public bool SubjectDisabled { get; set; }

    /// <summary>Offer View (Chart · Table · Chart and table) in the dialog and draw <see cref="View"/>.</summary>
    [Parameter] public bool ViewToggle { get; set; }

    /// <summary>What the card shows, while <see cref="ViewToggle"/> is on.</summary>
    [Parameter] public OdsChartView View { get; set; } = OdsChartView.Chart;

    /// <summary>The View choices' wording; null keeps the dialog's default.</summary>
    [Parameter] public IReadOnlyList<OdsRadioOption>? ViewOptions { get; set; }

    /// <summary>Writes a period's date in the table; null writes it by <see cref="Interval"/> (<see cref="PeriodTextFor"/>).</summary>
    [Parameter] public Func<DateOnly, string>? PeriodFormat { get; set; }

    /// <summary>With a table, any mix of groups and no palette cap (see <see cref="OdsTermHistoryChart.TableAnyMix"/>).</summary>
    [Parameter] public bool TableAnyMix { get; set; } = true;

    /// <summary>With a table, the most picks: the server read's own cap. Null: every series.</summary>
    [Parameter] public int? TableCap { get; set; }

    [Parameter] public OdsChartInterval Interval { get; set; } = OdsChartInterval.Weekly;

    /// <summary>The text-equivalent table's first column; null names it from <see cref="Interval"/>.</summary>
    [Parameter] public string? TextEquivalentLabelOverride { get; set; }

    [Parameter] public IReadOnlyList<OdsOption> BaseOptions { get; set; } = [];

    [Parameter] public string? MainCurrencyCode { get; set; }

    [Parameter] public string BaseHelp { get; set; } = "Rates are shown in this currency.";

    [Parameter] public IReadOnlyList<OdsRadioOption>? ScaleOptions { get; set; }

    [Parameter] public IReadOnlyList<OdsRadioOption>? IntervalOptions { get; set; }

    [Parameter] public DateTime? MinDate { get; set; }

    [Parameter, EditorRequired] public DateTime MaxDate { get; set; }

    /// <summary>Raised once per Apply with the dialog's base, resolution, Show and range.</summary>
    [Parameter] public EventCallback<OdsHistoryChartSettings> OnSettingsChange { get; set; }

    /// <summary>Raised when the settings open, so the host can empty its live region first.</summary>
    [Parameter] public EventCallback OnSettingsOpen { get; set; }

    [Parameter] public string? Class { get; set; }

    /// <summary>The present, forwarded to the chart: a host of timed points passes its own clock (weather at Hourly). Tests pin it.</summary>
    [Parameter] public DateTime? Now { get; set; }

    private ElementReference _region;
    private bool _settingsOpen;
    private string? _draftBase;
    private OdsStepScale? _draftScale;
    private OdsChartInterval? _draftInterval;
    private string? _draftSubject;
    private OdsChartView? _draftView;

    private OdsChartView EffectiveView => ViewToggle ? View : OdsChartView.Chart;

    private OdsStepScale ChartScale => FixedScale ?? Scale;

    /// <summary>Where the dense chart's points are read: the table, when this card offers one (DS <c>denseNote</c>).</summary>
    internal string DenseNote => !ViewToggle ? "Focus the chart and use the arrow keys to read them one by one."
        : EffectiveView == OdsChartView.Both ? "The table under the chart lists them."
        : "Choose Table in the chart settings to read them page by page.";

    private Func<DateOnly, string> EffectivePeriodFormat => PeriodFormat ?? (d => PeriodTextFor(d, Interval));

    /// <summary>Unique per card instance: the id the info button's description is found by.</summary>
    private string AboutId { get; } = $"hcc-about-{Guid.NewGuid():N}";

    /// <summary>
    /// The About lines as one plain string, for the info button's <c>aria-describedby</c>: one line reads as it is,
    /// several as sentences ("NOK per 1 unit · weekly · last 12 months. Rates from Norges Bank.").
    /// </summary>
    internal string AboutText
    {
        get
        {
            var lines = AboutLines.Where(l => !string.IsNullOrEmpty(l)).ToList();
            return lines.Count <= 1
                ? string.Join("", lines)
                : string.Join(" ", lines.Select(l => l.EndsWith('.') ? l : $"{l}."));
        }
    }

    private string TextEquivalentLabel => TextEquivalentLabelOverride ?? TextEquivalentLabelFor(Interval);

    /// <summary>The first column of the chart's text equivalent: what each sampled point closes.</summary>
    public static string TextEquivalentLabelFor(OdsChartInterval? interval) => interval switch
    {
        OdsChartInterval.Weekly => "Week ending",
        OdsChartInterval.Monthly => "Month ending",
        OdsChartInterval.Yearly => "Year ending",
        OdsChartInterval.Hourly => "Time",
        _ => "Date",
    };

    /// <summary>
    /// A period's date in the table, by resolution: "Mon, 3 Nov 2026" · "3 Nov 2026" · "November 2026" · "2026". An
    /// hourly period's time is added by <see cref="OdsTermHistoryChart"/> ("Sat, 3 Oct 2026, 14:00").
    /// </summary>
    public static string PeriodTextFor(DateOnly date, OdsChartInterval interval) => interval switch
    {
        OdsChartInterval.Hourly or OdsChartInterval.Daily => date.ToString("ddd, d MMM yyyy", CultureInfo.InvariantCulture),
        OdsChartInterval.Monthly => date.ToString("MMMM yyyy", CultureInfo.InvariantCulture),
        OdsChartInterval.Yearly => date.ToString("yyyy", CultureInfo.InvariantCulture),
        _ => date.ToString("d MMM yyyy", CultureInfo.InvariantCulture),
    };

    /// <summary>
    /// The period column of a finance card (exchange rates, instrument prices), whose point is the value in force at
    /// the period's close: Date · Week ending · Month · Year — a month or a year is named, not dated.
    /// </summary>
    public static string FinancePeriodLabelFor(ExchangeRateHistoryInterval? interval) => interval switch
    {
        ExchangeRateHistoryInterval.Weekly => "Week ending",
        ExchangeRateHistoryInterval.Monthly => "Month",
        ExchangeRateHistoryInterval.Yearly => "Year",
        _ => "Date",
    };

    /// <summary>Moves focus to the chart region (after a successful retry). Quiet when it is not rendered.</summary>
    public async Task FocusAsync()
    {
        try
        {
            await _region.FocusAsync();
        }
        catch (InvalidOperationException)
        {
            // Not rendered after all (a newer request won); nothing to move focus to.
        }
    }

    private async Task OpenSettings()
    {
        _draftBase = null;
        _draftScale = null;
        _draftInterval = null;
        _draftSubject = null;
        _draftView = null;
        await OnSettingsOpen.InvokeAsync();
        _settingsOpen = true;
    }

    /// <summary>The dialog raises base, resolution and Show first, then the range: collect them and raise once.</summary>
    private Task ApplyRangeAsync(NetWorthRange range) =>
        OnSettingsChange.InvokeAsync(new OdsHistoryChartSettings(
            range,
            FixedScale ?? _draftScale ?? Scale,
            _draftBase ?? BaseCurrency,
            _draftInterval ?? Interval,
            _draftSubject ?? Subject,
            _draftView ?? EffectiveView));
}
