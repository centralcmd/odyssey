using System.Net;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using MudBlazor;
using Odyssey.ApiClient;
using Odyssey.Client.Authorization;
using Odyssey.Client.Components;
using Odyssey.Client.Theme;
using Odyssey.Dtos;
using Odyssey.Dtos.Internet;

namespace Odyssey.Client.Pages.Internet;

public partial class NewsFeedsPage
{
    // ── The row menu ───────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// View articles first (a podcast: View episodes, then Download all episodes), then the whole-feed read-state and
    /// extraction items (<see cref="AddBulkItems"/>), then only what the caller can do now (§3.3, AC 14, 32): an action the claim or the feed's
    /// state rules out is ABSENT, never dimmed. Delete… is offered on any feed — there is no archive-first step;
    /// Release only on a quarantined feed; Resume replaces Pause while paused and Unarchive replaces Archive while
    /// archived. The feed's tags are edited in its Edit dialog.
    /// </summary>
    internal IReadOnlyList<OdsMenuItem> MenuFor(ExistingNewsFeed feed)
    {
        var items = new List<OdsMenuItem>();
        var archived = feed.ArchivedAtUtc is not null;
        var name = feed.DisplayTitle;
        var id = feed.Id;
        items.Add(feed.Kind == NewsFeedKind.Podcast
            ? Item("podcasts", "View episodes", name, () => Nav.NavigateTo($"podcasts?feedId={id}"))
            : Item("feed", "View articles", name, () => Nav.NavigateTo($"news?feedId={id}")));
        if (OffersDownloadAll(feed))
        {
            items.Add(Item("cloud_download", "Download all episodes", name, () => OpenDownloadAllAsync(feed)));
        }

        AddBulkItems(items, feed, name);

        items.Add(new OdsMenuItem { Divider = true });
        if (_canUpdate)
        {
            if (!archived && feed.Management is not null)
            {
                items.Add(Item("edit", "Edit", name, () => OpenEdit(feed)));
            }

            AddImageItems(items, feed, name);

            if (!archived && feed.IsActive && feed.Health != NewsFeedHealth.Quarantined)
            {
                items.Add(Item("refresh", "Refresh now", name, () => RefreshAsync(feed)));
            }

            if (!archived && feed.Management is not null)
            {
                items.Add(feed.IsActive
                    ? Item("pause_circle", "Pause", name, () => SetActiveAsync(feed, false))
                    : Item("play_circle", "Resume", name, () => SetActiveAsync(feed, true)));
            }

            if (feed.Health == NewsFeedHealth.Quarantined)
            {
                items.Add(Item("gpp_good", "Release from quarantine", name, () => ReleaseAsync(feed)));
            }

            items.Add(new OdsMenuItem { Divider = true });
            items.Add(archived
                ? Item("unarchive", "Unarchive", name, () => SetArchivedAsync(feed, false))
                : Item("archive", "Archive", name, () => SetArchivedAsync(feed, true)));
        }

        if (_canDelete)
        {
            var delete = Item("delete", "Delete…", name, () => OpenDelete(feed));
            delete.Danger = true;
            items.Add(delete);
        }

        return items;
    }

    private OdsMenuItem Item(string icon, string label, string name, Func<Task> action) => new()
    {
        Icon = icon,
        Label = label,
        AriaLabel = $"{label} {name}",
        OnClick = EventCallback.Factory.Create(this, action),
    };

    private OdsMenuItem Item(string icon, string label, string name, Action action) => new()
    {
        Icon = icon,
        Label = label,
        AriaLabel = $"{label} {name}",
        OnClick = EventCallback.Factory.Create(this, action),
    };

    /// <summary>
    /// The <c>PUT</c> body for a feed as it stands, so a one-field change replays the rest unchanged. A <c>PUT</c> is a
    /// full replacement: every <c>[Required]</c> field must be sent or model validation answers <c>400</c>.
    /// <see cref="NewsFeedKindChoice.Automatic"/> keeps the stored kind and its source; null tags and extraction keep theirs.
    /// </summary>
    internal static UpdateNewsFeed UpdateOf(ExistingNewsFeed feed) => new()
    {
        Version = feed.Version,
        Url = feed.Management?.Url,
        CustomTitle = feed.CustomTitle,
        FetchIntervalMinutes = feed.FetchIntervalMinutes,
        DownloadImages = feed.DownloadImages,
        IsActive = feed.IsActive,
        Kind = NewsFeedKindChoice.Automatic,
        AutoDownload = feed.Podcast?.AutoDownload ?? false,
        AutoDeleteEnabled = feed.Podcast?.AutoDeleteEnabled ?? false,
        AutoDeleteAfterDays = feed.Podcast?.AutoDeleteAfterDays ?? PodcastLimits.DefaultAutoDeleteDays,
    };

