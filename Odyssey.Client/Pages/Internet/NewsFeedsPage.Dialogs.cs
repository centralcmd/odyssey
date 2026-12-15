using System.Net;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.JSInterop;
using MudBlazor;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Authorization;
using Odyssey.Client.Components;
using Odyssey.Client.Services;
using Odyssey.Dtos;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Internet;

namespace Odyssey.Client.Pages.Internet;

public partial class NewsFeedsPage
{
    // ── New / Edit ─────────────────────────────────────────────────────────────────────────────────

    private Guid _dialogKey;
    private bool _dialogOpen;
    private ExistingNewsFeed? _dialogFeed;
    private bool _dialogConflict;
    private string? _dialogUrl;

    private void NewFeedClicked()
    {
        if (!_canCreate)
        {
            return;
        }

        OpenDialog(null, conflict: false, url: null);
    }

    private void OpenEdit(ExistingNewsFeed feed)
    {
        if (!_canUpdate || feed.Management is null)
        {
            return;
        }

        OpenDialog(feed, conflict: false, url: null);
    }

    private void OpenDialog(ExistingNewsFeed? feed, bool conflict, string? url)
    {
        _dialogFeed = feed;
        _dialogConflict = conflict;
        _dialogUrl = url;
        _dialogKey = Guid.NewGuid();
        _dialogOpen = true;
    }

    private void OnDialogOpenChanged(bool open) => _dialogOpen = open;

    /// <summary>
    /// A tag created inline in the dialog — on a save, or on a Cancel, since the create POSTs at once (issue #613): the
    /// page's filter, chips and next dialog need it. A failed re-read keeps the list the page has rather than blanking
    /// every chip.
    /// </summary>
    internal async Task OnTagsCreatedAsync(IEnumerable<Guid> ids)
    {
        if (!TagQuickCreateHost.NeedsTagReload(ids, _tagsById))
        {
            return;
        }

        var tags = await Catalogue.GetTagsAsync();
        if (tags.IsSuccess)
        {
            SetTags(tags.Value ?? []);
            StateHasChanged();
        }
    }

    private async Task OnFeedSavedAsync(ExistingNewsFeed saved)
    {
        var created = _dialogFeed is null;
        _dialogOpen = false;
        Replace(saved);
        Catalogue.Invalidate();
        await OnTagsCreatedAsync(saved.TagIds);

        if (created)
        {
            // The new card is shown expanded, marked Pending first fetch, with focus on its header; the page polls it.
            if (!Shows(saved))
            {
                _search = string.Empty;
                _tagFilter = [];
                _statuses = [NewsVisuals.Key(NewsFeedStatus.Active)];
                Persist();
            }

            _openId = saved.Id;
            _revealId = saved.Id;
            Say(NewsFeedback.Success(Snackbar, saved.KindSource == NewsFeedKindSource.Pending
                ? "Feed added. Odyssey fetches it shortly and then sets its type."
                : "Feed added. Odyssey will fetch it shortly."));
        }
        else
        {
            // An edit that turned a podcast into an article feed says so. The reverse is toasted by the dialog
            // ("Feed saved. Episodes appear after the next check."), so the page adds nothing: one toast per save.
            var toArticles = _dialogFeed is { Kind: NewsFeedKind.Podcast } && saved.Kind == NewsFeedKind.Article;
            var toPodcast = _dialogFeed is { Kind: NewsFeedKind.Article } && saved.Kind == NewsFeedKind.Podcast;
            if (!toPodcast)
            {
                Say(NewsFeedback.Success(Snackbar, toArticles ? "Feed saved as articles." : "Feed saved"));
            }
        }

        StateHasChanged();
        await FocusCardAsync(saved.Id);
    }

    private async Task GoToFeedAsync(Guid id)
    {
        _dialogOpen = false;
        if (!_feeds.Any(f => f.Id == id) && (await News.GetFeedAsync(id)).Value is { } fetched)
        {
            Replace(fetched);
        }

        _search = string.Empty;
        _tagFilter = [];
        _statuses = [];
        _openId = id;
        _revealId = id;
        StateHasChanged();
        await FocusCardAsync(id);
    }

    private void OnFeedGoneInDialog(Guid id)
    {
        _feeds.RemoveAll(f => f.Id == id);
        Catalogue.Invalidate();
    }

    // ── Delete ─────────────────────────────────────────────────────────────────────────────────────

    private ExistingNewsFeed? _deleting;
    private Guid _deleteKey;
    private bool _deleteOpen;
    private bool _deleteAck;
    private bool _deleteBusy;
    private string? _deleteError;

    private void OpenDelete(ExistingNewsFeed feed)
    {
        if (!_canDelete)
        {
            return;
        }

        _deleting = feed;
        _deleteAck = false;
        _deleteError = null;
        _deleteKey = Guid.NewGuid();
        _deleteOpen = true;
    }

    private void OnDeleteOpenChanged(bool open)
    {
        _deleteOpen = open;
        if (!open)
        {
            _deleting = null;
        }
    }

    private void CloseDelete() => OnDeleteOpenChanged(false);

    private async Task DeleteAsync()
    {
        if (_deleting is not { } feed || !_deleteAck || _deleteBusy)
        {
            return;
        }

        _deleteBusy = true;
        _deleteError = null;
        StateHasChanged();
        var next = Neighbour(feed.Id);
        var result = await News.DeleteFeedAsync(feed.Id);
        _deleteBusy = false;

        if (result.IsSuccess || result.Status == HttpStatusCode.NotFound)
        {
            _feeds.RemoveAll(f => f.Id == feed.Id);
            Catalogue.Invalidate();
            _deleteOpen = false;
            _deleting = null;
            Say(result.IsSuccess
                ? NewsFeedback.Success(Snackbar, "Feed deleted. Its articles are being removed in the background.")
                : NewsFeedback.Gone(Snackbar));
            StateHasChanged();
            await FocusAfterRemovalAsync(next);
            return;
        }

        _deleteError = NewsFeedback.IsBusy(result.Problem) ? NewsFeedback.BusyText : result.Error;
        StateHasChanged();
    }
}
