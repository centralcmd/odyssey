using Odyssey.Client.Components;
using Odyssey.Client.Pages.Internet;
using Odyssey.Dtos.Internet;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// The one mark resolver (issue #648 §5.2, AC 6): feed precedence (custom → artwork → glyph), the article rule, all
/// four <see cref="EpisodeArtworkSource"/> values, and the fit per source — <see cref="OdsAvatarFit.Contain"/> in a
/// rounded square for an uploaded image (a logo is never cut), <see cref="OdsAvatarFit.Cover"/> for fetched artwork.
/// </summary>
public class NewsFeedMarksTests
{
    private static string Custom(Guid feedId, Guid version) => $"custom/{feedId}?v={version}";

    private static string Artwork(Guid artworkId) => $"art/{artworkId}";

    private static ExistingNewsFeed Feed(NewsFeedKind kind, Guid? version, Guid? artworkId) => new()
    {
        Id = Guid.NewGuid(),
        Kind = kind,
        CustomImageVersion = version,
        Podcast = kind == NewsFeedKind.Podcast ? new NewsFeedPodcast { ArtworkId = artworkId } : null,
    };

    [Fact]
    public void A_feeds_uploaded_image_wins_over_its_show_artwork_and_is_contained()
    {
        var version = Guid.NewGuid();
        var feed = Feed(NewsFeedKind.Podcast, version, Guid.NewGuid());

        var mark = NewsFeedMarks.ForFeed(feed, Custom, Artwork);

        Assert.Equal(new OdsRecordImage(Custom(feed.Id, version), OdsAvatarFit.Contain, Round: false), mark);
    }

    [Fact]
    public void A_podcast_without_an_upload_shows_its_artwork_cover_and_an_article_feed_the_glyph()
    {
        var art = Guid.NewGuid();
        var podcast = Feed(NewsFeedKind.Podcast, null, art);

        Assert.Equal(new OdsRecordImage(Artwork(art), OdsAvatarFit.Cover), NewsFeedMarks.ForFeed(podcast, Custom, Artwork));
        Assert.Null(NewsFeedMarks.ForFeed(Feed(NewsFeedKind.Podcast, null, null), Custom, Artwork));
        Assert.Null(NewsFeedMarks.ForFeed(Feed(NewsFeedKind.Article, null, null), Custom, Artwork));
    }

    [Fact]
    public void An_article_feeds_upload_is_its_mark()
    {
        var version = Guid.NewGuid();
        var feed = Feed(NewsFeedKind.Article, version, null);

        Assert.Equal(OdsAvatarFit.Contain, NewsFeedMarks.ForFeed(feed, Custom, Artwork)!.Fit);
    }

    [Fact]
    public void An_article_shows_its_feeds_upload_else_the_glyph()
    {
        var feedId = Guid.NewGuid();
        var version = Guid.NewGuid();

        var mark = NewsFeedMarks.ForArticle(new NewsArticleSummary { FeedId = feedId, FeedCustomImageVersion = version }, Custom);

        Assert.Equal(new OdsRecordImage(Custom(feedId, version), OdsAvatarFit.Contain, Round: false), mark);
        Assert.Null(NewsFeedMarks.ForArticle(new NewsArticleSummary { FeedId = feedId }, Custom));
    }

    [Theory]
    [InlineData(EpisodeArtworkSource.Episode)]
    [InlineData(EpisodeArtworkSource.Show)]
    public void An_episode_with_artwork_draws_it_cover(EpisodeArtworkSource source)
    {
        var art = Guid.NewGuid();
        var episode = new PodcastEpisodeSummary { FeedId = Guid.NewGuid(), ArtworkSource = source, ArtworkId = art, FeedCustomImageVersion = Guid.NewGuid() };

        // The feed has an upload too: the server's ArtworkSource decides, never ArtworkId or the version alone.
        Assert.Equal(new OdsRecordImage(Artwork(art), OdsAvatarFit.Cover), NewsFeedMarks.ForEpisode(episode, Custom, Artwork));
    }

    [Fact]
    public void An_episode_resolved_to_the_feeds_upload_draws_it_contained_even_with_show_artwork()
    {
        var feedId = Guid.NewGuid();
        var version = Guid.NewGuid();
        var episode = new PodcastEpisodeSummary
        {
            FeedId = feedId,
            ArtworkSource = EpisodeArtworkSource.FeedCustomImage,
            ArtworkId = Guid.NewGuid(),
            FeedCustomImageVersion = version,
        };

        Assert.Equal(new OdsRecordImage(Custom(feedId, version), OdsAvatarFit.Contain, Round: false), NewsFeedMarks.ForEpisode(episode, Custom, Artwork));
    }

    [Theory]
    [InlineData(EpisodeArtworkSource.None)]
    [InlineData(EpisodeArtworkSource.Unknown)]
    public void An_episode_with_no_source_or_an_unknown_one_keeps_the_glyph(EpisodeArtworkSource source)
    {
        var episode = new PodcastEpisodeSummary { FeedId = Guid.NewGuid(), ArtworkSource = source, ArtworkId = Guid.NewGuid(), FeedCustomImageVersion = Guid.NewGuid() };

        Assert.Null(NewsFeedMarks.ForEpisode(episode, Custom, Artwork));
    }
}
