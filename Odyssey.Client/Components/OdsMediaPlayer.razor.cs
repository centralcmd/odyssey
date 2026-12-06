using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;

namespace Odyssey.Client.Components;

/// <summary>The shared media player view (design system <c>MediaPlayer</c>): a strip or a card over one playback session.</summary>
public partial class OdsMediaPlayer
{
    /// <summary>The module that binds the seek keys and measures the line.</summary>
    public const string ModulePath = "./js/media-player.js";

    [Inject] private IJSRuntime JS { get; set; } = default!;

    [Parameter] public OdsMediaPlayerLayout Layout { get; set; } = OdsMediaPlayerLayout.Strip;

    /// <summary>The strip's density; the card ignores it.</summary>
    [Parameter] public OdsMediaPlayerDensity Density { get; set; } = OdsMediaPlayerDensity.Comfortable;

    /// <summary>What is playing; part of every accessible name.</summary>
    [Parameter, EditorRequired] public string Title { get; set; } = string.Empty;

    /// <summary>The card's second line: the show, the album, the file name.</summary>
    [Parameter] public string? Subtitle { get; set; }

    /// <summary>
    /// The card: details after the subtitle, each after a " · ", in the app's language (no <see cref="Lang"/>) — a
    /// podcast episode's "S1E23" and "1 Dec 2026". Null entries are skipped; shown only with a <see cref="Subtitle"/>.
    /// </summary>
    [Parameter] public IReadOnlyList<OdsMediaDetail?>? SubtitleDetails { get; set; }

    /// <summary>The media's language: set on the title, subtitle and chapter titles, never on the player's own labels.</summary>
    [Parameter] public string? Lang { get; set; }

    /// <summary>The card's artwork, resolved by the page to an image the app serves. None ⇒ <see cref="ArtworkIcon"/>.</summary>
    [Parameter] public OdsMediaArtwork? Artwork { get; set; }

    [Parameter] public string ArtworkIcon { get; set; } = "graphic_eq";

    [Parameter] public OdsMediaPlayerState State { get; set; } = OdsMediaPlayerState.Paused;

    /// <summary>Where playback is, in seconds. The slider's value text does not follow these ticks.</summary>
    [Parameter] public double CurrentSeconds { get; set; }

    /// <summary>The length once known; unknown ⇒ "--:--" and an aria-disabled slider.</summary>
    [Parameter] public double? DurationSeconds { get; set; }

    /// <summary>How far the media is buffered, drawn under the fill.</summary>
    [Parameter] public double? BufferedSeconds { get; set; }

    /// <summary>Two or more chapters split the line and add the chapters button.</summary>
    [Parameter] public IReadOnlyList<OdsMediaChapter>? Chapters { get; set; }

    /// <summary>0–100.</summary>
    [Parameter] public int Volume { get; set; } = 100;

    [Parameter] public bool Muted { get; set; }

    /// <summary>The status line; on the card it replaces the current chapter line.</summary>
    [Parameter] public OdsMediaPlayerStatus? Status { get; set; }

    [Parameter] public OdsMediaPlayerError? Error { get; set; }

    /// <summary>The ⋯ menu (Save to device, Download to server, later Playback speed). None ⇒ no ⋯ button.</summary>
    [Parameter] public IReadOnlyList<OdsMenuItem>? Actions { get; set; }

    /// <summary>Takes the play toggle's place (card and comfortable strip): "Download to server" before there is audio.</summary>
    [Parameter] public OdsMediaPlayerPrimaryAction? PrimaryAction { get; set; }

    /// <summary>Overrides the Play name: "Resume from 12:34".</summary>
    [Parameter] public string? PlayLabel { get; set; }

    [Parameter] public bool Disabled { get; set; }

    /// <summary>The volume button (card, comfortable strip). False while nothing is loaded: the level belongs to a session.</summary>
    [Parameter] public bool ShowVolume { get; set; } = true;

    [Parameter] public EventCallback OnToggle { get; set; }

    /// <summary>A committed seek in whole seconds: a key press, the end of a drag, or a chapter when OnChapter is not set.</summary>
    [Parameter] public EventCallback<int> OnSeek { get; set; }

    /// <summary>A chapter picked from the menu: its index in <see cref="Chapters"/>.</summary>
    [Parameter] public EventCallback<int> OnChapter { get; set; }

    [Parameter] public EventCallback<int> OnVolume { get; set; }

    [Parameter] public EventCallback OnMute { get; set; }

    [Parameter] public EventCallback OnRetry { get; set; }

    /// <summary>The ids the page moves focus to.</summary>
    [Parameter] public string? ToggleId { get; set; }

