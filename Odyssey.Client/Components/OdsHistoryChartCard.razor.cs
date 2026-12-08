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

/// <summary>What the settings dialog applied, in one piece: the host keeps it and fetches when it must.</summary>
public sealed record OdsHistoryChartSettings(
    NetWorthRange Range,
    OdsStepScale Scale,
    string BaseCurrency,
    ExchangeRateHistoryInterval Interval);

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

    /// <summary>The currency the card is drawn in: named over the value axis and offered in the dialog.</summary>
    [Parameter] public string BaseCurrency { get; set; } = "";

    [Parameter] public ExchangeRateHistoryInterval Interval { get; set; } = ExchangeRateHistoryInterval.Weekly;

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

    private ElementReference _region;
    private bool _settingsOpen;
    private string? _draftBase;
    private OdsStepScale? _draftScale;
    private ExchangeRateHistoryInterval? _draftInterval;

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
    public static string TextEquivalentLabelFor(ExchangeRateHistoryInterval? interval) => interval switch
    {
        ExchangeRateHistoryInterval.Weekly => "Week ending",
        ExchangeRateHistoryInterval.Monthly => "Month ending",
        ExchangeRateHistoryInterval.Yearly => "Year ending",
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
        await OnSettingsOpen.InvokeAsync();
        _settingsOpen = true;
    }

    /// <summary>The dialog raises base, resolution and Show first, then the range: collect them and raise once.</summary>
    private Task ApplyRangeAsync(NetWorthRange range) =>
        OnSettingsChange.InvokeAsync(new OdsHistoryChartSettings(
            range,
            _draftScale ?? Scale,
            _draftBase ?? BaseCurrency,
            _draftInterval ?? Interval));
}
