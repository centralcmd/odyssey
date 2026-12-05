using AngleSharp.Dom;
using Microsoft.JSInterop;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using MudBlazor.Services;
using Odyssey.Client.Components;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// The shared media player (design system <c>MediaPlayer</c>, 1796485729-c413): the <see cref="OdsMediaPlayback"/> rules
/// and <see cref="OdsMediaPlayer"/>'s layouts and accessibility contract.
/// </summary>
public class MediaPlayerTests : IAsyncDisposable
{
    private const string Episode = "Fog horns";

    private static readonly IReadOnlyList<OdsMediaChapter> SixChapters =
    [
        new(0, "Cold open"),
        new(600, "Leaving port"),
        new(1200, "The lighthouse"),
        new(1800, "Fog"),
        new(2400, "Horns"),
        new(3000, "Home"),
    ];

    private readonly BunitContext ctx = new();

    public MediaPlayerTests()
    {
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();
    }

    public async ValueTask DisposeAsync()
    {
        await ctx.DisposeAsync();
        GC.SuppressFinalize(this);
    }

    private IRenderedComponent<IComponent> Host(Dictionary<string, object?> parameters) =>
        ctx.Render(builder =>
        {
            // MudBlazor portals an open popover (chapters, volume) into this provider.
            builder.OpenComponent<MudPopoverProvider>(0);
            builder.CloseComponent();
            builder.OpenComponent<OdsMediaPlayer>(1);
            var seq = 2;
            builder.AddComponentParameter(seq++, nameof(OdsMediaPlayer.Title), Episode);
            builder.AddComponentParameter(seq++, nameof(OdsMediaPlayer.CurrentSeconds), 754d);
            builder.AddComponentParameter(seq++, nameof(OdsMediaPlayer.DurationSeconds), (double?)3127);
            builder.AddComponentParameter(seq++, nameof(OdsMediaPlayer.Volume), 70);
            foreach (var (name, value) in parameters)
            {
                builder.AddComponentParameter(seq++, name, value);
            }

            builder.CloseComponent();
        });

    private IRenderedComponent<IComponent> Host(params (string Name, object? Value)[] parameters) =>
        Host(parameters.ToDictionary(p => p.Name, p => p.Value));

    private static IElement Root(IRenderedComponent<IComponent> cut) => cut.Find(".odc-mplayer");

    // ── The shared rules ───────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Chapters_sort_number_and_end_and_need_two()
    {
        var chs = OdsMediaPlayback.Chapters([new(600, "B"), new(0, null), new(9000, "Past the end")], 3127);

        Assert.Equal(2, chs.Count);
        Assert.Equal(("Chapter 2", 1, 1, 0d, (double?)600), (chs[0].Title, chs[0].Index, chs[0].Number, chs[0].Start, chs[0].End));
        Assert.Equal(("B", 0, 2, 600d, (double?)3127), (chs[1].Title, chs[1].Index, chs[1].Number, chs[1].Start, chs[1].End));
        Assert.Empty(OdsMediaPlayback.Chapters([new(0, "Only")], 3127));
        Assert.Null(OdsMediaPlayback.Chapters([new(0, "A"), new(60, "B")], null)[1].End);
    }

    [Fact]
    public void The_line_splits_only_while_every_segment_is_wide_enough()
    {
        var chs = OdsMediaPlayback.Chapters(SixChapters, 3127);

        Assert.True(OdsMediaPlayback.Segmented(chs, 3127, 400));
        Assert.False(OdsMediaPlayback.Segmented(chs, 3127, 60));
        Assert.False(OdsMediaPlayback.Segmented(chs, null, 400));
        Assert.False(OdsMediaPlayback.Segmented(chs, 3127, 0));

        // 40 chapters of 87 s: every segment is under 12 px at 400 px, so the line stays one line.
        var many = OdsMediaPlayback.Chapters([.. Enumerable.Range(0, 40).Select(i => new OdsMediaChapter(i * 87, null))], 3480);
        Assert.False(OdsMediaPlayback.Segmented(many, 3480, 400));
    }

    [Fact]
    public void The_value_text_names_the_chapter()
    {
        var chs = OdsMediaPlayback.Chapters(SixChapters, 3127);
        var at = OdsMediaPlayback.ChapterAt(chs, 754);

        Assert.Equal("12 minutes 34 seconds of 52 minutes 7 seconds, chapter 2 of 6, Leaving port",
            OdsMediaPlayback.ValueText(754, 3127, at, chs.Count));
        Assert.Equal("5 seconds elapsed, length unknown", OdsMediaPlayback.ValueText(5, null, null, 0));
    }

    [Theory]
    [InlineData(0, 3127.0, "52 min left")]
    [InlineData(3100, 3127.0, "27 s left")]
    [InlineData(3127, 3127.0, "Finished")]
    [InlineData(0, 4410.0, "1 h 14 min left")]
    [InlineData(0, null, "")]
    public void Time_left_reads_as_words(double current, double? total, string expected) =>
        Assert.Equal(expected, OdsMediaPlayback.TimeLeft(current, total));

