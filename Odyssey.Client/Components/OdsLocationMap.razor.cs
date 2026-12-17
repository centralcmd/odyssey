using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Odyssey.Client.Pages.Journal;
using Odyssey.Client.Services;
using Odyssey.Client.Theme;
using Odyssey.Dtos.Journal;

namespace Odyssey.Client.Components;

/// <summary>Where the location map is (issue #371 §3). Only <see cref="Loading"/>, <see cref="Ready"/> and
/// <see cref="Degraded"/> show the frame; the rest replace it with the state box.</summary>
public enum OdsLocationMapState
{
    Loading,
    Ready,
    Degraded,
    TilesFailed,
    WebGlUnavailable,
    ConfigUnavailable,
    InvalidCoordinates,
}

public partial class OdsLocationMap
{
    /// <summary>Centre zoom on create (§3). The camera keeps the user's zoom on a later move.</summary>
    public const int StartZoom = 14;

    /// <summary>
    /// The top of MapLibre's documented zoom range (0–24), so a user can zoom as far as it supports. It is not the
    /// privacy bound (#370 §7.5): the browser never requests a tile finer than the SOURCE's
    /// maxzoom and over-zooms past it locally, so with OpenFreeMap (maxzoom 14) the tile host learns the
    /// same at 24 as at 16. Only an operator-configured source with finer tiles would change that.
    /// </summary>
    public const int MaxZoom = 24;

    internal const string ModulePath = "./js/location-map.js";

    [Inject] private IJSRuntime JS { get; set; } = default!;
    [Inject] private IMapStylesCache StylesCache { get; set; } = default!;
    [Inject] private IUserPreferenceService Preferences { get; set; } = default!;

    [Parameter, EditorRequired] public decimal Latitude { get; set; }

    [Parameter, EditorRequired] public decimal Longitude { get; set; }

    /// <summary>The location's name: always text — the pin's name, the popup heading and the map's label.</summary>
    [Parameter, EditorRequired] public string Name { get; set; } = string.Empty;

    /// <summary>A full sentence naming the location, for the page's polite announcer (§6.9).</summary>
    [Parameter] public EventCallback<string> OnStatus { get; set; }

    /// <summary>
    /// Secondary pins (issue #659): at most <see cref="MaxMarkers"/> are drawn, each with a usable position within
    /// <see cref="MarkerReachDegrees"/> of the main pin, de-duplicated by id. Compared by value, so a list rebuilt
    /// with the same content changes nothing.
    /// </summary>
    [Parameter] public IReadOnlyList<OdsMapMarker> Markers { get; set; } = [];

    /// <summary>The words for the secondary pins in the Re-centre label and the announcements.</summary>
    [Parameter] public OdsMapMarkerNoun MarkerNoun { get; set; } = OdsMapMarkerNoun.Pins;

    /// <summary>
    /// The basemap credit under the frame. Off where the section heading carries it instead, as an info icon
    /// (<see cref="OdsLocationMapCredit"/>, the weather point record).
    /// </summary>
    [Parameter] public bool Caption { get; set; } = true;

    /// <summary>The most secondary pins the map draws: one per weather measure group (temperature, precipitation, wind,
    /// cloud cover) when each has its own station.</summary>
    public const int MaxMarkers = 4;

    /// <summary>A marker further than this from the main pin, on either axis, drops the whole set: the view could
    /// not fit it without losing the main pin's street-level detail, so the map keeps today's view instead.</summary>
    public const decimal MarkerReachDegrees = 1m;

    private readonly string _uid = Guid.NewGuid().ToString("N")[..8];
    private readonly CancellationTokenSource _cts = new();
    private OdsLocationMapState _state = OdsLocationMapState.Loading;
    private MapStyles? _styles;
    private IJSObjectReference? _module;
    private int? _handle;
    private DotNetObjectReference<OdsLocationMap>? _selfRef;
    private ElementReference _host;
    private ElementReference _frame;
    private ElementReference _stateBox;
    private bool _dark;
    private bool _disposed;
    private bool _createPending;
    private int _generation;
    private int _styleGeneration;
    private string? _appliedStyleUrl;
    private (decimal Lat, decimal Lng, string Name) _shown;
    private IReadOnlyList<OdsMapMarker> _shownMarkers = [];
    private bool _announceReady;
    private FocusTarget _focusAfterRender;

