using System.Globalization;
using Microsoft.AspNetCore.Components;
using Odyssey.Client.Components;
using Odyssey.Dtos.Internet;

namespace Odyssey.Client.Pages.Internet;

/// <summary>An audio action on one episode (issue #559 §3.2.5).</summary>
public enum PodcastAudioAction { Download, Cancel, Save, Remove, Retry, Clear, Play }

public partial class PodcastAudioActions
{
    [Parameter, EditorRequired] public PodcastEpisodeSummary Episode { get; set; } = default!;

    /// <summary><c>podcast-audio.create</c>: Download to server and Try again.</summary>
    [Parameter] public bool CanRequest { get; set; }

    /// <summary><c>podcast-audio.delete</c>: Cancel, Clear and Remove from server.</summary>
    [Parameter] public bool CanDelete { get; set; }

    /// <summary>The action whose request is in flight on this episode, if any.</summary>
    [Parameter] public PodcastAudioAction? Pending { get; set; }

    /// <summary>Three polls in a row failed: the in-flight line shows.</summary>
    [Parameter] public bool PollTrouble { get; set; }

    /// <summary>The page stopped checking a waiting download after 30 minutes.</summary>
    [Parameter] public bool WaitStopped { get; set; }

    /// <summary>The reader's "now", from the page's clock, to tell whether the cooldown still runs.</summary>
    [Parameter] public DateTimeOffset Now { get; set; }

    /// <summary>The reader's time zone, for the "Available again at" clock time.</summary>
    [Parameter] public TimeZoneInfo TimeZone { get; set; } = TimeZoneInfo.Local;

    [Parameter] public EventCallback<PodcastAudioAction> OnAction { get; set; }

    [Parameter] public EventCallback OnCheckAgain { get; set; }

    /// <summary>The page's playback session; the card draws it while it holds this episode (#594).</summary>
    [Parameter] public PodcastPlaybackSession? Session { get; set; }

    /// <summary>This browser cannot play the episode's audio type: the card is disabled and an info error says so.</summary>
    [Parameter] public bool Unsupported { get; set; }

    /// <summary>The podcast's language, for the player's title.</summary>
    [Parameter] public string? Lang { get; set; }

    /// <summary>The player card's artwork: the episode card's mark (<see cref="NewsFeedMarks.ForEpisode"/>), never a feed URL.</summary>
    [Parameter] public OdsMediaArtwork? Artwork { get; set; }

    /// <summary>The episode's chapters once its detail is loaded; they split the player's line and fill its chapters menu.</summary>
    [Parameter] public IReadOnlyList<PodcastEpisodeChapterItem>? Chapters { get; set; }

    /// <summary>Playback from a position: a seek or chapter pick on the idle card starts the session there (#594).</summary>
    [Parameter] public EventCallback<int> OnPlayFrom { get; set; }

    /// <summary>The card's info error naming an unsupported format.</summary>
    public static string UnsupportedId(Guid episodeId) => $"pod-unsupported-{episodeId}";

    /// <summary>The card's status line (without a session): focus lands here when the audio went away mid-listen.</summary>
    public static string StatusId(Guid episodeId) => $"pod-status-{episodeId}";

    public static string PlayerToggleId(Guid episodeId) => $"pod-player-toggle-{episodeId}";

    public static string PlayerRetryId(Guid episodeId) => $"pod-player-retry-{episodeId}";

    public static string PlayerAlertId(Guid episodeId) => $"pod-player-alert-{episodeId}";

    /// <summary>The card's ⋯ button: Cancel download, Clear, Save to device and Remove from server as the state allows.</summary>
    public static string PlayerActionsId(Guid episodeId) => $"pod-player-actions-{episodeId}";

    /// <summary>
    /// The id of the button in play's place — <see cref="PodcastAudioAction.Download"/> or
    /// <see cref="PodcastAudioAction.Retry"/>: the page moves focus to it after Cancel, Clear and Remove.
    /// </summary>
    public static string ActionId(PodcastAudioAction action, Guid episodeId) =>
        $"pod-{action.ToString().ToLowerInvariant()}-{episodeId}";

    private bool Stored => Episode.Audio.State == PodcastAudioState.Stored;

    /// <summary>The session holds this episode, whatever its audio state now (a removal shows its error here).</summary>
    private bool SessionHere => Session?.Is(Episode.Id) == true;

    /// <summary>The session, while it holds this episode and its audio is still on the server: the card draws it.</summary>
    private PodcastPlaybackSession? PlayerSession => SessionHere && Stored ? Session : null;

    private bool NoPlay => Stored && Unsupported;

