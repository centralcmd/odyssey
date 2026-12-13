using System.Globalization;
using Microsoft.AspNetCore.Components;
using Odyssey.Client.Components;
using Odyssey.Client.Pages.Dashboards;
using Odyssey.Dtos.Finance;

namespace Odyssey.Client.Pages.Finance.Instruments;

/// <summary>The instrument-price card's persisted state (<see cref="InstrumentPriceHistoryCard.PageStateKey"/>).</summary>
public sealed class InstrumentPriceHistoryPageState
{
    /// <summary>The instruments the reader chose, in the order they chose them.</summary>
    public List<Guid>? Ids { get; set; }

    public NetWorthRange? Range { get; set; }

    /// <summary>How the chart reads (the settings dialog's Show); null reads as Automatic.</summary>
    public OdsStepScale? Scale { get; set; }

    /// <summary>
    /// The currency the card is drawn in, when the reader chose one other than their main currency. Null follows
    /// the main currency; a code no longer active is ignored.
    /// </summary>
    public string? BaseCurrencyCode { get; set; }

    /// <summary>The sampling (the settings dialog's Resolution); null reads as Weekly. Stored by number.</summary>
    public ExchangeRateHistoryInterval? Interval { get; set; }

    /// <summary>What the card shows (the settings dialog's View); null reads as Chart. Stored by number.</summary>
    public OdsChartView? View { get; set; }
}

public partial class InstrumentPriceHistoryCard
{
    /// <summary>The dashboard this card sits on: its settings are kept per dashboard (<see cref="DashboardPageState"/>).</summary>
    [Parameter] public DashboardKind Dashboard { get; set; } = DashboardKind.Finance;

    /// <summary>The card's own page-state key on <see cref="Dashboard"/>, apart from the net-worth chart's.</summary>
    internal string PageStateKey => DashboardPageState.Key(Dashboard, Widget);

    /// <summary>The widget's name in its page-state key.</summary>
    internal const string Widget = "instrument-prices";

    /// <summary>The design's default period: the last 12 months.</summary>
    internal static readonly NetWorthRange DefaultRange = new(NetWorthRangePreset.TwelveMonths);

    /// <summary>The design's default resolution: a point per week.</summary>
    internal const ExchangeRateHistoryInterval DefaultInterval = ExchangeRateHistoryInterval.Weekly;

    /// <summary>The Show group in instrument words.</summary>
    internal static readonly IReadOnlyList<OdsRadioOption> ScaleOptions =
    [
        new(nameof(OdsStepScale.Auto), "Automatic") { Description = "Value for one instrument, change when comparing several" },
        new(nameof(OdsStepScale.Absolute), "Value") { Description = "What one unit closed at, in the base currency" },
        new(nameof(OdsStepScale.Indexed), "Change") { Description = "The move in % since the start of the period" },
    ];

    /// <summary>The Resolution group: prices close on trading days, not business days.</summary>
    internal static readonly IReadOnlyList<OdsRadioOption> IntervalOptions =
    [
        new(nameof(ExchangeRateHistoryInterval.Daily), "Daily") { Description = "A point per trading day" },
        new(nameof(ExchangeRateHistoryInterval.Weekly), "Weekly") { Description = "A point per week" },
        new(nameof(ExchangeRateHistoryInterval.Monthly), "Monthly") { Description = "A point per month" },
        new(nameof(ExchangeRateHistoryInterval.Yearly), "Yearly") { Description = "A point per year" },
    ];

    /// <summary>The View group in instrument words.</summary>
    internal static readonly IReadOnlyList<OdsRadioOption> ViewOptions =
    [
        new(nameof(OdsChartView.Chart), "Chart") { Description = "Each instrument over time as a line" },
        new(nameof(OdsChartView.Table), "Table") { Description = "A row per period, a column per instrument" },
        new(nameof(OdsChartView.Both), "Chart and table") { Description = "The table under the chart" },
    ];

    /// <summary>
    /// The ids a request asks for: the chart draws up to the palette, a table up to the server's own cap
    /// (<see cref="InstrumentPriceHistoryQuery.MaxInstruments"/>).
    /// </summary>
    internal static List<Guid> RequestIds(IEnumerable<string> selection, OdsChartView view) =>
        selection
            .Select(k => Guid.TryParse(k, out var id) ? id : Guid.Empty)
            .Where(id => id != Guid.Empty)
            .Distinct()
            .Take(view == OdsChartView.Chart
                ? Math.Min(InstrumentPriceHistoryQuery.MaxInstruments, OdsTermHistoryChart.DefaultPalette.Count)
                : InstrumentPriceHistoryQuery.MaxInstruments)
            .ToList();

    /// <summary>The main currency, as Home resolved it. Null until then: the card shows its skeleton and asks nothing.</summary>
    [Parameter] public string? MainCurrencyCode { get; set; }