    [Theory]
    [InlineData(70, false, "volume_up")]
    [InlineData(30, false, "volume_down")]
    [InlineData(0, false, "volume_off")]
    [InlineData(70, true, "volume_off")]
    public void The_volume_glyph_follows_level_and_mute(int volume, bool muted, string icon) =>
        Assert.Equal(icon, OdsMediaPlayback.VolumeIcon(volume, muted));

    // ── The comfortable strip ──────────────────────────────────────────────────────────────────────

    [Fact]
    public void The_strip_names_its_group_and_toggle_and_hides_the_times()
    {
        var cut = Host();
        var root = Root(cut);

        Assert.Contains("strip", root.ClassList);
        Assert.Contains("comfortable", root.ClassList);
        Assert.Equal("group", root.GetAttribute("role"));
        Assert.Equal($"Player, {Episode}", root.GetAttribute("aria-label"));
        Assert.Equal($"Play, {Episode}", cut.Find(".odc-mplayer-toggle").GetAttribute("aria-label"));
        Assert.All(cut.FindAll(".odc-mplayer-timeline > .odc-mplayer-time"), t => Assert.Equal("true", t.GetAttribute("aria-hidden")));
        Assert.Equal("−39:33", cut.Find(".odc-mplayer-time.end").TextContent);
        Assert.Equal("Volume, 70 percent", cut.Find(".odc-mplayer-tools .odc-popmenu-trigger").GetAttribute("aria-label"));

        // No chapters ⇒ no chapters button; no actions ⇒ no ⋯.
        Assert.Single(cut.FindAll(".odc-mplayer-tools .odc-popmenu-trigger"));
        Assert.Empty(cut.FindAll(".odc-mplayer-actions"));
    }

    [Theory]
    [InlineData(OdsMediaPlayerState.Playing, null, "Pause")]
    [InlineData(OdsMediaPlayerState.Buffering, "Resume from 12:34", "Pause")]
    [InlineData(OdsMediaPlayerState.Paused, "Resume from 12:34", "Resume from 12:34")]
    [InlineData(OdsMediaPlayerState.Ended, null, "Play")]
    public void The_toggle_name_carries_the_state(OdsMediaPlayerState state, string? playLabel, string verb)
    {
        var cut = Host((nameof(OdsMediaPlayer.State), state), (nameof(OdsMediaPlayer.PlayLabel), playLabel));
        Assert.Equal($"{verb}, {Episode}", cut.Find(".odc-mplayer-toggle").GetAttribute("aria-label"));
    }

    [Fact]
    public void A_committed_seek_is_clamped_and_reported_in_whole_seconds()
    {
        var seeks = new List<int>();
        var cut = Host((nameof(OdsMediaPlayer.OnSeek), EventCallback.Factory.Create<int>(this, seeks.Add)));

        cut.Find(".odc-mplayer-seek").Change("9999");

        Assert.Equal([3127], seeks);
    }

    [Fact]
    public void Unknown_length_disables_the_slider_and_shows_no_times()
    {
        var cut = Host((nameof(OdsMediaPlayer.DurationSeconds), null));

        var seek = cut.Find(".odc-mplayer-seek");
        Assert.Equal("true", seek.GetAttribute("aria-disabled"));
        Assert.Equal("12 minutes 34 seconds elapsed, length unknown", seek.GetAttribute("aria-valuetext"));
        Assert.Equal("--:--", cut.Find(".odc-mplayer-time.end").TextContent);
        Assert.Contains("off", cut.Find(".odc-mplayer-timeline").ClassList);
        Assert.Empty(cut.FindAll(".odc-mplayer-thumb"));
    }

    [Fact]
    public void The_language_marks_the_title_never_the_players_own_labels()
    {
        var cut = Host((nameof(OdsMediaPlayer.Lang), "nb"), (nameof(OdsMediaPlayer.Density), OdsMediaPlayerDensity.Compact));

        Assert.Null(Root(cut).GetAttribute("lang"));
        Assert.Equal("nb", cut.Find(".odc-mplayer-title").GetAttribute("lang"));
    }

    // ── Chapters ───────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Chapters_split_the_line_only_when_the_measured_width_allows()
    {
        var cut = Host((nameof(OdsMediaPlayer.Chapters), SixChapters));
        var player = cut.FindComponent<OdsMediaPlayer>();

        // Before the width is known the line is one segment.
        Assert.Single(cut.FindAll(".odc-mplayer-seg"));

        await cut.InvokeAsync(() => player.Instance.OnLineWidth(400));
        Assert.Equal(6, cut.FindAll(".odc-mplayer-seg").Count);
        Assert.Contains("segmented", cut.Find(".odc-mplayer-line").ClassList);

        await cut.InvokeAsync(() => player.Instance.OnLineWidth(60));
        Assert.Single(cut.FindAll(".odc-mplayer-seg"));
    }

