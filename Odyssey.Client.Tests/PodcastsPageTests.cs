using System.Net;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Odyssey.ApiClient;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Components;
using Odyssey.Client.Pages.Internet;
using Odyssey.Dtos;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Internet;
using Xunit;
using static Odyssey.Client.Tests.NewsPageTestContext;

namespace Odyssey.Client.Tests;

/// <summary>
/// <c>/podcasts</c> (issue #559 §3.2; design system ui_kits/web/Podcasts.jsx): the header's sums over the podcast
/// blocks, the overview's tag and saved tiles, the card's chips and spoken forms, the Status filter, the deep link, the
/// audio actions with their claims, cooldown and focus, the Remove dialog, the archived refusal and the polling.
/// </summary>
public class PodcastsPageTests
{
    private static readonly string[] Listener =
        [.. AllNewsClaims, PermissionClaims.PodcastAudioCreate, PermissionClaims.PodcastAudioDelete];

    private static readonly string[] Guest = [PermissionClaims.NewsRead];

    private static readonly Guid TagId = Guid.NewGuid();

    internal static ExistingNewsFeed Podcast(string title, Action<ExistingNewsFeed>? edit = null)
    {
        var feed = NewsFeedsPageTests.Feed(title, f =>
        {
            f.Kind = NewsFeedKind.Podcast;
            f.Podcast = new NewsFeedPodcast { EpisodeCount = 10, SavedEpisodeCount = 4, StoredAudioCount = 1, StoredAudioBytes = 47L * 1024 * 1024 };
        });
        edit?.Invoke(feed);
        return feed;
    }

    internal static PodcastEpisodeSummary Episode(ExistingNewsFeed feed, string title, PodcastAudioState state = PodcastAudioState.None,
        Action<PodcastEpisodeSummary>? edit = null)
    {
        var episode = new PodcastEpisodeSummary
        {
            Id = Guid.NewGuid(),
            FeedId = feed.Id,
            FeedTitle = feed.DisplayTitle,
            Title = title,
            PublishedAtUtc = Now.UtcDateTime.AddHours(-5),
            SortAtUtc = Now.UtcDateTime.AddHours(-5),
            DurationSeconds = 3127,
            SeasonNumber = 2,
            EpisodeNumber = 14,
            Audio = new PodcastEpisodeAudioInfo
            {
                State = state,
                SizeBytes = state == PodcastAudioState.Stored ? 47L * 1024 * 1024 : null,
                ContentType = state == PodcastAudioState.Stored ? "audio/mpeg" : null,
            },
        };
        edit?.Invoke(episode);
        return episode;
    }

    private static PodcastEpisodeDetail Detail(PodcastEpisodeSummary e, Action<PodcastEpisodeDetail>? edit = null)
    {
        var detail = new PodcastEpisodeDetail
        {
            Id = e.Id,
            FeedId = e.FeedId,
            FeedTitle = e.FeedTitle,
            Title = e.Title,
            PublishedAtUtc = e.PublishedAtUtc,
            SortAtUtc = e.SortAtUtc,
            DurationSeconds = e.DurationSeconds,
            SeasonNumber = e.SeasonNumber,
            EpisodeNumber = e.EpisodeNumber,
            EpisodeType = e.EpisodeType,
            Audio = e.Audio,
            LastPlayedAtUtc = e.LastPlayedAtUtc,
            LastListenedAtUtc = e.LastListenedAtUtc,
            PlaybackPositionSeconds = e.PlaybackPositionSeconds,
            ArtworkId = e.ArtworkId,
            ArtworkSource = e.ArtworkSource,
            FeedCustomImageVersion = e.FeedCustomImageVersion,
            Description = "About it.",
        };
        edit?.Invoke(detail);
        return detail;
    }

    private sealed class Harness : IAsyncDisposable
    {
        public Harness(IReadOnlyList<ExistingNewsFeed> feeds, IReadOnlyList<PodcastEpisodeSummary> episodes, IReadOnlyList<string>? claims = null,
            List<ExistingNewsTag>? tags = null)
        {
            Context = new NewsPageTestContext(claims ?? Listener);
            Episodes = [.. episodes];
            Context.Podcasts.Setup(p => p.ListFeedsAsync(1, NewsLimits.MaxPageSize, It.IsAny<CancellationToken>()))
                .ReturnsAsync(Ok(new PagedResult<ExistingNewsFeed> { Items = [.. feeds], TotalCount = feeds.Count }));
            Context.NewsTags.Setup(n => n.ListAllAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>())).ReturnsAsync(Ok(tags ?? []));
            Context.Podcasts.Setup(p => p.ListEpisodesAsync(It.IsAny<PodcastEpisodeListFilter>(), It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((PodcastEpisodeListFilter filter, int _, string? _, CancellationToken _) =>
                {
                    Filters.Add(filter);
                    if (filter.AudioStates?.Count == PodcastAudioPoller.PolledStates.Count && filter.IncludeArchivedFeeds)
                    {
                        return PollResult ?? Ok(new PodcastEpisodePage { Items = [.. Episodes.Where(e => OdsInFlight(e.Audio.State))] });
                    }

                    return Ok(new PodcastEpisodePage { Items = [.. Episodes], TotalCount = Episodes.Count, AsOfUtc = Now.UtcDateTime });
                });
            Context.Podcasts.Setup(p => p.GetEpisodeAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((Guid id, CancellationToken _) => Details.TryGetValue(id, out var d) ? Ok(d)
                    : Episodes.FirstOrDefault(e => e.Id == id) is { } e ? Ok(Detail(e)) : Fail<PodcastEpisodeDetail>(HttpStatusCode.NotFound));
        }

        private static bool OdsInFlight(PodcastAudioState s) => Odyssey.Client.Components.OdsPodcastAudioState.InFlight(s);

        public NewsPageTestContext Context { get; }

        public List<PodcastEpisodeSummary> Episodes { get; }

        public Dictionary<Guid, PodcastEpisodeDetail> Details { get; } = [];

        public List<PodcastEpisodeListFilter> Filters { get; } = [];

        public ApiResult<PodcastEpisodePage>? PollResult { get; set; }

        public IRenderedComponent<Bunit.Rendering.ContainerFragment> Render(Guid? feedId = null)
        {
            if (feedId is { } id)
            {
                Context.Ctx.Services.GetRequiredService<Microsoft.AspNetCore.Components.NavigationManager>().NavigateTo($"podcasts?feedId={id}");
            }

            var cut = Context.Render<PodcastsPage>();
            cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".nw-loading")));
            return cut;
        }

