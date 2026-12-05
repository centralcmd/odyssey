using System.Net;
using Odyssey.Dtos.Internet;

namespace Odyssey.Client.Pages.Internet;

/// <summary>
/// "Download all episodes" (podcast feeds): a confirmation that first reads the server's count of episodes not on the
/// server (failed downloads included) and their declared size, then queues them all for a SERVER download. Downloads
/// past the audio storage limit wait on the server until space frees; only an already-full limit refuses.
/// </summary>
public partial class NewsFeedsPage
{
    private ExistingNewsFeed? _downloadAll;
    private Guid _downloadAllKey;
    private bool _downloadAllOpen;
    private bool _downloadAllBusy;
    private bool _downloadAllLoading;
    private string? _downloadAllError;
    private PodcastBulkDownloadPreview? _downloadAllPreview;

    /// <summary>Offered on an active, unarchived podcast feed to a <c>podcast-audio.create</c> holder (absent otherwise).</summary>
    internal bool OffersDownloadAll(ExistingNewsFeed feed) =>
        _canRequestAudio && feed.Kind == NewsFeedKind.Podcast && feed.ArchivedAtUtc is null && feed.IsActive;

    private async Task OpenDownloadAllAsync(ExistingNewsFeed feed)
    {
        if (!OffersDownloadAll(feed))
        {
            return;
        }

        _downloadAll = feed;
        _downloadAllPreview = null;
        _downloadAllError = null;
        _downloadAllBusy = false;
        _downloadAllLoading = true;
        _downloadAllKey = Guid.NewGuid();
        _downloadAllOpen = true;
        StateHasChanged();

        var result = await Podcasts.GetDownloadAllPreviewAsync(feed.Id);
        if (_downloadAll?.Id != feed.Id)
        {
            return;
        }

        _downloadAllLoading = false;
        if (result.IsSuccess && result.Value is { } preview)
        {
            _downloadAllPreview = preview;
        }
        else
        {
            _downloadAllError = DownloadAllFailureText(result.Status, result.Problem, counting: true);
        }

        StateHasChanged();
    }

    private void OnDownloadAllOpenChanged(bool open)
    {
        if (_downloadAllBusy && !open)
        {
            return;
        }

        _downloadAllOpen = open;
        if (!open)
        {
            _downloadAll = null;
        }
    }

    private void CloseDownloadAll() => OnDownloadAllOpenChanged(false);

    private async Task DownloadAllAsync()
    {
        if (_downloadAll is not { } feed || _downloadAllBusy || _downloadAllPreview is not { EligibleCount: > 0 })
        {
            return;
        }

        _downloadAllBusy = true;
        _downloadAllError = null;
        StateHasChanged();
        var result = await Podcasts.DownloadAllAsync(feed.Id);
        _downloadAllBusy = false;

        if (result.IsSuccess)
        {
            var queued = result.Value?.QueuedCount ?? 0;
            _downloadAllOpen = false;
            _downloadAll = null;
            Say(NewsFeedback.Success(Snackbar, queued == 1
                ? "Queued 1 episode for download."
                : $"Queued {NewsFeedback.Count(queued, "episode", "episodes")} for download."));
            StateHasChanged();
            return;
        }

        if (result.Status == HttpStatusCode.NotFound)
        {
            _downloadAllOpen = false;
            _downloadAll = null;
            Say(NewsFeedback.Gone(Snackbar));
            StateHasChanged();
            return;
        }

        _downloadAllError = DownloadAllFailureText(result.Status, result.Problem, counting: false);
        StateHasChanged();
    }

    internal static string DownloadAllFailureText(HttpStatusCode status, Odyssey.ApiClient.ApiProblem? problem, bool counting)
    {
        if (NewsFeedback.IsBusy(problem))
        {
            return NewsFeedback.BusyText;
        }

        if (NewsFeedback.Is(problem, NewsErrorCodes.PodcastAudioQuotaReached) || (int)status == 507)
        {
            return "The audio storage limit is reached. Remove audio from the server, or ask an administrator to raise the limit.";
        }

        if (NewsFeedback.Is(problem, NewsErrorCodes.FeedInactive))
        {
            return "This podcast was paused or archived meanwhile. Resume it to download episodes.";
        }

        if (NewsFeedback.Is(problem, NewsErrorCodes.StorageUnavailable))
        {
            return "Audio storage isn’t available right now. Try again later.";
        }

        return counting ? "Couldn’t count the episodes. Close and try again." : "Couldn’t queue the downloads. Try again.";
    }

    /// <summary>"12 episodes aren’t on the server yet, about 696 MB (2 give no size)."</summary>
    internal static string DownloadAllSummary(PodcastBulkDownloadPreview preview)
    {
        var n = preview.EligibleCount;
        var text = n == 1
            ? "1 episode isn’t on the server yet"
            : $"{n.ToString("N0", System.Globalization.CultureInfo.CurrentCulture)} episodes aren’t on the server yet";
        if (preview.DeclaredBytes > 0)
        {
            text += $", about {PodcastFormat.Size(preview.DeclaredBytes)}";
        }

        if (preview.UndeclaredSizeCount > 0)
        {
            var u = preview.UndeclaredSizeCount;
            text += $" ({u.ToString("N0", System.Globalization.CultureInfo.CurrentCulture)} {(u == 1 ? "gives" : "give")} no size)";
        }

        return text + ". Odyssey downloads them to the server in the background. Episodes that don’t fit in the audio storage limit wait until space frees up.";
    }
}