    private string Title => PodcastEpisodeCard.TitleOf(Episode);

    private string CooldownId => $"pod-cd-{Episode.Id}";

    /// <summary>When the cooldown ends, while it still runs.</summary>
    private DateTime? CooldownUntil =>
        Episode.Audio.RequestAvailableAtUtc is { } at && new DateTimeOffset(DateTime.SpecifyKind(at, DateTimeKind.Utc)) > Now ? at : null;

    private bool ShowsCooldown =>
        CanRequest && Episode.Audio.State is PodcastAudioState.None or PodcastAudioState.Failed;

    /// <summary>The card's subtitle line after the podcast: "S1E23 · 1 Dec 2026", each part omitted when unknown.</summary>
    private OdsMediaDetail?[] SubtitleDetails =>
    [
        PodcastFormat.SeasonEpisodeShort(Episode.SeasonNumber, Episode.EpisodeNumber) is { } se ? new OdsMediaDetail(se.Visible, se.Spoken) : null,
        Episode.PublishedAtUtc is { } published
            ? new OdsMediaDetail(PodcastFormat.Date(published, TimeZone), DateTime: DateTime.SpecifyKind(published, DateTimeKind.Utc).ToString("O", CultureInfo.InvariantCulture))
            : null,
    ];

    private string CooldownText => CooldownUntil is { } at ? PodcastFormat.LocalTime(at, TimeZone) : string.Empty;

    private string StatusText => Stored
        ? PodcastFormat.StoredLine(Episode.Audio) + (Episode.Audio.RequestedBy == PodcastAudioRequestedBy.Auto ? " Downloaded automatically." : string.Empty)
        : OdsPodcastAudioState.StatusLine(Episode.Audio);

    private string PlayLabelText => OdsPodcastPlayback.PlayActionLabel(Episode.PlaybackPositionSeconds, Episode.DurationSeconds);

    private OdsMediaPlayerState CardState => PlayerSession is { } s ? PlayerState(s.State) : OdsMediaPlayerState.Paused;

    private double CardSeconds => PlayerSession?.CurrentSeconds
        ?? (Stored ? OdsPodcastPlayback.ResumeAt(Episode.PlaybackPositionSeconds, Episode.DurationSeconds) : 0);

    private double? CardDuration => PlayerSession is { } s ? s.DurationSeconds : Episode.DurationSeconds;

    /// <summary>Nothing to play: every state but Stored, and a Stored type this browser cannot play.</summary>
    private bool CardDisabled => !Stored || NoPlay;

    /// <summary>The session's line while it draws here; otherwise the audio state's, a focus target.</summary>
    private OdsMediaPlayerStatus? CardStatus => PlayerSession is { } s
        ? PlayerStatus(s)
        : new OdsMediaPlayerStatus(
            StatusText,
            Info: OdsPodcastAudioState.InFlight(Episode.Audio.State),
            Busy: Episode.Audio.State == PodcastAudioState.Downloading || Pending is PodcastAudioAction.Cancel or PodcastAudioAction.Clear,
            Id: StatusId(Episode.Id));

    private OdsMediaPlayerError? CardError => SessionHere && Session!.Error is { } error
        ? PlayerError(error, PodcastFormat.Type(Episode.Audio.ContentType))
        : NoPlay ? PlayerError(OdsPodcastPlayerError.Unsupported, PodcastFormat.Type(Episode.Audio.ContentType)) : null;

    /// <summary>Download to server (None) or Try again (Failed) in play's place, for a <c>podcast-audio.create</c> holder.</summary>
    private OdsMediaPlayerPrimaryAction? CardPrimary
    {
        get
        {
            PodcastAudioAction? kind = Episode.Audio.State switch
            {
                PodcastAudioState.None => PodcastAudioAction.Download,
                PodcastAudioState.Failed => PodcastAudioAction.Retry,
                _ => null,
            };
            if (kind is not { } action || !CanRequest)
            {
                return null;
            }

            var cooled = CooldownUntil is not null;
            var download = action == PodcastAudioAction.Download;
            return new OdsMediaPlayerPrimaryAction(
                download ? "Download to server" : "Try again",
                download ? "cloud_download" : "refresh",
                EventCallback.Factory.Create(this, () => RequestAsync(action)),
                Id: ActionId(action, Episode.Id),
                Loading: Pending == action,
                AriaDisabled: cooled || (Pending is { } pending && pending != action),
                DescribedBy: cooled ? CooldownId : null);
        }
    }

