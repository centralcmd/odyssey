using System.Globalization;
using Microsoft.AspNetCore.Components;

namespace Odyssey.Client.Components;

/// <summary>Which of the two player layouts <see cref="OdsMediaPlayer"/> draws (design system <c>MediaPlayer</c> <c>layout</c>).</summary>
public enum OdsMediaPlayerLayout
{
    /// <summary>The standard player: one line.</summary>
    Strip,

    /// <summary>The rich player: header, centred play, timeline at the bottom.</summary>
    Card,
}

/// <summary>The strip's density (design system <c>MediaPlayer</c> <c>density</c>). The card ignores it.</summary>
public enum OdsMediaPlayerDensity
{
    /// <summary>play · elapsed · timeline · remaining · [chapters] · volume · [⋯]</summary>
    Comfortable,

    /// <summary>small play · title + "0:00 / 2:41" over the timeline · [chapters] · [⋯]</summary>
    Compact,

    /// <summary>A list row: outlined play · title over a display-only progress bar · "46 min left".</summary>
    Minimal,
}

/// <summary>What <see cref="OdsMediaPlayer"/> draws (design system <c>MediaPlayer</c> <c>state</c>).</summary>
public enum OdsMediaPlayerState
{
    Loading,
    Playing,
    Paused,
    Buffering,
    Ended,
}

/// <summary>One chapter as the caller knows it: a start and a title (missing ⇒ "Chapter N").</summary>
public sealed record OdsMediaChapter(double StartSeconds, string? Title);

/// <summary>A chapter after <see cref="OdsMediaPlayback.Chapters"/>: sorted, numbered from 1, with its end.</summary>
/// <param name="Index">The position in the caller's list, handed back by <c>OnChapter</c>.</param>
/// <param name="Number">1-based position in start order.</param>
/// <param name="End">The next chapter's start, else the length; null when the length is unknown.</param>
public sealed record OdsMediaChapterSpan(int Index, int Number, string Title, double Start, double? End);

/// <summary>
/// The status line under the title (design system <c>status</c>). <c>Info</c> draws it in the info colour; <c>Busy</c>
/// adds a decorative spinner (downloading); <c>Id</c> makes the line a focus target (<c>tabindex=-1</c>) for a page
/// that moves focus to the status after a state change.
/// </summary>
public sealed record OdsMediaPlayerStatus(string Text, bool Info = false, bool Busy = false, string? Id = null);

/// <summary>
/// One detail after the card's subtitle (design system <c>subtitleDetails</c>), in the app's language: plain text, a
/// <c>&lt;time&gt;</c> when <see cref="DateTime"/> is set, or an abbreviation read as <see cref="Spoken"/>
/// ("S1E23" ⇒ "Season 1, episode 23").
/// </summary>
/// <param name="Text">What the eye reads.</param>
/// <param name="Spoken">Read in place of <see cref="Text"/>, which is then aria-hidden.</param>
/// <param name="DateTime">An ISO 8601 value for <c>&lt;time datetime&gt;</c>.</param>
public sealed record OdsMediaDetail(string Text, string? Spoken = null, string? DateTime = null);

/// <summary>The error block (design system <c>error</c>). <c>Retry</c> offers Try again; <c>Blocked</c> also blocks the toggle.</summary>
public sealed record OdsMediaPlayerError(string Text, bool Info = false, bool Retry = false, bool Blocked = false);

/// <summary>
/// The card's artwork (design system <c>artwork</c>): an image the APP serves, already resolved by the module that owns
/// the media — a podcast's stored artwork or its feed's uploaded image (<c>NewsFeedMarks</c>), later an album's cover
/// from a stored file. Never a publisher's URL: the player draws <see cref="Src"/> as given, so the type exists to make
/// the caller resolve first rather than pass whatever source the media named. <see cref="OdsAvatarFit.Contain"/> draws
/// an uploaded logo whole, letterboxed; <see cref="OdsAvatarFit.Cover"/> fills the square, as artwork does.
/// </summary>
public sealed record OdsMediaArtwork(string Src, OdsAvatarFit Fit = OdsAvatarFit.Cover);

/// <summary>
/// A button that takes the play toggle's place (design system <c>primaryAction</c>): "Download to server". The
/// <see cref="OdsButton"/> states: <c>Loading</c> while its request runs, and <c>AriaDisabled</c> (focusable, clicks
/// swallowed) with <c>DescribedBy</c> naming the line that says why — the re-request cooldown's "Available again at
/// 14:32.". <c>Id</c> is the page's focus target.
/// </summary>
public sealed record OdsMediaPlayerPrimaryAction(
    string Label,
    string? Icon,
    EventCallback OnClick,
    string? AriaLabel = null,
    string? Id = null,
    bool Loading = false,
    bool AriaDisabled = false,
    string? DescribedBy = null);

/// <summary>
/// The shared player's rules and wording (the design system's <c>MediaPlayer.jsx</c> exports). The clock and the spoken
/// form are <see cref="OdsPodcastPlayback"/>'s, so the two players can never disagree while both exist.
/// </summary>
public static class OdsMediaPlayback
{
    /// <summary>←/→ (and ↓/↑) on the seek slider.</summary>
    public const int SeekStepSeconds = OdsPodcastPlayback.SeekStepSeconds;

