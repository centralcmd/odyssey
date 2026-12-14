using System.Globalization;
using Microsoft.AspNetCore.Components;
using Odyssey.Client.Components;
using Odyssey.Client.Pages.Dashboards;
using Odyssey.Dtos.Finance;

namespace Odyssey.Client.Pages.Finance;

/// <summary>The exchange-rate card's persisted state (<see cref="ExchangeRateHistoryCard.PageStateKey"/>).</summary>
public sealed class ExchangeRateHistoryPageState
{
    /// <summary>The currencies the reader chose, in the order they chose them.</summary>
    public List<string>? Codes { get; set; }

    public NetWorthRange? Range { get; set; }

    /// <summary>How the chart reads (the settings dialog's Show); null reads as Automatic.</summary>
    public OdsStepScale? Scale { get; set; }

    /// <summary>
    /// The currency the card is drawn in, when the reader chose one other than their main currency. Null follows
    /// the main currency, so a later change in Preferences carries through; a code no longer active is ignored.
    /// </summary>
    public string? BaseCurrencyCode { get; set; }

    /// <summary>The sampling (the settings dialog's Resolution); null reads as Weekly. Stored by number.</summary>
    public ExchangeRateHistoryInterval? Interval { get; set; }

    /// <summary>What the card shows (the settings dialog's View); null reads as Chart. Stored by number.</summary>
    public OdsChartView? View { get; set; }
}

public partial class ExchangeRateHistoryCard
{
    /// <summary>The dashboard this card sits on: its settings are kept per dashboard (<see cref="DashboardPageState"/>).</summary>
    [Parameter] public DashboardKind Dashboard { get; set; } = DashboardKind.Finance;

    /// <summary>The card's own page-state key on <see cref="Dashboard"/>, apart from the net-worth chart's.</summary>
    internal string PageStateKey => DashboardPageState.Key(Dashboard, Widget);

    /// <summary>The widget's name in its page-state key.</summary>
    internal const string Widget = "exchange-rates";

    /// <summary>The design's default period: the last 12 months.</summary>
    internal static readonly NetWorthRange DefaultRange = new(NetWorthRangePreset.TwelveMonths);

    /// <summary>The design's default resolution: a point per week, whatever the period.</summary>
    internal const ExchangeRateHistoryInterval DefaultInterval = ExchangeRateHistoryInterval.Weekly;

    /// <summary>The main currency, as Home resolved it. Null until then: the card shows its skeleton and asks nothing.</summary>
    [Parameter] public string? MainCurrencyCode { get; set; }

    /// <summary>The currencies the reader's accounts hold, offered first.</summary>
    [Parameter] public IReadOnlyCollection<string> HeldCurrencyCodes { get; set; } = [];

    private OdsHistoryChartState _state = OdsHistoryChartState.Loading;
    private ExchangeRateHistory? _history;
    private IReadOnlyDictionary<string, string> _names = new Dictionary<string, string>();
    private List<OdsTermHistorySeries> _series = [];
    private List<string> _selection = [];
    private NetWorthRange _range = DefaultRange;
    private OdsStepScale _scale = OdsStepScale.Auto;
    private ExchangeRateHistoryInterval _interval = DefaultInterval;
    private OdsChartView _view = OdsChartView.Chart;
    private List<string> _requestedCodes = [];
    private string? _baseCode;
    private IReadOnlyList<OdsOption> _baseOptions = [];
    private bool _stateLoaded;
    private string? _requested;
    private int _request;
    private IReadOnlyCollection<string> _orderedBy = [];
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
        if (!ReferenceEquals(_orderedBy, HeldCurrencyCodes) && _history is not null)
        {
            BuildSeries();
        }

        if (string.IsNullOrWhiteSpace(MainCurrencyCode) || MainCurrencyCode == _requested)
        {
            return;
        }