    private OdsHistoryChartState _state = OdsHistoryChartState.Loading;
    private InstrumentPriceHistory? _history;
    private List<OdsTermHistorySeries> _series = [];
    private List<string> _selection = [];
    private NetWorthRange _range = DefaultRange;
    private OdsStepScale _scale = OdsStepScale.Auto;
    private ExchangeRateHistoryInterval _interval = DefaultInterval;
    private OdsChartView _view = OdsChartView.Chart;
    private List<Guid> _requestedIds = [];
    private string? _baseCode;
    private IReadOnlyList<OdsOption> _baseOptions = [];
    private bool _stateLoaded;
    private string? _requested;
    private int _request;
    private string _status = string.Empty;
    private bool _busy;
    private bool _refetchFailed;
    private bool _focusChart;
    private OdsHistoryChartCard? _card;

    private DateOnly Today => DateOnly.FromDateTime(Time.GetUtcNow().UtcDateTime);

    private string Main => _history?.MainCurrencyCode ?? Base;

    /// <summary>The currency the card is drawn in: the reader's choice for this card, else their main currency.</summary>
    private string Base => _baseCode ?? _requested ?? MainCurrencyCode ?? string.Empty;

    protected override async Task OnParametersSetAsync()
    {
        if (string.IsNullOrWhiteSpace(MainCurrencyCode) || MainCurrencyCode == _requested)
        {
            return;
        }

        if (!_stateLoaded)
        {
            _stateLoaded = true;
            if (await PageState.LoadWidgetAsync<InstrumentPriceHistoryPageState>(Dashboard, Widget) is { } kept)
            {
                _selection = (kept.Ids ?? []).Select(id => id.ToString()).ToList();
                if (kept.Range is { Error: null } range && Enum.IsDefined(range.Preset))
                {
                    _range = range.Normalized;
                }

                if (kept.Scale is { } scale && Enum.IsDefined(scale))
                {
                    _scale = scale;
                }

                _baseCode = kept.BaseCurrencyCode;
                if (kept.Interval is { } interval && Enum.IsDefined(interval))
                {
                    _interval = interval;
                }

                if (kept.View is { } view && Enum.IsDefined(view))
                {
                    _view = view;
                }
            }

            _baseOptions = await ReferenceData.CurrencyOptionsAsync();
            _baseCode = _baseOptions.FirstOrDefault(o => string.Equals(o.Value, _baseCode, StringComparison.OrdinalIgnoreCase))?.Value;
        }

        _requested = MainCurrencyCode;
        _state = OdsHistoryChartState.Loading;
        _history = null;
        _status = "Loading instrument prices";
        await FetchAsync();
    }

