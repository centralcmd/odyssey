using System.Net;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Odyssey.ApiClient.Resources;
using Odyssey.Dtos.Weather;

namespace Odyssey.Client.Pages.Weather;

public partial class WeatherPointNearbySection : IAsyncDisposable
{
    [Inject] private IWeatherApiClient Weather { get; set; } = default!;

    [Inject] private IJSRuntime JS { get; set; } = default!;


    [Parameter, EditorRequired] public Guid WeatherPointId { get; set; }

    [Parameter] public string PointName { get; set; } = "";

    /// <summary>
    /// Bumped by the page after a successful write to this point (a move, a switch, a create): the section reloads
    /// once, silently — the write's own announcement is the only message (§3.6). A failed reload still alerts.
    /// </summary>
    [Parameter] public int ReloadToken { get; set; }

    /// <summary>The page's polite region: one message per expand (§6).</summary>
    [Parameter] public EventCallback<string> OnAnnounce { get; set; }

    /// <summary>A 403 from the point endpoint — the page hands it to the claims refresher.</summary>
    [Parameter] public EventCallback<HttpStatusCode> OnStatus { get; set; }

    internal enum Phase { Loading, Ready, Error, RateLimited, Forbidden }

    private Phase _phase = Phase.Loading;
    private WeatherPointNearbyLocations _nearby = new();
    private Guid _loadedFor;
    private int _loadedToken;
    private CancellationTokenSource? _coolDown;
    private IJSObjectReference? _module;

    /// <summary>Only the newest read may land: a second reload token can overtake the first (out-of-order guard).</summary>
    private int _request;

    /// <summary>The section label: where focus goes when Try again is pressed, since the button leaves the DOM.</summary>
    internal string HeadingId => $"wx-nearby-{WeatherPointId:N}";

    protected override async Task OnParametersSetAsync()
    {
        if (_loadedFor != WeatherPointId)
        {
            _loadedFor = WeatherPointId;
            _loadedToken = ReloadToken;
            await LoadAsync(silent: false);
        }
        else if (_loadedToken != ReloadToken)
        {
            _loadedToken = ReloadToken;
            await LoadAsync(silent: true);
        }
    }

    /// <summary><i>12 places</i>.</summary>
    internal static string Count(int count) => $"{count} {(count == 1 ? "place" : "places")}";

    /// <summary>
    /// The tile's overline: <i>Forecast</i>, <i>History</i> or <i>Forecast and history</i>, the kinds in words, never
    /// colour — short, so it stays on one line.
    /// </summary>
    internal static string Tag(WeatherPointNearbyLocation place) =>
        place.ServesForecast && place.ServesHistory ? "Forecast and history" : place.ServesForecast ? "Forecast" : "History";

    /// <summary>The tile's caption: <i>3 km away</i>, plus <i>· archived</i> in words for an archived place.</summary>
    internal static string Caption(WeatherPointNearbyLocation place) =>
        $"{WeatherVisuals.Km(place.DistanceKm)} away{(place.Archived ? " · archived" : "")}";

    internal static string EmptyText(WeatherPointNearbyLocations nearby) =>
        $"No place is within {nearby.MaxDistanceKm} km of this point.";

    /// <summary>The one polite message of an expand: <i>12 nearby places, showing the nearest 200</i>, or the empty line.</summary>
    internal static string Announcement(WeatherPointNearbyLocations nearby) =>
        nearby.Items.Count == 0
            ? EmptyText(nearby)
            : $"{nearby.Items.Count} nearby {(nearby.Items.Count == 1 ? "place" : "places")}{(nearby.Truncated ? $", showing the nearest {nearby.Limit}" : "")}";

    private async Task RetryAsync()
    {
        if (_coolDown is not null)
        {
            return;
        }

        // The button is about to leave the DOM (WCAG 2.4.3): put focus on the section label first, never on body.
        try
        {
            _module ??= await JS.InvokeAsync<IJSObjectReference>("import", "./js/weather-hours.js");
            await _module.InvokeVoidAsync("focusById", HeadingId);
        }
        catch (Exception)
        {
            // Best-effort, as CalendarEventWeatherSection.RetryAsync: the result still renders.
        }

        await LoadAsync(silent: false);
    }

    /// <summary>
    /// A silent reload (after a write to the point) keeps the current list on screen until the answer lands, so
    /// nothing jumps; a first load or a retry shows the skeleton.
    /// </summary>
    private async Task LoadAsync(bool silent)
    {
        var request = ++_request;
        if (!silent || _phase != Phase.Ready)
        {
            _phase = Phase.Loading;
            StateHasChanged();
        }

        var result = await Weather.NearbyLocationsAsync(WeatherPointId);
        if (request != _request)
        {
            return;
        }

        await OnStatus.InvokeAsync(result.Status);
        if (result.Status == HttpStatusCode.Forbidden)
        {
            _phase = Phase.Forbidden;
            return;
        }

        if (result.Status == HttpStatusCode.TooManyRequests)
        {
            _phase = Phase.RateLimited;
            StartCoolDown();
            return;
        }

        if (!result.IsSuccess || result.Value is null)
        {
            _phase = Phase.Error;
            return;
        }

        _nearby = result.Value;
        _phase = Phase.Ready;
        if (!silent)
        {
            await OnAnnounce.InvokeAsync(Announcement(_nearby));
        }
    }

    private void StartCoolDown()
    {
        StopCoolDown();
        var coolDown = new CancellationTokenSource();
        _coolDown = coolDown;
        _ = EndCoolDownAsync(coolDown);
    }

    private async Task EndCoolDownAsync(CancellationTokenSource coolDown)
    {
        try
        {
            await Task.Delay(WeatherRetry.CoolDown, coolDown.Token);
        }
        catch (TaskCanceledException)
        {
            return;
        }

        if (ReferenceEquals(_coolDown, coolDown))
        {
            _coolDown = null;
            coolDown.Dispose();
            await OnAnnounce.InvokeAsync("You can try again now.");
            await InvokeAsync(StateHasChanged);
        }
    }

    private void StopCoolDown()
    {
        var coolDown = _coolDown;
        _coolDown = null;
        if (coolDown is null)
        {
            return;
        }

        coolDown.Cancel();
        coolDown.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        StopCoolDown();
        if (_module is not null)
        {
            try
            {
                await _module.DisposeAsync();
            }
            catch (JSDisconnectedException)
            {
                // The circuit is gone; nothing to release.
            }
        }
    }
}
