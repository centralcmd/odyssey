using Microsoft.AspNetCore.Components;
using Odyssey.ApiClient;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Components;
using Odyssey.Client.Pages.Finance;
using Odyssey.Client.Services;
using Odyssey.Dtos.Finance;
using Odyssey.Dtos.Weather;

namespace Odyssey.Client.Pages.Dashboards;

/// <summary>The weather-history card's persisted state (<see cref="WeatherHistoryCard.PageStateKey"/>).</summary>
public sealed class WeatherHistoryPageState
{
    /// <summary>The measures the reader picked (the response fields' names), in the order they picked them.</summary>
    public List<string>? Measures { get; set; }

    /// <summary>The weather point the reader chose; null follows their own (preference, else the household default).</summary>
    public Guid? WeatherPointId { get; set; }

    public NetWorthRange? Range { get; set; }

    /// <summary>
    /// The resolution (the settings dialog's Resolution); null reads as Weekly. Stored by number, which the four
    /// finance-shared values kept when this was the exchange-rate interval.
    /// </summary>
    public OdsChartInterval? Interval { get; set; }

    /// <summary>What the card shows (the settings dialog's View); null reads as Chart. Stored by number.</summary>
    public OdsChartView? View { get; set; }
}

public partial class WeatherHistoryCard
{
    [Inject] private IWeatherApiClient Weather { get; set; } = default!;
    [Inject] private IWeatherPointOptionsCache OptionsCache { get; set; } = default!;
    [Inject] private IPageStateService PageState { get; set; } = default!;
    [Inject] private TimeProvider Time { get; set; } = default!;

    /// <summary>The dashboard this card sits on: its settings are kept per dashboard (<see cref="DashboardPageState"/>).</summary>
    [Parameter] public DashboardKind Dashboard { get; set; } = DashboardKind.Journal;

    /// <summary>
    /// The weather point the card always shows (a weather point's own record), or null for the reader's choice. Fixed,
    /// the settings dialog shows the point disabled, and the card never keeps a point of its own.
    /// </summary>
    [Parameter] public Guid? FixedPointId { get; set; }

    /// <summary>
    /// Which of several cards on one surface this is (a weather point's record shows five, 0–4). Slot 0 keeps the plain
    /// key; slot n keeps its own (<c>weather-history-2</c>, …), so each card is configured on its own.
    /// </summary>
    [Parameter] public int Slot { get; set; }

    /// <summary>The card's name: its region, its ⚙ button and its dialog are named from it.</summary>
    [Parameter] public string Title { get; set; } = "Weather history";

    /// <summary>The widget's name in its page-state key.</summary>
    internal const string Widget = "weather-history";

    internal string SlotWidget => Slot > 0 ? $"{Widget}-{Slot + 1}" : Widget;

    internal string PageStateKey => DashboardPageState.Key(Dashboard, SlotWidget);

    /// <summary>The design's defaults: the last 12 months, a point per week, Mean temperature picked.</summary>
    internal static readonly NetWorthRange DefaultRange = new(NetWorthRangePreset.TwelveMonths);

    internal const OdsChartInterval DefaultInterval = OdsChartInterval.Weekly;

    internal static readonly IReadOnlyList<string> DefaultMeasures = [WeatherHistoryMeasures.All[WeatherHistoryMeasures.MeanTempC].Field];

    /// <summary>
    /// A slot's first-visit measures, so five cards start on different things: mean temperature; precipitation; mean
    /// wind and gusts; daylight; the air-quality index. A measure the point does not store is simply not offered.
    /// </summary>
    internal static IReadOnlyList<string> DefaultMeasuresFor(int slot) => slot switch
    {
        1 => [WeatherHistoryMeasures.All[WeatherHistoryMeasures.PrecipitationMm].Field],
        2 => [WeatherHistoryMeasures.All[WeatherHistoryMeasures.MeanWindSpeedMps].Field, WeatherHistoryMeasures.All[WeatherHistoryMeasures.MaxWindGustMps].Field],
        3 => [WeatherHistoryMeasures.All[WeatherHistoryMeasures.DaylightMinutes].Field],
        4 => [WeatherHistoryMeasures.All[WeatherHistoryMeasures.Aqi].Field],
        _ => DefaultMeasures,
    };