    [Fact]
    public void The_seek_value_and_chapters_button_name_the_current_chapter()
    {
        var cut = Host((nameof(OdsMediaPlayer.Chapters), SixChapters));

        Assert.Equal("12 minutes 34 seconds of 52 minutes 7 seconds, chapter 2 of 6, Leaving port",
            cut.Find(".odc-mplayer-seek").GetAttribute("aria-valuetext"));
        var trigger = cut.FindAll(".odc-mplayer-tools .odc-popmenu-trigger")[0];
        Assert.Equal("Chapters, 2 of 6: Leaving port", trigger.GetAttribute("aria-label"));
        Assert.Equal("menu", trigger.GetAttribute("aria-haspopup"));
    }

    [Fact]
    public void Picking_a_chapter_reports_the_callers_index()
    {
        var picked = new List<int>();
        IReadOnlyList<OdsMediaChapter> unsorted = [new(600, "Leaving port"), new(0, "Cold open"), new(1200, "The lighthouse")];
        var cut = Host(
            (nameof(OdsMediaPlayer.Chapters), unsorted),
            (nameof(OdsMediaPlayer.OnChapter), EventCallback.Factory.Create<int>(this, picked.Add)));

        cut.FindAll(".odc-mplayer-tools .odc-popmenu-trigger")[0].Click();
        var rows = cut.FindAll("[role=menuitemradio]");

        Assert.Equal(3, rows.Count);
        Assert.Equal(["false", "true", "false"], rows.Select(r => r.GetAttribute("aria-checked")));
        Assert.Contains("Cold open", rows[0].TextContent);

        rows[2].Click();
        Assert.Equal([2], picked);
    }

    [Fact]
    public void Without_OnChapter_a_chapter_pick_seeks_to_its_start()
    {
        var seeks = new List<int>();
        var cut = Host(
            (nameof(OdsMediaPlayer.Chapters), SixChapters),
            (nameof(OdsMediaPlayer.OnSeek), EventCallback.Factory.Create<int>(this, seeks.Add)));

        cut.FindAll(".odc-mplayer-tools .odc-popmenu-trigger")[0].Click();
        cut.FindAll("[role=menuitemradio]")[3].Click();

        Assert.Equal([1800], seeks);
    }

    [Fact]
    public async Task Hovering_the_line_names_the_chapter_under_the_pointer()
    {
        var cut = Host((nameof(OdsMediaPlayer.Chapters), SixChapters));
        var player = cut.FindComponent<OdsMediaPlayer>();
        await cut.InvokeAsync(() => player.Instance.OnLineWidth(400));

        // 50 % of 3127 s is in chapter 3 (1200–1800 s).
        cut.Find(".odc-mplayer-line").TriggerEvent("onpointermove", new PointerEventArgs { OffsetX = 200 });

        var tip = cut.Find(".odc-mplayer-tip");
        Assert.Equal("true", tip.GetAttribute("aria-hidden"));
        Assert.Contains("20:00", tip.TextContent);
        Assert.Contains("The lighthouse", tip.TextContent);
        Assert.Contains("lit", cut.FindAll(".odc-mplayer-seg")[2].ClassList);

        cut.Find(".odc-mplayer-line").TriggerEvent("onpointerleave", new PointerEventArgs());
        Assert.Empty(cut.FindAll(".odc-mplayer-tip"));
    }

    // ── Volume and actions ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public void The_volume_popover_is_a_named_dialog_with_mute_and_a_slider()
    {
        var volumes = new List<int>();
        var cut = Host(
            (nameof(OdsMediaPlayer.Muted), true),
            (nameof(OdsMediaPlayer.OnVolume), EventCallback.Factory.Create<int>(this, volumes.Add)));

        var trigger = cut.Find(".odc-mplayer-tools .odc-popmenu-trigger");
        Assert.Equal("Volume, 70 percent, muted", trigger.GetAttribute("aria-label"));
        Assert.Equal("dialog", trigger.GetAttribute("aria-haspopup"));
        trigger.Click();

        Assert.Equal("Volume", cut.Find("[role=dialog].odc-popmenu-panel").GetAttribute("aria-label"));
        Assert.Equal("Unmute", cut.Find(".odc-mplayer-volume button").GetAttribute("aria-label"));
        var slider = cut.Find(".odc-mplayer-vol");
        Assert.Equal("70 percent, muted", slider.GetAttribute("aria-valuetext"));
        slider.Change("150");
        Assert.Equal([100], volumes);
    }

    [Fact]
    public void Actions_go_in_the_overflow_menu()
    {
        var cut = Host((nameof(OdsMediaPlayer.Actions), (IReadOnlyList<OdsMenuItem>)[new() { Label = "Save to device", Icon = "download" }]));
        Assert.Equal($"More actions, {Episode}", cut.Find(".odc-mplayer-actions button").GetAttribute("aria-label"));
    }

