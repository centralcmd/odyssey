using Odyssey.Dtos.Internet;

namespace Odyssey.Core.Internet.News.Parsing;

/// <summary>
/// Decides a <see cref="NewsFeedKindSource.Pending"/> feed's type from its first successful parse (issue #610 §8.1). Pure
/// and in-memory over the parser's capped item list. Channel-level podcast fields are no signal: the parser fills them
/// from a plain RSS <c>image/url</c> too. A misclassification costs little — a detected podcast has automation off,
/// and the user's re-type is final.
/// </summary>
public static class NewsFeedKindClassifier
{
    /// <summary>From this many items the majority rule applies; fewer need every item to carry audio.</summary>
    public const int MinItemsForMajority = 3;

    /// <summary><c>Podcast</c> or <c>Article</c>, or <c>null</c> when the parse has no items to decide from.</summary>
    public static NewsFeedKind? Classify(NewsParsedFeed feed)
    {
        ArgumentNullException.ThrowIfNull(feed);
        var items = feed.Items.Count;
        if (items == 0)
        {
            return null;
        }

        var audio = feed.Items.Count(i => i.Podcast?.Audio is not null);
        var podcast = items < MinItemsForMajority ? audio == items : 2 * audio >= items;
        return podcast ? NewsFeedKind.Podcast : NewsFeedKind.Article;
    }
}
