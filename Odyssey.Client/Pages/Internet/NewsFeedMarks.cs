using Odyssey.Client.Components;
using Odyssey.Dtos.Internet;

namespace Odyssey.Client.Pages.Internet;

/// <summary>
/// The ONE resolver for a feed's mark on the three cards that draw it (issue #648 §5.2; Odyssey Design System ·
/// ui_kits/web/NewsFeeds.jsx, News.jsx, Podcasts.jsx). A feed's uploaded image is a logo — the contact organization
/// rule — so it is drawn <see cref="OdsAvatarFit.Contain"/> in a rounded square and never cut; fetched podcast artwork
/// keeps <see cref="OdsAvatarFit.Cover"/>. <c>null</c> leaves the card's kind glyph.
/// <para>
/// The URL builders are passed in, so the resolver is pure and its test needs no DI: the pages hand it
/// <c>INewsApiClient.FeedCustomImageUrl</c> and <c>id =&gt; IPodcastsApiClient.ArtworkUrl(id, Small)</c>, the only
/// builders of those URLs. The episode precedence (own artwork → uploaded feed image → show artwork → glyph) is the
/// server's <see cref="PodcastEpisodeSummary.ArtworkSource"/>; it is never re-derived here from <c>ArtworkId</c> alone.
/// </para>
/// </summary>
internal static class NewsFeedMarks
{
    /// <summary>The feed card: the uploaded image, else (a podcast) its stored show artwork, else the glyph.</summary>
    public static OdsRecordImage? ForFeed(ExistingNewsFeed feed, Func<Guid, Guid, string> customUrl, Func<Guid, string> artworkUrl)
    {
        if (feed.CustomImageVersion is { } version)
        {
            return Custom(customUrl(feed.Id, version));
        }

        return feed.Kind == NewsFeedKind.Podcast && feed.Podcast?.ArtworkId is { } art ? Artwork(artworkUrl(art)) : null;
    }

    /// <summary>The article card: its feed's uploaded image, else the <c>article</c> glyph.</summary>
    public static OdsRecordImage? ForArticle(NewsArticleSummary article, Func<Guid, Guid, string> customUrl) =>
        article.FeedCustomImageVersion is { } version ? Custom(customUrl(article.FeedId, version)) : null;

    /// <summary>The episode card, by the server's <see cref="EpisodeArtworkSource"/>; an unknown value draws the glyph.</summary>
    public static OdsRecordImage? ForEpisode(PodcastEpisodeSummary episode, Func<Guid, Guid, string> customUrl, Func<Guid, string> artworkUrl) =>
        episode.ArtworkSource switch
        {
            EpisodeArtworkSource.Episode or EpisodeArtworkSource.Show when episode.ArtworkId is { } art => Artwork(artworkUrl(art)),
            EpisodeArtworkSource.FeedCustomImage when episode.FeedCustomImageVersion is { } version => Custom(customUrl(episode.FeedId, version)),
            _ => null,
        };

    private static OdsRecordImage Custom(string url) => new(url, OdsAvatarFit.Contain, Round: false);

    private static OdsRecordImage Artwork(string url) => new(url, OdsAvatarFit.Cover);
}
