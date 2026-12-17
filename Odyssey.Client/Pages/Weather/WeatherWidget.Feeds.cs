using System.Net;
using Microsoft.JSInterop;
using Odyssey.ApiClient;
using Odyssey.Dtos.Weather;

namespace Odyssey.Client.Pages.Weather;

/// <summary>
/// The dashboard card's MET feeds (issue #699 §3.1; design system · Weather.jsx <c>WeatherWidget</c>): the warnings
/// banner under the head, and sun, moon and air quality on each day tile and in its hours. Each feed is read on its own
/// once the forecast is shown, never blocks it, and a quiet outcome (off, no data, outside coverage, not configured)
/// shows nothing. The warnings failure is said in the banner's place, because a silently missing warning reads as no
/// warning; a sun-and-moon or air-quality failure, or a stale air quality, is one line under the tiles. Hidden warnings
/// are not requested. Sun, moon and air quality follow the point's switches, not the Show boxes: a box hides a value on
/// the tiles only, and the hours always show everything. No toasts.
/// </summary>
public partial class WeatherWidget
{
    [Microsoft.AspNetCore.Components.Inject] private IJSRuntime Js { get; set; } = default!;

    /// <summary>The warnings choice (the card's only feed outside the day values); loaded with the measures.</summary>
    private WeatherCardFeeds _feeds = WeatherCardFeeds.ShowAll;

    private WeatherFeedLoad _alertsLoad = WeatherFeedLoad.Omitted;
    private WeatherAlertsResponse? _alerts;
    private WeatherFeedLoad _astroLoad = WeatherFeedLoad.Omitted;
    private WeatherAstronomyResponse? _astro;
    private WeatherFeedLoad _airLoad = WeatherFeedLoad.Omitted;
    private WeatherAirQualityResponse? _air;
    private bool _alertsBusy;
    private bool _astroBusy;
    private bool _airBusy;

    /// <summary>Bumped by every card reload, so a late feed answer for an earlier point is dropped.</summary>
    private int _feedSeq;

    /// <summary>Feeds show only beside a place the card names: a forecast, or a point still without one.</summary>
    private bool FeedsOn => ShowHeader;

    /// <summary>The day values need day tiles to sit on: only while a forecast shows.</summary>
    private bool DayFeedsOn => FeedsOn && _current is { Status: WeatherStatus.Ok, Step: not null };

    private string AlertsFocusId => $"wx-feed-alerts-{_resolved?.WeatherPointId:N}";

    private string DaysFocusId => $"wx-feed-days-{_resolved?.WeatherPointId:N}";

    /// <summary>The point's own today, which the forecast's day tiles start from.</summary>
    private DateOnly PointToday => _current?.Today?.Date ?? ViewerToday;

    /// <summary>The day feeds the forecast body hands to its tiles and hours.</summary>
    private WeatherCardDayFeeds? DayFeeds => !DayFeedsOn ? null
        : _astroLoad == WeatherFeedLoad.Loading || _airLoad == WeatherFeedLoad.Loading ? WeatherCardDayFeeds.Loading(DaysFocusId)
        : WeatherCardDayFeeds.From(DaysFocusId, _astroLoad == WeatherFeedLoad.Ok ? _astro : null, _airLoad == WeatherFeedLoad.Ok ? _air : null, PointToday);

    /// <summary>Starts the reads of every shown feed; each settles on its own.</summary>
    private void StartFeeds()
    {
        var seq = ++_feedSeq;
        _alerts = null;
        _astro = null;
        _air = null;
        _alertsLoad = _astroLoad = _airLoad = WeatherFeedLoad.Omitted;
        if (!FeedsOn)
        {
            return;
        }

        if (_feeds.Shows(WeatherCardFeeds.Alerts))
        {
            _alertsLoad = WeatherFeedLoad.Loading;
            _ = Settle(seq, ReadAlertsAsync());
        }

        if (DayFeedsOn)
        {
            _astroLoad = WeatherFeedLoad.Loading;
            _ = Settle(seq, ReadAstroAsync());
            _airLoad = WeatherFeedLoad.Loading;
            _ = Settle(seq, ReadAirAsync());
        }
    }

    private async Task Settle(int seq, Task<FeedRead> read)
    {
        var apply = (await read).Apply;
        if (seq != _feedSeq)
        {
            return;
        }

        apply();
        StateHasChanged();
    }

    /// <summary>Whether a feed answer is a result to show, a quiet outcome, or a failure.</summary>
    private WeatherFeedLoad Outcome<T>(ApiResult<T> result) where T : WeatherFeedResponse =>
        !result.IsSuccess || result.Value is null ? WeatherFeedLoad.Error
        : result.Value.Point?.WeatherPointId is { } id && id != _resolved?.WeatherPointId ? WeatherFeedLoad.Omitted
        : result.Value.Status == WeatherFeedStatus.Ok ? WeatherFeedLoad.Ok
        : WeatherFeedLoad.Omitted;

    /// <summary>A finished feed read: how to apply it to the card, and the HTTP status it ended with.</summary>
    private readonly record struct FeedRead(Action Apply, HttpStatusCode Status);

    // The card's reads carry no point and no dates: the server resolves the same point the forecast did, and uses
    // the point's own today.
    private Task<FeedRead> ReadAlertsAsync() =>
        ReadFeedAsync(() => Weather.AlertsAsync(FixedPoint?.WeatherPointId), (load, value) => (_alertsLoad, _alerts) = (load, value));

