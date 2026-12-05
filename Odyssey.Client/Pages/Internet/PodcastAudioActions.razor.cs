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

    /// <summary>The page's playback session; the player renders here while it holds this episode (#594).</summary>
    [Parameter] public PodcastPlaybackSession? Session { get; set; }

    /// <summary>This browser cannot play the episode's audio type: Play is removed and an info line says so.</summary>
    [Parameter] public bool Unsupported { get; set; }

    /// <summary>The podcast's language, for the player's title.</summary>
    [Parameter] public string? Lang { get; set; }

    /// <summary>The player card's artwork: the episode card's mark (<see cref="NewsFeedMarks.ForEpisode"/>), never a feed URL.</summary>
    [Parameter] public OdsMediaArtwork? Artwork { get; set; }

    /// <summary>The episode's chapters once its detail is loaded; they split the player's line and fill its chapters menu.</summary>
    [Parameter] public IReadOnlyList<PodcastEpisodeChapterItem>? Chapters { get; set; }

    /// <summary>The info line naming an unsupported format; the page moves focus here when Save to device is absent.</summary>
    public static string UnsupportedId(Guid episodeId) => $"pod-unsupported-{episodeId}";

    /// <summary>The status line: focus lands here when the audio went away mid-listen.</summary>
    public static string StatusId(Guid episodeId) => $"pod-status-{episodeId}";

    public static string PlayerToggleId(Guid episodeId) => $"pod-player-toggle-{episodeId}";

    public static string PlayerRetryId(Guid episodeId) => $"pod-player-retry-{episodeId}";

    public static string PlayerAlertId(Guid episodeId) => $"pod-player-alert-{episodeId}";

    /// <summary>The player's ⋯ menu, which holds Save to device and Remove from server while the player shows.</summary>
    public static string PlayerActionsId(Guid episodeId) => $"pod-player-actions-{episodeId}";

    private bool PlayerHere => Session?.Is(Episode.Id) == true;

    /// <summary>The button id an action renders under — the page moves focus to it after a state change.</summary>
    public static string ActionId(PodcastAudioAction action, Guid episodeId) =>
        $"pod-{action.ToString().ToLowerInvariant()}-{episodeId}";

    private sealed record ActionSpec(PodcastAudioAction Kind, string Label, string Icon, OdsButtonVariant Variant, bool Cooled = false);

    private string Title => PodcastEpisodeCard.TitleOf(Episode);

    private string CooldownId => $"pod-cd-{Episode.Id}";

    /// <summary>When the cooldown ends, while it still runs.</summary>
    private DateTime? CooldownUntil =>
        Episode.Audio.RequestAvailableAtUtc is { } at && new DateTimeOffset(DateTime.SpecifyKind(at, DateTimeKind.Utc)) > Now ? at : null;

    private bool ShowsCooldown =>
        CanRequest && Episode.Audio.State is PodcastAudioState.None or PodcastAudioState.Failed;

    private string CooldownText => CooldownUntil is { } at ? PodcastFormat.LocalTime(at, TimeZone) : string.Empty;

    private string StatusText => Episode.Audio.State == PodcastAudioState.Stored
        ? PodcastFormat.StoredLine(Episode.Audio) + (Episode.Audio.RequestedBy == PodcastAudioRequestedBy.Auto ? " Downloaded automatically." : string.Empty)
        : OdsPodcastAudioState.StatusLine(Episode.Audio);

    private IReadOnlyList<ActionSpec> Actions
    {
        get
        {
            var cooled = CooldownUntil is not null;
            var list = new List<ActionSpec>();
            switch (Episode.Audio.State)
            {
                case PodcastAudioState.None when CanRequest:
                    list.Add(new(PodcastAudioAction.Download, "Download to server", "cloud_download", OdsButtonVariant.Filled, cooled));
                    break;
                case PodcastAudioState.Queued or PodcastAudioState.Deferred when CanDelete:
                    list.Add(new(PodcastAudioAction.Cancel, "Cancel", "close", OdsButtonVariant.Outlined));
                    break;
                case PodcastAudioState.Stored:
                    // With the player here, Save and Remove are in its ⋯ (PlayerActions), so the row is empty.
                    if (PlayerHere)
                    {
                        break;
                    }

                    // Play / Resume leads while this card has no player (#594 §3); Save to device turns outlined.
                    if (!Unsupported)
                    {
                        list.Add(new(PodcastAudioAction.Play, OdsPodcastPlayback.PlayActionLabel(Episode.PlaybackPositionSeconds, Episode.DurationSeconds), "play_arrow", OdsButtonVariant.Filled));
                    }

                    list.Add(new(PodcastAudioAction.Save, "Save to device", "download", OdsButtonVariant.Outlined));
                    if (CanDelete)
                    {
                        list.Add(new(PodcastAudioAction.Remove, "Remove from server", "delete", OdsButtonVariant.Outlined));
                    }

                    break;
                case PodcastAudioState.Failed:
                    if (CanRequest)
                    {
                        list.Add(new(PodcastAudioAction.Retry, "Try again", "refresh", OdsButtonVariant.Filled, cooled));
                    }

                    if (CanDelete)
                    {
                        list.Add(new(PodcastAudioAction.Clear, "Clear", "close", OdsButtonVariant.Outlined));
                    }

                    break;
            }

            return list;
        }
    }

    /// <summary>The player's ⋯: Save to device always, Remove from server for a <c>podcast-audio.delete</c> holder.</summary>
    private IReadOnlyList<OdsMenuItem> PlayerActions
    {
        get
        {
            var items = new List<OdsMenuItem>
            {
                new() { Label = "Save to device", Icon = "download", OnClick = EventCallback.Factory.Create(this, () => OnAction.InvokeAsync(PodcastAudioAction.Save)) },
            };
            if (CanDelete)
            {
                items.Add(new() { Label = "Remove from server", Icon = "delete", Danger = true, OnClick = EventCallback.Factory.Create(this, () => OnAction.InvokeAsync(PodcastAudioAction.Remove)) });
            }

            return items;
        }
    }

    private IReadOnlyList<OdsMediaChapter>? PlayerChapters =>
        Chapters is { Count: > 0 } list ? [.. list.Select(c => new OdsMediaChapter(c.StartMs / 1000.0, c.Title))] : null;

    /// <summary>The session's states onto the shared player's: an autoplay refusal is a pause whose status says "Press play to start."</summary>
    internal static OdsMediaPlayerState PlayerState(OdsPodcastPlayerState state) => state switch
    {
        OdsPodcastPlayerState.Loading => OdsMediaPlayerState.Loading,
        OdsPodcastPlayerState.Playing => OdsMediaPlayerState.Playing,
        OdsPodcastPlayerState.Buffering => OdsMediaPlayerState.Buffering,
        OdsPodcastPlayerState.Ended => OdsMediaPlayerState.Ended,
        _ => OdsMediaPlayerState.Paused,
    };

    /// <summary>The session's status (or the state's own line), then a save note: one line, as OdsPodcastPlayer drew it.</summary>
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
    private OdsMediaPlayerError? PlayerError(OdsPodcastPlayerError? error) => PlayerError(error, PodcastFormat.Type(Episode.Audio.ContentType));

    internal static OdsMediaPlayerError? PlayerError(OdsPodcastPlayerError? error, string? contentTypeLabel) => error is { } e
        ? new OdsMediaPlayerError(
            OdsPodcastPlayback.ErrorText(e, contentTypeLabel),
            Info: e == OdsPodcastPlayerError.Unsupported,
            Retry: OdsPodcastPlayback.OffersRetry(e),
            Blocked: !OdsPodcastPlayback.OffersRetry(e))
        : null;

    /// <summary>A cooled action, and every action but Save while another is pending, is aria-disabled (focus kept): Play waits for a removal in flight.</summary>
    private bool IsLocked(ActionSpec action) =>
        action.Cooled || (Pending is { } pending && pending != action.Kind && action.Kind != PodcastAudioAction.Save);

    private Task PressAsync(ActionSpec action) =>
        IsLocked(action) || Pending == action.Kind ? Task.CompletedTask : OnAction.InvokeAsync(action.Kind);

    private static string Iso(DateTime value) =>
        DateTime.SpecifyKind(value, DateTimeKind.Utc).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
}