    // Set by Try again or by a re-create that took focus from the map; it holds until the outcome, so
    // the ready surface or the failure's state box receives focus rather than <body> (§6.12).
    private bool _focusOutcome;

    private enum FocusTarget { None, Frame, StateBox, Surface }

    internal OdsLocationMapState State => _state;

    /// <summary>The style URL applied after the latest theme change completed; <see langword="null"/> before any.</summary>
    internal string? AppliedStyleUrl => _appliedStyleUrl;

    internal int Generation => _generation;

    /// <summary>The pan pad's centre button: the point alone, or the point and its secondary pins (#659 §3.1 step 4).</summary>
    internal string RecentreLabel => _shownMarkers.Count > 0 ? $"Re-centre on {MarkerNoun.Main} and {MarkerNoun.Other}" : "Re-centre on pin";

    private string DescriptionId => $"loc-map-{_uid}-desc";

    private string KeysId => $"loc-map-{_uid}-keys";

    private string RootStyle => $"--loc-accent: {LocationVisuals.Accent}";

    private bool ShowsFrame => _state is OdsLocationMapState.Loading or OdsLocationMapState.Ready or OdsLocationMapState.Degraded;

    private bool ShowsCaption => Caption && _state is OdsLocationMapState.Ready or OdsLocationMapState.Degraded;

    private bool CanRetry => _state is OdsLocationMapState.TilesFailed or OdsLocationMapState.ConfigUnavailable;

    private string StateText => _state switch
    {
        OdsLocationMapState.TilesFailed => $"The map for {Name} couldn't load. The tile service may be down.",
        OdsLocationMapState.WebGlUnavailable =>
            "This browser can't draw maps (WebGL is off or unavailable). This place's coordinates are listed in this record.",
        OdsLocationMapState.ConfigUnavailable => "The map couldn't load its settings.",
        _ => "This location has no usable coordinates.",
    };

    /// <summary>Mirrors the server's <c>[Range]</c> and CHECK constraints; never replaces them (§8).</summary>
    public static bool AreUsable(decimal latitude, decimal longitude) =>
        latitude is >= -90m and <= 90m && longitude is >= -180m and <= 180m;

    /// <summary>
    /// The markers the map draws (#659 §8): usable positions only, first of each id, at most <see cref="MaxMarkers"/>,
    /// and none at all when one is beyond <see cref="MarkerReachDegrees"/> of the main pin. Never throws.
    /// </summary>
    internal static IReadOnlyList<OdsMapMarker> ValidMarkers(IReadOnlyList<OdsMapMarker>? markers, decimal latitude, decimal longitude)
    {
        if (markers is null || !AreUsable(latitude, longitude))
        {
            return [];
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var valid = new List<OdsMapMarker>();
        foreach (var m in markers)
        {
            if (valid.Count >= MaxMarkers)
            {
                break;
            }

            if (m?.Id is null || !AreUsable(m.Latitude, m.Longitude) || !seen.Add(m.Id))
            {
                continue;
            }

            valid.Add(m);
        }

        return valid.Any(m => Math.Abs(m.Latitude - latitude) > MarkerReachDegrees || Math.Abs(m.Longitude - longitude) > MarkerReachDegrees)
            ? []
            : valid;
    }

    private string MarkerCount(int n) => n == 0 ? $"no {MarkerNoun.Other}" : $"{n} {(n == 1 ? MarkerNoun.One : MarkerNoun.Other)}";

    private static object MarkersForJs(IReadOnlyList<OdsMapMarker> markers) =>
        markers.Select(m => new
        {
            id = m.Id,
            lat = (double)m.Latitude,
            lng = (double)m.Longitude,
            pinName = m.PinName,
            heading = m.Heading,
            lines = m.Lines,
        }).ToArray();

    protected override void OnInitialized()
    {
        _dark = Preferences.Current.DarkModeEnabled;
        Preferences.DarkModeChanged += OnDarkModeChanged;
        _shown = (Latitude, Longitude, Name);
        _shownMarkers = ValidMarkers(Markers, Latitude, Longitude);
    }

    protected override async Task OnParametersSetAsync()
    {
        // The main pin first: setMarkers re-validates the markers against the map's CURRENT centre, so a point that
        // moved and changed its stations in one render must move before its new pins are sent (PR #660 review).
        await UpdateMainPinAsync();
        await SyncMarkersAsync();
    }

    private async Task UpdateMainPinAsync()
    {
        if ((Latitude, Longitude, Name) == _shown)
        {
            return;
        }

        var moved = Latitude != _shown.Lat || Longitude != _shown.Lng;
        _shown = (Latitude, Longitude, Name);

        if (!AreUsable(Latitude, Longitude))
        {
            await DisposeMapAsync();
            _state = OdsLocationMapState.InvalidCoordinates;
            return;
        }

        if (_state == OdsLocationMapState.InvalidCoordinates && moved)
        {
            _state = OdsLocationMapState.Loading;
            _ = CreateAsync();
            return;
        }

        if (_handle is { } handle && _module is not null)
        {
            await SafeInvokeAsync(() => _module.InvokeVoidAsync("update", handle, new
            {
                lat = (double)Latitude,
                lng = (double)Longitude,
                name = Name,
            }));
        }
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender)
        {
            await CreateAsync();
            return;
        }

        var target = _focusAfterRender;
        _focusAfterRender = FocusTarget.None;
        switch (target)
        {
            case FocusTarget.Frame when ShowsFrame:
                await SafeFocusAsync(_frame);
                break;
            case FocusTarget.StateBox when !ShowsFrame:
                await SafeFocusAsync(_stateBox);
                break;
            case FocusTarget.Surface when _handle is { } handle && _module is not null:
                await SafeInvokeAsync(() => _module.InvokeVoidAsync("focusSurface", handle));
                break;
        }
    }