    [Parameter] public string? RetryId { get; set; }

    /// <summary>The ⋯ menu's root (OdsMenu <c>TriggerId</c>): where focus returns when an action's dialog closes.</summary>
    [Parameter] public string? ActionsId { get; set; }

    [Parameter] public string? AlertId { get; set; }

    [Parameter] public string? Class { get; set; }

    private readonly string _uid = Guid.NewGuid().ToString("N")[..8];
    private ElementReference _seek;
    private ElementReference _line;
    private IJSObjectReference? _module;
    private DotNetObjectReference<OdsMediaPlayer>? _self;
    private (OdsMediaPlayerLayout, OdsMediaPlayerDensity)? _observed;
    private ElementReference _boundSeek;
    private bool _seekBound;
    private bool _skipRender;
    private double _lineWidth;
    private double? _scrub;
    private (double At, double Fraction)? _hover;
    private string _valueText = string.Empty;
    private OdsMediaPlayerState? _lastState;
    private bool _lastKnown;
    private int _lastTotal;
    private int _lastChapterCount;
    private IReadOnlyList<OdsMediaChapterSpan> _chs = [];

    private string Name => string.IsNullOrWhiteSpace(Title) ? "(untitled)" : Title;

    private string SeekId => $"mplayer-seek-{_uid}";

    private IReadOnlyList<OdsMediaChapterSpan> Chs => _chs;

    private bool Known => OdsMediaPlayback.LengthKnown(DurationSeconds);

    private int Total => Known ? (int)Math.Floor(DurationSeconds!.Value) : 0;

    private double Current => Math.Max(0, Math.Min(Known ? Total : double.MaxValue, double.IsFinite(CurrentSeconds) ? CurrentSeconds : 0));

    private int Shown => _scrub is { } s ? (int)s : (int)Math.Floor(Current);

    private bool Busy => State == OdsMediaPlayerState.Loading;

    /// <summary>A loading or aria-disabled primary action: announced unavailable, focus kept, clicks swallowed.</summary>
    private static bool PrimaryUnavailable(OdsMediaPlayerPrimaryAction action) => action.AriaDisabled || action.Loading;

    private bool PlayingNow => State is OdsMediaPlayerState.Playing or OdsMediaPlayerState.Buffering;

    private bool Blocked => Busy || Disabled || Error is { Blocked: true };

    private bool TimelineOff => !Known || Disabled;

    private string ToggleName => PlayingNow
        ? $"Pause, {Name}"
        : !string.IsNullOrWhiteSpace(PlayLabel) ? $"{PlayLabel}, {Name}" : $"Play, {Name}";

    private OdsMediaChapterSpan? CurrentChapter => OdsMediaPlayback.ChapterAt(Chs, Shown);

    private OdsMediaChapterSpan? HoverChapter => _hover is { } h ? OdsMediaPlayback.ChapterAt(Chs, h.At) : null;

    private bool Segmented => OdsMediaPlayback.Segmented(Chs, DurationSeconds, _lineWidth);

    private double FillPercent => Known && Total > 0 ? Math.Clamp(Shown * 100.0 / Total, 0, 100) : 0;

    private bool BufferedPercentKnown => Known && BufferedSeconds is { } b && double.IsFinite(b) && b > 0;

    private string RootClass(string variant) => string.IsNullOrWhiteSpace(Class) ? $"odc-mplayer {variant}" : $"odc-mplayer {variant} {Class.Trim()}";

    protected override void OnParametersSet()
    {
        _chs = OdsMediaPlayback.Chapters(Chapters, DurationSeconds);
        if (!Known)
        {
            _hover = null;
        }

        // The value text follows a seek, a pause, a newly known length and a new chapter list — never a playback tick.
        if (_lastState is null || (_lastState != State && !PlayingNow) || Known != _lastKnown || Total != _lastTotal || _chs.Count != _lastChapterCount)
        {
            RefreshValueText(null);
        }

        _lastState = State;
        _lastKnown = Known;
        _lastTotal = Total;
        _lastChapterCount = _chs.Count;
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        try
        {
            if (firstRender)
            {
                _module = await JS.InvokeAsync<IJSObjectReference>("import", ModulePath);
                _self = DotNetObjectReference.Create(this);
            }

            if (_module is null)
            {
                return;
            }

            // The minimal row draws no seekable line; a layout or density change swaps the line element.
            var hasLine = !(Layout == OdsMediaPlayerLayout.Strip && Density == OdsMediaPlayerDensity.Minimal);
            var key = (Layout, Density);
            if (_observed != key)
            {
                // The old line and range are already gone from the DOM, so the observer is released by key (an
                // ElementReference to a removed element reaches JS as null); the old range's key listener goes with it.
                if (_observed is not null)
                {
                    await _module.InvokeVoidAsync("unobserveWidth", _uid);
                    _seekBound = false;
                }

                _observed = key;
                _lineWidth = 0;
                if (hasLine)
                {
                    await _module.InvokeVoidAsync("observeWidth", _uid, _line, _self);
                }
            }

            if (hasLine && !_seekBound)
            {
                _seekBound = true;
                _boundSeek = _seek;
                await _module.InvokeVoidAsync("bindSeek", _seek, OdsMediaPlayback.SeekStepSeconds, OdsMediaPlayback.SeekPageSeconds);
            }
        }
        catch (JSException)
        {
            // Without the module the native range keys (1 s steps) still work, and the line stays continuous.
        }
        catch (JSDisconnectedException)
        {
        }
    }