    // Sun and moon for every tile's day, in one read: the point's today to its last tile, within the server's own
    // forward bound.
    private Task<FeedRead> ReadAstroAsync() =>
        ReadFeedAsync(() => Weather.AstronomyAsync(FixedPoint?.WeatherPointId, PointToday, PointToday.AddDays(Math.Min(DaysShown - 1, WeatherRules.AstronomyForwardDays))),
            (load, value) => (_astroLoad, _astro) = (load, value));

    // Air quality for today and tomorrow (MET's horizon). The point's zone is not known before the answer, so the read
    // spans every zone's two days (UTC ± 14 h) and the answer is grouped by the point's own day, keeping only those two.
    private Task<FeedRead> ReadAirAsync() =>
        ReadFeedAsync(() => Weather.AirQualityAsync(FixedPoint?.WeatherPointId, AirFromUtc(PointToday), AirToUtc(PointToday)),
            (load, value) => (_airLoad, _air) = (load, value));

    internal static DateTime AirFromUtc(DateOnly today) => today.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddHours(-14);

    internal static DateTime AirToUtc(DateOnly today) => today.AddDays(2).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddHours(14);

    /// <summary>
    /// One feed read. A read that throws rather than returning a failed result still settles, as that feed's error
    /// state: a skeleton left forever under the warnings would read as "no warnings yet".
    /// </summary>
    private async Task<FeedRead> ReadFeedAsync<T>(Func<Task<ApiResult<T>>> call, Action<WeatherFeedLoad, T?> set)
        where T : WeatherFeedResponse
    {
        ApiResult<T> result;
        try
        {
            result = await call();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new FeedRead(() => set(WeatherFeedLoad.Error, null), default);
        }

        return new FeedRead(() =>
        {
            var load = Outcome(result);
            set(load, load == WeatherFeedLoad.Ok ? result.Value : null);
        }, result.Status);
    }

    /// <summary>The current warnings the banner shows: active and upcoming, in server order.</summary>
    private IReadOnlyList<WeatherAlertDto> CurrentAlerts =>
        [.. (_alerts?.Alerts ?? []).Where(a => a.IsActive || a.IsUpcoming)];

    private Task RetryAlerts() => RetryAsync(
        () => _alertsBusy, b => _alertsBusy = b, ReadAlertsAsync, () => _alertsLoad, AlertsFocusId,
        () => WeatherFeedText.AlertsLoaded(CurrentAlerts.Count, _resolved?.Name ?? "this point"), "weather warnings");

    private Task RetryAstro() => RetryAsync(
        () => _astroBusy, b => _astroBusy = b, ReadAstroAsync, () => _astroLoad, DaysFocusId,
        () => "Sun and moon loaded.", "sun and moon");

    private Task RetryAir() => RetryAsync(
        () => _airBusy, b => _airBusy = b, ReadAirAsync, () => _airLoad, DaysFocusId,
        () => "Air quality loaded.", "air quality");

    /// <summary>
    /// A feed's Try again: the button stays mounted while it runs. On success focus moves to what replaced it and the
    /// result is announced; on failure focus stays on the button and "Still couldn't load …" is announced. A 429 waits
    /// out <see cref="WeatherRetry.CoolDown"/> first.
    /// </summary>
    private async Task RetryAsync(Func<bool> busy, Action<bool> setBusy, Func<Task<FeedRead>> read, Func<WeatherFeedLoad> load,
        string focusId, Func<string> said, string feed)
    {
        if (busy())
        {
            return;
        }

        var seq = _feedSeq;
        setBusy(true);
        StateHasChanged();
        var done = await read();
        if (seq != _feedSeq)
        {
            setBusy(false);
            return;
        }

        done.Apply();
        if (load() == WeatherFeedLoad.Error)
        {
            if (done.Status == HttpStatusCode.TooManyRequests)
            {
                // Still "Trying again…": the button cannot be pressed into another 429 straight away.
                await Task.Delay(WeatherRetry.CoolDown);
            }

            setBusy(false);
            _announce = $"Still couldn’t load {feed}.";
            StateHasChanged();
            return;
        }

        setBusy(false);
        _announce = said();
        StateHasChanged();
        await Task.Yield();
        try
        {
            await Js.InvokeVoidAsync("odsFocusById", focusId);
        }
        catch (JSException)
        {
        }
        catch (InvalidOperationException)
        {
        }
    }

    /// <summary>
    /// Applies the warnings choice and keeps it with the measures in one save; warnings shown again are read now. The
    /// dialog raises it after <c>OnApply</c> on every Apply, so this save also rewrites both lists (a feed key the
    /// retired "Also show" group kept leaves the feeds list here).
    /// </summary>
    private void ApplyFeeds(WeatherCardFeeds feeds)
    {
        var alertsWere = _feeds.Shows(WeatherCardFeeds.Alerts);
        _feeds = feeds;
        PageState.QueueSave(PageStateKey, new WeatherCardPageState { HiddenMeasures = _measures.Hidden, HiddenFeeds = feeds.Hidden });
        if (_phase != Phase.Ready || alertsWere == feeds.Shows(WeatherCardFeeds.Alerts))
        {
            return;
        }

        if (feeds.Shows(WeatherCardFeeds.Alerts) && FeedsOn)
        {
            _alertsLoad = WeatherFeedLoad.Loading;
            _ = Settle(_feedSeq, ReadAlertsAsync());
        }
        else
        {
            _alertsLoad = WeatherFeedLoad.Omitted;
            _alerts = null;
        }
    }

    /// <summary>A failed or stale day feed: one line under the tiles, the tiles keep their forecast.</summary>
    private bool HasFeedNotes => DayFeedsOn
        && (_astroLoad == WeatherFeedLoad.Error || _airLoad == WeatherFeedLoad.Error || (_airLoad == WeatherFeedLoad.Ok && _air?.Stale == true));
}
