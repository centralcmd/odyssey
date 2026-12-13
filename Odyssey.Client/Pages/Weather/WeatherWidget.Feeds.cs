using System.Net;
using Microsoft.JSInterop;
using Odyssey.ApiClient;
using Odyssey.Dtos.Journal;

namespace Odyssey.Client.Pages.Weather;

/// <summary>
/// The dashboard card's MET feeds (issue #699 §3.1): the warnings banner above the head and the Today strip under it.
/// Each feed is read on its own once the forecast is shown, never blocks it, and a quiet outcome (off, no data,
/// outside coverage, not configured) shows nothing. Only a warnings failure is said, because a silently missing
/// warning reads as no warning. A feed the reader hid is not requested. No toasts.
/// </summary>
public partial class WeatherWidget
{
    [Microsoft.AspNetCore.Components.Inject] private IJSRuntime Js { get; set; } = default!;

    /// <summary>The feeds the reader shows; loaded with the measures.</summary>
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

    private bool ShowsAstro => _feeds.Shows(WeatherCardFeeds.Sun) || _feeds.Shows(WeatherCardFeeds.Moon);

    /// <summary>Feeds show only beside a place the card names: a forecast, or a point still without one.</summary>
    private bool FeedsOn => ShowHeader;

    private string AlertsFocusId => $"wx-feed-alerts-{_resolved?.WeatherPointId:N}";

    private string TodayFocusId => $"wx-feed-today-{_resolved?.WeatherPointId:N}";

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

        if (ShowsAstro)
        {
            _astroLoad = WeatherFeedLoad.Loading;
            _ = Settle(seq, ReadAstroAsync());
        }

        if (_feeds.Shows(WeatherCardFeeds.AirQuality))
        {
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
        ReadFeedAsync(() => Weather.AlertsAsync(), (load, value) => (_alertsLoad, _alerts) = (load, value));

    private Task<FeedRead> ReadAstroAsync() =>
        ReadFeedAsync(() => Weather.AstronomyAsync(), (load, value) => (_astroLoad, _astro) = (load, value));

    private Task<FeedRead> ReadAirAsync() =>
        ReadFeedAsync(() => Weather.AirQualityAsync(), (load, value) => (_airLoad, _air) = (load, value));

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
        () => _astroBusy, b => _astroBusy = b, ReadAstroAsync, () => _astroLoad, TodayFocusId,
        () => "Sun and moon loaded.", "sun and moon");

    private Task RetryAir() => RetryAsync(
        () => _airBusy, b => _airBusy = b, ReadAirAsync, () => _airLoad, TodayFocusId,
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
    /// Applies the reader's feeds and keeps them with the measures in one save; a feed shown again is read now. The
    /// dialog raises it after <c>OnApply</c> on every Apply.
    /// </summary>
    private void ApplyFeeds(WeatherCardFeeds feeds)
    {
        var changed = !feeds.Hidden.SequenceEqual(_feeds.Hidden);
        _feeds = feeds;
        PageState.QueueSave(PageStateKey, new WeatherCardPageState { HiddenMeasures = _measures.Hidden, HiddenFeeds = feeds.Hidden });
        if (changed && _phase == Phase.Ready)
        {
            StartFeeds();
        }
    }
}
