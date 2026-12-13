using Odyssey.Dtos.Internet;

namespace Odyssey.Api.Tests.News;

/// <summary>Maps a stored kind onto the request choice that names it explicitly (issue #610 §8.2).</summary>
internal static class NewsFeedKindChoices
{
    public static NewsFeedKindChoice ToChoice(this NewsFeedKind kind) => kind switch
    {
        NewsFeedKind.Article => NewsFeedKindChoice.Article,
        NewsFeedKind.Podcast => NewsFeedKindChoice.Podcast,
        _ => NewsFeedKindChoice.Unknown,
    };
}