    /// <summary>Asks again after a failure. The failed card stays up, busy, until the answer is in.</summary>
    private async Task RetryAsync()
    {
        if (_busy)
        {
            return;
        }

        _busy = true;
        _status = "Loading instrument prices";
        await FetchAsync();
        _busy = false;
        if (_state == OdsHistoryChartState.Ready && !_refetchFailed)
        {
            _focusChart = true;
        }
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_focusChart)
        {
            _focusChart = false;
            if (_card is not null)
            {
                await _card.FocusAsync();
            }
        }
    }

    /// <summary>
    /// Asks for the chosen instruments over the chosen period, in the base. A newer request supersedes one in
    /// flight, so a slow reply for an older selection never overwrites the newer one.
    /// </summary>
    private async Task FetchAsync()
    {
        var request = ++_request;
        var (from, to) = ExchangeRateHistoryCard.RequestWindow(_range, Today);
        var ids = RequestIds(_selection, _view);
        var result = await Instruments.GetHistoryAsync(Base, ids, from, to, _interval);
        if (request != _request)
        {
            return;
        }

        var redraw = _history is not null;
        if (result is { IsSuccess: true, Value: { } history })
        {
            _history = history;
            _requestedIds = ids;
            _series = BuildSeries(history);
            _state = OdsHistoryChartState.Ready;
            _refetchFailed = false;
            _status = redraw ? "Instrument-price chart updated" : string.Empty;
        }
        else if (redraw)
        {
            // Keep what is on screen; the inline alert says the redraw failed.
            _refetchFailed = true;
            _status = string.Empty;
        }
        else
        {
            _state = OdsHistoryChartState.Error;
            _status = string.Empty;
        }

        StateHasChanged();
    }

    /// <summary>
    /// One series per instrument the picker offers, in the server's order (watchlist first, then by symbol). An
    /// instrument with no rate into the base is left out. A requested one carries its sampled closes; any other only
    /// its latest close, enough for the picker's row and replaced by its history once picked.
    /// </summary>
    internal static List<OdsTermHistorySeries> BuildSeries(InstrumentPriceHistory history)
    {
        var main = history.MainCurrencyCode;
        var sampled = history.Series.ToDictionary(s => s.InstrumentId);
        string Format(decimal n) => $"{FormatClose(n)} {main}";

        return history.Available
            .Where(a => !a.Unconvertible)
            .Select(a =>
            {
                List<OdsStepPoint> points = sampled.TryGetValue(a.InstrumentId, out var series)
                    ? series.Points.Select(p => new OdsStepPoint(p.Date, p.Close)).ToList()
                    : a.LatestClose is { } close ? [new OdsStepPoint(history.To, close)] : [];
                return new OdsTermHistorySeries
                {
                    Key = a.InstrumentId.ToString(),
                    Label = $"{a.Symbol} · {a.Name}",
                    Value = a.LatestClose is { } latest ? Format(latest) : null,
                    Group = $"price:{main}",
                    Format = Format,
                    AxisFormat = AxisFormat,
                    Unit = main,
                    TableLabel = a.Symbol,
                    TableFormat = FormatClose,
                    Points = points,
                };
            })
            .Where(s => s.Points.Count > 0)
            .ToList();
    }

    /// <summary>A close to two decimals: "1,234.50".</summary>
    internal static string FormatClose(decimal n) => n.ToString("#,##0.00", CultureInfo.InvariantCulture);

    /// <summary>A compact tick: whole numbers from 100 up.</summary>
    internal static string AxisFormat(decimal n) =>
        n.ToString(Math.Abs(n) >= 100 ? "#,##0" : "#,##0.##", CultureInfo.InvariantCulture);

    private string EmptyLabel => _series.Count > 0
        ? $"Choose one or more instruments to see what each has been worth in {Main} over time."
        : $"No instrument has a price that can be shown in {Main} yet. Prices entered by hand or fetched from a price source appear here.";

    /// <summary>What the info button says, one fact a line.</summary>
    internal IReadOnlyList<string> AboutLines => _history is null ? [] : AboutLinesFor(_history, _range);

    internal static IReadOnlyList<string> AboutLinesFor(InstrumentPriceHistory history, NetWorthRange range)
    {
        var step = history.Interval switch
        {
            ExchangeRateHistoryInterval.Daily => "daily",
            ExchangeRateHistoryInterval.Weekly => "weekly",
            ExchangeRateHistoryInterval.Yearly => "yearly",
            _ => "monthly",
        };
        var period = range.Preset == NetWorthRangePreset.Custom
            ? $"{history.From:yyyy-MM-dd} – {history.To:yyyy-MM-dd}"
            : NetWorthRange.Options.First(o => o.Preset == range.Preset).Label.ToLowerInvariant();
        var lines = new List<string>
        {
            $"{history.MainCurrencyCode} per 1 unit · {step} · {period}",
            "Closing prices, converted at each day’s exchange rate",
        };
        if (SourcesLine(history) is { } sources)
        {
            lines.Add(sources);
        }

        var leftOut = history.Available.Count(a => a.Unconvertible);
        if (leftOut > 0)
        {
            lines.Add(leftOut == 1
                ? $"1 instrument has no exchange rate into {history.MainCurrencyCode} and isn’t listed"
                : $"{leftOut} instruments have no exchange rate into {history.MainCurrencyCode} and aren’t listed");
        }

        return lines;
    }

    /// <summary>"Prices from Tiingo and entered by hand", "Prices from Tiingo", "Prices entered by hand", or nothing.</summary>
    internal static string? SourcesLine(InstrumentPriceHistory history)
    {
        var from = history.Attributions.Count > 0 ? $"from {string.Join(", ", history.Attributions)}" : null;
        return (from, history.IncludesManual) switch
        {
            (not null, true) => $"Prices {from} and entered by hand",
            (not null, false) => $"Prices {from}",
            (null, true) => "Prices entered by hand",
            _ => null,
        };
    }

    private InstrumentPriceHistoryPageState Kept => new()
    {
        Ids = _selection.Select(k => Guid.TryParse(k, out var id) ? id : Guid.Empty).Where(id => id != Guid.Empty).ToList(),
        Range = _range,
        Scale = _scale,
        BaseCurrencyCode = _baseCode,
        Interval = _interval,
        View = _view,
    };

    /// <summary>Empties the live region before the settings open, so a repeated "updated" is announced again.</summary>
    private void OnSettingsOpen() => _status = string.Empty;

    private async Task OnSelectedChanged(IReadOnlyList<string> keys)
    {
        _status = "Loading instrument prices";
        _selection = [.. keys];
        PageState.QueueSave(PageStateKey, Kept);
        await FetchAsync();
    }

    /// <summary>
    /// The dialog's Apply: base, resolution, View, Show and range in one save. The main currency itself is kept as
    /// "none", so the card follows a later change of it. Only a new range, base or resolution fetches.
    /// </summary>
    private async Task ApplySettingsAsync(OdsHistoryChartSettings settings)
    {
        _baseCode = string.Equals(settings.BaseCurrency, MainCurrencyCode, StringComparison.OrdinalIgnoreCase)
            ? null
            : settings.BaseCurrency;
        _interval = settings.Interval.ToExchangeRateInterval();
        _scale = settings.Scale;
        _view = settings.View;
        // A view with a table may ask for more instruments than the chart drew, so a changed request fetches too.
        var sameWindow = settings.Range == _range && !_refetchFailed
            && string.Equals(_history?.MainCurrencyCode, Base, StringComparison.OrdinalIgnoreCase)
            && _history?.Interval == _interval
            && RequestIds(_selection, _view).SequenceEqual(_requestedIds);
        _range = settings.Range;
        PageState.QueueSave(PageStateKey, Kept);
        if (sameWindow)
        {
            _status = "Instrument-price chart updated";
            return;
        }

        _status = "Loading instrument prices";
        await FetchAsync();
    }
}