    /// <summary>The card's ⋯: the state's other actions. Requests are ignored while another is pending; Save never is.</summary>
    private IReadOnlyList<OdsMenuItem> CardActions
    {
        get
        {
            var items = new List<OdsMenuItem>();
            switch (Episode.Audio.State)
            {
                case PodcastAudioState.Queued or PodcastAudioState.Deferred when CanDelete:
                    items.Add(Item("Cancel download", "close", PodcastAudioAction.Cancel));
                    break;
                case PodcastAudioState.Stored:
                    items.Add(new() { Label = "Save to device", Icon = "download", OnClick = EventCallback.Factory.Create(this, () => OnAction.InvokeAsync(PodcastAudioAction.Save)) });
                    if (CanDelete)
                    {
                        items.Add(Item("Remove from server", "delete", PodcastAudioAction.Remove, danger: true));
                    }

                    break;
                case PodcastAudioState.Failed when CanDelete:
                    items.Add(Item("Clear", "close", PodcastAudioAction.Clear));
                    break;
            }

            return items;
        }
    }

    private OdsMenuItem Item(string label, string icon, PodcastAudioAction action, bool danger = false) =>
        new() { Label = label, Icon = icon, Danger = danger, OnClick = EventCallback.Factory.Create(this, () => RequestAsync(action)) };

    private Task RequestAsync(PodcastAudioAction action) =>
        Pending is not null || (action is PodcastAudioAction.Download or PodcastAudioAction.Retry && CooldownUntil is not null)
            ? Task.CompletedTask
            : OnAction.InvokeAsync(action);

    private IReadOnlyList<OdsMediaChapter>? PlayerChapters =>
        Chapters is { Count: > 0 } list ? [.. list.Select(c => new OdsMediaChapter(c.StartMs / 1000.0, c.Title))] : null;

    private Task ToggleAsync() => PlayerSession is { } s ? s.ToggleAsync() : OnAction.InvokeAsync(PodcastAudioAction.Play);

    /// <summary>A seek on the idle card starts playback at that position; with a session it seeks.</summary>
    private Task SeekAsync(int seconds) => PlayerSession is { } s
        ? s.SeekAsync(seconds)
        : Stored && !NoPlay ? OnPlayFrom.InvokeAsync(seconds) : Task.CompletedTask;

    private Task VolumeAsync(int percent) => PlayerSession?.SetVolumeAsync(percent) ?? Task.CompletedTask;

    private Task MuteAsync() => PlayerSession?.ToggleMuteAsync() ?? Task.CompletedTask;

    private Task RetryAsync() => PlayerSession?.RetryAsync() ?? Task.CompletedTask;

    /// <summary>The session's states onto the shared player's: an autoplay refusal is a pause whose status says "Press play to start."</summary>
    internal static OdsMediaPlayerState PlayerState(OdsPodcastPlayerState state) => state switch
    {
        OdsPodcastPlayerState.Loading => OdsMediaPlayerState.Loading,
        OdsPodcastPlayerState.Playing => OdsMediaPlayerState.Playing,
        OdsPodcastPlayerState.Buffering => OdsMediaPlayerState.Buffering,
        OdsPodcastPlayerState.Ended => OdsMediaPlayerState.Ended,
        _ => OdsMediaPlayerState.Paused,
    };

    /// <summary>The session's status (or the state's own line), then a save note: one line.</summary>
    private static OdsMediaPlayerStatus? PlayerStatus(PodcastPlaybackSession session) =>
        PlayerStatus(session.Status, session.State, session.SaveNote);

    internal static OdsMediaPlayerStatus? PlayerStatus(string? status, OdsPodcastPlayerState state, OdsPodcastPlayerSaveNote? saveNote)
    {
        var line = status ?? OdsPodcastPlayback.StatusText(state);
        var note = saveNote is { } n ? OdsPodcastPlayback.SaveNoteText(n) : null;
        var text = string.Join(' ', new[] { line, note }.Where(t => !string.IsNullOrEmpty(t)));
        return text.Length == 0 ? null : new OdsMediaPlayerStatus(text);
    }

    /// <summary>The #594 error texts; only a network failure offers Try again, and every other error blocks the toggle.</summary>
    internal static OdsMediaPlayerError? PlayerError(OdsPodcastPlayerError? error, string? contentTypeLabel) => error is { } e
        ? new OdsMediaPlayerError(
            OdsPodcastPlayback.ErrorText(e, contentTypeLabel),
            Info: e == OdsPodcastPlayerError.Unsupported,
            Retry: OdsPodcastPlayback.OffersRetry(e),
            Blocked: !OdsPodcastPlayback.OffersRetry(e))
        : null;

    private static string Iso(DateTime value) =>
        DateTime.SpecifyKind(value, DateTimeKind.Utc).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
}