    /// <summary>
    /// The Resolution group in weather words: a coarser point folds its days by each measure's rule. Hourly comes first
    /// and offers the two stores that keep hours: air quality, and measured weather where a point has hourly history.
    /// </summary>
    internal static readonly IReadOnlyList<OdsRadioOption> IntervalOptions =
    [
        new(nameof(OdsChartInterval.Hourly), "Hourly") { Description = "A point per hour · measured weather and air quality" },
        new(nameof(OdsChartInterval.Daily), "Daily") { Description = "A point per day" },
        new(nameof(OdsChartInterval.Weekly), "Weekly") { Description = "A point per week, folded by each measure’s rule" },
        new(nameof(OdsChartInterval.Monthly), "Monthly") { Description = "A point per month, folded by each measure’s rule" },
        new(nameof(OdsChartInterval.Yearly), "Yearly") { Description = "A point per year, folded by each measure’s rule" },
    ];

    /// <summary>The View group in measure words.</summary>
    internal static readonly IReadOnlyList<OdsRadioOption> ViewOptions =
    [
        new(nameof(OdsChartView.Chart), "Chart") { Description = "The measures over time as lines" },
        new(nameof(OdsChartView.Table), "Table") { Description = "A row per period, a column per measure" },
        new(nameof(OdsChartView.Both), "Chart and table") { Description = "The table under the chart" },
    ];

    private OdsHistoryChartState _state = OdsHistoryChartState.Loading;
    private WeatherHistoryResponse? _history;
    private List<OdsTermHistorySeries> _series = [];
    private List<string> _selection = [.. DefaultMeasures];
    private NetWorthRange _range = DefaultRange;
    private OdsChartInterval _interval = DefaultInterval;
    private OdsChartView _view = OdsChartView.Chart;
    private Guid? _pointKept;
    private List<WeatherPointOption> _measured = [];
    private List<OdsOption> _pointOptions = [];
    private WeatherPointOption? _fallback;
    private WeatherPointOption? _point;
    private bool _optionsLoaded;
    private int _request;
    private string _status = string.Empty;
    private bool _busy;
    private bool _refetchFailed;
    private bool _focusChart;
    private OdsHistoryChartCard? _card;

    /// <summary>
    /// The latest day the read can answer for: the point's own today, which east of UTC can already be tomorrow's
    /// UTC date. The point's newest stored day (<see cref="WeatherPointOption.HistoryThrough"/>, never past its
    /// local today) carries that, so the window never ends a day short around local midnight.
    /// </summary>
    private DateOnly Today => LatestDay(DateOnly.FromDateTime(Time.GetUtcNow().UtcDateTime), _point?.HistoryThrough);

    internal static DateOnly LatestDay(DateOnly utcToday, DateOnly? historyThrough) =>
        historyThrough is { } through && through > utcToday ? through : utcToday;

    private string PointName => _point?.Name ?? "this point";

    /// <summary>
    /// The present on the point's clock, at Hourly: the hours are its local wall-clock times, so the chart's today
    /// marker (and what reads as scheduled) must be too. Null at a daily or coarser resolution, whose days need no zone.
    /// It takes the newest period's offset, the offset the chart's time axis reads in (<c>OdsStepChart</c> places each
    /// hour by its instant in that offset), so the marker stays right across a daylight-saving change in the range.
    /// </summary>
    internal DateTime? ChartNow => _interval == OdsChartInterval.Hourly
        && _history?.Periods.LastOrDefault(p => p.At is not null)?.At is { } at
            ? Time.GetUtcNow().ToOffset(at.Offset).DateTime
            : null;

    protected override async Task OnInitializedAsync()
    {
        _selection = [.. DefaultMeasuresFor(Slot)];
        if (await PageState.LoadWidgetAsync<WeatherHistoryPageState>(Dashboard, SlotWidget) is { } kept)
        {
            if (kept.Measures is { } measures)
            {
                _selection = [.. measures];
            }

            if (kept.Range is { Error: null } range && Enum.IsDefined(range.Preset))
            {
                _range = range.Normalized;
            }

            if (kept.Interval is { } interval && Enum.IsDefined(interval))
            {
                _interval = interval;
            }

            if (kept.View is { } view && Enum.IsDefined(view))
            {
                _view = view;
            }

            _pointKept = FixedPointId is null ? kept.WeatherPointId : null;
        }

        _status = LoadingStatus;
        await LoadAsync();
    }