    [Fact]
    public void Only_unavailable_actions_mean_no_overflow_button()
    {
        var cut = Host((nameof(OdsMediaPlayer.Actions), (IReadOnlyList<OdsMenuItem>)[new() { Label = "Save to device", Disabled = true }]));
        Assert.Empty(cut.FindAll(".odc-mplayer-actions"));
    }

    // ── Other layouts ──────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void The_card_shows_artwork_the_current_chapter_and_a_centred_large_toggle()
    {
        var cut = Host(
            (nameof(OdsMediaPlayer.Layout), OdsMediaPlayerLayout.Card),
            (nameof(OdsMediaPlayer.Subtitle), "Coastal radio"),
            (nameof(OdsMediaPlayer.Chapters), SixChapters));

        Assert.Equal("SECTION", Root(cut).TagName);
        Assert.Contains("card", Root(cut).ClassList);
        Assert.Equal("graphic_eq", cut.Find(".odc-mplayer-art .material-icons").TextContent);
        Assert.Equal("Ch. 2 · Leaving port", cut.Find(".odc-mplayer-chapter-now").TextContent);
        Assert.Contains("lg", cut.Find(".odc-mplayer-controls .odc-mplayer-toggle").ClassList);
        Assert.Equal(2, cut.FindAll(".odc-mplayer-tools .odc-popmenu-trigger").Count); // chapters · volume
    }

    [Fact] // lang on the subtitle only; the details are the app's language, abbreviations spoken in full
    public void The_card_subtitle_carries_its_details_after_middle_dots()
    {
        var cut = Host(
            (nameof(OdsMediaPlayer.Layout), OdsMediaPlayerLayout.Card),
            (nameof(OdsMediaPlayer.Subtitle), "Kystradioen"),
            (nameof(OdsMediaPlayer.Lang), "nb"),
            (nameof(OdsMediaPlayer.SubtitleDetails), (IReadOnlyList<OdsMediaDetail?>)
            [
                new OdsMediaDetail("S1E23", Spoken: "Season 1, episode 23"),
                null,
                new OdsMediaDetail("1 Dec 2026", DateTime: "2026-12-01T05:00:00.0000000Z"),
            ]));

        var sub = cut.Find(".odc-mplayer-sub");
        Assert.Null(sub.GetAttribute("lang"));
        Assert.Equal("nb", sub.QuerySelector("bdi")!.GetAttribute("lang"));
        Assert.Equal("Kystradioen · S1E23Season 1, episode 23 · 1 Dec 2026", sub.TextContent.Trim());
        Assert.Equal("Season 1, episode 23", sub.QuerySelector(".odc-sr-only")!.TextContent);
        Assert.Equal("2026-12-01T05:00:00.0000000Z", sub.QuerySelector("time")!.GetAttribute("datetime"));
    }

    [Theory] // the page resolves the artwork; the player draws it decoratively, a logo whole
    [InlineData(OdsAvatarFit.Cover, false)]
    [InlineData(OdsAvatarFit.Contain, true)]
    public void The_card_draws_resolved_artwork_with_its_fit(OdsAvatarFit fit, bool contained)
    {
        var cut = Host(
            (nameof(OdsMediaPlayer.Layout), OdsMediaPlayerLayout.Card),
            (nameof(OdsMediaPlayer.Artwork), new OdsMediaArtwork("/api/news-feeds/1/custom-image?v=2", fit)));

        var img = cut.Find(".odc-mplayer-art img");
        Assert.Equal("/api/news-feeds/1/custom-image?v=2", img.GetAttribute("src"));
        Assert.Equal(string.Empty, img.GetAttribute("alt"));
        Assert.Equal("true", cut.Find(".odc-mplayer-art").GetAttribute("aria-hidden"));
        Assert.Equal(contained, img.ClassList.Contains("contain"));
        Assert.Empty(cut.FindAll(".odc-mplayer-art .material-icons"));
    }

    [Fact]
    public void The_overflow_menu_takes_the_actions_id_on_its_root()
    {
        var cut = Host(
            (nameof(OdsMediaPlayer.Actions), (IReadOnlyList<OdsMenuItem>)[new() { Label = "Save to device", Icon = "download" }]),
            (nameof(OdsMediaPlayer.ActionsId), "player-actions"));
        Assert.NotNull(cut.Find("#player-actions button"));
    }