        if (!_stateLoaded)
        {
            _stateLoaded = true;
            if (await PageState.LoadWidgetAsync<ExchangeRateHistoryPageState>(Dashboard, Widget) is { } kept)
            {
                _selection = kept.Codes ?? [];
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
            _names = (await ReferenceData.CurrenciesAsync())
                .GroupBy(c => c.CurrencyCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().Name, StringComparer.OrdinalIgnoreCase);
        }

        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        if (string.IsNullOrWhiteSpace(MainCurrencyCode))
        {
            return;
        }

        _requested = MainCurrencyCode;
        _state = OdsHistoryChartState.Loading;
        _history = null;
        _status = "Loading exchange rates";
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
        _status = "Loading exchange rates";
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

    /// <summary>The View group in currency words.</summary>
    internal static readonly IReadOnlyList<OdsRadioOption> ViewOptions =
    [
        new(nameof(OdsChartView.Chart), "Chart") { Description = "Each currency over time as a line" },
        new(nameof(OdsChartView.Table), "Table") { Description = "A row per period, a column per currency" },
        new(nameof(OdsChartView.Both), "Chart and table") { Description = "The table under the chart" },
    ];

    /// <summary>
    /// The codes a request asks for: the chart draws up to the palette, a table up to the server's own cap
    /// (<see cref="ExchangeRateHistoryQuery.MaxCurrencies"/>). The base itself is never charted against itself, so a
    /// kept pick equal to it is left out.
    /// </summary>
    internal static List<string> RequestCodes(IEnumerable<string> selection, string main, OdsChartView view) =>
        selection
            .Where(c => !string.Equals(c, main, StringComparison.OrdinalIgnoreCase))
            .Take(view == OdsChartView.Chart
                ? Math.Min(ExchangeRateHistoryQuery.MaxCurrencies, OdsTermHistoryChart.DefaultPalette.Count)
                : ExchangeRateHistoryQuery.MaxCurrencies)
            .ToList();

    /// <summary>
    /// Asks for the chosen currencies over the chosen period. A newer request supersedes one in flight, so a slow
    /// reply for an older selection never overwrites the newer one.
    /// </summary>
    private async Task FetchAsync()
    {
        var request = ++_request;
        var (from, to) = RequestWindow(_range, Today);
        var main = Base;
        var codes = RequestCodes(_selection, main, _view);
        var result = await ExchangeRates.GetHistoryAsync(main, codes, from, to, _interval);
        if (request != _request)
        {
            return;
        }

        var redraw = _history is not null;
        if (result is { IsSuccess: true, Value: { } history })
        {
            _history = history;
            _requestedCodes = codes;
            BuildSeries();
            _state = OdsHistoryChartState.Ready;
            _refetchFailed = false;
            _status = redraw ? "Exchange-rate chart updated" : string.Empty;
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
    /// The window a range asks for. A preset sends only its start and leaves "today" to the server (a <c>to</c>
    /// built from local time can be tomorrow in UTC, which the server refuses); All time sends neither, and the
    /// server opens the window at the earliest rate.
    /// </summary>
    internal static (DateOnly? From, DateOnly? To) RequestWindow(NetWorthRange range, DateOnly today) => range.Preset switch
    {
        NetWorthRangePreset.SixMonths => (today.AddMonths(-6), null),
        NetWorthRangePreset.TwelveMonths => (today.AddMonths(-12), null),
        NetWorthRangePreset.Custom => (range.From, range.To),
        _ => (null, null),
    };

    /// <summary>
    /// One series per currency the picker offers. A requested currency carries its sampled history; any other
    /// carries only its rate in force now — enough for the picker's row, and replaced by its history once picked.
    /// </summary>
    private void BuildSeries()
    {
        _orderedBy = HeldCurrencyCodes;
        _series = _history is null ? [] : BuildSeries(_history, HeldCurrencyCodes, _names);
    }

    internal static List<OdsTermHistorySeries> BuildSeries(
        ExchangeRateHistory history, IReadOnlyCollection<string> held, IReadOnlyDictionary<string, string> names)
    {
        var main = history.MainCurrencyCode;
        var sampled = history.Series.ToDictionary(s => s.CurrencyCode, StringComparer.OrdinalIgnoreCase);
        var heldSet = new HashSet<string>(held, StringComparer.OrdinalIgnoreCase);
        string Format(decimal n) => $"{FormatRate(n)} {main}";

        return history.Available
            .OrderBy(a => heldSet.Contains(a.CurrencyCode) ? 0 : 1)
            .ThenBy(a => a.CurrencyCode, StringComparer.Ordinal)
            .Select(a => new OdsTermHistorySeries
            {
                Key = a.CurrencyCode,
                Label = names.TryGetValue(a.CurrencyCode, out var name) ? $"{a.CurrencyCode} · {name}" : a.CurrencyCode,
                Value = $"1 {a.CurrencyCode} = {Format(a.LatestRate)}",
                Group = $"rate:{main}",
                Format = Format,
                AxisFormat = AxisFormat,
                Unit = main,
                TableLabel = a.CurrencyCode,
                TableFormat = FormatRate,
                Points = sampled.TryGetValue(a.CurrencyCode, out var series)
                    ? series.Points.Select(p => new OdsStepPoint(p.Date, p.Rate)).ToList()
                    : [new OdsStepPoint(history.To, a.LatestRate)],
            })
            .ToList();
    }

    /// <summary>A rate to four decimals: "10.4880".</summary>
    internal static string FormatRate(decimal n) => n.ToString("#,##0.0000", CultureInfo.InvariantCulture);

    /// <summary>A compact tick: fewer decimals the larger the rate.</summary>
    internal static string AxisFormat(decimal n) =>
        n.ToString(Math.Abs(n) >= 10 ? "#,##0.#" : Math.Abs(n) >= 1 ? "#,##0.##" : "#,##0.####", CultureInfo.InvariantCulture);

    private string EmptyLabel => _series.Count > 0
        ? $"Choose one or more currencies to see what each is worth in {Main} over time."
        : $"No currency has an exchange rate against {Main} yet. Rates recorded by hand or synced from Norges Bank appear here.";

    private string TextEquivalentLabel => OdsHistoryChartCard.FinancePeriodLabelFor(_history?.Interval);

    /// <summary>The unit, the sampling and the period: "NOK per 1 unit · weekly · last 12 months".</summary>
    internal string AboutUnit => _history is null ? string.Empty : AboutUnitFor(_history, _range);

    /// <summary>
    /// What the info button says, one fact a line: the unit line, then the source when a fetched rate is in play.
    /// </summary>
    internal IReadOnlyList<string> AboutLines => string.IsNullOrEmpty(_history?.Attribution)
        ? [AboutUnit]
        : [AboutUnit, $"Rates from {_history.Attribution}"];

    internal static string AboutUnitFor(ExchangeRateHistory history, NetWorthRange range)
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
        return $"{history.MainCurrencyCode} per 1 unit · {step} · {period}";
    }

    private ExchangeRateHistoryPageState Kept => new()
    {
        Codes = _selection,
        Range = _range,
        Scale = _scale,
        BaseCurrencyCode = _baseCode,
        Interval = _interval,
        View = _view,
    };

    /// <summary>
    /// Opens the settings. The live region is emptied first, so the same "updated" text after a second Show-only
    /// Apply is a change and is announced again.
    /// </summary>
    private void OnSettingsOpen() => _status = string.Empty;

    private async Task OnSelectedChanged(IReadOnlyList<string> keys)
    {
        _status = "Loading exchange rates";
        _selection = [.. keys];
        PageState.QueueSave(PageStateKey, Kept);
        await FetchAsync();
    }

    /// <summary>
    /// The dialog's Apply: base, resolution, View, Show and range in one save. The main currency itself is kept as
    /// "none", so the card follows a later change of it. How the chart reads needs no request: only a new range,
    /// base or resolution fetches.
    /// </summary>
    private async Task ApplySettingsAsync(OdsHistoryChartSettings settings)
    {
        _baseCode = string.Equals(settings.BaseCurrency, MainCurrencyCode, StringComparison.OrdinalIgnoreCase)
            ? null
            : settings.BaseCurrency;
        _interval = settings.Interval.ToExchangeRateInterval();
        _scale = settings.Scale;
        _view = settings.View;
        var range = settings.Range;
        // A failed redraw is retried even for the same window: the reader re-applied to get the chart back. A view
        // with a table may ask for more currencies than the chart drew, so a changed request fetches too.
        var sameWindow = range == _range && !_refetchFailed
            && string.Equals(_history?.MainCurrencyCode, Base, StringComparison.OrdinalIgnoreCase)
            && _history?.Interval == _interval
            && RequestCodes(_selection, Base, _view).SequenceEqual(_requestedCodes, StringComparer.OrdinalIgnoreCase);
        _range = range;
        PageState.QueueSave(PageStateKey, Kept);
        if (sameWindow)
        {
            // Only Show changed (or nothing): the plot redraws from what it has; say so, as a fetch would.
            _status = "Exchange-rate chart updated";
            return;
        }

        _status = "Loading exchange rates";
        await FetchAsync();
    }
}
