using System.Net;
using Microsoft.AspNetCore.Components;
using Odyssey.ApiClient;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Components;
using Odyssey.Dtos.Internet;

namespace Odyssey.Client.Pages.Internet;

/// <summary>
/// The whole-feed actions of a feed's ⋯ menu (Odyssey Design System · ui_kits/web/NewsFeeds.jsx, "Read state and
/// full-article extraction, whole feed"): Mark all as read / unread, run at once with no dialog — each undoes the other —
/// through <see cref="NewsMarkAllRun"/> with the feed as the scope; and Extract full articles (with AI…), which queue the
/// feed's articles not yet extracted, up to the caller's free queue places. Every item is absent, never disabled, when it
/// does not apply. The card shows Saving… while a run is in flight, and the result is a toast.
/// </summary>
public partial class NewsFeedsPage
{
    [Inject] private TimeProvider Time { get; set; } = default!;

    private bool _canMarkRead;
    private bool _canExtract;
    private bool _canExtractAi;

    private ExistingNewsFeed? _aiFeed;
    private Guid _aiFeedKey;
    private bool _aiFeedOpen;

    /// <summary>What the feed holds: an article feed's articles, a podcast's episodes (an episode is an article).</summary>
    internal static int HeldCount(ExistingNewsFeed feed) =>
        feed.Kind == NewsFeedKind.Podcast ? feed.Podcast?.EpisodeCount ?? 0 : feed.ArticleCount;

    internal bool OffersMarkAllRead(ExistingNewsFeed feed) => _canMarkRead && feed.UnreadCount > 0;

    /// <summary>A podcast with an episode still marked new, for a <c>news.update</c> holder (the claim of the one-episode write).</summary>
    internal bool OffersMarkAllSeen(ExistingNewsFeed feed) =>
        _canMarkRead && feed.Kind == NewsFeedKind.Podcast && (feed.Podcast?.NewEpisodeCount ?? 0) > 0;

    internal bool OffersMarkAllUnread(ExistingNewsFeed feed) => _canMarkRead && HeldCount(feed) > feed.UnreadCount;

    /// <summary>An article feed (never a podcast), not archived, with extraction not Off.</summary>
    private static bool OffersExtraction(ExistingNewsFeed feed) =>
        feed.Kind != NewsFeedKind.Podcast && feed.ArchivedAtUtc is null && feed.ExtractionMode != NewsExtractionMode.Off;

    internal bool OffersExtractAll(ExistingNewsFeed feed) => _canExtract && OffersExtraction(feed);

    /// <summary>AI turned off or capped shows in the consent dialog, as on News.</summary>
    internal bool OffersExtractAllAi(ExistingNewsFeed feed) => _canExtractAi && OffersExtraction(feed);

    private void AddBulkItems(List<OdsMenuItem> items, ExistingNewsFeed feed, string name)
    {
        if (OffersMarkAllSeen(feed))
        {
            items.Add(Item("done_all", "Mark all episodes seen", name, () => MarkAllSeenAsync(feed)));
        }

        if (OffersMarkAllRead(feed))
        {
            items.Add(Item("done_all", "Mark all as read", name, () => MarkAllAsync(feed, isRead: true)));
        }

        if (OffersMarkAllUnread(feed))
        {
            items.Add(Item("mark_email_unread", "Mark all as unread", name, () => MarkAllAsync(feed, isRead: false)));
        }

        if (OffersExtractAll(feed))
        {
            items.Add(Item("article", "Extract full articles", name, () => ExtractAllAsync(feed)));
        }

        if (OffersExtractAllAi(feed))
        {
            items.Add(Item("auto_awesome", "Extract full articles with AI…", name, () => OpenExtractAllAi(feed)));
        }
    }

    private async Task MarkAllAsync(ExistingNewsFeed feed, bool isRead)
    {
        if (!_canMarkRead || !_busyIds.Add(feed.Id))
        {
            return;
        }

        StateHasChanged();
        NewsMarkAllResult result;
        try
        {
            var filter = new NewsArticleListFilter { FeedIds = [feed.Id], IncludeArchivedFeeds = true };
            var run = new NewsMarkAllRun(News, Time);
            result = await run.RunAsync(filter, Time.GetUtcNow().UtcDateTime, _ => Task.CompletedTask, isRead);
        }
        finally
        {
            _busyIds.Remove(feed.Id);
        }

        if (result.Total > 0)
        {
            Catalogue.Invalidate();
            if (await News.GetFeedAsync(feed.Id) is { IsSuccess: true, Value: { } updated })
            {
                Replace(updated);
            }
        }

        Say(result.End switch
        {
            NewsMarkAllEnd.Finished => NewsFeedback.Success(Snackbar, MarkAllText(feed, result.Total, isRead)),
            NewsMarkAllEnd.Failed or NewsMarkAllEnd.OutOfDate => NewsFeedback.Failure(Snackbar, MarkAllFailureText),
            _ => NewsFeedback.Failure(Snackbar, $"{MarkAllText(feed, result.Total, isRead)} {MarkAllFailureText}"),
        });
        StateHasChanged();
    }