    [Fact]
    public void A_status_replaces_the_chapter_line_and_a_primary_action_replaces_play()
    {
        var clicks = 0;
        var cut = Host(
            (nameof(OdsMediaPlayer.Layout), OdsMediaPlayerLayout.Card),
            (nameof(OdsMediaPlayer.Chapters), SixChapters),
            (nameof(OdsMediaPlayer.Status), new OdsMediaPlayerStatus("Downloading 40 %", Info: true)),
            (nameof(OdsMediaPlayer.PrimaryAction), new OdsMediaPlayerPrimaryAction("Download to server", "cloud_download",
                EventCallback.Factory.Create(this, () => clicks++))));

        Assert.Empty(cut.FindAll(".odc-mplayer-chapter-now"));
        Assert.Contains("info", cut.Find(".odc-mplayer-status").ClassList);
        Assert.Empty(cut.FindAll(".odc-mplayer-toggle"));
        var primary = cut.Find(".odc-mplayer-primary");
        Assert.Equal($"Download to server, {Episode}", primary.GetAttribute("aria-label"));
        primary.Click();
        Assert.Equal(1, clicks);
    }

    [Fact] // the re-request cooldown: focusable, clicks swallowed, described by the line that says why
    public void An_aria_disabled_primary_action_keeps_focus_swallows_clicks_and_is_described()
    {
        var clicks = 0;
        var cut = Host(
            (nameof(OdsMediaPlayer.Layout), OdsMediaPlayerLayout.Card),
            (nameof(OdsMediaPlayer.PrimaryAction), new OdsMediaPlayerPrimaryAction("Download to server", "cloud_download",
                EventCallback.Factory.Create(this, () => clicks++), Id: "dl", AriaDisabled: true, DescribedBy: "cooldown")));

        var primary = cut.Find("#dl");
        Assert.Equal("true", primary.GetAttribute("aria-disabled"));
        Assert.Equal("cooldown", primary.GetAttribute("aria-describedby"));
        Assert.False(primary.HasAttribute("disabled"));
        primary.Click();
        Assert.Equal(0, clicks);
    }

    [Fact]
    public void A_loading_primary_action_is_busy_and_does_not_fire_again()
    {
        var clicks = 0;
        var cut = Host(
            (nameof(OdsMediaPlayer.Layout), OdsMediaPlayerLayout.Card),
            (nameof(OdsMediaPlayer.PrimaryAction), new OdsMediaPlayerPrimaryAction("Try again", "refresh",
                EventCallback.Factory.Create(this, () => clicks++), Id: "retry", Loading: true)));

        var primary = cut.Find("#retry");
        Assert.Equal("true", primary.GetAttribute("aria-busy"));
        Assert.Equal("true", primary.GetAttribute("aria-disabled"));
        primary.Click();
        Assert.Equal(0, clicks);
    }

    [Fact]
    public void A_busy_status_shows_a_decorative_spinner_and_an_id_makes_it_a_focus_target()
    {
        var cut = Host(
            (nameof(OdsMediaPlayer.Layout), OdsMediaPlayerLayout.Card),
            (nameof(OdsMediaPlayer.Status), new OdsMediaPlayerStatus("Downloading to the server…", Info: true, Busy: true, Id: "st")));

        var status = cut.Find("#st");
        Assert.Equal("-1", status.GetAttribute("tabindex"));
        Assert.Equal("true", status.QuerySelector(".odc-mplayer-status-spin")!.GetAttribute("aria-hidden"));
        Assert.Equal("Downloading to the server…", status.TextContent.Trim());
    }

    [Fact]
    public void A_plain_status_is_not_a_focus_target_and_has_no_spinner()
    {
        var cut = Host(
            (nameof(OdsMediaPlayer.Layout), OdsMediaPlayerLayout.Card),
            (nameof(OdsMediaPlayer.Status), new OdsMediaPlayerStatus("Not downloaded to the server.")));
        Assert.Null(cut.Find(".odc-mplayer-status").GetAttribute("tabindex"));
        Assert.Empty(cut.FindAll(".odc-mplayer-status-spin"));
    }

    [Fact]
    public void Show_volume_false_hides_the_volume_button()
    {
        var cut = Host((nameof(OdsMediaPlayer.Layout), OdsMediaPlayerLayout.Card), (nameof(OdsMediaPlayer.ShowVolume), false));
        Assert.Empty(cut.FindAll("[aria-label^='Volume']"));
        Assert.NotEmpty(cut.FindAll(".odc-mplayer-toggle"));
    }

    [Fact]
    public void The_minimal_row_is_display_only_and_says_the_time_left()
    {
        var cut = Host((nameof(OdsMediaPlayer.Density), OdsMediaPlayerDensity.Minimal));

        Assert.Contains("minimal", Root(cut).ClassList);
        Assert.Empty(cut.FindAll(".odc-mplayer-seek"));
        Assert.Contains("thin", cut.Find(".odc-mplayer-line").ClassList);
        Assert.Equal("40 min left", cut.Find(".odc-mplayer-time.end").TextContent);
        Assert.Equal($"Play, {Episode}", cut.Find(".odc-mplayer-mini-toggle").GetAttribute("aria-label"));
    }

