using System.Net;
using Odyssey.Client.Components;
using Odyssey.Dtos.Internet;

namespace Odyssey.Client.Pages.Internet;

/// <summary>
/// A feed's uploaded image (issue #648; Odyssey Design System · ui_kits/web/NewsFeeds.jsx): the row-menu items, the crop
/// dialog's binding and the remove confirmation, handled the way a contact's image is. Neither flow sets the card's
/// <c>Busy</c> flag — each dialog owns its busy state, so the card's ⋯ trigger stays mounted and every close returns focus
/// to it (§6.4). Every close re-reads the feed, so the card shows the current image even after a <c>409</c> (§3.1).
/// </summary>
public partial class NewsFeedsPage
{
    /// <summary>The announcement after a successful remove — once, politely, never a toast (§6.5).</summary>
    internal const string ImageRemovedText = "Image removed.";

    /// <summary>The announcement when a re-read finds the feed gone (§3.1).</summary>
    internal const string FeedNoLongerExistsText = "This feed no longer exists.";

    private ExistingNewsFeed? _imageFeed;
    private Guid _imageKey;
    private bool _imageOpen;
    private HttpStatusCode? _imageFailure;

    private ExistingNewsFeed? _removingImage;
    private Guid _removeImageKey;
    private bool _removeImageOpen;
    private bool _removeImageBusy;
    private string? _removeImageError;
    private HttpStatusCode? _removeImageFailure;

    /// <summary>
    /// The image items, directly after Edit (§3 Entry points): Add image, or Change image and Remove image once one is
    /// set. Offered on any feed that is not archived — unlike Edit they need nothing from the management block. The
    /// archived rule is presentation only; the server accepts image writes on an archived feed (#647 §5.4a).
    /// </summary>
    private void AddImageItems(List<OdsMenuItem> items, ExistingNewsFeed feed, string name)
    {
        if (feed.ArchivedAtUtc is not null)
        {
            return;
        }

        var hasImage = feed.CustomImageVersion is not null;
        items.Add(hasImage
            ? Item("photo_camera", "Change image", name, () => OpenImage(feed))
            : Item("add_photo_alternate", "Add image", name, () => OpenImage(feed)));
        if (hasImage)
        {
            items.Add(Item("hide_image", "Remove image", name, () => OpenRemoveImage(feed)));
        }
    }

    // ── Add / change ───────────────────────────────────────────────────────────────────────────────

    private void OpenImage(ExistingNewsFeed feed)
    {
        if (!_canUpdate)
        {
            return;
        }

        // As for contacts, the card opens first, so the user sees the record the image lands on.
        _openId = feed.Id;
        _imageFeed = feed;
        _imageFailure = null;
        _imageKey = Guid.NewGuid();
        _imageOpen = true;
    }

    /// <summary>
    /// The dialog stays MOUNTED after it closes (the feed reference is kept until the next open re-keys it): the modal
    /// restores focus to <see cref="NewsFeedCard.MenuTriggerId"/> on its own closed render, which never comes if the
    /// close unmounts it.
    /// </summary>
    private async Task OnImageOpenChangedAsync(bool open)
    {
        var wasOpen = _imageOpen;
        _imageOpen = open;
        if (open || !wasOpen || _imageFeed is not { } feed)
        {
            return;
        }

        var failure = _imageFailure;
        _imageFailure = null;
        await AfterImageDialogAsync(feed.Id, failure);
    }

    private void OnImageFailed(HttpStatusCode status) => _imageFailure = status;

    // ── Remove ─────────────────────────────────────────────────────────────────────────────────────

    private void OpenRemoveImage(ExistingNewsFeed feed)
    {
        if (!_canUpdate)
        {
            return;
        }

        _removingImage = feed;
        _removeImageBusy = false;
        _removeImageError = null;
        _removeImageFailure = null;
        _removeImageKey = Guid.NewGuid();
        _removeImageOpen = true;
    }

    /// <summary>The remove body's fallback: a podcast with stored show artwork goes back to it (§3.2).</summary>
    internal static bool FallsBackToArtwork(ExistingNewsFeed feed) =>
        feed.Kind == NewsFeedKind.Podcast && feed.Podcast?.ArtworkId is not null;

    /// <summary>Kept mounted after close, as the crop dialog is, so its focus return runs.</summary>
    private async Task OnRemoveImageOpenChangedAsync(bool open)
    {
        var wasOpen = _removeImageOpen;
        _removeImageOpen = open;
        if (open || !wasOpen || _removingImage is not { } feed || _removeImageBusy)
        {
            return;
        }

        var failure = _removeImageFailure;
        _removeImageError = null;
        _removeImageFailure = null;
        await AfterImageDialogAsync(feed.Id, failure);
    }

    private Task CloseRemoveImageAsync() => OnRemoveImageOpenChangedAsync(false);

    private async Task RemoveImageAsync()
    {
        if (_removingImage is not { } feed || _removeImageBusy)
        {
            return;
        }

        _removeImageBusy = true;
        _removeImageError = null;
        StateHasChanged();
        var result = await News.DeleteFeedCustomImageAsync(feed.Id);
        _removeImageBusy = false;

        if (result.IsSuccess || result.Status == HttpStatusCode.NotFound)
        {
            // A 404 is either "no image" (already removed — treated as removed, §7) or "no feed": the re-read on close
            // tells them apart and, for a feed that is gone, says so instead.
            _removeImageOpen = false;
            var gone = !await RereadAsync(feed.Id);
            if (!gone)
            {
                Say(ImageRemovedText);
            }

            StateHasChanged();
            return;
        }

        // Rendered only on failure: inserting the role="alert" node is what announces it. The dialog stays open.
        _removeImageFailure = result.Status;
        _removeImageError = NewsFeedback.IsBusy(result.Problem) ? NewsFeedback.BusyText : result.Error;
        if (!_removeImageOpen)
        {
            // Closed (Escape) while the request ran: the close skipped its re-read, so it happens now.
            var failure = _removeImageFailure;
            _removeImageError = null;
            _removeImageFailure = null;
            await AfterImageDialogAsync(feed.Id, failure);
            return;
        }

        StateHasChanged();
    }

    // ── After either dialog ────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Every close re-reads the feed (§3.1, §3.3); a <c>403</c> while the dialog was open refreshes the claims, so the
    /// image items the caller lost leave the menu (§3 state 14).
    /// </summary>
    private async Task AfterImageDialogAsync(Guid feedId, HttpStatusCode? failure)
    {
        if (failure == HttpStatusCode.Forbidden)
        {
            await ClaimsRefresher.OnResponseAsync(HttpStatusCode.Forbidden);
        }

        await RereadAsync(feedId);
        StateHasChanged();
    }

    /// <summary>
    /// One read of the feed, replacing it in the list. Its id stays the card's <c>@key</c>, so the ⋯ trigger keeps its
    /// id and the dialog's focus return finds it. A <c>404</c> reloads the list and says the feed is gone; returns
    /// <c>false</c> then. Any other failure leaves the card as it was.
    /// </summary>
    private async Task<bool> RereadAsync(Guid feedId)
    {
        var result = await News.GetFeedAsync(feedId);
        if (result.Status == HttpStatusCode.NotFound)
        {
            await LoadAsync();
            Say(FeedNoLongerExistsText);
            return false;
        }

        if (result.Value is { } fresh)
        {
            Replace(fresh);
        }

        return true;
    }
}