    /// <summary>
    /// Mark all episodes seen: one <c>POST …/podcast-episodes/mark-seen</c> (a single bulk update on the server), then the
    /// feed is re-read so its new count drops. Toast "Marked 3 episodes as seen."
    /// </summary>
    private async Task MarkAllSeenAsync(ExistingNewsFeed feed)
    {
        if (!_canMarkRead || !_busyIds.Add(feed.Id))
        {
            return;
        }

        StateHasChanged();
        var next = Neighbour(feed.Id);
        ApiResult<PodcastMarkSeenResult> result;
        try
        {
            result = await Podcasts.MarkFeedSeenAsync(feed.Id);
        }
        finally
        {
            _busyIds.Remove(feed.Id);
        }

        if (result is { IsSuccess: true, Value: { } marked })
        {
            // A failed re-read still clears the count locally: the server has just marked every episode seen.
            Replace(await News.GetFeedAsync(feed.Id) is { IsSuccess: true, Value: { } updated }
                ? updated
                : feed with { Podcast = feed.Podcast! with { NewEpisodeCount = 0 } });
            Say(NewsFeedback.Success(Snackbar, MarkSeenText(marked.MarkedCount)));
        }
        else if (result.Status == HttpStatusCode.NotFound)
        {
            // Gone elsewhere (deleted, or no longer a podcast): the card is removed, as for the other feed actions.
            _feeds.RemoveAll(f => f.Id == feed.Id);
            Catalogue.Invalidate();
            Say(NewsFeedback.Gone(Snackbar));
            StateHasChanged();
            await FocusAfterRemovalAsync(next);
            return;
        }
        else
        {
            Say(NewsFeedback.Failure(Snackbar, MarkSeenFailureText));
        }

        StateHasChanged();
    }

    /// <summary>"Marked 3 episodes as seen." · "Nothing to mark."</summary>
    internal static string MarkSeenText(int total) =>
        total == 0 ? "Nothing to mark." : $"Marked {NewsFeedback.Count(total, "episode", "episodes")} as seen.";

    internal const string MarkSeenFailureText = "Couldn’t mark the episodes. Try again.";

    /// <summary>"Marked 12 articles as read." · "Marked 1 episode as unread." · "Nothing to mark."</summary>
    internal static string MarkAllText(ExistingNewsFeed feed, int total, bool isRead)
    {
        if (total == 0)
        {
            return "Nothing to mark.";
        }

        var unit = feed.Kind == NewsFeedKind.Podcast
            ? NewsFeedback.Count(total, "episode", "episodes")
            : NewsFeedback.Count(total, "article", "articles");
        return $"Marked {unit} as {(isRead ? "read" : "unread")}.";
    }

    /// <summary>The design's one failure line for both directions (NewsFeeds.jsx, markAllOf).</summary>
    internal const string MarkAllFailureText = "Couldn’t mark the articles. Try again.";

    private async Task ExtractAllAsync(ExistingNewsFeed feed)
    {
        if (!OffersExtractAll(feed) || !_busyIds.Add(feed.Id))
        {
            return;
        }

        StateHasChanged();
        ApiResult<NewsFeedExtractionResult> result;
        try
        {
            result = await News.RequestFeedStandardExtractionAsync(feed.Id);
        }
        finally
        {
            _busyIds.Remove(feed.Id);
        }

        if (result is { IsSuccess: true, Value: { } outcome })
        {
            Say(NewsFeedback.Success(Snackbar, ExtractAllText(outcome, ai: false)));
        }
        else
        {
            Say(NewsFeedback.Failure(Snackbar, ExtractAllFailureText(result.Status, result.Problem, result.RetryAfter)));
        }

        StateHasChanged();
    }

    private void OpenExtractAllAi(ExistingNewsFeed feed)
    {
        if (!OffersExtractAllAi(feed))
        {
            return;
        }

        _aiFeed = feed;
        _aiFeedKey = Guid.NewGuid();
        _aiFeedOpen = true;
        StateHasChanged();
    }

    /// <summary>
    /// Only the open flag flips: the dialog stays mounted while closed so OdsModal can hand focus back to the card's ⋯
    /// trigger; the next open replaces it through a fresh key.
    /// </summary>
    private void OnAiFeedOpenChanged(bool open) => _aiFeedOpen = open;

    private void OnAiFeedQueued(NewsFeedExtractionResult outcome) =>
        Say(NewsFeedback.Success(Snackbar, ExtractAllText(outcome, ai: true)));

    /// <summary>
    /// "Queued 50 articles for full-text extraction. 120 more are waiting — run it again once these finish." ·
    /// "Every article is already extracted or on its way."
    /// </summary>
    internal static string ExtractAllText(NewsFeedExtractionResult outcome, bool ai)
    {
        if (outcome.QueuedCount == 0 && outcome.RemainingCount == 0)
        {
            return "Every article is already extracted or on its way.";
        }

        var head = $"Queued {NewsFeedback.Count(outcome.QueuedCount, "article", "articles")} for {(ai ? "AI " : string.Empty)}full-text extraction.";
        return outcome.RemainingCount > 0
            ? $"{head} {NewsFeedback.Count(outcome.RemainingCount, "more is", "more are")} waiting — run it again once these finish."
            : head;
    }

    internal static string ExtractAllFailureText(HttpStatusCode status, ApiProblem? problem, TimeSpan? retryAfter) => status switch
    {
        _ when NewsFeedback.IsBusy(problem) => NewsFeedback.BusyText,
        HttpStatusCode.NotFound => "This feed no longer exists.",
        HttpStatusCode.Forbidden => NewsExtractionTexts.NoLongerAllowed,
        _ when NewsFeedback.Is(problem, NewsErrorCodes.ExtractionOff) => "Full-text extraction is turned off for this feed.",
        _ when NewsFeedback.Is(problem, NewsErrorCodes.ExtractionQueueFull) => NewsExtractionTexts.QueueFull,
        HttpStatusCode.TooManyRequests => NewsExtractionTexts.RateLimited(retryAfter),
        _ => "Couldn’t queue the extractions. Try again.",
    };
}