    [Fact]
    public void The_compact_strip_has_no_volume_button()
    {
        var cut = Host((nameof(OdsMediaPlayer.Density), OdsMediaPlayerDensity.Compact));

        Assert.Contains("compact", Root(cut).ClassList);
        Assert.Contains("sm", cut.Find(".odc-mplayer-toggle").ClassList);
        Assert.Empty(cut.FindAll(".odc-mplayer-tools .odc-popmenu-trigger"));
        Assert.Equal("12:34 / 52:07", cut.Find(".odc-mplayer-compact-head .odc-mplayer-time").TextContent);
    }

    // ── Loading and errors ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Loading_is_busy_and_swallows_the_click()
    {
        var toggles = 0;
        var cut = Host(
            (nameof(OdsMediaPlayer.State), OdsMediaPlayerState.Loading),
            (nameof(OdsMediaPlayer.OnToggle), EventCallback.Factory.Create(this, () => toggles++)));

        var toggle = cut.Find(".odc-mplayer-toggle");
        Assert.Equal("true", toggle.GetAttribute("aria-busy"));
        Assert.Equal("true", toggle.GetAttribute("aria-disabled"));
        toggle.Click();
        Assert.Equal(0, toggles);
    }

    [Fact]
    public void A_blocking_error_disables_play()
    {
        var blocked = Host((nameof(OdsMediaPlayer.Error), new OdsMediaPlayerError("This file is gone.", Blocked: true)));
        Assert.Equal("true", blocked.Find(".odc-mplayer-toggle").GetAttribute("aria-disabled"));
        Assert.Equal("alert", blocked.Find(".odc-mplayer-alert").GetAttribute("role"));
        Assert.Empty(blocked.FindAll(".odc-mplayer-alert button"));
    }

    [Fact]
    public void A_retryable_error_offers_try_again()
    {
        var retries = 0;
        var retry = Host(
            (nameof(OdsMediaPlayer.Error), new OdsMediaPlayerError("Couldn't reach the server.", Retry: true)),
            (nameof(OdsMediaPlayer.OnRetry), EventCallback.Factory.Create(this, () => retries++)));
        Assert.Null(retry.Find(".odc-mplayer-toggle").GetAttribute("aria-disabled"));
        var button = retry.Find(".odc-mplayer-alert button");
        Assert.Equal($"Try again, {Episode}", button.GetAttribute("aria-label"));
        button.Click();
        Assert.Equal(1, retries);
    }

    // ── Round 2 (PR review): rule boundaries ───────────────────────────────────────────────────────

    [Fact]
    public void Chapters_clean_bad_starts_keep_duplicates_in_input_order_and_sort_without_a_length()
    {
        var chs = OdsMediaPlayback.Chapters(
            [new(double.NaN, "Nan start"), new(-30, "Negative"), new(120, "B"), new(120, "B too"), new(60, "A")], null);

        Assert.Equal(["Nan start", "Negative", "A", "B", "B too"], chs.Select(c => c.Title));
        Assert.Equal([0d, 0d, 60d, 120d, 120d], chs.Select(c => c.Start));
        Assert.Equal([1, 2, 3, 4, 5], chs.Select(c => c.Number));
        Assert.Null(chs[^1].End);
        Assert.Empty(OdsMediaPlayback.Chapters(null, 3127));
    }

    [Fact]
    public void ChapterAt_takes_the_first_chapter_before_its_start_and_the_later_one_on_a_boundary()
    {
        var chs = OdsMediaPlayback.Chapters([new(10, "One"), new(600, "Two")], 3127);

        Assert.Equal("One", OdsMediaPlayback.ChapterAt(chs, 5)!.Title);
        Assert.Equal("Two", OdsMediaPlayback.ChapterAt(chs, 600)!.Title);
        Assert.Equal("One", OdsMediaPlayback.ChapterAt(chs, 599.9)!.Title);
        Assert.Null(OdsMediaPlayback.ChapterAt([], 5));
    }

    // The design system's mediaPlayerTimeLeft rounds the same way (Math.ceil under a minute, Math.round above), so
    // 59.5 s left reads "60 s left"; the client keeps parity rather than diverging on wording.
    [Theory]
    [InlineData(3067.5, 3127.0, "60 s left")]
    [InlineData(3126.5, 3127.0, "Finished")]
    [InlineData(double.NaN, 3127.0, "52 min left")]
    [InlineData(-60, 3127.0, "53 min left")]
    public void Time_left_edges_follow_the_design_system(double current, double? total, string expected) =>
        Assert.Equal(expected, OdsMediaPlayback.TimeLeft(current, total));

    // ── Round 2: identifiers, fallbacks and the rest of the states ─────────────────────────────────

