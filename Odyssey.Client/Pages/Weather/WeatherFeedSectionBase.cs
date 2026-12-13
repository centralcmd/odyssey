using System.Net;
using Microsoft.AspNetCore.Components;
using Odyssey.ApiClient;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Services;
using Odyssey.Dtos.Journal;

namespace Odyssey.Client.Pages.Weather;

/// <summary>Where a feed section's read stands.</summary>
public enum WeatherFeedSectionPhase { Loading, Ready, RateLimited, Error }

/// <summary>A feed section's remembered range: dates only, never feed data.</summary>
public sealed class WeatherFeedSavedRange
{
    public DateOnly? From { get; set; }
    public DateOnly? To { get; set; }
}

/// <summary>
/// What the three MET feed sections share (issue #699 §3.5; design system · Weather.jsx <c>WxFeedSection</c>): the
/// range in the card head, remembered per point; a span checked against the server's cap before any request; one
/// read in flight, cancelled when the range changes so a late answer never overwrites a newer range; the polite
/// announcement of a user-chosen range; and the saved range dropped on a <c>404</c>.
/// </summary>
public abstract class WeatherFeedSectionBase<TResponse> : ComponentBase, IDisposable where TResponse : WeatherFeedResponse
{
    [Parameter, EditorRequired] public Guid WeatherPointId { get; set; }

    /// <summary>The point's name, for the feed-off notice and the charts' accessible names.</summary>
    [Parameter, EditorRequired] public string PointName { get; set; } = "";

    /// <summary>On a place, where the weather comes from (<i>from Oslo · 2 km</i>); else null.</summary>
    [Parameter] public string? Source { get; set; }

    /// <summary>weather.points.update: the no-data text points at Weather points.</summary>
    [Parameter] public bool CanSetUp { get; set; }

    /// <summary>system-settings.update: the not-configured text links to System settings.</summary>
    [Parameter] public bool CanOpenSettings { get; set; }

    /// <summary>
    /// The page the range is remembered for: <c>weather-points-page</c> or <c>locations-page</c>. The key is
    /// <c>{prefix}-feeds-{kind}-{pointId}</c>.
    /// </summary>
    [Parameter] public string StatePrefix { get; set; } = WeatherFeedSections.PointsPrefix;

    /// <summary>Show the skeleton while the first read runs; otherwise nothing renders until it says Ok.</summary>
    [Parameter] public bool ShowWhileLoading { get; set; } = true;

    [Inject] protected IWeatherApiClient Weather { get; set; } = default!;
    [Inject] private IPageStateService PageState { get; set; } = default!;

    /// <summary>The viewer's today, as a seam for bUnit.</summary>
    internal static Func<DateOnly> Today = static () => DateOnly.FromDateTime(DateTime.Now);

    protected WeatherFeedSectionPhase Phase { get; private set; } = WeatherFeedSectionPhase.Loading;
    protected TResponse? Response { get; private set; }
    protected DateOnly From { get; private set; }
    protected DateOnly To { get; private set; }
    protected string? RangeError { get; private set; }
    protected string Said { get; private set; } = "";

    private CancellationTokenSource? _inFlight;
    private Guid _loadedFor;
    private bool _disposed;

    /// <summary>The kind in the page-state key: <c>alerts</c>, <c>astronomy</c> or <c>air-quality</c>.</summary>
    protected abstract string Kind { get; }

    /// <summary>The server's span cap, named from <see cref="WeatherRules"/>.</summary>
    protected abstract int Cap { get; }

    protected abstract (DateOnly From, DateOnly To) DefaultRange(DateOnly today);

    protected virtual DateOnly? MinDate(DateOnly today) => null;

    protected virtual DateOnly? MaxDate(DateOnly today) => null;

    protected abstract Task<ApiResult<TResponse>> ReadAsync(DateOnly from, DateOnly to, CancellationToken ct);

    /// <summary>What a user-chosen range says once it has loaded.</summary>
    protected abstract string Announcement(TResponse response);

    internal string StateKey => WeatherFeedSections.StateKey(StatePrefix, Kind, WeatherPointId);

    protected int Days => To.DayNumber - From.DayNumber + 1;

    protected string RangeText => WeatherFeedText.Range(From, To);

    protected DateTime? MinPick => MinDate(Today())?.ToDateTime(TimeOnly.MinValue);

    protected DateTime? MaxPick => MaxDate(Today())?.ToDateTime(TimeOnly.MinValue);

    protected override async Task OnParametersSetAsync()
    {
        if (_loadedFor == WeatherPointId)
        {
            return;
        }

        _loadedFor = WeatherPointId;
        Response = null;
        Phase = WeatherFeedSectionPhase.Loading;
        var saved = await PageState.LoadAsync<WeatherFeedSavedRange>(StateKey);
        if (_loadedFor != WeatherPointId)
        {
            return;
        }

        (From, To) = Restore(saved, Today());
        await LoadAsync(announce: false);
    }