    /// <summary>The line's measured width, from media-player.js.</summary>
    [JSInvokable]
    public Task OnLineWidth(double width)
    {
        if (Math.Abs(width - _lineWidth) < 0.5)
        {
            return Task.CompletedTask;
        }

        _lineWidth = width;
        return InvokeAsync(StateHasChanged);
    }

    private void RefreshValueText(int? at)
    {
        var v = at ?? Shown;
        _valueText = OdsMediaPlayback.ValueText(v, Known ? Total : null, OdsMediaPlayback.ChapterAt(_chs, v), _chs.Count);
    }

    private void OnSeekFocus() => RefreshValueText(Shown);

    private void OnScrub(ChangeEventArgs e)
    {
        if (!TimelineOff && TryParse(e.Value, out var v))
        {
            _scrub = v;
        }
    }

    private async Task OnSeekCommitAsync(ChangeEventArgs e)
    {
        _scrub = null;
        if (TimelineOff || !TryParse(e.Value, out var v))
        {
            return;
        }

        var to = Math.Clamp(v, 0, Total);
        RefreshValueText(to);
        await OnSeek.InvokeAsync(to);
    }

    // The pointer is over the transparent range that covers the line, so OffsetX is measured from the line's edge.
    // Re-render only when the hovered whole second changes: a pointer move within the same second would redraw the
    // whole player (its menus included) for nothing.
    private void OnLinePointerMove(PointerEventArgs e)
    {
        if (!Known || _lineWidth <= 0)
        {
            _skipRender = true;
            return;
        }

        var f = Math.Clamp(e.OffsetX / _lineWidth, 0, 1);
        var at = Math.Floor(f * Total);
        if (_hover is { } h && h.At == at)
        {
            _skipRender = true;
            return;
        }

        _hover = (at, f);
    }

    private void OnLinePointerLeave()
    {
        _skipRender = _hover is null;
        _hover = null;
    }

    protected override bool ShouldRender()
    {
        if (_skipRender)
        {
            _skipRender = false;
            return false;
        }

        return true;
    }

    private async Task PickChapterAsync(OdsMediaChapterSpan chapter)
    {
        var start = (int)Math.Floor(chapter.Start);
        RefreshValueText(start);
        if (OnChapter.HasDelegate)
        {
            await OnChapter.InvokeAsync(chapter.Index);
        }
        else
        {
            await OnSeek.InvokeAsync(start);
        }
    }

    private Task ToggleAsync() => Blocked ? Task.CompletedTask : OnToggle.InvokeAsync();

    private static double SegmentPercent(double value, double start, double width) =>
        width > 0 ? Math.Clamp((value - start) / width * 100, 0, 100) : 0;

    private static string Pct(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    private static bool TryParse(object? value, out int result)
    {
        result = 0;
        if (value is null || !double.TryParse(value.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) || !double.IsFinite(d))
        {
            return false;
        }

        result = (int)Math.Round(d);
        return true;
    }

    private static async Task TryJsAsync(Func<ValueTask> call)
    {
        try
        {
            await call();
        }
        catch (JSDisconnectedException)
        {
        }
        catch (JSException)
        {
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_module is { } module)
        {
            // Each call on its own: a failed unobserve or unbind must not skip the module's disposal.
            if (_observed is not null)
            {
                await TryJsAsync(() => module.InvokeVoidAsync("unobserveWidth", _uid));
            }

            if (_seekBound)
            {
                await TryJsAsync(() => module.InvokeVoidAsync("unbindSeek", _boundSeek));
            }

            await TryJsAsync(() => module.DisposeAsync());
        }

        _self?.Dispose();
        GC.SuppressFinalize(this);
    }
}