    [Fact]
    public void Ids_and_class_land_on_their_elements_and_an_empty_title_reads_untitled()
    {
        var cut = Host(
            (nameof(OdsMediaPlayer.Title), " "),
            (nameof(OdsMediaPlayer.ToggleId), "ep-toggle"),
            (nameof(OdsMediaPlayer.RetryId), "ep-retry"),
            (nameof(OdsMediaPlayer.AlertId), "ep-alert"),
            (nameof(OdsMediaPlayer.Class), "extra"),
            (nameof(OdsMediaPlayer.Error), new OdsMediaPlayerError("Couldn't reach the server.", Retry: true)),
            (nameof(OdsMediaPlayer.OnRetry), EventCallback.Factory.Create(this, () => { })));

        Assert.Contains("extra", Root(cut).ClassList);
        Assert.Equal("Player, (untitled)", Root(cut).GetAttribute("aria-label"));
        Assert.Equal("Play, (untitled)", cut.Find("#ep-toggle").GetAttribute("aria-label"));
        Assert.Equal("Try again, (untitled)", cut.Find("#ep-retry").GetAttribute("aria-label"));
        Assert.Equal("-1", cut.Find("#ep-alert").GetAttribute("tabindex"));
    }

    [Fact]
    public void Ended_offers_play_again_and_the_value_text_is_at_the_end()
    {
        var cut = Host((nameof(OdsMediaPlayer.State), OdsMediaPlayerState.Ended), (nameof(OdsMediaPlayer.CurrentSeconds), 3127d));

        Assert.Equal($"Play, {Episode}", cut.Find(".odc-mplayer-toggle").GetAttribute("aria-label"));
        Assert.Null(cut.Find(".odc-mplayer-toggle").GetAttribute("aria-disabled"));
        Assert.Equal("52 minutes 7 seconds of 52 minutes 7 seconds", cut.Find(".odc-mplayer-seek").GetAttribute("aria-valuetext"));
        Assert.Equal("−0:00", cut.Find(".odc-mplayer-time.end").TextContent);
    }

    [Fact]
    public void Disabled_blocks_play_and_seek_and_hides_the_thumb()
    {
        var toggles = 0;
        var seeks = new List<int>();
        var cut = Host(
            (nameof(OdsMediaPlayer.Disabled), true),
            (nameof(OdsMediaPlayer.OnToggle), EventCallback.Factory.Create(this, () => toggles++)),
            (nameof(OdsMediaPlayer.OnSeek), EventCallback.Factory.Create<int>(this, seeks.Add)));

        var toggle = cut.Find(".odc-mplayer-toggle");
        Assert.Equal("true", toggle.GetAttribute("aria-disabled"));
        Assert.Null(toggle.GetAttribute("aria-busy"));
        toggle.Click();
        Assert.Equal("true", cut.Find(".odc-mplayer-seek").GetAttribute("aria-disabled"));
        cut.Find(".odc-mplayer-seek").Change("100");
        Assert.Equal(0, toggles);
        Assert.Empty(seeks);
        Assert.Empty(cut.FindAll(".odc-mplayer-thumb"));
        Assert.Contains("off", cut.Find(".odc-mplayer-timeline").ClassList);
    }

    [Fact]
    public void The_mute_button_reports_a_click()
    {
        var mutes = 0;
        var cut = Host((nameof(OdsMediaPlayer.OnMute), EventCallback.Factory.Create(this, () => mutes++)));

        cut.Find(".odc-mplayer-tools .odc-popmenu-trigger").Click();
        cut.Find(".odc-mplayer-volume button").Click();

        Assert.Equal(1, mutes);
        Assert.Equal("Mute", cut.Find(".odc-mplayer-volume button").GetAttribute("aria-label"));
    }

    // ── Round 2: the seek slider ───────────────────────────────────────────────────────────────────

    [Fact]
    public void A_drag_shows_its_position_and_seeks_only_on_release()
    {
        var seeks = new List<int>();
        var cut = Host((nameof(OdsMediaPlayer.OnSeek), EventCallback.Factory.Create<int>(this, seeks.Add)));

        cut.Find(".odc-mplayer-seek").Input("100");

        Assert.Equal("1:40", cut.Find(".odc-mplayer-timeline > .odc-mplayer-time").TextContent);
        Assert.Empty(seeks);

        cut.Find(".odc-mplayer-seek").Change("100");
        Assert.Equal([100], seeks);
        Assert.Equal("1 minute 40 seconds of 52 minutes 7 seconds", cut.Find(".odc-mplayer-seek").GetAttribute("aria-valuetext"));
    }

    [Theory]
    [InlineData("abc", 3127.0)]
    [InlineData("Infinity", 3127.0)]
    [InlineData("100", null)]
    public void A_bad_value_or_an_unknown_length_seeks_nowhere(string value, double? duration)
    {
        var seeks = new List<int>();
        var cut = Host(
            (nameof(OdsMediaPlayer.DurationSeconds), duration),
            (nameof(OdsMediaPlayer.OnSeek), EventCallback.Factory.Create<int>(this, seeks.Add)));

        cut.Find(".odc-mplayer-seek").Input(value);
        cut.Find(".odc-mplayer-seek").Change(value);

        Assert.Empty(seeks);
    }

