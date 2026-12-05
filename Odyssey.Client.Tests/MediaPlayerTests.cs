using AngleSharp.Dom;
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
    public void Chapters_split_the_line_only_when_the_measured_width_allows()
    {
        var cut = Host((nameof(OdsMediaPlayer.Chapters), SixChapters));
        var player = cut.FindComponent<OdsMediaPlayer>();

        // Before the width is known the line is one segment.
        Assert.Single(cut.FindAll(".odc-mplayer-seg"));

        cut.InvokeAsync(() => player.Instance.OnLineWidth(400));
        Assert.Equal(6, cut.FindAll(".odc-mplayer-seg").Count);
        Assert.Contains("segmented", cut.Find(".odc-mplayer-line").ClassList);

        cut.InvokeAsync(() => player.Instance.OnLineWidth(60));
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
    public void Hovering_the_line_names_the_chapter_under_the_pointer()
    {
        var cut = Host((nameof(OdsMediaPlayer.Chapters), SixChapters));
        var player = cut.FindComponent<OdsMediaPlayer>();
        cut.InvokeAsync(() => player.Instance.OnLineWidth(400));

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
}
