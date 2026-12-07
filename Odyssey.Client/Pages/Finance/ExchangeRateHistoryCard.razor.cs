using System.Globalization;
using Microsoft.AspNetCore.Components;
using Odyssey.Client.Components;
using Odyssey.Dtos.Finance;

namespace Odyssey.Client.Pages.Finance;

/// <summary>What the dashboard's exchange-rate card is showing.</summary>
public enum ExchangeRateHistoryState
{
    Loading,
    Ready,
    Error,
}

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
}

public partial class ExchangeRateHistoryCard
{
    /// <summary>The card's own page state, kept apart from the net-worth chart's <c>home-page</c>.</summary>
    internal const string PageStateKey = "home-exchange-rates-page";

    /// <summary>The design's default period: the last 12 months.</summary>
    internal static readonly NetWorthRange DefaultRange = new(NetWorthRangePreset.TwelveMonths);

    /// <summary>The design's default resolution: a point per week, whatever the period.</summary>
    internal const ExchangeRateHistoryInterval DefaultInterval = ExchangeRateHistoryInterval.Weekly;

    /// <summary>The main currency, as Home resolved it. Null until then: the card shows its skeleton and asks nothing.</summary>
    [Parameter] public string? MainCurrencyCode { get; set; }

    /// <summary>The currencies the reader's accounts hold, offered first.</summary>
    [Parameter] public IReadOnlyCollection<string> HeldCurrencyCodes { get; set; } = [];

    private ExchangeRateHistoryState _state = ExchangeRateHistoryState.Loading;
    private ExchangeRateHistory? _history;
    private IReadOnlyDictionary<string, string> _names = new Dictionary<string, string>();
    private List<OdsTermHistorySeries> _series = [];
    private List<string> _selection = [];
    private NetWorthRange _range = DefaultRange;
    private OdsStepScale _scale = OdsStepScale.Auto;
    private ExchangeRateHistoryInterval _interval = DefaultInterval;
    private string? _baseCode;
    private IReadOnlyList<OdsOption> _baseOptions = [];
    private bool _stateLoaded;
    private bool _rangeDialogOpen;
    private string? _requested;
    private int _request;
    private IReadOnlyCollection<string> _orderedBy = [];
    private string _status = string.Empty;
    private bool _busy;
    private bool _refetchFailed;
    private bool _focusChart;
    private ElementReference _chartRef;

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
            if (await PageState.LoadAsync<ExchangeRateHistoryPageState>(PageStateKey) is { } kept)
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
        _state = ExchangeRateHistoryState.Loading;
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
        if (_state == ExchangeRateHistoryState.Ready && !_refetchFailed)
        {
            _focusChart = true;
        }
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_focusChart)
        {
            _focusChart = false;
            try
            {
                await _chartRef.FocusAsync();
            }
            catch (InvalidOperationException)
            {
                // Not rendered after all (a newer request won); nothing to move focus to.
            }
        }
    }

    /// <summary>
    /// Asks for the chosen currencies over the chosen period. A newer request supersedes one in flight, so a slow
    /// reply for an older selection never overwrites the newer one.
    /// </summary>
    private async Task FetchAsync()
    {
        var request = ++_request;
        var (from, to) = RequestWindow(_range, Today);
        // The base itself is never charted against itself: a kept pick equal to it is left out of the request.
        var main = Base;
        var result = await ExchangeRates.GetHistoryAsync(
            main,
            _selection.Where(c => !string.Equals(c, main, StringComparison.OrdinalIgnoreCase))
                .Take(ExchangeRateHistoryQuery.MaxCurrencies).ToList(),
            from,
            to,
            _interval);
        if (request != _request)
        {
            return;
        }

        var redraw = _history is not null;
        if (result is { IsSuccess: true, Value: { } history })
        {
            _history = history;
            BuildSeries();
            _state = ExchangeRateHistoryState.Ready;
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
            _state = ExchangeRateHistoryState.Error;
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

    private string TextEquivalentLabel => _history?.Interval switch
    {
        ExchangeRateHistoryInterval.Weekly => "Week ending",
        ExchangeRateHistoryInterval.Monthly => "Month ending",
        ExchangeRateHistoryInterval.Yearly => "Year ending",
        _ => "Date",
    };

    /// <summary>The unit, the sampling and the period: "NOK per 1 unit · weekly · last 12 months".</summary>
    internal string AboutUnit => _history is null ? string.Empty : AboutUnitFor(_history, _range);

    /// <summary>
    /// What the info button says, as one plain string for its <c>aria-describedby</c>: the unit line, then the
    /// source when a fetched rate is in play. The tooltip draws the same two parts as lines.
    /// </summary>
    internal string AboutText => string.IsNullOrEmpty(_history?.Attribution)
        ? AboutUnit
        : $"{AboutUnit}. Rates from {_history.Attribution}.";

    /// <summary>Unique per card instance: the id the info button's description is found by.</summary>
    private string AboutId { get; } = $"fxh-about-{Guid.NewGuid():N}";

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
    };

    /// <summary>
    /// The dialog's base, raised before its Show and range (<see cref="ApplyRangeAsync"/>, which saves and fetches).
    /// The main currency itself is kept as "none", so the card follows a later change of it.
    /// </summary>
    private void ApplyBaseCurrency(string code) =>
        _baseCode = string.Equals(code, MainCurrencyCode, StringComparison.OrdinalIgnoreCase) ? null : code;

    /// <summary>
    /// The dialog's Resolution, raised after its base and before its Show and range (<see cref="ApplyRangeAsync"/>,
    /// which saves and fetches when it changed).
    /// </summary>
    private void ApplyInterval(ExchangeRateHistoryInterval interval) => _interval = interval;

    /// <summary>
    /// The dialog's Show, raised just before its range (<see cref="ApplyRangeAsync"/>), which keeps both in one save.
    /// How the chart reads needs no request: only a new range, base or resolution fetches.
    /// </summary>
    private void ApplyScale(OdsStepScale scale) => _scale = scale;

    /// <summary>
    /// Opens the settings. The live region is emptied first, so the same "updated" text after a second Show-only
    /// Apply is a change and is announced again.
    /// </summary>
    private void OpenSettings()
    {
        _status = string.Empty;
        _rangeDialogOpen = true;
    }

    private async Task OnSelectedChanged(IReadOnlyList<string> keys)
    {
        _status = "Loading exchange rates";
        _selection = [.. keys];
        PageState.QueueSave(PageStateKey, Kept);
        await FetchAsync();
    }

    private async Task ApplyRangeAsync(NetWorthRange range)
    {
        // A failed redraw is retried even for the same window: the reader re-applied to get the chart back.
        var sameWindow = range == _range && !_refetchFailed
            && string.Equals(_history?.MainCurrencyCode, Base, StringComparison.OrdinalIgnoreCase)
            && _history?.Interval == _interval;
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