    /// <summary>The points with stored history and the reader's own, then the history of the point in force.</summary>
    private async Task LoadAsync()
    {
        if (!_optionsLoaded)
        {
            var options = OptionsCache.GetAsync();
            // A fixed card never follows the reader's own point, so it does not ask for it.
            Task<ApiResult<WeatherPreferences>>? preferences = FixedPointId is null ? Weather.PreferencesAsync() : null;
            var optionsResult = await options;
            ApiResult<WeatherPreferences>? preferencesResult = preferences is null ? null : await preferences;
            if (optionsResult is not { IsSuccess: true, Value: { } list })
            {
                _state = OdsHistoryChartState.Error;
                _status = string.Empty;
                return;
            }

            _optionsLoaded = true;
            ResolvePoints(list, preferencesResult?.Value);
        }

        await FetchAsync();
    }

    /// <summary>
    /// The points with any stored history, by name, and the default: the reader's weather point, else the household's,
    /// else the first — each only when it has history. A kept point that has none any more falls back to it.
    /// </summary>
    private void ResolvePoints(WeatherPointOptions options, WeatherPreferences? preferences)
    {
        if (FixedPointId is { } fixedId)
        {
            // The record's own point, stored history or not: the card says so rather than showing another point.
            _measured = [.. options.Points.Where(p => p.WeatherPointId == fixedId)];
            _pointOptions = _measured.Select(p => new OdsOption(p.WeatherPointId.ToString(), p.Name)).ToList();
            _fallback = _measured.FirstOrDefault();
            ResolvePoint();
            return;
        }

        _measured = options.Points
            .Where(p => p.HistoryFrom is not null)
            .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        _pointOptions = _measured.Select(p => new OdsOption(p.WeatherPointId.ToString(), p.Name)).ToList();
        var household = options.HouseholdDefaultPointId ?? preferences?.HouseholdDefaultPoint?.WeatherPointId;
        _fallback = _measured.FirstOrDefault(p => p.WeatherPointId == preferences?.DefaultPoint?.WeatherPointId)
            ?? _measured.FirstOrDefault(p => p.WeatherPointId == household)
            ?? _measured.FirstOrDefault();
        ResolvePoint();
    }

    private void ResolvePoint() =>
        _point = _measured.FirstOrDefault(p => p.WeatherPointId == _pointKept) ?? _fallback;