        public ValueTask DisposeAsync() => Context.DisposeAsync();
    }

    private static string Polite(IRenderedComponent<Bunit.Rendering.ContainerFragment> cut) =>
        string.Concat(cut.FindAll("[aria-live=polite]").Select(e => e.TextContent));

    private static void Expand(IRenderedComponent<Bunit.Rendering.ContainerFragment> cut, PodcastEpisodeSummary episode)
    {
        cut.Find($"#pod-{episode.Id} .odc-record-trigger").Click();
        cut.WaitForElement($"#pod-{episode.Id} .pod-audio");
    }

    /// <summary>
    /// The element that performs <paramref name="action"/> on the episode's player card: Download to server and Try again
    /// sit in play's place, Play is the card's toggle, and the other actions are items of its ⋯ (opened here).
    /// </summary>
    private static AngleSharp.Dom.IElement Action(IRenderedComponent<Bunit.Rendering.ContainerFragment> cut, PodcastAudioAction action, PodcastEpisodeSummary episode)
    {
        switch (action)
        {
            case PodcastAudioAction.Download or PodcastAudioAction.Retry:
                return cut.Find($"#{PodcastAudioActions.ActionId(action, episode.Id)}");
            case PodcastAudioAction.Play:
                return cut.Find($"#{PodcastAudioActions.PlayerToggleId(episode.Id)}");
        }

        var label = MenuLabel(action);
        if (!cut.FindAll(".mud-menu-item").Any(i => i.TextContent.Contains(label, StringComparison.Ordinal)))
        {
            cut.Find($"#{PodcastAudioActions.PlayerActionsId(episode.Id)} button").Click();
            cut.WaitForElement("div.mud-menu-item");
        }

        return cut.FindAll(".mud-menu-item").First(i => i.TextContent.Contains(label, StringComparison.Ordinal));
    }

    private static string MenuLabel(PodcastAudioAction action) => action switch
    {
        PodcastAudioAction.Cancel => "Cancel download",
        PodcastAudioAction.Clear => "Clear",
        PodcastAudioAction.Save => "Save to device",
        PodcastAudioAction.Remove => "Remove from server",
        _ => throw new ArgumentOutOfRangeException(nameof(action)),
    };

    /// <summary>The labels in the episode's player ⋯, opening it; empty when the card has no ⋯.</summary>
    private static List<string> MenuLabels(IRenderedComponent<Bunit.Rendering.ContainerFragment> cut, PodcastEpisodeSummary episode)
    {
        var trigger = cut.FindAll($"#{PodcastAudioActions.PlayerActionsId(episode.Id)} button");
        if (trigger.Count == 0)
        {
            return [];
        }

        trigger[0].Click();
        cut.WaitForElement("div.mud-menu-item");
        return [.. cut.FindAll(".mud-menu-item .odc-menu-item-body > span:first-child").Select(e => e.TextContent.Trim())];
    }

    // ── Header and overview ────────────────────────────────────────────────────────────────────────

    [Fact] // issue #648 AC 6: the mark follows the server's ArtworkSource, through NewsFeedMarks
    public async Task An_episodes_mark_follows_its_artwork_source()
    {
        var version = Guid.NewGuid();
        var show = Podcast("Tidewater Talks", f => f.CustomImageVersion = version);
        var own = Episode(show, "Own art", edit: e => { e.ArtworkId = Guid.NewGuid(); e.ArtworkSource = EpisodeArtworkSource.Episode; e.FeedCustomImageVersion = version; });
        var custom = Episode(show, "Feed image", edit: e => { e.ArtworkId = Guid.NewGuid(); e.ArtworkSource = EpisodeArtworkSource.FeedCustomImage; e.FeedCustomImageVersion = version; });
        var none = Episode(show, "Nothing", edit: e => e.ArtworkSource = EpisodeArtworkSource.None);
        await using var page = new Harness([show], [own, custom, none]);
        page.Context.News.Setup(n => n.FeedCustomImageUrl(It.IsAny<Guid>(), It.IsAny<Guid>()))
            .Returns((Guid id, Guid v) => $"http://localhost/api/news-feeds/{id}/custom-image?v={v}");

        var cut = page.Render();

        var ownMark = cut.Find($"#pod-{own.Id} .odc-record-mark.img");
        Assert.DoesNotContain("ground", ownMark.ClassList);
        Assert.Equal($"http://localhost/api/podcast-artwork/{own.ArtworkId}/content?size=Small", ownMark.QuerySelector("img")!.GetAttribute("src"));
        var customMark = cut.Find($"#pod-{custom.Id} .odc-record-mark.img");
        Assert.Contains("ground", customMark.ClassList);
        Assert.Equal($"http://localhost/api/news-feeds/{show.Id}/custom-image?v={version}", customMark.QuerySelector("img")!.GetAttribute("src"));
        Assert.Empty(cut.FindAll($"#pod-{none.Id} .odc-record-mark.img"));
        Assert.Equal("podcasts", cut.Find($"#pod-{none.Id} .odc-record-mark .material-icons").TextContent.Trim());
    }

    [Fact]
    public async Task The_header_sums_every_podcast_and_the_overview_counts_tags_and_saved_episodes()
    {
        var tag = new ExistingNewsTag { NewsTagId = TagId, Name = "Local" };
        var live = Podcast("Tidewater Talks", f => f.TagIds = [TagId]);
        var archived = Podcast("Garden Hour", f => { f.ArchivedAtUtc = Now.UtcDateTime; f.IsActive = false; f.Health = NewsFeedHealth.Archived; });
        await using var page = new Harness([live, archived], [Episode(live, "One")], tags: [tag]);

        var cut = page.Render();

        Assert.Contains("2 podcasts · 2 episodes on the server (94.0 MB)", cut.Markup, StringComparison.Ordinal);
        var episodes = cut.FindAll(".odc-summary-grid > *").Single(t => t.TextContent.Contains("Episodes", StringComparison.Ordinal) && t.TextContent.Contains("Saved to a device", StringComparison.Ordinal));
        Assert.Contains("8", episodes.TextContent, StringComparison.Ordinal);
        Assert.Contains("12", episodes.TextContent, StringComparison.Ordinal);
        var byTags = cut.FindAll(".odc-summary-grid > *").Single(t => t.TextContent.Contains("By tags", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("Local", byTags.TextContent, StringComparison.Ordinal);
        Assert.Contains("No tag", byTags.TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task By_podcast_lists_every_active_podcast_by_its_episodes_and_totals_them()
    {
        var big = Podcast("Tidewater Talks", f => f.Podcast!.EpisodeCount = 30);
        var small = Podcast("Garden Hour");
        var paused = Podcast("Quiet Show", f => { f.IsActive = false; f.Health = NewsFeedHealth.Paused; f.Podcast!.EpisodeCount = 99; });
        await using var page = new Harness([small, big, paused], [Episode(big, "One")]);

        var cut = page.Render();

        var tile = cut.FindComponents<OdsBreakdownTile>().Single(t => t.Instance.Label == "By podcast");
        Assert.Equal([("Tidewater Talks", 30), ("Garden Hour", 10)], tile.Instance.Rows.Select(r => (r.Label, (int)r.Count)));
        Assert.Contains("40", tile.Find(".odc-breakdown-total").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task No_podcasts_offers_new_podcast_with_the_claim_and_a_sentence_without()
    {
        await using (var page = new Harness([], []))
        {
            var cut = page.Render();
            Assert.Contains("No podcasts yet", cut.Markup, StringComparison.Ordinal);
            Assert.Contains(cut.FindAll("button"), b => b.TextContent.Contains("New podcast", StringComparison.Ordinal));
        }

        await using (var page = new Harness([], [], Guest))
        {
            var cut = page.Render();
            Assert.Contains("Ask an administrator or owner to add one.", cut.Markup, StringComparison.Ordinal);
            Assert.DoesNotContain(cut.FindAll("button"), b => b.TextContent.Contains("New podcast", StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_new_podcast_dialog_offers_tag_create_only_with_the_news_tags_create_claim(bool canCreateTags)
    {
        string[] claims = canCreateTags
            ? Listener
            : [.. Listener.Where(c => c != PermissionClaims.NewsTagsCreate)];
        await using var page = new Harness([], [], claims);
        var cut = page.Render();

        cut.FindAll("button").First(b => b.TextContent.Contains("New podcast", StringComparison.Ordinal)).Click();

        Assert.Equal(canCreateTags, cut.FindComponent<NewsFeedDialog>().Instance.CanCreateTags);
    }

    /// <summary>
    /// Issue #613: a tag created inline in the New podcast dialog exists even when the dialog is cancelled, so the
    /// page re-reads its tags on close and the next dialog offers it; a failed re-read keeps the list it had.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_tag_created_in_a_cancelled_dialog_is_offered_by_the_next_one(bool readSucceeds)
    {
        var known = new ExistingNewsTag { NewsTagId = Guid.NewGuid(), Name = "Known" };
        var minted = new ExistingNewsTag { NewsTagId = Guid.NewGuid(), Name = "Minted" };
        await using var page = new Harness([], []);
        var lists = 0;
        page.Context.NewsTags.Setup(n => n.ListAllAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => ++lists == 1 ? Ok(new List<ExistingNewsTag> { known })
                : readSucceeds ? Ok(new List<ExistingNewsTag> { known, minted })
                : ApiResult<List<ExistingNewsTag>>.Failure(HttpStatusCode.InternalServerError, new ApiProblem { Status = 500 }));
        var cut = page.Render();

        cut.FindAll("button").First(b => b.TextContent.Contains("New podcast", StringComparison.Ordinal)).Click();
        var dialog = cut.FindComponent<NewsFeedDialog>();
        await cut.InvokeAsync(() => dialog.Instance.OnTagsCreated.InvokeAsync([known.NewsTagId]));
        Assert.Equal(1, lists);
        // The real create drops the catalogue's cached tags (TagQuickCreate.InvalidateCachedTags).
        page.Context.Ctx.Services.GetRequiredService<Odyssey.Client.Services.INewsCatalogueCache>().InvalidateTags();
        await cut.InvokeAsync(() => dialog.Instance.OnTagsCreated.InvokeAsync([minted.NewsTagId]));
        await cut.InvokeAsync(() => dialog.Instance.OpenChanged.InvokeAsync(false));

        cut.WaitForAssertion(() => Assert.Equal(2, lists));
        cut.FindAll("button").First(b => b.TextContent.Contains("New podcast", StringComparison.Ordinal)).Click();
        var offered = cut.FindComponent<NewsFeedDialog>().Instance.Tags.Select(t => t.Name).ToList();
        Assert.Equal(readSucceeds ? ["Known", "Minted"] : ["Known"], offered);
    }

    // ── Cards ──────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_card_shows_its_state_saved_and_type_chips_and_reads_each_abbreviation_once()
    {
        var feed = Podcast("Tidewater Talks");
        var episode = Episode(feed, "Fog horns", PodcastAudioState.Stored, e =>
        {
            e.LastPlayedAtUtc = Now.UtcDateTime.AddHours(-1);
            e.EpisodeType = PodcastEpisodeType.Bonus;
            e.Explicit = true;
        });
        await using var page = new Harness([feed], [episode]);

        var cut = page.Render();

        var card = cut.Find($"#pod-{episode.Id}");
        Assert.Contains("On the server", card.QuerySelector(".odc-podaudio")!.TextContent, StringComparison.Ordinal);
        var chips = card.QuerySelectorAll(".odc-chip").Select(c => c.TextContent.Trim()).ToList();
        Assert.Contains("Saved to a device", chips.Single(c => c.Contains("Saved", StringComparison.Ordinal)), StringComparison.Ordinal);
        Assert.Contains("Bonus", chips);
        Assert.Contains("Explicit", chips);
        Assert.Contains(card.QuerySelectorAll("[aria-hidden=true]"), e => e.TextContent == "52 min");
        Assert.Contains(card.QuerySelectorAll(".odc-sr-only"), e => e.TextContent == "52 minutes");
        Assert.Contains(card.QuerySelectorAll(".odc-sr-only"), e => e.TextContent == "Season 2, episode 14");
        Assert.Equal("3", card.QuerySelector("[role=heading]")!.GetAttribute("aria-level"));
    }

    [Fact]
    public async Task Open_the_audio_panel_tiles_and_sections_follow_the_fixed_order()
    {
        var feed = Podcast("Tidewater Talks");
        var episode = Episode(feed, "Logbooks", PodcastAudioState.Stored, e => e.LastPlayedAtUtc = Now.UtcDateTime.AddHours(-1));
        await using var page = new Harness([feed], [episode]);
        page.Details[episode.Id] = Detail(episode, d =>
        {
            d.ShowNotes = "Notes.";
            d.Chapters = [new() { StartMs = 724_000, Title = "The winter of 1881", Url = "https://show.example/1881" }];
            d.ChaptersSource = PodcastChapterSource.Json;
        });

        var cut = page.Render();
        Expand(cut, episode);

        cut.WaitForAssertion(() => Assert.Contains("Chapters", cut.Markup, StringComparison.OrdinalIgnoreCase));
        var card = cut.Find($"#pod-{episode.Id}");
        Assert.Contains("On the server · 47.0 MB · MP3.", card.QuerySelector(".odc-mplayer-status")!.TextContent, StringComparison.Ordinal);
        Assert.Contains("Last saved to a device", card.TextContent, StringComparison.Ordinal);
        var headings = card.QuerySelectorAll("[aria-level='4']").Select(h => h.TextContent.Trim()).ToList();
        Assert.Equal(["Chapters"], headings);
        var tiles = card.QuerySelectorAll(".pod-text-tiles .odc-infotile.wide .odc-infotile-k").Select(k => k.TextContent.Trim()).ToList();
        Assert.Equal(["About this episode", "Show notes"], tiles);
        Assert.Contains("From the publisher’s chapter file", card.TextContent, StringComparison.Ordinal);
        Assert.Equal("PT12M4S", card.QuerySelector(".pod-chapter time")!.GetAttribute("datetime"));
    }

    [Fact]
    public async Task An_episode_card_sits_in_the_neutral_tile_wrapper()
    {
        var feed = Podcast("Tidewater Talks");
        var episode = Episode(feed, "Logbooks", PodcastAudioState.Stored);
        await using var page = new Harness([feed], [episode]);

        var cut = page.Render();
        Expand(cut, episode);

        // podcasts.css .pod-card-wrap resets the info tiles' accent, so only the record carries the audio state's tone.
        var card = cut.Find($"#pod-{episode.Id}");
        Assert.Equal("pod-card-wrap", card.ParentElement!.ClassName);
        Assert.NotEmpty(card.QuerySelectorAll(".odc-infotile"));
    }

    [Fact]
    public async Task A_guest_sees_states_play_and_save_to_device_only()
    {
        var feed = Podcast("Tidewater Talks");
        var stored = Episode(feed, "Stored", PodcastAudioState.Stored);
        await using var page = new Harness([feed], [stored], Guest);

        var cut = page.Render();
        Expand(cut, stored);

        // Play is news.read, like the stream it loads (#594 §3); a guest plays but never saves.
        Assert.Equal("Play, Stored", Action(cut, PodcastAudioAction.Play, stored).GetAttribute("aria-label"));
        Assert.Equal(["Save to device"], MenuLabels(cut, stored));
        Assert.DoesNotContain("Last saved to a device", cut.Find($"#pod-{stored.Id}").TextContent, StringComparison.Ordinal);
    }

    // ── Filters and the deep link ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_restored_status_maps_to_audio_states_and_the_saved_member()
    {
        var feed = Podcast("Tidewater Talks");
        await using var page = new Harness([feed], [Episode(feed, "One")]);
        page.Context.State.Setup(s => s.LoadAsync<PodcastsPage.PodcastsPageState>(PodcastsPage.PageStateKey))
            .ReturnsAsync(new PodcastsPage.PodcastsPageState { Statuses = ["Stored", PodcastsPage.SavedKey, "Bogus"] });

        page.Render();

        var filter = page.Filters[0];
        Assert.Equal([PodcastAudioState.Stored], filter.AudioStates);
        Assert.True(filter.SavedToDevice);
        Assert.False(filter.IncludeArchivedFeeds);
    }

    [Theory]
    [InlineData(new[] { PodcastsPage.SavedKey }, true)]
    [InlineData(new[] { PodcastsPage.UnsavedKey }, false)]
    [InlineData(new[] { PodcastsPage.SavedKey, PodcastsPage.UnsavedKey }, null)]
    [InlineData(new string[0], null)]
    public async Task The_page_sends_the_device_members_and_the_search_on_its_list_query(string[] statuses, bool? saved)
    {
        var feed = Podcast("Tidewater Talks");
        await using var page = new Harness([feed], [Episode(feed, "One")]);
        page.Context.State.Setup(s => s.LoadAsync<PodcastsPage.PodcastsPageState>(PodcastsPage.PageStateKey))
            .ReturnsAsync(new PodcastsPage.PodcastsPageState { Statuses = [.. statuses], Search = "  ferry  " });

        page.Render();

        var filter = page.Filters[0];
        Assert.Equal(saved, filter.SavedToDevice);
        Assert.Null(filter.AudioStates);
        Assert.Equal("ferry", filter.Search);
    }

    [Theory]
    [InlineData(new[] { PodcastsPage.NewKey }, true)]
    [InlineData(new[] { PodcastsPage.SeenKey }, false)]
    [InlineData(new[] { PodcastsPage.NewKey, PodcastsPage.SeenKey }, null)]
    [InlineData(new[] { PodcastsPage.SavedKey }, null)]
    public async Task The_page_sends_the_new_members_on_its_list_query(string[] statuses, bool? isNew)
    {
        var feed = Podcast("Tidewater Talks");
        await using var page = new Harness([feed], [Episode(feed, "One")]);
        page.Context.State.Setup(s => s.LoadAsync<PodcastsPage.PodcastsPageState>(PodcastsPage.PageStateKey))
            .ReturnsAsync(new PodcastsPage.PodcastsPageState { Statuses = [.. statuses] });

        page.Render();

        Assert.Equal(isNew, page.Filters[0].IsNew);
    }

    [Fact]
    public async Task A_deep_link_preselects_its_podcast_and_a_non_podcast_id_is_dropped()
    {
        var feed = Podcast("Tidewater Talks");
        await using (var page = new Harness([feed], [Episode(feed, "One")]))
        {
            page.Render(feed.Id);
            Assert.Equal([feed.Id], page.Filters[0].FeedIds);
        }

        await using (var page = new Harness([feed], [Episode(feed, "One")]))
        {
            page.Render(Guid.NewGuid());
            Assert.Null(page.Filters[0].FeedIds);
        }
    }

    // ── Audio actions ──────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Download_to_server_queues_moves_focus_to_the_menu_holding_cancel_and_says_so()
    {
        var feed = Podcast("Tidewater Talks");
        var episode = Episode(feed, "Ferry timetables");
        await using var page = new Harness([feed], [episode]);
        page.Context.Podcasts.Setup(p => p.RequestAudioAsync(episode.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(new PodcastEpisodeAudioInfo { State = PodcastAudioState.Queued, RequestedBy = PodcastAudioRequestedBy.User }));

        var cut = page.Render();
        Expand(cut, episode);
        Assert.Equal("Download to server, Ferry timetables", Action(cut, PodcastAudioAction.Download, episode).GetAttribute("aria-label"));
        Action(cut, PodcastAudioAction.Download, episode).Click();

        cut.WaitForAssertion(() => Assert.Contains("Queued for download to the server.", cut.Find($"#pod-{episode.Id} .odc-mplayer-status").TextContent, StringComparison.Ordinal));
        cut.WaitForAssertion(() => Assert.Contains("Queued for download to the server.", Polite(cut), StringComparison.Ordinal));
        Assert.Contains(page.Context.Ctx.JSInterop.Invocations, i => i.Identifier == "odsFocusFirstIn"
            && Equals(i.Arguments[0], PodcastAudioActions.PlayerActionsId(episode.Id)));
    }

    [Fact]
    public async Task During_the_cooldown_download_is_aria_disabled_and_described_then_comes_back_and_is_announced()
    {
        var feed = Podcast("Tidewater Talks");
        var episode = Episode(feed, "Season three", edit: e => e.Audio.RequestAvailableAtUtc = Now.UtcDateTime.AddMinutes(14));
        await using var page = new Harness([feed], [episode]);

        var cut = page.Render();
        Expand(cut, episode);

        var button = Action(cut, PodcastAudioAction.Download, episode);
        Assert.Equal("true", button.GetAttribute("aria-disabled"));
        Assert.Equal($"pod-cd-{episode.Id}", button.GetAttribute("aria-describedby"));
        Assert.Contains("Available again at", cut.Find($"#pod-cd-{episode.Id}").TextContent, StringComparison.Ordinal);
        button.Click();
        page.Context.Podcasts.Verify(p => p.RequestAudioAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);

        page.Context.Time.Advance(TimeSpan.FromMinutes(15));

        cut.WaitForAssertion(() => Assert.Null(Action(cut, PodcastAudioAction.Download, episode).GetAttribute("aria-disabled")));
        Assert.Empty(cut.FindAll($"#pod-cd-{episode.Id}"));
        cut.WaitForAssertion(() => Assert.Contains("Download to server is available again for Season three.", Polite(cut), StringComparison.Ordinal));
    }

    [Fact]
    public async Task Remove_from_server_confirms_then_toasts_and_shows_the_cooldown()
    {
        var feed = Podcast("Tidewater Talks");
        var episode = Episode(feed, "Logbooks", PodcastAudioState.Stored);
        await using var page = new Harness([feed], [episode]);
        page.Context.Podcasts.Setup(p => p.RemoveAudioAsync(episode.Id, It.IsAny<CancellationToken>())).ReturnsAsync(ApiResult.Success(HttpStatusCode.NoContent));

        var cut = page.Render();
        Expand(cut, episode);
        Action(cut, PodcastAudioAction.Remove, episode).Click();
        cut.WaitForAssertion(() => Assert.Contains("Remove audio from the server?", cut.Markup, StringComparison.Ordinal));
        var body = cut.Find(".odc-confirm-body");
        Assert.Equal("Logbooks", body.QuerySelector("strong > bdi")!.TextContent);
        Assert.StartsWith("Logbooks. The episode, its show notes and chapters stay.", body.TextContent, StringComparison.Ordinal);
        page.Details[episode.Id] = Detail(episode, d => d.Audio = new PodcastEpisodeAudioInfo
        {
            State = PodcastAudioState.None,
            RequestAvailableAtUtc = Now.UtcDateTime.AddMinutes(10),
        });

        cut.FindAll(".mud-dialog button").Single(b => b.TextContent.Trim().EndsWith("Remove", StringComparison.Ordinal)).Click();

        cut.WaitForAssertion(() => Assert.Contains("Audio removed from the server.", cut.Markup, StringComparison.Ordinal));
        cut.WaitForAssertion(() => Assert.Equal("true", Action(cut, PodcastAudioAction.Download, episode).GetAttribute("aria-disabled")));
        page.Context.Podcasts.Verify(p => p.RemoveAudioAsync(episode.Id, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task No_matches_offers_clear_filters_only_while_a_filter_is_active()
    {
        var feed = Podcast("Tidewater Talks");
        await using (var page = new Harness([feed], []))
        {
            var cut = page.Render();
            Assert.Contains("No episodes match these filters", cut.Markup, StringComparison.Ordinal);
            Assert.DoesNotContain(cut.FindAll("button"), b => b.TextContent.Contains("Clear filters", StringComparison.Ordinal));
        }

        await using (var page = new Harness([feed], []))
        {
            page.Context.State.Setup(s => s.LoadAsync<PodcastsPage.PodcastsPageState>(PodcastsPage.PageStateKey))
                .ReturnsAsync(new PodcastsPage.PodcastsPageState { Search = "ferry" });
            var cut = page.Render();
            Assert.Contains("No episodes match these filters", cut.Markup, StringComparison.Ordinal);
            Assert.Contains(cut.FindAll("button"), b => b.TextContent.Contains("Clear filters", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task An_archived_podcast_refusal_is_a_card_alert_with_a_link_to_feeds()
    {
        var feed = Podcast("Garden Hour");
        var episode = Episode(feed, "Pruning");
        await using var page = new Harness([feed], [episode]);
        page.Context.Podcasts.Setup(p => p.RequestAudioAsync(episode.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Fail<PodcastEpisodeAudioInfo>(HttpStatusCode.UnprocessableEntity, NewsErrorCodes.FeedInactive));

        var cut = page.Render();
        Expand(cut, episode);
        Action(cut, PodcastAudioAction.Download, episode).Click();

        cut.WaitForAssertion(() => Assert.Contains("This podcast is paused or archived. Resume or unarchive it on the Feeds page to download audio.",
            cut.Find($"#pod-{episode.Id} [role=alert]").TextContent, StringComparison.Ordinal));
        Assert.Equal($"news-feeds?state=All&reveal={feed.Id}", cut.Find($"#pod-{episode.Id} [role=alert] a").GetAttribute("href"));
    }

    [Fact]
    public async Task The_pressed_action_stays_focusable_while_its_request_runs()
    {
        var feed = Podcast("Tidewater Talks");
        var episode = Episode(feed, "Ferry timetables");
        await using var page = new Harness([feed], [episode]);
        var pending = new TaskCompletionSource<ApiResult<PodcastEpisodeAudioInfo>>();
        page.Context.Podcasts.Setup(p => p.RequestAudioAsync(episode.Id, It.IsAny<CancellationToken>())).Returns(pending.Task);

        var cut = page.Render();
        Expand(cut, episode);
        Action(cut, PodcastAudioAction.Download, episode).Click();

        cut.WaitForAssertion(() =>
        {
            var button = Action(cut, PodcastAudioAction.Download, episode);
            Assert.Equal("true", button.GetAttribute("aria-disabled"));
            Assert.False(button.HasAttribute("disabled"));
        });
        Action(cut, PodcastAudioAction.Download, episode).Click();
        page.Context.Podcasts.Verify(p => p.RequestAudioAsync(episode.Id, It.IsAny<CancellationToken>()), Times.Once);

        pending.SetResult(Fail<PodcastEpisodeAudioInfo>(HttpStatusCode.InternalServerError));
        cut.WaitForAssertion(() => Assert.Null(Action(cut, PodcastAudioAction.Download, episode).GetAttribute("aria-disabled")));
    }

    [Fact]
    public async Task Save_to_device_downloads_natively_never_requests_and_rereads_the_saved_episode()
    {
        var feed = Podcast("Tidewater Talks");
        var episode = Episode(feed, "Logbooks", PodcastAudioState.Stored);
        await using var page = new Harness([feed], [episode]);
        var url = $"api/podcast-episodes/{episode.Id}/audio";
        page.Context.Podcasts.Setup(p => p.AudioUrl(episode.Id)).Returns(url);

        var cut = page.Render();
        Expand(cut, episode);
        Assert.DoesNotContain("Saved to a device", cut.Find($"#pod-{episode.Id}").TextContent, StringComparison.Ordinal);
        page.Details[episode.Id] = Detail(episode, d => d.LastPlayedAtUtc = Now.UtcDateTime);
        Action(cut, PodcastAudioAction.Save, episode).Click();

        // A menu item awaits its menu's close before it raises OnClick, so the download lands after Click returns.
        cut.WaitForAssertion(() => page.Context.Transfer.Verify(t => t.DownloadAsync(url), Times.Once));
        page.Context.Podcasts.Verify(p => p.RequestAudioAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        cut.WaitForAssertion(() => Assert.Contains("Saved to a device", cut.Find($"#pod-{episode.Id}").TextContent, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict, NewsErrorCodes.PodcastAudioBusy, "The audio is downloading right now. Try again when it’s finished.")]
    [InlineData(HttpStatusCode.TooManyRequests, NewsErrorCodes.PodcastAudioCooldown, "You can try again at ")]
    [InlineData((HttpStatusCode)507, NewsErrorCodes.PodcastAudioQuotaReached, "The audio storage limit is reached. Remove audio from the server, or ask an administrator to raise the limit in Settings.")]
    [InlineData(HttpStatusCode.Forbidden, null, "You no longer have permission to do this.")]
    [InlineData(HttpStatusCode.InternalServerError, null, "Couldn’t do that. Try again.")]
    public async Task A_refused_download_is_a_card_alert_naming_why(HttpStatusCode status, string? code, string text)
    {
        var feed = Podcast("Garden Hour");
        var episode = Episode(feed, "Pruning");
        await using var page = new Harness([feed], [episode]);
        page.Context.Podcasts.Setup(p => p.RequestAudioAsync(episode.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Fail<PodcastEpisodeAudioInfo>(status, code, status == HttpStatusCode.TooManyRequests ? TimeSpan.FromMinutes(5) : null));

        var cut = page.Render();
        Expand(cut, episode);
        if (status == HttpStatusCode.TooManyRequests)
        {
            // The refusal re-reads the episode, whose cooldown then describes the button.
            page.Details[episode.Id] = Detail(episode, d => d.Audio = new PodcastEpisodeAudioInfo
            {
                State = PodcastAudioState.None,
                RequestAvailableAtUtc = Now.UtcDateTime.AddMinutes(5),
            });
        }

        Action(cut, PodcastAudioAction.Download, episode).Click();

        cut.WaitForAssertion(() => Assert.Contains(text, cut.Find($"#pod-{episode.Id} [role=alert]").TextContent, StringComparison.Ordinal));
        if (status == HttpStatusCode.TooManyRequests)
        {
            cut.WaitForAssertion(() => Assert.Contains("Available again at", cut.Find($"#pod-cd-{episode.Id}").TextContent, StringComparison.Ordinal));
            Assert.Equal("true", Action(cut, PodcastAudioAction.Download, episode).GetAttribute("aria-disabled"));
        }
    }

    [Fact]
    public async Task A_refusal_for_an_episode_that_is_gone_removes_its_card_and_says_so()
    {
        var feed = Podcast("Garden Hour");
        var episode = Episode(feed, "Pruning");
        await using var page = new Harness([feed], [episode]);
        page.Context.Podcasts.Setup(p => p.RequestAudioAsync(episode.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Fail<PodcastEpisodeAudioInfo>(HttpStatusCode.NotFound));

        var cut = page.Render();
        Expand(cut, episode);
        Action(cut, PodcastAudioAction.Download, episode).Click();

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll($"#pod-{episode.Id}")));
        cut.WaitForAssertion(() => Assert.Contains("This episode is no longer available.", Polite(cut), StringComparison.Ordinal));
    }

    [Fact]
    public async Task Cancel_releases_the_request_says_so_and_focuses_download()
    {
        var feed = Podcast("Tidewater Talks");
        var episode = Episode(feed, "Logbooks", PodcastAudioState.Queued);
        await using var page = new Harness([feed], [episode]);
        page.Context.Podcasts.Setup(p => p.RemoveAudioAsync(episode.Id, It.IsAny<CancellationToken>())).ReturnsAsync(ApiResult.Success(HttpStatusCode.NoContent));

        var cut = page.Render();
        Expand(cut, episode);
        page.Details[episode.Id] = Detail(episode, d => d.Audio = new PodcastEpisodeAudioInfo { State = PodcastAudioState.None });
        Action(cut, PodcastAudioAction.Cancel, episode).Click();

        cut.WaitForAssertion(() => Assert.Contains("Download cancelled.", Polite(cut), StringComparison.Ordinal));
        cut.WaitForAssertion(() => Assert.Contains("Not downloaded", cut.Find($"#pod-{episode.Id} .odc-podaudio").TextContent, StringComparison.Ordinal));
        Assert.Contains(page.Context.Ctx.JSInterop.Invocations, i => i.Identifier == "odsFocusFirstIn"
            && Equals(i.Arguments[0], PodcastAudioActions.ActionId(PodcastAudioAction.Download, episode.Id)));
    }

    [Theory] // the Audio panel is one player card in every state (design system docs/components-podcasts.md)
    [InlineData(PodcastAudioState.None, "Not downloaded to the server.", false, false, "Download to server", new string[0])]
    [InlineData(PodcastAudioState.Queued, "Queued for download to the server.", true, false, null, new[] { "Cancel download" })]
    [InlineData(PodcastAudioState.Downloading, "Downloading to the server…", true, true, null, new string[0])]
    [InlineData(PodcastAudioState.Deferred, "Waiting: the audio storage limit is reached.", true, false, null, new[] { "Cancel download" })]
    [InlineData(PodcastAudioState.Failed, "Couldn’t download:", false, false, "Try again", new[] { "Clear" })]
    public async Task Each_audio_state_is_the_player_cards_status_primary_action_and_menu(
        PodcastAudioState state, string status, bool info, bool busy, string? primary, string[] menu)
    {
        var feed = Podcast("Tidewater Talks");
        var episode = Episode(feed, "Logbooks", state, e =>
        {
            e.Audio.DeferredReason = state == PodcastAudioState.Deferred ? PodcastAudioDeferredReason.AudioQuota : null;
            e.Audio.FailureKind = state == PodcastAudioState.Failed ? PodcastAudioFailureKind.TooLarge : null;
        });
        await using var page = new Harness([feed], [episode]);

        var cut = page.Render();
        Expand(cut, episode);

        var line = cut.Find($"#{PodcastAudioActions.StatusId(episode.Id)}");
        Assert.Contains(status, line.TextContent, StringComparison.Ordinal);
        Assert.Equal(info, line.ClassList.Contains("info"));
        Assert.Equal(busy, line.QuerySelector(".odc-mplayer-status-spin") is not null);
        if (primary is null)
        {
            Assert.Empty(cut.FindAll($"#pod-{episode.Id} .odc-mplayer-primary"));
            Assert.Equal("true", cut.Find($"#{PodcastAudioActions.PlayerToggleId(episode.Id)}").GetAttribute("aria-disabled"));
        }
        else
        {
            Assert.Equal($"{primary}, Logbooks", cut.Find($"#pod-{episode.Id} .odc-mplayer-primary").GetAttribute("aria-label"));
        }

        Assert.Equal(menu, MenuLabels(cut, episode));
    }

    [Fact] // without podcast-audio.create / .delete the requests are absent, not disabled
    public async Task A_guest_sees_a_failed_download_with_no_request_and_no_menu()
    {
        var feed = Podcast("Tidewater Talks");
        var episode = Episode(feed, "Logbooks", PodcastAudioState.Failed, e => e.Audio.FailureKind = PodcastAudioFailureKind.TooLarge);
        await using var page = new Harness([feed], [episode], Guest);

        var cut = page.Render();
        Expand(cut, episode);

        Assert.Empty(cut.FindAll($"#pod-{episode.Id} .odc-mplayer-primary"));
        Assert.Empty(MenuLabels(cut, episode));
    }

    [Fact] // a pending Cancel spins the status line; a second request meanwhile is ignored
    public async Task A_pending_cancel_spins_the_status_and_ignores_other_requests()
    {
        var feed = Podcast("Tidewater Talks");
        var episode = Episode(feed, "Logbooks", PodcastAudioState.Queued);
        await using var page = new Harness([feed], [episode]);
        var release = new TaskCompletionSource<ApiResult>();
        page.Context.Podcasts.Setup(p => p.RemoveAudioAsync(episode.Id, It.IsAny<CancellationToken>())).Returns(release.Task);

        var cut = page.Render();
        Expand(cut, episode);
        Action(cut, PodcastAudioAction.Cancel, episode).Click();

        cut.WaitForAssertion(() => Assert.NotNull(cut.Find($"#{PodcastAudioActions.StatusId(episode.Id)} .odc-mplayer-status-spin")));
        Action(cut, PodcastAudioAction.Cancel, episode).Click();
        page.Context.Podcasts.Verify(p => p.RemoveAudioAsync(episode.Id, It.IsAny<CancellationToken>()), Times.Once);

        page.Details[episode.Id] = Detail(episode, d => d.Audio = new PodcastEpisodeAudioInfo { State = PodcastAudioState.None });
        release.SetResult(ApiResult.Success(HttpStatusCode.NoContent));
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll($"#{PodcastAudioActions.StatusId(episode.Id)} .odc-mplayer-status-spin")));
    }

    [Fact]
    public async Task Cancel_after_the_claim_was_lost_is_a_card_alert_and_keeps_the_card()
    {
        var feed = Podcast("Tidewater Talks");
        var episode = Episode(feed, "Logbooks", PodcastAudioState.Deferred);
        await using var page = new Harness([feed], [episode]);
        page.Context.Podcasts.Setup(p => p.RemoveAudioAsync(episode.Id, It.IsAny<CancellationToken>())).ReturnsAsync(Fail(HttpStatusCode.Forbidden));

        var cut = page.Render();
        Expand(cut, episode);
        Action(cut, PodcastAudioAction.Cancel, episode).Click();

        cut.WaitForAssertion(() => Assert.Contains("You no longer have permission to do this.", cut.Find($"#pod-{episode.Id} [role=alert]").TextContent, StringComparison.Ordinal));
        Assert.Contains("Waiting for space", cut.Find($"#pod-{episode.Id} .odc-podaudio").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Try_again_on_a_failed_download_queues_it_again()
    {
        var feed = Podcast("Tidewater Talks");
        var episode = Episode(feed, "Logbooks", PodcastAudioState.Failed, e => e.Audio.FailureKind = PodcastAudioFailureKind.TooLarge);
        await using var page = new Harness([feed], [episode]);
        page.Context.Podcasts.Setup(p => p.RequestAudioAsync(episode.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(new PodcastEpisodeAudioInfo { State = PodcastAudioState.Queued, RequestedBy = PodcastAudioRequestedBy.User }));

        var cut = page.Render();
        Expand(cut, episode);
        Assert.Contains("Couldn’t download: the file is larger than the server allows.", cut.Find($"#pod-{episode.Id} .odc-mplayer-status").TextContent, StringComparison.Ordinal);
        Action(cut, PodcastAudioAction.Retry, episode).Click();

        cut.WaitForAssertion(() => Assert.Contains("Queued", cut.Find($"#pod-{episode.Id} .odc-podaudio").TextContent, StringComparison.Ordinal));
        page.Context.Podcasts.Verify(p => p.RequestAudioAsync(episode.Id, It.IsAny<CancellationToken>()), Times.Once);
    }

    // ── Polling ────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_poll_rereads_an_episode_that_left_the_in_flight_set_and_announces_it_once()
    {
        var feed = Podcast("Tidewater Talks");
        var episode = Episode(feed, "Logbooks", PodcastAudioState.Downloading);
        await using var page = new Harness([feed], [episode]);
        page.PollResult = Ok(new PodcastEpisodePage { Items = [] });
        page.Details[episode.Id] = Detail(episode, d => d.Audio = new PodcastEpisodeAudioInfo { State = PodcastAudioState.Stored, SizeBytes = 1024 * 1024, ContentType = "audio/mpeg" });

        var cut = page.Render();
        page.Context.Time.Advance(PodcastAudioPoller.ActiveInterval);

        cut.WaitForAssertion(() => Assert.Contains("On the server", cut.Find($"#pod-{episode.Id} .odc-podaudio").TextContent, StringComparison.Ordinal));
        var poll = page.Filters.Single(f => f.IncludeArchivedFeeds);
        Assert.Equal([feed.Id], poll.FeedIds);
        Assert.Equal(PodcastAudioPoller.PolledStates, poll.AudioStates);
        cut.WaitForAssertion(() => Assert.Contains("Logbooks is on the server and ready to save.", Polite(cut), StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_poll_into_downloading_moves_focus_out_of_the_vanished_menu_only_when_it_held_focus(bool menuFocused)
    {
        var feed = Podcast("Tidewater Talks");
        var queued = Episode(feed, "Logbooks", PodcastAudioState.Queued);
        await using var page = new Harness([feed], [queued]);
        page.PollResult = Ok(new PodcastEpisodePage { Items = [queued with { Audio = new PodcastEpisodeAudioInfo { State = PodcastAudioState.Downloading } }] });
        var actionsId = PodcastAudioActions.PlayerActionsId(queued.Id);
        page.Context.Ctx.JSInterop.Setup<string?>("odsFocusWithinAny", _ => true).SetResult(menuFocused ? actionsId : null);

        var cut = page.Render();
        Expand(cut, queued);
        Assert.Single(cut.FindAll($"#{actionsId}"));
        page.Context.Time.Advance(PodcastAudioPoller.ActiveInterval);

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll($"#{actionsId}")));
        cut.WaitForAssertion(() => Assert.Contains(page.Context.Ctx.JSInterop.Invocations, i => i.Identifier == "odsFocusWithinAny"));
        var toggle = PodcastAudioActions.PlayerToggleId(queued.Id);
        if (menuFocused)
        {
            cut.WaitForAssertion(() => Assert.Contains(page.Context.Ctx.JSInterop.Invocations,
                i => i.Identifier == "odsFocusFirstIn" && Equals(i.Arguments[0], toggle)));
        }
        else
        {
            Assert.DoesNotContain(page.Context.Ctx.JSInterop.Invocations, i => i.Identifier == "odsFocusFirstIn" && Equals(i.Arguments[0], toggle));
        }
    }

    [Fact]
    public async Task A_hidden_tab_pauses_polling_and_a_visible_one_resumes_it()
    {
        var feed = Podcast("Tidewater Talks");
        var episode = Episode(feed, "Logbooks", PodcastAudioState.Downloading);
        await using var page = new Harness([feed], [episode]);
        page.Context.Ctx.JSInterop.Setup<bool>("odsPageHidden").SetResult(true);

        var cut = page.Render();
        page.Context.Time.Advance(PodcastAudioPoller.ActiveInterval);
        cut.WaitForAssertion(() => Assert.Contains(page.Context.Ctx.JSInterop.Invocations, i => i.Identifier == "odsPageHidden"));
        Assert.DoesNotContain(page.Filters, f => f.IncludeArchivedFeeds);

        page.Context.Ctx.JSInterop.Setup<bool>("odsPageHidden").SetResult(false);
        page.Context.Time.Advance(PodcastAudioPoller.ActiveInterval);
        cut.WaitForAssertion(() => Assert.Single(page.Filters, f => f.IncludeArchivedFeeds));
    }

    [Fact]
    public async Task Three_failed_polls_put_the_line_on_in_flight_cards_and_check_again_retries()
    {
        var feed = Podcast("Tidewater Talks");
        var episode = Episode(feed, "Logbooks", PodcastAudioState.Queued);
        await using var page = new Harness([feed], [episode]);
        page.PollResult = Fail<PodcastEpisodePage>(HttpStatusCode.InternalServerError);

        var cut = page.Render();
        Expand(cut, episode);
        page.Context.Time.Advance(PodcastAudioPoller.ActiveInterval);
        cut.WaitForAssertion(() => Assert.Equal(1, page.Filters.Count(f => f.IncludeArchivedFeeds)));
        Assert.DoesNotContain("Couldn’t refresh the download status.", cut.Markup, StringComparison.Ordinal);
        page.Context.Time.Advance(TimeSpan.FromSeconds(20));
        cut.WaitForAssertion(() => Assert.Equal(2, page.Filters.Count(f => f.IncludeArchivedFeeds)));
        page.Context.Time.Advance(TimeSpan.FromSeconds(40));

        cut.WaitForAssertion(() => Assert.Contains("Couldn’t refresh the download status.", cut.Find($"#pod-{episode.Id} .pod-audio").TextContent, StringComparison.Ordinal));
        cut.WaitForAssertion(() => Assert.Contains("Couldn’t refresh the download status.", Polite(cut), StringComparison.Ordinal));

        page.PollResult = null;
        cut.FindAll($"#pod-{episode.Id} .pod-audio-trouble button").Single().Click();
        cut.WaitForAssertion(() => Assert.DoesNotContain("Couldn’t refresh the download status.", cut.Find($"#pod-{episode.Id} .pod-audio").TextContent, StringComparison.Ordinal));
    }

    // ── In-browser playback (issue #594) ───────────────────────────────────────────────────────────

    private static Bunit.BunitJSModuleInterop PlayerModule(Harness page, bool canPlay = true)
    {
        // The view's own module (seek keys, line width): loose, as it returns nothing the page reads.
        page.Context.Ctx.JSInterop.SetupModule(Odyssey.Client.Components.OdsMediaPlayer.ModulePath).Mode = JSRuntimeMode.Loose;
        var module = page.Context.Ctx.JSInterop.SetupModule(Odyssey.Client.Pages.Internet.PodcastPlaybackSession.ModulePath);
        module.Setup<bool>("canPlay", _ => true).SetResult(canPlay);
        module.Setup<string>("start", _ => true).SetResult("ok");
        module.Setup<string>("play", _ => true).SetResult("ok");
        module.Setup<int>("readVolume", _ => true).SetResult(80);
        page.Context.Podcasts.Setup(p => p.AudioStreamUrl(It.IsAny<Guid>())).Returns((Guid id) => $"http://localhost/api/podcast-episodes/{id}/audio/stream");
        page.Context.Podcasts.Setup(p => p.AudioStreamPathPattern).Returns("^/api/podcast-episodes/[0-9a-f-]{36}/audio/stream$");
        return module;
    }

    [Fact]
    public async Task Playback_an_idle_stored_card_sits_at_the_saved_position_and_offers_resume()
    {
        var feed = Podcast("Tidewater Talks");
        var stored = Episode(feed, "Logbooks", PodcastAudioState.Stored, e => { e.PlaybackPositionSeconds = 754; e.DurationSeconds = 3127; });
        await using var page = new Harness([feed], [stored]);
        PlayerModule(page);

        var cut = page.Render();
        Expand(cut, stored);

        var toggle = Action(cut, PodcastAudioAction.Play, stored);
        Assert.Equal("Resume from 12:34, Logbooks", toggle.GetAttribute("aria-label"));
        Assert.Null(toggle.GetAttribute("aria-disabled"));
        Assert.Equal("754", cut.Find($"#pod-{stored.Id} .odc-mplayer-seek").GetAttribute("value"));
        // No session yet: the level belongs to one, so there is no volume button.
        Assert.Empty(cut.FindAll($"#pod-{stored.Id} [aria-label^='Volume']"));
        Assert.Equal(["Save to device", "Remove from server"], MenuLabels(cut, stored));
    }

    [Fact] // a seek on the idle card starts the session at that position, not at the saved one
    public async Task Playback_a_seek_on_the_idle_card_starts_playback_there()
    {
        var feed = Podcast("Tidewater Talks");
        var stored = Episode(feed, "Logbooks", PodcastAudioState.Stored, e => { e.PlaybackPositionSeconds = 754; e.DurationSeconds = 3127; });
        await using var page = new Harness([feed], [stored]);
        var module = PlayerModule(page);

        var cut = page.Render();
        Expand(cut, stored);
        cut.Find($"#pod-{stored.Id} .odc-mplayer-seek").Change("1800");

        cut.WaitForAssertion(() => Assert.Contains(module.Invocations, i => i.Identifier == "start"));
        var start = module.Invocations.First(i => i.Identifier == "start");
        Assert.Contains("startAt = 1800", start.Arguments[1]!.ToString(), StringComparison.Ordinal);
        cut.WaitForAssertion(() => Assert.Equal("Pause, Logbooks", cut.Find($"#{PodcastAudioActions.PlayerToggleId(stored.Id)}").GetAttribute("aria-label")));
    }

    [Fact]
    public async Task Playback_a_chapter_pick_on_the_idle_card_starts_playback_at_the_chapter()
    {
        var feed = Podcast("Tidewater Talks");
        var stored = Episode(feed, "Logbooks", PodcastAudioState.Stored, e => e.DurationSeconds = 3127);
        await using var page = new Harness([feed], [stored]);
        page.Details[stored.Id] = Detail(stored, d => d.Chapters =
        [
            new() { StartMs = 0, Title = "Leaving port" },
            new() { StartMs = 724_000, Title = "The winter of 1881" },
        ]);
        var module = PlayerModule(page);

        var cut = page.Render();
        Expand(cut, stored);
        cut.WaitForElement($"#pod-{stored.Id} .odc-mplayer-tools .odc-popmenu-trigger").Click();
        cut.WaitForElement("[role=menuitemradio]");
        cut.FindAll("[role=menuitemradio]")[1].Click();

        cut.WaitForAssertion(() => Assert.Contains(module.Invocations, i => i.Identifier == "start"));
        var start = module.Invocations.First(i => i.Identifier == "start");
        Assert.Contains("startAt = 724", start.Arguments[1]!.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Playback_play_starts_the_stream_shows_the_player_and_announces_it()
    {
        var feed = Podcast("Tidewater Talks");
        var stored = Episode(feed, "Logbooks", PodcastAudioState.Stored, e => e.DurationSeconds = 3127);
        await using var page = new Harness([feed], [stored]);
        var module = PlayerModule(page);

        var cut = page.Render();
        Expand(cut, stored);
        Action(cut, PodcastAudioAction.Play, stored).Click();

        cut.WaitForElement($"#pod-{stored.Id} .odc-mplayer");
        Assert.Equal("Pause, Logbooks", cut.Find($"#{PodcastAudioActions.PlayerToggleId(stored.Id)}").GetAttribute("aria-label"));
        Assert.Empty(cut.FindAll($"#{PodcastAudioActions.ActionId(PodcastAudioAction.Play, stored.Id)}"));
        page.Context.Podcasts.Verify(p => p.AudioStreamUrl(stored.Id), Times.AtLeastOnce());
        page.Context.Podcasts.Verify(p => p.AudioUrl(It.IsAny<Guid>()), Times.Never());
        Assert.Contains(module.Invocations, i => i.Identifier == "start");
        cut.WaitForAssertion(() => Assert.Contains("Playing.", Polite(cut), StringComparison.Ordinal));
    }

    [Fact]
    public async Task Playback_a_collapsed_playing_card_shows_playing_and_a_pause_button()
    {
        var feed = Podcast("Tidewater Talks");
        var stored = Episode(feed, "Logbooks", PodcastAudioState.Stored, e => e.DurationSeconds = 3127);
        await using var page = new Harness([feed], [stored]);
        PlayerModule(page);

        var cut = page.Render();
        Expand(cut, stored);
        Action(cut, PodcastAudioAction.Play, stored).Click();
        cut.WaitForElement($"#pod-{stored.Id} .odc-mplayer");
        cut.Find($"#pod-{stored.Id} .odc-record-trigger").Click();

        cut.WaitForAssertion(() => Assert.Contains("Playing", cut.Find($"#pod-{stored.Id}").TextContent, StringComparison.Ordinal));
        Assert.Equal("Pause, Logbooks", cut.Find($"#{PodcastEpisodeCard.HeaderToggleId(stored.Id)}").GetAttribute("aria-label"));
    }

    [Fact]
    public async Task Playback_an_unsupported_format_disables_the_card_and_says_why()
    {
        var feed = Podcast("Tidewater Talks");
        var stored = Episode(feed, "Logbooks", PodcastAudioState.Stored, e => e.Audio.ContentType = "audio/ogg");
        await using var page = new Harness([feed], [stored]);
        var module = PlayerModule(page, canPlay: false);

        var cut = page.Render();
        Expand(cut, stored);
        Action(cut, PodcastAudioAction.Play, stored).Click();

        cut.WaitForElement($"#{PodcastAudioActions.UnsupportedId(stored.Id)}");
        // The card turns disabled; Save to device stays in its ⋯, which takes focus.
        Assert.Equal("true", cut.Find($"#{PodcastAudioActions.PlayerToggleId(stored.Id)}").GetAttribute("aria-disabled"));
        Assert.Contains(page.Context.Ctx.JSInterop.Invocations, i => i.Identifier == "odsFocusFirstIn"
            && Equals(i.Arguments[0], PodcastAudioActions.PlayerActionsId(stored.Id)));
        Assert.DoesNotContain(module.Invocations, i => i.Identifier == "start");
        cut.WaitForAssertion(() => Assert.Contains("can’t play this audio format", Polite(cut), StringComparison.Ordinal));
    }

    [Fact]
    public async Task Playback_a_finished_listen_shows_the_listened_chip_and_tile()
    {
        var feed = Podcast("Tidewater Talks");
        var stored = Episode(feed, "Logbooks", PodcastAudioState.Stored, e => e.LastListenedAtUtc = Now.UtcDateTime.AddDays(-1));
        await using var page = new Harness([feed], [stored]);
        PlayerModule(page);

        var cut = page.Render();
        Assert.Contains("Listened", cut.Find($"#pod-{stored.Id}").TextContent, StringComparison.Ordinal);
        Assert.DoesNotContain("Played", cut.Find($"#pod-{stored.Id}").TextContent, StringComparison.Ordinal);
        Expand(cut, stored);
        Assert.Contains("Last listened", cut.Find($"#pod-{stored.Id}").TextContent, StringComparison.Ordinal);
    }

    /// <summary>Chooses an item from the player's ⋯, where Save to device and Remove from server sit while it shows.</summary>
    private static void PlayerAction(IRenderedComponent<Bunit.Rendering.ContainerFragment> cut, PodcastEpisodeSummary episode, string label)
    {
        cut.Find($"#{PodcastAudioActions.PlayerActionsId(episode.Id)} button").Click();
        cut.WaitForElement("div.mud-menu-item");
        cut.FindAll(".mud-menu-item").First(i => i.TextContent.Contains(label, StringComparison.Ordinal)).Click();
    }

    private static void Play(IRenderedComponent<Bunit.Rendering.ContainerFragment> cut, PodcastEpisodeSummary episode)
    {
        Action(cut, PodcastAudioAction.Play, episode).Click();
        cut.WaitForElement($"#{PodcastAudioActions.PlayerToggleId(episode.Id)}");
    }

    [Fact] // the shared player shows the card's own mark: the feed's uploaded image, contained, never a feed URL
    public async Task Playback_the_player_card_shows_the_feeds_uploaded_image_and_the_episodes_chapters()
    {
        var version = Guid.NewGuid();
        var feed = Podcast("Tidewater Talks", f => f.CustomImageVersion = version);
        var stored = Episode(feed, "Logbooks", PodcastAudioState.Stored, e =>
        {
            e.DurationSeconds = 3127;
            e.FeedTitle = "Tidewater Talks";
            e.SeasonNumber = 1;
            e.EpisodeNumber = 23;
            e.PublishedAtUtc = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);
            e.ArtworkSource = EpisodeArtworkSource.FeedCustomImage;
            e.FeedCustomImageVersion = version;
        });
        await using var page = new Harness([feed], [stored]);
        page.Context.News.Setup(n => n.FeedCustomImageUrl(It.IsAny<Guid>(), It.IsAny<Guid>()))
            .Returns((Guid id, Guid v) => $"http://localhost/api/news-feeds/{id}/custom-image?v={v}");
        page.Details[stored.Id] = Detail(stored, d => d.Chapters =
        [
            new() { StartMs = 0, Title = "Leaving port" },
            new() { StartMs = 724_000, Title = "The winter of 1881" },
        ]);
        PlayerModule(page);

        var cut = page.Render();
        Expand(cut, stored);
        Play(cut, stored);

        var player = cut.Find($"#pod-{stored.Id} .odc-mplayer.card");
        var img = player.QuerySelector(".odc-mplayer-art img")!;
        Assert.Equal($"http://localhost/api/news-feeds/{feed.Id}/custom-image?v={version}", img.GetAttribute("src"));
        Assert.Contains("contain", img.ClassList);
        var sub = player.QuerySelector(".odc-mplayer-sub")!;
        Assert.Equal("Tidewater Talks", sub.QuerySelector("bdi")!.TextContent);
        Assert.Contains("Tidewater Talks · S1E23Season 1, episode 23 · ", sub.TextContent, StringComparison.Ordinal);
        Assert.Equal("1 Dec 2026", sub.QuerySelector("time")!.TextContent);
        cut.WaitForAssertion(() => Assert.StartsWith("Chapters, 1 of 2",
            cut.Find($"#pod-{stored.Id} .odc-mplayer-tools .odc-popmenu-trigger").GetAttribute("aria-label"), StringComparison.Ordinal));
    }

    [Fact]
    public async Task Playback_with_no_artwork_the_player_draws_the_podcasts_glyph()
    {
        var feed = Podcast("Tidewater Talks");
        var stored = Episode(feed, "Logbooks", PodcastAudioState.Stored, e => e.ArtworkSource = EpisodeArtworkSource.None);
        await using var page = new Harness([feed], [stored]);
        PlayerModule(page);

        var cut = page.Render();
        Expand(cut, stored);
        Play(cut, stored);

        var art = cut.Find($"#pod-{stored.Id} .odc-mplayer-art");
        Assert.Null(art.QuerySelector("img"));
        Assert.Equal("podcasts", art.TextContent.Trim());
    }

    [Theory] // Save to device and Remove from server leave the button row for the player's ⋯
    [InlineData(true)]
    [InlineData(false)]
    public async Task Playback_the_players_menu_holds_the_audio_actions_the_caller_may_use(bool canDelete)
    {
        var feed = Podcast("Tidewater Talks");
        var stored = Episode(feed, "Logbooks", PodcastAudioState.Stored);
        string[] claims = canDelete ? Listener : [.. Listener.Where(c => c != PermissionClaims.PodcastAudioDelete)];
        await using var page = new Harness([feed], [stored], claims);
        PlayerModule(page);

        var cut = page.Render();
        Expand(cut, stored);
        Play(cut, stored);

        Assert.Empty(cut.FindAll($"#{PodcastAudioActions.ActionId(PodcastAudioAction.Download, stored.Id)}"));
        Assert.Equal("More actions, Logbooks", cut.Find($"#{PodcastAudioActions.PlayerActionsId(stored.Id)} button").GetAttribute("aria-label"));
        cut.Find($"#{PodcastAudioActions.PlayerActionsId(stored.Id)} button").Click();
        cut.WaitForElement("div.mud-menu-item");
        var labels = cut.FindAll(".mud-menu-item .odc-menu-item-body > span:first-child")
            .Select(n => n.TextContent.Trim()).Where(t => t.Length > 0).ToList();
        Assert.Equal(canDelete ? ["Save to device", "Remove from server"] : ["Save to device"], labels);
    }

    [Theory] // the session's #594 states onto the shared player's
    [InlineData(OdsPodcastPlayerState.Loading, OdsMediaPlayerState.Loading)]
    [InlineData(OdsPodcastPlayerState.Playing, OdsMediaPlayerState.Playing)]
    [InlineData(OdsPodcastPlayerState.Paused, OdsMediaPlayerState.Paused)]
    [InlineData(OdsPodcastPlayerState.Buffering, OdsMediaPlayerState.Buffering)]
    [InlineData(OdsPodcastPlayerState.Blocked, OdsMediaPlayerState.Paused)]
    [InlineData(OdsPodcastPlayerState.Ended, OdsMediaPlayerState.Ended)]
    public void Playback_session_states_map_onto_the_shared_player(OdsPodcastPlayerState from, OdsMediaPlayerState to) =>
        Assert.Equal(to, PodcastAudioActions.PlayerState(from));

    [Theory] // only a network failure offers Try again; every other error blocks the toggle; unsupported is info
    [InlineData(OdsPodcastPlayerError.Network, false, true, false)]
    [InlineData(OdsPodcastPlayerError.Removed, false, false, true)]
    [InlineData(OdsPodcastPlayerError.Decode, false, false, true)]
    [InlineData(OdsPodcastPlayerError.Forbidden, false, false, true)]
    [InlineData(OdsPodcastPlayerError.Unsupported, true, false, true)]
    public void Playback_session_errors_map_onto_the_shared_player(OdsPodcastPlayerError error, bool info, bool retry, bool blocked)
    {
        var mapped = PodcastAudioActions.PlayerError(error, "OGG")!;
        Assert.Equal(OdsPodcastPlayback.ErrorText(error, "OGG"), mapped.Text);
        Assert.Equal((info, retry, blocked), (mapped.Info, mapped.Retry, mapped.Blocked));
        Assert.Null(PodcastAudioActions.PlayerError(null, "OGG"));
    }

    [Fact]
    public void Playback_the_players_status_is_the_line_then_the_save_note_or_nothing()
    {
        Assert.Null(PodcastAudioActions.PlayerStatus(null, OdsPodcastPlayerState.Playing, null));
        Assert.Equal("Press play to start.", PodcastAudioActions.PlayerStatus(null, OdsPodcastPlayerState.Blocked, null)!.Text);
        Assert.Equal("Finished. Listened just now. Couldn’t save your place.",
            PodcastAudioActions.PlayerStatus("Finished. Listened just now.", OdsPodcastPlayerState.Ended, OdsPodcastPlayerSaveNote.Trouble)!.Text);
        Assert.Equal("Your place isn’t being saved.", PodcastAudioActions.PlayerStatus(null, OdsPodcastPlayerState.Paused, OdsPodcastPlayerSaveNote.Off)!.Text);
    }

    [Fact] // a chapter's start is milliseconds on the wire and whole seconds at the player
    public async Task Playback_picking_a_chapter_seeks_to_its_start_in_seconds()
    {
        var feed = Podcast("Tidewater Talks");
        var stored = Episode(feed, "Logbooks", PodcastAudioState.Stored, e => e.DurationSeconds = 3127);
        await using var page = new Harness([feed], [stored]);
        page.Details[stored.Id] = Detail(stored, d => d.Chapters =
        [
            new() { StartMs = 0, Title = "Leaving port" },
            new() { StartMs = 724_000, Title = "The winter of 1881" },
        ]);
        var module = PlayerModule(page);

        var cut = page.Render();
        Expand(cut, stored);
        Play(cut, stored);
        cut.WaitForElement($"#pod-{stored.Id} .odc-mplayer-tools .odc-popmenu-trigger").Click();
        cut.WaitForElement(".odc-mplayer-chapter");
        cut.FindAll(".odc-mplayer-chapter")[1].Click();

        cut.WaitForAssertion(() => Assert.Contains(module.Invocations, i => i.Identifier == "seek" && Equals(i.Arguments[0], 724)));
    }

    [Theory] // Remove from server closes back onto where it was chosen: the player's ⋯, or the row's button
    [InlineData(true)]
    [InlineData(false)]
    public async Task Remove_returns_focus_to_where_it_was_chosen(bool playing)
    {
        var feed = Podcast("Tidewater Talks");
        var stored = Episode(feed, "Logbooks", PodcastAudioState.Stored);
        await using var page = new Harness([feed], [stored]);
        PlayerModule(page);

        var cut = page.Render();
        Expand(cut, stored);
        if (playing)
        {
            Play(cut, stored);
        }

        Action(cut, PodcastAudioAction.Remove, stored).Click();

        // Remove from server is in the card's ⋯ whether or not the episode plays.
        cut.WaitForAssertion(() => Assert.Contains("Remove audio from the server?", cut.Markup, StringComparison.Ordinal));
        Assert.Equal(PodcastAudioActions.PlayerActionsId(stored.Id), cut.FindComponent<OdsConfirmDialog>().Instance.ReturnFocusToId);
    }

    [Fact]
    public async Task Playback_play_moves_focus_to_the_players_toggle()
    {
        var feed = Podcast("Tidewater Talks");
        var stored = Episode(feed, "Logbooks", PodcastAudioState.Stored);
        await using var page = new Harness([feed], [stored]);
        PlayerModule(page);

        var cut = page.Render();
        Expand(cut, stored);
        Play(cut, stored);

        cut.WaitForAssertion(() => Assert.Contains(page.Context.Ctx.JSInterop.Invocations,
            i => i.Identifier == "odsFocusFirstIn" && Equals(i.Arguments[0], PodcastAudioActions.PlayerToggleId(stored.Id))));
    }

    [Fact]
    public async Task Playback_a_second_play_stops_and_saves_the_first()
    {
        var feed = Podcast("Tidewater Talks");
        var first = Episode(feed, "Logbooks", PodcastAudioState.Stored);
        var second = Episode(feed, "Fog horns", PodcastAudioState.Stored);
        await using var page = new Harness([feed], [first, second]);
        var module = PlayerModule(page);
        page.Context.Podcasts.Setup(p => p.SavePlaybackAsync(It.IsAny<Guid>(), It.IsAny<int?>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult.Success(HttpStatusCode.NoContent));

        var cut = page.Render();
        Expand(cut, first);
        Play(cut, first);
        Expand(cut, second);
        Play(cut, second);

        Assert.Contains(module.Invocations, i => i.Identifier == "stop");
        page.Context.Podcasts.Verify(p => p.SavePlaybackAsync(first.Id, It.IsAny<int?>(), false, It.IsAny<CancellationToken>()), Times.Once);
        Assert.Single(cut.FindAll(".odc-mplayer"));
        cut.WaitForAssertion(() => Assert.Contains("Paused Logbooks.", Polite(cut), StringComparison.Ordinal));
    }

    [Fact]
    public async Task Playback_removing_the_playing_episode_stops_it_before_the_request()
    {
        var feed = Podcast("Tidewater Talks");
        var stored = Episode(feed, "Logbooks", PodcastAudioState.Stored);
        await using var page = new Harness([feed], [stored]);
        var module = PlayerModule(page);
        var stoppedFirst = false;
        page.Context.Podcasts.Setup(p => p.RemoveAudioAsync(stored.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                stoppedFirst = module.Invocations.Any(i => i.Identifier == "stop");
                return ApiResult.Success(HttpStatusCode.NoContent);
            });

        var cut = page.Render();
        Expand(cut, stored);
        Play(cut, stored);
        PlayerAction(cut, stored, "Remove from server");
        cut.WaitForAssertion(() => Assert.Contains("Remove audio from the server?", cut.Markup, StringComparison.Ordinal));
        page.Details[stored.Id] = Detail(stored, d => d.Audio = new PodcastEpisodeAudioInfo { State = PodcastAudioState.None });
        cut.FindAll(".mud-dialog button").Single(b => b.TextContent.Trim().EndsWith("Remove", StringComparison.Ordinal)).Click();

        cut.WaitForAssertion(() => Assert.True(stoppedFirst));
        // The card stays, back in the not-downloaded state.
        cut.WaitForAssertion(() => Assert.Contains("Not downloaded to the server.", cut.Find($"#pod-{stored.Id} .odc-mplayer-status").TextContent, StringComparison.Ordinal));
    }

    [Fact] // stopping the session keeps the card and its ⋯, so a refusal closes focus back onto the ⋯
    public async Task Playback_a_failed_remove_stops_the_session_and_returns_focus_to_the_cards_menu()
    {
        var feed = Podcast("Tidewater Talks");
        var stored = Episode(feed, "Logbooks", PodcastAudioState.Stored);
        await using var page = new Harness([feed], [stored]);
        PlayerModule(page);
        page.Context.Podcasts.Setup(p => p.RemoveAudioAsync(stored.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Fail(HttpStatusCode.InternalServerError));

        var cut = page.Render();
        Expand(cut, stored);
        Play(cut, stored);
        PlayerAction(cut, stored, "Remove from server");
        cut.WaitForAssertion(() => Assert.Contains("Remove audio from the server?", cut.Markup, StringComparison.Ordinal));
        Assert.Equal(PodcastAudioActions.PlayerActionsId(stored.Id), cut.FindComponent<OdsConfirmDialog>().Instance.ReturnFocusToId);
        cut.FindAll(".mud-dialog button").Single(b => b.TextContent.Trim().EndsWith("Remove", StringComparison.Ordinal)).Click();

        cut.WaitForAssertion(() => Assert.Equal("Play, Logbooks", cut.Find($"#{PodcastAudioActions.PlayerToggleId(stored.Id)}").GetAttribute("aria-label")));
        Assert.Equal(PodcastAudioActions.PlayerActionsId(stored.Id), cut.FindComponent<OdsConfirmDialog>().Instance.ReturnFocusToId);
        Assert.NotNull(cut.Find($"#{PodcastAudioActions.PlayerActionsId(stored.Id)}"));
    }

    [Fact]
    public async Task Playback_an_episode_that_leaves_the_list_stops_and_says_so()
    {
        var feed = Podcast("Tidewater Talks");
        var stored = Episode(feed, "Logbooks", PodcastAudioState.Stored);
        await using var page = new Harness([feed], [stored]);
        var module = PlayerModule(page);
        page.Context.Transfer.Setup(t => t.DownloadAsync(It.IsAny<string>())).Returns(ValueTask.CompletedTask);

        var cut = page.Render();
        Expand(cut, stored);
        Play(cut, stored);
        // The server no longer has it: the re-read after Save to device is a 404 and the card goes.
        page.Episodes.Clear();
        PlayerAction(cut, stored, "Save to device");

        cut.WaitForAssertion(() => Assert.Contains(module.Invocations, i => i.Identifier == "stop"));
        cut.WaitForAssertion(() => Assert.Contains("Stopped Logbooks.", Polite(cut), StringComparison.Ordinal));
    }

    [Fact]
    public async Task Playback_the_open_playing_card_keeps_its_chip_and_leaves_the_toggle_to_the_player()
    {
        var feed = Podcast("Tidewater Talks");
        var stored = Episode(feed, "Logbooks", PodcastAudioState.Stored, e => e.DurationSeconds = 3127);
        await using var page = new Harness([feed], [stored]);
        var module = PlayerModule(page);
        List<string> Chips(IRenderedComponent<Bunit.Rendering.ContainerFragment> cut) =>
            [.. cut.FindAll($"#pod-{stored.Id} .odc-record-trigger .odc-chip").Select(c => c.TextContent)];

        var cut = page.Render();
        Expand(cut, stored);
        Assert.DoesNotContain(Chips(cut), c => c.Contains("Playing", StringComparison.Ordinal) || c.Contains("Paused", StringComparison.Ordinal));
        Play(cut, stored);

        cut.WaitForAssertion(() => Assert.Contains(Chips(cut), c => c.Contains("Playing", StringComparison.Ordinal)));
        Assert.Empty(cut.FindAll($"#{PodcastEpisodeCard.HeaderToggleId(stored.Id)}"));

        var self = (Microsoft.JSInterop.DotNetObjectReference<PodcastPlaybackSession>)module.Invocations.First(i => i.Identifier == "start").Arguments[0]!;
        await cut.InvokeAsync(() => self.Value.OnPlayerEvent("pause", 12, 3127, null));
        cut.WaitForAssertion(() => Assert.Contains(Chips(cut), c => c.Contains("Paused", StringComparison.Ordinal)));

        await cut.InvokeAsync(() => self.Value.OnPlayerEvent("error", 12, 3127, "3"));

        // The open card's player explains an error, so the header does not also claim a state.
        cut.WaitForAssertion(() => Assert.DoesNotContain(Chips(cut), c => c.Contains("Playing", StringComparison.Ordinal) || c.Contains("Paused", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Playback_a_listen_that_reached_the_end_shows_no_playback_chip()
    {
        var feed = Podcast("Tidewater Talks");
        var stored = Episode(feed, "Logbooks", PodcastAudioState.Stored, e => e.DurationSeconds = 3127);
        await using var page = new Harness([feed], [stored]);
        var module = PlayerModule(page);
        var cut = page.Render();
        Expand(cut, stored);
        Play(cut, stored);
        cut.WaitForAssertion(() => Assert.Contains("Playing", cut.Find($"#pod-{stored.Id} .odc-record-trigger").TextContent, StringComparison.Ordinal));

        var self = (Microsoft.JSInterop.DotNetObjectReference<PodcastPlaybackSession>)module.Invocations.First(i => i.Identifier == "start").Arguments[0]!;
        await cut.InvokeAsync(() => self.Value.OnPlayerEvent("ended", 3127, 3127, null));

        cut.WaitForAssertion(() =>
        {
            var header = cut.Find($"#pod-{stored.Id} .odc-record-trigger").TextContent;
            Assert.DoesNotContain("Playing", header, StringComparison.Ordinal);
            Assert.DoesNotContain("Paused", header, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task Playback_the_collapsed_cards_button_pauses()
    {
        var feed = Podcast("Tidewater Talks");
        var stored = Episode(feed, "Logbooks", PodcastAudioState.Stored);
        await using var page = new Harness([feed], [stored]);
        var module = PlayerModule(page);

        var cut = page.Render();
        Expand(cut, stored);
        Play(cut, stored);
        cut.Find($"#pod-{stored.Id} .odc-record-trigger").Click();
        cut.WaitForElement($"#{PodcastEpisodeCard.HeaderToggleId(stored.Id)}").Click();

        cut.WaitForAssertion(() => Assert.Contains(module.Invocations, i => i.Identifier == "pause"));
    }

    [Fact]
    public async Task Playback_an_error_on_a_collapsed_card_opens_it_so_the_alert_is_seen()
    {
        var feed = Podcast("Tidewater Talks");
        var stored = Episode(feed, "Logbooks", PodcastAudioState.Stored);
        await using var page = new Harness([feed], [stored]);
        var module = PlayerModule(page);

        var cut = page.Render();
        Expand(cut, stored);
        Play(cut, stored);
        cut.Find($"#pod-{stored.Id} .odc-record-trigger").Click();
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll($"#pod-{stored.Id} .odc-mplayer")));

        // The module reports a decode error through the session's DotNetObjectReference.
        var self = (Microsoft.JSInterop.DotNetObjectReference<PodcastPlaybackSession>)module.Invocations.First(i => i.Identifier == "start").Arguments[0]!;
        await cut.InvokeAsync(() => self.Value.OnPlayerEvent("error", 12, 3127, "3"));

        cut.WaitForAssertion(() => Assert.Contains("This audio file couldn’t be played.", cut.Find($"#{PodcastAudioActions.PlayerAlertId(stored.Id)}").TextContent, StringComparison.Ordinal));
        Assert.Equal("alert", cut.Find($"#{PodcastAudioActions.PlayerAlertId(stored.Id)}").GetAttribute("role"));
        // Save to device is the way out, and it sits in the player's ⋯.
        cut.WaitForAssertion(() => Assert.Contains(page.Context.Ctx.JSInterop.Invocations,
            i => i.Identifier == "odsFocusFirstIn" && Equals(i.Arguments[0], PodcastAudioActions.PlayerActionsId(stored.Id))));
    }

    // ── Download to server in the card's menu ──────────────────────────────────────────────────────

    [Theory]
    [InlineData(PodcastAudioState.None, true)]
    [InlineData(PodcastAudioState.Failed, true)]
    [InlineData(PodcastAudioState.Queued, false)]
    [InlineData(PodcastAudioState.Downloading, false)]
    [InlineData(PodcastAudioState.Deferred, false)]
    [InlineData(PodcastAudioState.Stored, false)]
    public async Task The_card_menu_offers_download_only_while_the_audio_is_not_on_the_server(PodcastAudioState state, bool offered)
    {
        var feed = Podcast("Tidewater Talks");
        var episode = Episode(feed, "Ferry timetables", state);
        await using (var page = new Harness([feed], [episode]))
        {
            var cut = page.Render();
            string[] expected = offered
                ? ["Mark as new", "Download to server", "Show episodes from Tidewater Talks"]
                : ["Mark as new", "Show episodes from Tidewater Talks"];
            Assert.Equal(expected, MenuOf(cut, episode).Take(expected.Length));
        }

        await using var guest = new Harness([feed], [episode], Guest);
        Assert.DoesNotContain("Download to server", MenuOf(guest.Render(), episode));
    }

    [Fact]
    public async Task The_card_menus_download_is_gated_on_podcast_audio_create_alone()
    {
        var feed = Podcast("Tidewater Talks");
        var episode = Episode(feed, "Ferry timetables");
        await using (var page = new Harness([feed], [episode], [.. Listener.Where(c => c != PermissionClaims.PodcastAudioCreate)]))
        {
            Assert.DoesNotContain("Download to server", MenuOf(page.Render(), episode));
        }

        await using var requester = new Harness([feed], [episode], [PermissionClaims.NewsRead, PermissionClaims.PodcastAudioCreate]);
        Assert.Equal(["Download to server", "Show episodes from Tidewater Talks"], MenuOf(requester.Render(), episode));
    }

    [Fact]
    public async Task The_card_menus_download_returns_when_the_cooldown_ends()
    {
        var feed = Podcast("Tidewater Talks");
        var episode = Episode(feed, "Season three", edit: e => e.Audio.RequestAvailableAtUtc = Now.UtcDateTime.AddMinutes(14));
        await using var page = new Harness([feed], [episode]);
        var cut = page.Render();
        Assert.DoesNotContain("Download to server", MenuOf(cut, episode));

        page.Context.Time.Advance(TimeSpan.FromMinutes(15));

        cut.WaitForAssertion(() => Assert.Contains("Download to server", MenuOf(cut, episode)));
    }

    [Theory]
    [InlineData(PodcastAudioState.None)]
    [InlineData(PodcastAudioState.Failed)]
    public async Task Download_from_the_menu_of_a_collapsed_card_queues_it_and_leaves_focus_and_the_card_alone(PodcastAudioState state)
    {
        var feed = Podcast("Tidewater Talks");
        var episode = Episode(feed, "Ferry timetables", state);
        await using var page = new Harness([feed], [episode]);
        var pending = new TaskCompletionSource<ApiResult<PodcastEpisodeAudioInfo>>();
        page.Context.Podcasts.Setup(p => p.RequestAudioAsync(episode.Id, It.IsAny<CancellationToken>())).Returns(pending.Task);
        var cut = page.Render();

        var click = ClickMenu(cut, episode, "Download to server");
        cut.WaitForAssertion(() => Assert.DoesNotContain("Download to server", MenuOf(cut, episode)));
        pending.SetResult(Ok(new PodcastEpisodeAudioInfo { State = PodcastAudioState.Queued, RequestedBy = PodcastAudioRequestedBy.User }));
        await click;

        cut.WaitForAssertion(() => Assert.Contains("Queued for download to the server.", Polite(cut), StringComparison.Ordinal));
        Assert.Contains("Queued", cut.Find($"#pod-{episode.Id} .odc-podaudio").TextContent, StringComparison.Ordinal);
        Assert.Empty(cut.FindAll($"#pod-{episode.Id} .pod-audio"));
        Assert.DoesNotContain(page.Context.Ctx.JSInterop.Invocations, i => i.Identifier == "odsFocusFirstIn");
        page.Context.Podcasts.Verify(p => p.RequestAudioAsync(episode.Id, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task A_refused_download_from_the_menu_opens_the_collapsed_card_on_its_alert()
    {
        var feed = Podcast("Garden Hour");
        var episode = Episode(feed, "Pruning");
        await using var page = new Harness([feed], [episode]);
        page.Context.Podcasts.Setup(p => p.RequestAudioAsync(episode.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Fail<PodcastEpisodeAudioInfo>((HttpStatusCode)507, NewsErrorCodes.PodcastAudioQuotaReached));
        var cut = page.Render();

        await ClickMenu(cut, episode, "Download to server");

        cut.WaitForAssertion(() => Assert.Contains("The audio storage limit is reached.",
            cut.Find($"#pod-{episode.Id} [role=alert]").TextContent, StringComparison.Ordinal));
        Assert.Equal("true", cut.Find($"#pod-{episode.Id} .odc-record-trigger").GetAttribute("aria-expanded"));
    }

    [Theory]
    [InlineData(PodcastAudioState.None, PodcastAudioAction.Download)]
    [InlineData(PodcastAudioState.Failed, PodcastAudioAction.Retry)]
    public async Task Download_from_the_menu_of_an_open_card_loads_its_button_and_a_refusal_does_not_reopen_it(PodcastAudioState state, PodcastAudioAction button)
    {
        var feed = Podcast("Garden Hour");
        var episode = Episode(feed, "Pruning", state);
        await using var page = new Harness([feed], [episode]);
        var pending = new TaskCompletionSource<ApiResult<PodcastEpisodeAudioInfo>>();
        page.Context.Podcasts.Setup(p => p.RequestAudioAsync(episode.Id, It.IsAny<CancellationToken>())).Returns(pending.Task);
        var cut = page.Render();
        Expand(cut, episode);

        var click = ClickMenu(cut, episode, "Download to server");
        cut.WaitForAssertion(() => Assert.Equal("true", Action(cut, button, episode).GetAttribute("aria-busy")));
        pending.SetResult(Fail<PodcastEpisodeAudioInfo>(HttpStatusCode.InternalServerError));
        await click;

        cut.WaitForAssertion(() => Assert.Contains("Couldn’t do that. Try again.",
            cut.Find($"#pod-{episode.Id} [role=alert]").TextContent, StringComparison.Ordinal));
        page.Context.Podcasts.Verify(p => p.GetEpisodeAsync(episode.Id, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task A_refused_download_for_an_episode_that_is_gone_leaves_the_open_card_open()
    {
        var feed = Podcast("Garden Hour");
        var gone = Episode(feed, "Pruning");
        var reading = Episode(feed, "Compost");
        await using var page = new Harness([feed], [gone, reading]);
        page.Context.Podcasts.Setup(p => p.RequestAudioAsync(gone.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Fail<PodcastEpisodeAudioInfo>(HttpStatusCode.Conflict, NewsErrorCodes.PodcastAudioBusy));
        var cut = page.Render();
        Expand(cut, reading);
        page.Episodes.Remove(gone);

        await ClickMenu(cut, gone, "Download to server");

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll($"#pod-{gone.Id}")));
        Assert.Equal("true", cut.Find($"#pod-{reading.Id} .odc-record-trigger").GetAttribute("aria-expanded"));
    }

    // ── New / seen ─────────────────────────────────────────────────────────────────────────────────

    private static string Toasts(IRenderedComponent<Bunit.Rendering.ContainerFragment> cut) =>
        string.Join(" | ", cut.FindAll(".mud-snackbar").Select(t => t.TextContent.Trim()));

    private static List<string?> MenuOf(IRenderedComponent<Bunit.Rendering.ContainerFragment> cut, PodcastEpisodeSummary episode) =>
        [.. cut.FindComponents<PodcastEpisodeCard>().Single(c => c.Instance.Episode.Id == episode.Id).Instance.Menu.Select(i => i.Label)];

    private static Task ClickMenu(IRenderedComponent<Bunit.Rendering.ContainerFragment> cut, PodcastEpisodeSummary episode, string label)
    {
        var page = cut.FindComponent<PodcastsPage>().Instance;
        return cut.InvokeAsync(() => page.MenuFor(episode).Single(i => i.Label == label).OnClick.InvokeAsync());
    }

    [Fact]
    public async Task The_card_menu_offers_mark_as_seen_or_new_first_and_only_with_news_update()
    {
        var feed = Podcast("Tidewater Talks");
        var fresh = Episode(feed, "Fresh", edit: e => e.IsNew = true);
        var seen = Episode(feed, "Seen");
        await using (var page = new Harness([feed], [fresh, seen]))
        {
            var cut = page.Render();
            var instance = cut.FindComponent<PodcastsPage>().Instance;

            var freshItem = instance.MenuFor(fresh)[0];
            var seenItem = instance.MenuFor(seen)[0];
            Assert.Equal(("Mark as seen", "done"), (freshItem.Label, freshItem.Icon));
            Assert.Equal(("Mark as new", "fiber_new"), (seenItem.Label, seenItem.Icon));
            Assert.Single(cut.FindAll($"#pod-{fresh.Id} .odc-chip"), c => c.TextContent.Trim() == "New");
            Assert.DoesNotContain(cut.FindAll($"#pod-{seen.Id} .odc-chip"), c => c.TextContent.Trim() == "New");
        }

        await using var guest = new Harness([feed], [fresh], Guest);
        var guestCut = guest.Render();
        Assert.DoesNotContain(guestCut.FindComponent<PodcastsPage>().Instance.MenuFor(fresh), i => i.Label is "Mark as seen" or "Mark as new");
    }

    [Fact]
    public async Task Mark_as_seen_sends_the_state_updates_the_card_and_says_so()
    {
        var feed = Podcast("Tidewater Talks");
        var fresh = Episode(feed, "Fresh", edit: e => e.IsNew = true);
        await using var page = new Harness([feed], [fresh]);
        page.Context.Podcasts.Setup(p => p.SetNewStateAsync(fresh.Id, false, It.IsAny<CancellationToken>())).ReturnsAsync(ApiResult.Success(HttpStatusCode.NoContent));
        var cut = page.Render();

        await ClickMenu(cut, fresh, "Mark as seen");

        cut.WaitForAssertion(() => Assert.Contains("Marked as seen.", Toasts(cut), StringComparison.Ordinal));
        Assert.DoesNotContain(cut.FindAll($"#pod-{fresh.Id} .odc-chip"), c => c.TextContent.Trim() == "New");
        Assert.Equal("Mark as new", cut.FindComponent<PodcastsPage>().Instance.MenuFor(fresh with { IsNew = false })[0].Label);
        page.Context.Podcasts.Verify(p => p.SetNewStateAsync(fresh.Id, false, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Mark_as_new_on_a_gone_episode_removes_its_card_and_a_failure_is_an_error_toast()
    {
        var feed = Podcast("Tidewater Talks");
        var gone = Episode(feed, "Gone");
        var kept = Episode(feed, "Kept");
        await using var page = new Harness([feed], [gone, kept]);
        page.Context.Podcasts.Setup(p => p.SetNewStateAsync(gone.Id, true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Fail(HttpStatusCode.NotFound));
        page.Context.Podcasts.Setup(p => p.SetNewStateAsync(kept.Id, true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Fail(HttpStatusCode.InternalServerError));
        var cut = page.Render();

        await ClickMenu(cut, gone, "Mark as new");
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll($"#pod-{gone.Id}")));

        await ClickMenu(cut, kept, "Mark as new");
        cut.WaitForAssertion(() => Assert.Contains("Couldn’t change the episode. Try again.", Toasts(cut), StringComparison.Ordinal));
        Assert.DoesNotContain(cut.FindAll($"#pod-{kept.Id} .odc-chip"), c => c.TextContent.Trim() == "New");
    }
}