    [Fact]
    public void The_value_text_ignores_playback_ticks_and_follows_a_pause_a_known_length_and_new_chapters()
    {
        var cut = ctx.Render<OdsMediaPlayer>(p => p
            .Add(x => x.Title, Episode)
            .Add(x => x.State, OdsMediaPlayerState.Playing)
            .Add(x => x.CurrentSeconds, 754d));
        string Text() => cut.Find(".odc-mplayer-seek").GetAttribute("aria-valuetext")!;
        Assert.Equal("12 minutes 34 seconds elapsed, length unknown", Text());

        cut.Render(p => p.Add(x => x.CurrentSeconds, 760d));
        Assert.Equal("12 minutes 34 seconds elapsed, length unknown", Text());

        cut.Render(p => p.Add(x => x.DurationSeconds, (double?)3127));
        Assert.Equal("12 minutes 40 seconds of 52 minutes 7 seconds", Text());

        cut.Render(p => p.Add(x => x.CurrentSeconds, 770d));
        Assert.Equal("12 minutes 40 seconds of 52 minutes 7 seconds", Text());

        cut.Render(p => p.Add(x => x.Chapters, SixChapters));
        Assert.Equal("12 minutes 50 seconds of 52 minutes 7 seconds, chapter 2 of 6, Leaving port", Text());

        cut.Render(p => p.Add(x => x.CurrentSeconds, 800d));
        cut.Render(p => p.Add(x => x.State, OdsMediaPlayerState.Paused));
        Assert.Equal("13 minutes 20 seconds of 52 minutes 7 seconds, chapter 2 of 6, Leaving port", Text());
    }

    // ── Round 2: the JS module's lifecycle ─────────────────────────────────────────────────────────

    [Fact]
    public async Task The_module_observes_the_line_and_binds_the_seek_keys_and_releases_both()
    {
        var module = ctx.JSInterop.SetupModule(OdsMediaPlayer.ModulePath);
        module.SetupVoid("observeWidth", _ => true).SetVoidResult();
        module.SetupVoid("unobserveWidth", _ => true).SetVoidResult();
        module.SetupVoid("bindSeek", _ => true).SetVoidResult();
        module.SetupVoid("unbindSeek", _ => true).SetVoidResult();
        var cut = ctx.Render<OdsMediaPlayer>(p => p.Add(x => x.Title, Episode).Add(x => x.DurationSeconds, (double?)3127));

        var key = module.Invocations["observeWidth"].Single().Arguments[0];
        Assert.Single(module.Invocations["bindSeek"]);
        Assert.Equal([OdsMediaPlayback.SeekStepSeconds, OdsMediaPlayback.SeekPageSeconds], module.Invocations["bindSeek"].Single().Arguments.Skip(1));

        // A layout change swaps the line: the old observer is released by key, the new line observed and re-bound.
        cut.Render(p => p.Add(x => x.Layout, OdsMediaPlayerLayout.Card));
        Assert.Equal(key, module.Invocations["unobserveWidth"].Single().Arguments[0]);
        Assert.Equal(2, module.Invocations["observeWidth"].Count);
        Assert.Equal(2, module.Invocations["bindSeek"].Count);

        // The minimal row has no seekable line: nothing to observe or bind.
        cut.Render(p => p.Add(x => x.Layout, OdsMediaPlayerLayout.Strip).Add(x => x.Density, OdsMediaPlayerDensity.Minimal));
        Assert.Equal(2, module.Invocations["unobserveWidth"].Count);
        Assert.Equal(2, module.Invocations["observeWidth"].Count);

        await cut.Instance.DisposeAsync();
        Assert.Equal(3, module.Invocations["unobserveWidth"].Count);
    }

    [Fact]
    public async Task A_failing_module_call_leaves_the_player_working_and_disposal_finishes()
    {
        var module = ctx.JSInterop.SetupModule(OdsMediaPlayer.ModulePath);
        module.SetupVoid("observeWidth", _ => true).SetException(new JSException("no ResizeObserver"));
        module.SetupVoid("unobserveWidth", _ => true).SetException(new JSException("gone"));
        module.SetupVoid("bindSeek", _ => true).SetVoidResult();
        module.SetupVoid("unbindSeek", _ => true).SetVoidResult();
        var seeks = new List<int>();
        var cut = ctx.Render<OdsMediaPlayer>(p => p
            .Add(x => x.Title, Episode)
            .Add(x => x.DurationSeconds, (double?)3127)
            .Add(x => x.Chapters, SixChapters)
            .Add(x => x.OnSeek, EventCallback.Factory.Create<int>(this, seeks.Add)));

        // No width ⇒ the line stays one segment, and the slider still seeks.
        Assert.Single(cut.FindAll(".odc-mplayer-seg"));
        cut.Find(".odc-mplayer-seek").Change("60");
        Assert.Equal([60], seeks);

        // A failed unobserve does not stop the unbind that follows it.
        await cut.Instance.DisposeAsync();
        Assert.NotEmpty(module.Invocations["unbindSeek"]);
    }
}