    /// <summary>Asks again after a failure. The failed card stays up, busy, until the answer is in.</summary>
    private async Task RetryAsync()
    {
        if (_busy)
        {
            return;
        }

        _busy = true;
        _status = LoadingStatus;
        await LoadAsync();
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
    /// The window a range asks for, always both ends (the read requires them): a preset back from today, All time
    /// from the point's earliest stored day, Custom as given with an empty end running as far as All time does.
    /// </summary>
    internal static (DateOnly From, DateOnly To) RequestWindow(NetWorthRange range, DateOnly today, DateOnly? earliest)
    {
        var (from, to) = range.Preset switch
        {
            NetWorthRangePreset.SixMonths => (today.AddMonths(-6), today),
            NetWorthRangePreset.TwelveMonths => (today.AddMonths(-12), today),
            NetWorthRangePreset.Custom => (range.From ?? earliest ?? today, range.To ?? today),
            _ => (earliest ?? today, today),
        };
        return from > to ? (to, to) : (from, to);
    }

    internal static WeatherHistoryResolution ResolutionFor(OdsChartInterval interval) => interval switch
    {
        OdsChartInterval.Hourly => WeatherHistoryResolution.Hour,
        OdsChartInterval.Daily => WeatherHistoryResolution.Day,
        OdsChartInterval.Monthly => WeatherHistoryResolution.Month,
        OdsChartInterval.Yearly => WeatherHistoryResolution.Year,
        _ => WeatherHistoryResolution.Week,
    };

    /// <summary>The period column: weather periods are dated on their first day (a week starts Monday).</summary>
    internal static string PeriodLabelFor(OdsChartInterval interval) => interval switch
    {
        OdsChartInterval.Hourly => "Time",
        OdsChartInterval.Daily => "Date",
        OdsChartInterval.Monthly => "Month",
        OdsChartInterval.Yearly => "Year",
        _ => "Week of",
    };

    /// <summary>
    /// Asks for the point in force over the chosen period, every measure at once (the picker only chooses what is
    /// drawn). A newer request supersedes one in flight. With no point that has history there is nothing to ask.
    /// </summary>
    private async Task FetchAsync()
    {
        var request = ++_request;
        if (_point is not { } point)
        {
            _history = null;
            _series = [];
            _state = OdsHistoryChartState.Ready;
            _refetchFailed = false;
            _status = string.Empty;
            return;
        }

        var (from, to) = RequestWindow(_range, Today, point.HistoryFrom);
        var result = await Weather.HistoryAsync(from, to, ResolutionFor(_interval), point.WeatherPointId);
        if (request != _request)
        {
            return;
        }

        var redraw = _state == OdsHistoryChartState.Ready && _history is not null;
        if (result is { IsSuccess: true, Value: { } history })
        {
            _history = history;
            _series = WeatherHistoryMeasureVisuals.BuildSeries(history.Periods, _interval == OdsChartInterval.Hourly);
            _state = OdsHistoryChartState.Ready;
            _refetchFailed = false;
            _status = redraw ? UpdatedStatus : string.Empty;
        }
        else if (redraw)
        {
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

    /// <summary>The picks that are offered, in pick order: the chart's axis is the FIRST pick's unit.</summary>
    private List<WeatherHistoryMeasure> Shown => _selection
        .Where(k => _series.Any(s => s.Key == k))
        .Select(WeatherHistoryMeasureVisuals.ByKey)
        .OfType<WeatherHistoryMeasure>()
        .ToList();

    private string AxisUnit => Shown.Count > 0 ? Shown[0].Group.AxisUnit : WeatherHistoryMeasureVisuals.Celsius.AxisUnit;

    private string EmptyLabel => _point is null
        ? FixedPointId is null
            ? "No weather point has history yet. Turn on Historical data, Sun, Moon or Air quality for a weather point in Weather points."
            : "Nothing is stored for this weather point yet."
        : _series.Count > 0
            ? $"Choose one or more measures to see how {PointName} has been over time."
            : $"Nothing is stored for {PointName} in this period. Choose another period{(FixedPointId is null ? " or weather point" : "")} in the chart settings.";

    private string SubjectHelp => FixedPointId is not null
        ? "This chart always shows the weather point it belongs to."
        : _fallback is null
            ? "Points with stored history."
            : $"Points with stored history. Default: your weather point, {_fallback.Name}.";

    private string LoadingStatus => $"Loading {Title.ToLowerInvariant()}";

    private string UpdatedStatus => $"{Title} chart updated";

    /// <summary>
    /// What the ⓘ says, one fact a line: the point, resolution and period; at a coarser resolution how each plotted
    /// measure folds its days; one source line per plotted store; the moon's Daily-only times; the observed measures no
    /// station near the point measures. At Hourly: that hours are never folded, a point that keeps its measured weather
    /// a value per day, and the station each plotted weather group's hours came from (issue #724).
    /// </summary>
    internal IReadOnlyList<string> AboutLines => _point is null ? [] : AboutLinesFor(
        _point.Name, _range, _interval, _history, Shown, _point.MeasuredFrom, fixedPoint: FixedPointId is not null);

    internal static IReadOnlyList<string> AboutLinesFor(
        string name,
        NetWorthRange range,
        OdsChartInterval interval,
        WeatherHistoryResponse? history,
        IReadOnlyList<WeatherHistoryMeasure> shown,
        DateOnly? measuredFrom = null,
        bool fixedPoint = false)
    {
        var step = interval switch
        {
            OdsChartInterval.Hourly => "hourly",
            OdsChartInterval.Daily => "daily",
            OdsChartInterval.Monthly => "monthly",
            OdsChartInterval.Yearly => "yearly",
            _ => "weekly",
        };
        var period = range.Preset is NetWorthRangePreset.Custom or NetWorthRangePreset.All && history is { } h
            ? $"{h.From:yyyy-MM-dd} – {h.To:yyyy-MM-dd}"
            : NetWorthRange.Options.First(o => o.Preset == range.Preset).Label.ToLowerInvariant();
        var daily = interval == OdsChartInterval.Daily;
        var hourly = interval == OdsChartInterval.Hourly;
        var lines = new List<string> { $"{name} · {step} · {period}" };
        var periods = history?.Periods ?? [];
        if (hourly)
        {
            lines.Add("Each hour as stored, never folded. High and low are a day’s, so they are offered at Daily and coarser; sun and moon are a value per day");
            // No measured hour at all, while the point does measure days: it keeps them a value per day. The card names
            // no role: who may turn it on is the Weather points page's business.
            if (measuredFrom is not null && !periods.Any(p => WeatherHistoryMeasureVisuals.Has(p, WeatherHistoryStore.Observed)))
            {
                lines.Add($"{name} keeps its measured weather a value per day: hourly history is turned on per weather point, {(fixedPoint ? "in its Weather settings" : "in Weather points")}");
            }
        }
        else if (!daily)
        {
            var folds = shown.Where(m => m.Rule is not null).Select(m => $"{m.Label.ToLowerInvariant()} — {m.Rule}").ToList();
            lines.Add($"Each point folds its days: {(folds.Count > 0 ? string.Join(", ", folds) : "by each measure’s rule")}");
        }

        lines.AddRange(shown.Select(m => m.Store).Distinct().Select(store => WeatherHistoryMeasureVisuals.SourceLine(store, hourly)));
        if (hourly)
        {
            lines.AddRange(HourlyStationLines(history?.History?.HourlyStations, shown));
        }

        if (!daily && !hourly && periods.Any(p => WeatherHistoryMeasureVisuals.Has(p, WeatherHistoryStore.Moon)))
        {
            lines.Add("Moonrise and moonset are offered at Daily resolution only");
        }

        var observed = !hourly && periods.Any(p => WeatherHistoryMeasureVisuals.Has(p, WeatherHistoryStore.Observed));
        var noStation = observed
            // Server measures only: Temperature range repeats temperature's three, so it is not one more missing.
            ? WeatherHistoryMeasureVisuals.All.Count(m => m.OwnKey is null && m.Station is { } group
                && (history?.History?.Stations ?? []).Any(s => s.Group == group && string.IsNullOrEmpty(s.Name)))
            : 0;
        if (noStation > 0)
        {
            lines.Add(noStation == 1
                ? $"1 weather measure isn’t offered: no station near {name} measures it"
                : $"{noStation} weather measures aren’t offered: no station near {name} measures them");
        }

        return lines;
    }

    /// <summary>
    /// Per plotted weather group, in the card's fixed order, where its hours came from — by name and distance, never
    /// the station id the response leaves out — and whether that is the station the daily values come from.
    /// </summary>
    internal static IEnumerable<string> HourlyStationLines(
        IReadOnlyList<WeatherHourlyStationRef>? stations, IReadOnlyList<WeatherHistoryMeasure> shown) =>
        WeatherHistoryMeasureVisuals.All
            .Where(m => m.Station is not null && shown.Contains(m))
            .Select(m => m.Station!.Value)
            .Distinct()
            .SelectMany(group => (stations ?? []).Where(s => s.Group == group))
            .Select(s => $"Hourly {s.Group.ToString().ToLowerInvariant()}: {(string.IsNullOrEmpty(s.Name) ? "a MET station" : s.Name)}"
                + (s.DistanceKm is { } km ? $", {km} km away" : "")
                + (s.SameAsDaily ? " — the same station as the daily values" : " — another station than the daily values"));

    private WeatherHistoryPageState Kept => new()
    {
        Measures = _selection,
        WeatherPointId = _pointKept,
        Range = _range,
        Interval = _interval,
        View = _view,
    };

    /// <summary>Empties the live region before the settings open, so a repeated "updated" is announced again.</summary>
    private void OnSettingsOpen() => _status = string.Empty;

    /// <summary>
    /// Every measure is already fetched: a pick only redraws, and is kept. A kept pick the card does not offer now (a
    /// temperature at Hourly) stays kept behind the new picks, so it comes back at a resolution that offers it.
    /// </summary>
    private void OnSelectedChanged(IReadOnlyList<string> keys)
    {
        _selection = [.. keys, .. _selection.Where(k => !keys.Contains(k) && _series.All(s => s.Key != k))];
        PageState.QueueSave(PageStateKey, Kept);
    }

    /// <summary>
    /// The dialog's Apply: point, range, resolution and view in one save. The reader's own point is kept as "none", so
    /// the card follows a later change of it. Only the view changing needs no request.
    /// </summary>
    private async Task ApplySettingsAsync(OdsHistoryChartSettings settings)
    {
        var picked = Guid.TryParse(settings.Subject, out var id) ? _measured.FirstOrDefault(p => p.WeatherPointId == id) : null;
        var before = _point?.WeatherPointId;
        // A fixed card keeps its point whatever the dialog hands back.
        _pointKept = FixedPointId is not null || picked is null || picked.WeatherPointId == _fallback?.WeatherPointId ? null : picked.WeatherPointId;
        ResolvePoint();
        var sameWindow = settings.Range == _range && settings.Interval == _interval && before == _point?.WeatherPointId
            && !_refetchFailed && _history is not null;
        _range = settings.Range;
        _interval = settings.Interval;
        _view = settings.View;
        PageState.QueueSave(PageStateKey, Kept);
        if (sameWindow)
        {
            _status = UpdatedStatus;
            return;
        }

        _status = LoadingStatus;
        await FetchAsync();
    }
}