    /// <summary>
    /// Brings the secondary pins up to date when the set differs BY VALUE (#659 §3.1 step 9): the pins are rebuilt,
    /// the view re-fits only when the set goes from empty to non-empty, and a change on a shown map is announced
    /// once with the pin count.
    /// </summary>
    private async Task SyncMarkersAsync()
    {
        var next = ValidMarkers(Markers, Latitude, Longitude);
        if (next.SequenceEqual(_shownMarkers))
        {
            return;
        }

        var refit = _shownMarkers.Count == 0 && next.Count > 0;
        _shownMarkers = next;
        if (_handle is not { } handle || _module is null)
        {
            // A create in flight is brought up to date when it returns.
            return;
        }

        await SafeInvokeAsync(() => _module.InvokeVoidAsync("setMarkers", handle, MarkersForJs(next), refit, RecentreLabel));
        if (_state is OdsLocationMapState.Ready or OdsLocationMapState.Degraded)
        {
            var noun = MarkerNoun.Other;
            await AnnounceAsync($"{char.ToUpperInvariant(noun[0])}{noun[1..]} on the map of {Name} changed: {MarkerCount(next.Count)} shown.");
        }
    }

    /// <summary>The create sequence (§4): import → isSupported → styles → create. Each await re-checks disposal.</summary>
    private async Task CreateAsync()
    {
        var generation = ++_generation;
        var token = _cts.Token;

        if (!AreUsable(Latitude, Longitude))
        {
            _state = OdsLocationMapState.InvalidCoordinates;
            StateHasChanged();
            return;
        }

        try
        {
            _module ??= await JS.InvokeAsync<IJSObjectReference>("import", token, ModulePath);
            if (IsStale(generation))
            {
                return;
            }

            if (!await _module.InvokeAsync<bool>("isSupported", token))
            {
                await FailAsync(generation, OdsLocationMapState.WebGlUnavailable);
                return;
            }

            _styles = await StylesCache.GetAsync(token);
            if (IsStale(generation))
            {
                return;
            }

            if (_styles is null)
            {
                await FailAsync(generation, OdsLocationMapState.ConfigUnavailable);
                return;
            }

            if (_state != OdsLocationMapState.Loading)
            {
                _state = OdsLocationMapState.Loading;
                StateHasChanged();
                await Task.Yield();
            }

            _selfRef ??= DotNetObjectReference.Create(this);
            var styleUrl = StyleUrlFor(_dark);
            var created = (Latitude, Longitude, Name);
            var createdMarkers = _shownMarkers;
            _createPending = true;
            int handle;
            try
            {
                // No token: a cancelled await would abandon a map JS still builds. A late handle is released
                // by the stale check below instead.
                handle = await _module.InvokeAsync<int>("create", _host, new
                {
                    lat = (double)created.Latitude,
                    lng = (double)created.Longitude,
                    zoom = StartZoom,
                    maxZoom = MaxZoom,
                    styleUrl,
                    name = created.Name,
                    describedBy = $"{DescriptionId} {KeysId}",
                    markers = MarkersForJs(createdMarkers),
                    recentreLabel = RecentreLabel,
                }, _selfRef, generation);
            }
            finally
            {
                _createPending = false;
            }

            // Disposal or a newer create won the race: this map is not wanted.
            if (IsStale(generation))
            {
                await ReleaseAsync(handle);
                if (_disposed)
                {
                    await ReleaseModuleAsync();
                }

                return;
            }

            // 0: MapLibre could not create a GPU context — the browser can't draw maps.
            if (handle == 0)
            {
                await FailAsync(generation, OdsLocationMapState.WebGlUnavailable);
                return;
            }

            _handle = handle;
            _appliedStyleUrl = styleUrl;

            // A move or rename that landed while create was in flight was skipped (no handle yet); the map
            // was built with the values it was handed, so bring it up to date now.
            if ((Latitude, Longitude, Name) != created)
            {
                await SafeInvokeAsync(() => _module.InvokeVoidAsync("update", handle, new
                {
                    lat = (double)Latitude,
                    lng = (double)Longitude,
                    name = Name,
                }));
            }

            if (!_shownMarkers.SequenceEqual(createdMarkers))
            {
                var current = _shownMarkers;
                await SafeInvokeAsync(() => _module.InvokeVoidAsync("setMarkers", handle, MarkersForJs(current), createdMarkers.Count == 0, RecentreLabel));
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or JSDisconnectedException or ObjectDisposedException)
        {
            // Disposed mid-sequence; nothing left to show.
        }
        catch (JSException)
        {
            // MapLibre or the module could not be loaded: the map can't draw, the same as a failed style.
            await FailAsync(generation, OdsLocationMapState.TilesFailed);
        }
    }

    private bool IsStale(int generation) => _disposed || generation != _generation;

    private string StyleUrlFor(bool dark) => dark ? _styles!.DarkStyleUrl : _styles!.LightStyleUrl;

    private async Task FailAsync(int generation, OdsLocationMapState state)
    {
        if (IsStale(generation))
        {
            return;
        }

        await DisposeMapAsync();
        _state = state;
        if (_focusOutcome)
        {
            _focusOutcome = false;
            _focusAfterRender = FocusTarget.StateBox;
        }

        StateHasChanged();
        await AnnounceAsync(state switch
        {
            OdsLocationMapState.WebGlUnavailable => $"Map of {Name} can't be shown in this browser.",
            OdsLocationMapState.ConfigUnavailable => $"Map of {Name} couldn't load its settings.",
            _ => $"Map of {Name} couldn't load.",
        });
    }

    /// <summary>Try again: disposes what exists and runs the create sequence afresh (§3), focus to the loading frame.</summary>
    private async Task RetryAsync()
    {
        await DisposeMapAsync();
        _announceReady = true;
        _focusOutcome = true;
        _state = OdsLocationMapState.Loading;
        _focusAfterRender = FocusTarget.Frame;
        StateHasChanged();
        await Task.Yield();
        await CreateAsync();
    }

    // ── Callbacks from location-map.js, each tagged with the generation it was created under (R2-F1) ──

    [JSInvokable]
    public async Task OnReady(int generation)
    {
        if (IsStale(generation) || _state != OdsLocationMapState.Loading)
        {
            return;
        }

        _state = OdsLocationMapState.Ready;
        var announce = _announceReady;
        _announceReady = false;
        if (_focusOutcome)
        {
            _focusOutcome = false;
            _focusAfterRender = FocusTarget.Surface;
        }

        StateHasChanged();
        if (announce)
        {
            await AnnounceAsync(_shownMarkers.Count > 0
                ? $"Map of {Name} loaded, with {MarkerCount(_shownMarkers.Count)}."
                : $"Map of {Name} loaded.");
        }
    }

    [JSInvokable]
    public Task OnFailed(int generation, string kind) => FailAsync(generation, OdsLocationMapState.TilesFailed);

    [JSInvokable]
    public async Task OnDegraded(int generation)
    {
        if (IsStale(generation) || _state != OdsLocationMapState.Ready)
        {
            return;
        }

        _state = OdsLocationMapState.Degraded;
        StateHasChanged();
        await AnnounceAsync($"Map of {Name}: some tiles didn't load.");
    }

    /// <summary>30 s with no tile error ends the episode. Not announced (R2-F4, R2-X4).</summary>
    [JSInvokable]
    public Task OnRecovered(int generation)
    {
        if (!IsStale(generation) && _state == OdsLocationMapState.Degraded)
        {
            _state = OdsLocationMapState.Ready;
            StateHasChanged();
        }

        return Task.CompletedTask;
    }

    /// <summary>The WebGL context was lost and not restored within 3 s.</summary>
    [JSInvokable]
    public Task OnContextLost(int generation) => FailAsync(generation, OdsLocationMapState.WebGlUnavailable);

    /// <summary>Restored within the window: the map is recreated silently (F4).</summary>
    [JSInvokable]
    public async Task OnContextRestored(int generation)
    {
        if (IsStale(generation))
        {
            return;
        }

        // The canvas is about to be replaced: if it (or the pin, a control) held focus, keep it in the
        // map — the frame while loading, then the new surface — rather than letting it fall to <body>.
        var hadFocus = false;
        if (_handle is { } handle && _module is not null)
        {
            try
            {
                hadFocus = await _module.InvokeAsync<bool>("hasFocus", handle);
            }
            catch (Exception ex) when (ex is JSException or JSDisconnectedException or OperationCanceledException)
            {
            }
        }

        await DisposeMapAsync();
        _state = OdsLocationMapState.Loading;
        if (hadFocus)
        {
            _focusOutcome = true;
            _focusAfterRender = FocusTarget.Frame;
        }

        StateHasChanged();
        await Task.Yield();
        await CreateAsync();
    }

    // ── Theme (§4): the latest toggle wins ───────────────────────────────────────────────────────────

    private void OnDarkModeChanged(bool dark) => _ = InvokeAsync(() => ApplyThemeAsync(dark));

    internal async Task ApplyThemeAsync(bool dark)
    {
        _dark = dark;
        var generation = ++_styleGeneration;
        if (_disposed || _handle is not { } handle || _module is null || _styles is null)
        {
            return;
        }

        var url = StyleUrlFor(dark);
        await SafeInvokeAsync(() => _module.InvokeVoidAsync("setStyle", handle, url));

        // A completion from a superseded toggle changes nothing.
        if (generation == _styleGeneration && !_disposed)
        {
            _appliedStyleUrl = url;
        }
    }

    // ── Plumbing ─────────────────────────────────────────────────────────────────────────────────────

    private async Task AnnounceAsync(string sentence)
    {
        if (!_disposed && OnStatus.HasDelegate)
        {
            await OnStatus.InvokeAsync(sentence);
        }
    }

    private async Task DisposeMapAsync()
    {
        var handle = _handle;
        _handle = null;
        await ReleaseAsync(handle);
    }

    private async Task ReleaseAsync(int? handle)
    {
        if (handle is { } h && _module is not null)
        {
            await SafeInvokeAsync(() => _module.InvokeVoidAsync("dispose", h));
        }
    }

    private async Task ReleaseModuleAsync()
    {
        var module = _module;
        _module = null;
        if (module is not null)
        {
            await SafeInvokeAsync(() => module.DisposeAsync());
        }

        _selfRef?.Dispose();
        _selfRef = null;
    }

    private static async Task SafeFocusAsync(ElementReference element)
    {
        try
        {
            await element.FocusAsync();
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or InvalidOperationException)
        {
            // The element left the DOM before focus landed.
        }
    }

    private static async Task SafeInvokeAsync(Func<ValueTask> call)
    {
        try
        {
            await call();
        }
        catch (Exception ex) when (ex is JSDisconnectedException or OperationCanceledException or ObjectDisposedException or JSException)
        {
            // Disposal and teardown races are expected here and are not app errors.
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _cts.Cancel();
        Preferences.DarkModeChanged -= OnDarkModeChanged;
        await DisposeMapAsync();

        // A create still in flight owns the module until it returns: it disposes its own late handle and
        // then the module (CreateAsync's stale branch), so `dispose` still runs exactly once.
        if (!_createPending)
        {
            await ReleaseModuleAsync();
        }

        _cts.Dispose();
        GC.SuppressFinalize(this);
    }
}