    /// <summary>PageUp/PageDown on the seek slider.</summary>
    public const int SeekPageSeconds = OdsPodcastPlayback.SeekPageSeconds;

    /// <summary>The volume slider's step, in percent.</summary>
    public const int VolumeStep = OdsPodcastPlayback.VolumeStep;

    /// <summary>Below this width a chapter segment is too thin: the line goes continuous.</summary>
    public const int MinSegmentPx = 12;

    /// <summary>The gap between chapter segments (the CSS draws it; the width test subtracts it).</summary>
    public const int SegmentGapPx = 3;

    /// <inheritdoc cref="OdsPodcastPlayback.LengthKnown"/>
    public static bool LengthKnown(double? seconds) => OdsPodcastPlayback.LengthKnown(seconds);

    /// <inheritdoc cref="OdsPodcastPlayback.Clock"/>
    public static string Clock(double? seconds) => OdsPodcastPlayback.Clock(seconds);

    /// <inheritdoc cref="OdsPodcastPlayback.Spoken"/>
    public static string Spoken(double seconds) => OdsPodcastPlayback.Spoken(seconds);

    /// <summary>Chapters sorted by start and clamped to a known length; empty when fewer than 2 remain.</summary>
    public static IReadOnlyList<OdsMediaChapterSpan> Chapters(IReadOnlyList<OdsMediaChapter>? chapters, double? durationSeconds)
    {
        if (chapters is null || chapters.Count < 2)
        {
            return [];
        }

        var known = LengthKnown(durationSeconds);
        var list = chapters
            .Select((c, i) => (Index: i,
                               Title: string.IsNullOrWhiteSpace(c?.Title) ? $"Chapter {i + 1}" : c.Title!,
                               Start: c is not null && double.IsFinite(c.StartSeconds) ? Math.Max(0, c.StartSeconds) : 0))
            .Where(c => !known || c.Start < durationSeconds!.Value)
            .OrderBy(c => c.Start)
            .ThenBy(c => c.Index)
            .ToList();
        if (list.Count < 2)
        {
            return [];
        }

        return list
            .Select((c, i) => new OdsMediaChapterSpan(
                c.Index, i + 1, c.Title, c.Start,
                i + 1 < list.Count ? list[i + 1].Start : known ? durationSeconds : null))
            .ToList();
    }

    /// <summary>The chapter playing at <paramref name="seconds"/>, or null when there are none.</summary>
    public static OdsMediaChapterSpan? ChapterAt(IReadOnlyList<OdsMediaChapterSpan> chapters, double seconds)
    {
        if (chapters.Count == 0)
        {
            return null;
        }

        var hit = chapters[0];
        foreach (var c in chapters)
        {
            if (c.Start <= seconds)
            {
                hit = c;
            }
        }

        return hit;
    }

    /// <summary>True when the line can be split: 2+ chapters, a known length, every segment ≥ <see cref="MinSegmentPx"/> at <paramref name="widthPx"/>.</summary>
    public static bool Segmented(IReadOnlyList<OdsMediaChapterSpan> chapters, double? durationSeconds, double widthPx)
    {
        if (chapters.Count < 2 || !LengthKnown(durationSeconds) || !(widthPx > 0))
        {
            return false;
        }

        var total = durationSeconds!.Value;
        var usable = widthPx - SegmentGapPx * (chapters.Count - 1);
        return chapters.All(c => ((c.End ?? total) - c.Start) / total * usable >= MinSegmentPx);
    }

    /// <summary>The seek slider's <c>aria-valuetext</c>, naming the chapter: "…, chapter 2 of 6, Leaving port".</summary>
    public static string ValueText(double current, double? total, OdsMediaChapterSpan? chapter, int chapterCount)
    {
        var text = OdsPodcastPlayback.ValueText(current, total);
        return chapter is null
            ? text
            : string.Create(CultureInfo.InvariantCulture, $"{text}, chapter {chapter.Number} of {chapterCount}, {chapter.Title}");
    }

    /// <summary>"46 min left" for the minimal row; "Finished" at the end; "" when the length is unknown.</summary>
    public static string TimeLeft(double current, double? total)
    {
        if (!LengthKnown(total))
        {
            return string.Empty;
        }

        var left = Math.Max(0, total!.Value - (double.IsFinite(current) ? current : 0));
        if (left < 1)
        {
            return "Finished";
        }

        if (left < 60)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{Math.Ceiling(left)} s left");
        }

        // Math.Round in JS rounds .5 up; MidpointRounding.AwayFromZero matches it for positive values.
        var m = (long)Math.Round(left / 60, MidpointRounding.AwayFromZero);
        return m >= 60
            ? string.Create(CultureInfo.InvariantCulture, $"{m / 60} h {m % 60} min left")
            : string.Create(CultureInfo.InvariantCulture, $"{m} min left");
    }

    /// <summary>The volume's spoken value: "70 percent", ", muted" appended.</summary>
    public static string VolumeText(int volume, bool muted) =>
        string.Create(CultureInfo.InvariantCulture, $"{volume} percent{(muted ? ", muted" : string.Empty)}");

    /// <summary>The volume glyph: off when muted or 0, down under 50, else up.</summary>
    public static string VolumeIcon(int volume, bool muted) =>
        muted || volume == 0 ? "volume_off" : volume < 50 ? "volume_down" : "volume_up";
}