    private Task SetActiveAsync(ExistingNewsFeed feed, bool active)
    {
        var update = UpdateOf(feed);
        update.IsActive = active;
        return StateSwapAsync(feed, () => News.UpdateFeedAsync(feed.Id, update), active ? "resumed" : "paused",
            active ? "Couldn’t resume the feed" : "Couldn’t pause the feed");
    }

    private Task SetArchivedAsync(ExistingNewsFeed feed, bool archive) =>
        StateSwapAsync(feed, () => archive ? News.ArchiveFeedAsync(feed.Id) : News.UnarchiveFeedAsync(feed.Id),
            archive ? "archived" : "unarchived", archive ? "Couldn’t archive the feed" : "Couldn’t unarchive the feed");

    private Task ReleaseAsync(ExistingNewsFeed feed) =>
        StateSwapAsync(feed, () => News.ReleaseQuarantineAsync(feed.Id), "released from quarantine",
            "Couldn’t release the feed");

    /// <summary>
    /// One state change on a feed (§3.3, "State swaps are announced"): the card shows the server’s copy, and the page
    /// announcer says "Example News paused" — or, when the change also takes the card out of the current filter,
    /// "Example News paused and moved to Paused", with focus on the next card’s header.
    /// </summary>
    private async Task StateSwapAsync(ExistingNewsFeed feed, Func<Task<ApiResult<ExistingNewsFeed>>> write, string verb, string failureLead)
    {
        if (!_busyIds.Add(feed.Id))
        {
            return;
        }

        StateHasChanged();
        var next = Neighbour(feed.Id);
        var result = await write();
        _busyIds.Remove(feed.Id);

        if (result.IsSuccess && result.Value is { } updated)
        {
            Replace(updated);
            Catalogue.Invalidate();
            if (Shows(updated))
            {
                Say($"{updated.DisplayTitle} {verb}");
            }
            else
            {
                Say($"{updated.DisplayTitle} {verb} and moved to {NewsVisuals.Label(NewsVisuals.StatusOf(updated))}");
                if (_openId == updated.Id)
                {
                    _openId = null;
                }

                await FocusAfterRemovalAsync(next);
            }

            return;
        }

        await ActionFailedAsync(feed, result.Status, result.Problem, failureLead, next);
    }

    private async Task ActionFailedAsync(ExistingNewsFeed feed, HttpStatusCode status, ApiProblem? problem, string failureLead, Guid? next)
    {
        if (status == HttpStatusCode.NotFound)
        {
            // Gone elsewhere: the card is removed and focus moves on (§7.2).
            _feeds.RemoveAll(f => f.Id == feed.Id);
            Catalogue.Invalidate();
            Say(NewsFeedback.Gone(Snackbar));
            StateHasChanged();
            await FocusAfterRemovalAsync(next);
            return;
        }

        if (NewsFeedback.Is(problem, NewsErrorCodes.FeedChanged))
        {
            // Changed elsewhere between the read and this write: the card shows the server's copy and the reader retries.
            if ((await News.GetFeedAsync(feed.Id)).Value is { } fresh)
            {
                Replace(fresh);
            }

            const string changed = "This feed was changed elsewhere. Try again.";
            Snackbar.Add(changed, Severity.Warning);
            Say(NewsFeedback.Spoken(changed));
            StateHasChanged();
            return;
        }

        // A 422 not-archived / inactive / not-quarantined is only a race: the server's message (§7.2).
        Say(NewsFeedback.Failure(Snackbar, problem, failureLead));
        StateHasChanged();
    }

    private async Task RefreshAsync(ExistingNewsFeed feed)
    {
        if (!_busyIds.Add(feed.Id))
        {
            return;
        }

        StateHasChanged();
        var next = Neighbour(feed.Id);
        var result = await News.RefreshFeedAsync(feed.Id);
        _busyIds.Remove(feed.Id);
        if (result.IsSuccess)
        {
            Say(NewsFeedback.Success(Snackbar, "Refresh requested."));
            StateHasChanged();
            return;
        }

        await ActionFailedAsync(feed, result.Status, result.Problem, "Couldn’t refresh the feed", next);
    }
}