    /// <summary>
    /// A remembered range is untrusted: kept only when both dates lie inside the section's bounds and in order; a span
    /// over the cap is clamped to the newest valid window. Anything else is the default.
    /// </summary>
    internal (DateOnly From, DateOnly To) Restore(WeatherFeedSavedRange? saved, DateOnly today)
    {
        var fallback = DefaultRange(today);
        if (saved is not { From: { } from, To: { } to } || to < from
            || MinDate(today) is { } min && from < min
            || MaxDate(today) is { } max && to > max)
        {
            return fallback;
        }

        return to.DayNumber - from.DayNumber + 1 > Cap ? (to.AddDays(-(Cap - 1)), to) : (from, to);
    }

    protected async Task LoadAsync(bool announce)
    {
        _inFlight?.Cancel();
        _inFlight?.Dispose();
        var cts = _inFlight = new CancellationTokenSource();
        Phase = WeatherFeedSectionPhase.Loading;
        StateHasChanged();

        ApiResult<TResponse> result;
        try
        {
            result = await ReadAsync(From, To, cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (cts.IsCancellationRequested || _disposed)
        {
            return;
        }

        if (!result.IsSuccess || result.Value is not { } response)
        {
            if (result.Status == HttpStatusCode.NotFound)
            {
                Forget();
            }

            Phase = result.Status == HttpStatusCode.TooManyRequests ? WeatherFeedSectionPhase.RateLimited : WeatherFeedSectionPhase.Error;
            StateHasChanged();
            return;
        }

        Response = response;
        Phase = WeatherFeedSectionPhase.Ready;
        if (announce)
        {
            Said = Announcement(response);
        }

        StateHasChanged();
    }

    /// <summary>Awaited, and ignored while a read runs, so a double press cannot start two.</summary>
    protected Task Retry() => Phase == WeatherFeedSectionPhase.Loading ? Task.CompletedTask : LoadAsync(announce: false);

    /// <summary>
    /// The calendar's Clear has nothing to clear here, and a date equal to the range's own end is MudDatePicker echoing a
    /// value set from code, not a pick.
    /// </summary>
    protected Task PickFrom(DateTime? value) =>
        value is { } picked && DateOnly.FromDateTime(picked) is var from && from != From ? Pick(from, To) : Task.CompletedTask;

    protected Task PickTo(DateTime? value) =>
        value is { } picked && DateOnly.FromDateTime(picked) is var to && to != To ? Pick(From, to) : Task.CompletedTask;

    /// <summary>
    /// A span over the cap is refused before any request: the inline error names the effective cap, is announced once,
    /// and the last content stays. A valid pick is remembered and read.
    /// </summary>
    private Task Pick(DateOnly from, DateOnly to)
    {
        if (to < from)
        {
            return Task.CompletedTask;
        }

        if (to.DayNumber - from.DayNumber + 1 > Cap)
        {
            RangeError = WeatherFeedText.RangeTooLong(Cap);
            Said = RangeError;
            StateHasChanged();
            return Task.CompletedTask;
        }

        RangeError = null;
        From = from;
        To = to;
        OnRangeChanged();
        PageState.QueueSave(StateKey, new WeatherFeedSavedRange { From = from, To = to });
        return LoadAsync(announce: true);
    }

    /// <summary>A hook for a section that resets its own view state on a new range.</summary>
    protected virtual void OnRangeChanged()
    {
    }

    /// <summary>Drops the remembered range (an empty entry reads as none).</summary>
    private void Forget() => PageState.QueueSave(StateKey, new WeatherFeedSavedRange());

    public void Dispose()
    {
        _disposed = true;
        _inFlight?.Cancel();
        _inFlight?.Dispose();
        GC.SuppressFinalize(this);
    }
}

/// <summary>The feed sections' page-state keys, shared with the page that clears them when a point is deleted.</summary>
public static class WeatherFeedSections
{
    public const string PointsPrefix = "weather-points-page";
    public const string LocationsPrefix = "locations-page";

    public static readonly IReadOnlyList<string> Kinds = ["alerts", "astronomy", "air-quality"];

    public static string StateKey(string prefix, string kind, Guid weatherPointId) => $"{prefix}-feeds-{kind}-{weatherPointId}";

    /// <summary>Drops every remembered feed range of a deleted point, on both pages.</summary>
    public static void Forget(IPageStateService pageState, Guid weatherPointId)
    {
        foreach (var prefix in new[] { PointsPrefix, LocationsPrefix })
        {
            foreach (var kind in Kinds)
            {
                pageState.QueueSave(StateKey(prefix, kind, weatherPointId), new WeatherFeedSavedRange());
            }
        }
    }
}
