using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Odyssey.Context;
using Odyssey.Core.FileStorage;
using Odyssey.Core.Internet.News.CustomImages.Files;

namespace Odyssey.Core.Internet.News.CustomImages;

/// <summary>
/// <b>The release rule, expressed once</b> (issue #647 §7.10). Three paths release a feed's custom image and every one calls
/// this: <c>DELETE /api/news-feeds/{id}/custom-image</c>, the replace half of <c>POST</c>, and the feed purge
/// (<c>NewsFeedPurger</c>). It stages a graced release only when the stored object belongs to
/// <see cref="NewsFeedCustomImageStorage.FeatureKey"/>. A row mis-pointed at any other feature's object (an artwork, an
/// audio file, an article file, a Files-store file) is logged and the object is never released; the caller then detaches
/// the row from it (deletes the row, repoints it, or lets the purge cascade remove it). A content-type check would not be
/// enough: a mis-pointed row with a self-consistent <c>image/png</c> passes one.
///
/// <para>
/// A reservation that was never committed (a failed upload save) does not come here: it is abandoned with
/// <see cref="IObjectStore.AbandonReservationAsync"/>, because <see cref="IObjectStore.StageRelease"/> accepts committed
/// objects only.
/// </para>
/// </summary>
public static class NewsFeedCustomImageRelease
{
    /// <summary>
    /// Stages the release onto <paramref name="context"/> without saving, so it commits with the caller's change to the
    /// reference. Returns <c>true</c> when a release was staged; <c>false</c> when the object is gone or belongs to
    /// another feature (logged as a Warning, the object untouched).
    /// </summary>
    /// <param name="site">Which of the three paths is calling (<c>delete</c>, <c>replace</c>, <c>purge</c>), for the log only.</param>
    public static async Task<bool> StageAsync(
        IObjectStore store,
        OdysseyContext context,
        Guid storedObjectId,
        Guid feedId,
        ILogger logger,
        string site,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(logger);
        var stored = await context.StoredObjects.SingleOrDefaultAsync(o => o.Id == storedObjectId, cancellationToken);
        if (stored is null)
        {
            return false;
        }

        if (!string.Equals(stored.FeatureKey, NewsFeedCustomImageStorage.FeatureKey, StringComparison.Ordinal))
        {
            // Detach, never release: a mis-pointed reference is a defect to investigate, not a licence to destroy what it
            // points at. Ids and the feature key only.
            logger.LogWarning(
                "News feed {FeedId}'s custom image points at stored object {StoredObjectId} of feature {FeatureKey}, not "
                + "{ExpectedFeature}; the reference was detached and the object left untouched ({Site} path).",
                feedId, storedObjectId, stored.FeatureKey, NewsFeedCustomImageStorage.FeatureKey, site);
            return false;
        }

        if (stored.State is not (StoredObjectState.Committed or StoredObjectState.PendingDelete))
        {
            return false;
        }

        store.StageRelease(stored);
        return true;
    }
}
