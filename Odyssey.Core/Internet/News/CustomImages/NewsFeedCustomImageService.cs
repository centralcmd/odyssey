using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using MySqlConnector;
using Odyssey.Context;
using Odyssey.Core.Finance;
using Odyssey.Core.FileStorage;
using Odyssey.Core.Internet.News.CustomImages.Files;
using Odyssey.Core.Internet.News.Reading;
using Odyssey.Dtos.Internet;

namespace Odyssey.Core.Internet.News.CustomImages;

/// <summary>
/// What the read path needs to answer a request, from the row alone: the stored object, the allow-list constant for the
/// content type (never the column echoed back) and the hash for the strong <c>ETag</c>.
/// </summary>
public sealed record NewsFeedCustomImageDescriptor(Guid StoredObjectId, string ContentType, string Sha256Hex);

/// <summary>What an upload did.</summary>
public enum NewsFeedCustomImageUploadOutcome
{
    /// <summary>The feed is missing, pending deletion, or was purged while the upload ran: a <c>404</c>.</summary>
    FeedNotFound,

    /// <summary>The first image of the feed was stored.</summary>
    Created,

    /// <summary>The image was replaced in place and the previous object released.</summary>
    Replaced,

    /// <summary>The stripped bytes equal the current healthy image: nothing was written or released.</summary>
    Unchanged,
}

/// <summary>
/// A news feed's one uploaded image (issue #647): upload or replace, remove, and the read path's descriptor and content.
/// Shared household data, so there is no owner check; <c>news-feeds.update</c> gates the writes and <c>news.read</c> the
/// read. Rules that are easy to get backwards:
/// <list type="bullet">
///   <item>The bytes are reserved and written BEFORE the row write; the reservation's attach, the row's insert or in-place
///   update and the previous object's graced release share ONE <c>SaveChangesAsync</c>.</item>
///   <item>Only three classified save failures abandon the reservation: a concurrency-token mismatch or a duplicate key
///   (<c>409</c>), and a missing feed key (the feed was purged meanwhile, <c>404</c>). Any other failure is ambiguous —
///   the save may have committed — so it is rethrown (<c>500</c>) and the reservation is left to the store's
///   abandoned-write sweep; abandoning it then could delete the file of a committed row.</item>
///   <item>Every release goes through <see cref="NewsFeedCustomImageRelease"/>, which checks the object's feature.</item>
/// </list>
/// </summary>
public sealed class NewsFeedCustomImageService(
    OdysseyContext context,
    IObjectStore store,
    IUploadLimitsLookup uploadLimits,
    TimeProvider time,
    ILogger<NewsFeedCustomImageService> logger)
{
    /// <summary><c>min(global upload cap, <see cref="NewsFeedCustomImageLimits.MaxImageBytes"/>)</c>; <c>min</c> only.</summary>
    public async Task<long> GetEffectiveMaxBytesAsync(CancellationToken cancellationToken = default)
    {
        var limits = await uploadLimits.GetAsync(cancellationToken);
        return Math.Min(limits.MaxUploadBytes, NewsFeedCustomImageLimits.MaxImageBytes);
    }

    // ── Read ──────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The row's metadata only — never the stored bytes, so a revalidation that answers <c>304</c> opens nothing. <c>null</c>
    /// when the feed is missing or pending deletion, has no image, or the stored content type is not on the allow-list (a
    /// tampered row): the four are one <c>404</c>, and the allow-list check comes before any <c>304</c>.
    /// </summary>
    public Task<NewsFeedCustomImageDescriptor?> GetDescriptorAsync(Guid feedId, CancellationToken cancellationToken = default) =>
        NewsQueryGuard.RunAsync(async () =>
        {
            var row = await (from image in context.NewsFeedCustomImages.AsNoTracking()
                             join feed in context.NewsFeeds.AsNoTracking() on image.NewsFeedId equals feed.NewsFeedId
                             where image.NewsFeedId == feedId && feed.DeletionRequestedAtUtc == null
                             select new { image.StoredObjectId, image.ContentType, image.Sha256 })
                .News().FirstOrDefaultAsync(cancellationToken);
            if (row is null)
            {
                return null;
            }

            if (NewsFeedCustomImageLimits.CanonicalContentType(row.ContentType) is not { } contentType)
            {
                logger.LogWarning(
                    "News feed {FeedId}'s custom image has a content type outside the allow-list; it is not served.", feedId);
                return null;
            }

            return (NewsFeedCustomImageDescriptor?)new NewsFeedCustomImageDescriptor(
                row.StoredObjectId, contentType, Convert.ToHexStringLower(row.Sha256));
        });

    /// <summary>The stored bytes, or <c>null</c> when the object is gone or is not a committed object of this feature.</summary>
    public async Task<StoredObjectContent?> OpenAsync(NewsFeedCustomImageDescriptor descriptor, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        try
        {
            return await store.OpenReadAsync(NewsFeedCustomImageStorage.FeatureKey, descriptor.StoredObjectId, cancellationToken);
        }
        catch (DomainNotFoundException)
        {
            return null;
        }
    }

    // ── Write ─────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Validates, strips and stores <paramref name="bytes"/> as the feed's image (§3). The caller has already enforced the
    /// effective byte cap (<c>413</c>) and the one-<c>file</c>-part rule.
    /// </summary>
    /// <exception cref="NewsException"><c>400 news-feed-custom-image-invalid</c> or <c>409 news-feed-custom-image-changed</c>.</exception>
    public async Task<NewsFeedCustomImageUploadOutcome> UploadAsync(
        Guid feedId, byte[] bytes, string? declaredContentType, string userId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(bytes);

        // Existence FIRST: validation is the CPU-bound half, a container walk twice over untrusted bytes, so it is not
        // spent on an id that resolves to nothing.
        if (!await FeedExistsAsync(feedId, cancellationToken))
        {
            return NewsFeedCustomImageUploadOutcome.FeedNotFound;
        }

        var effectiveMaxBytes = await GetEffectiveMaxBytesAsync(cancellationToken);
        var validated = NewsFeedCustomImageValidator.Validate(bytes, declaredContentType, effectiveMaxBytes);
        var sha256 = SHA256.HashData(validated.Bytes);

        var existing = await context.NewsFeedCustomImages.FirstOrDefaultAsync(i => i.NewsFeedId == feedId, cancellationToken);
        if (existing is not null && existing.Sha256.AsSpan().SequenceEqual(sha256) && await IsHealthyAsync(existing, cancellationToken))
        {
            logger.LogInformation(
                "News feed {FeedId} custom image upload by {UserId} matched the current image ({ContentType}, {SizeBytes} bytes); nothing changed.",
                feedId, userId, validated.ContentType, validated.Bytes.LongLength);
            return NewsFeedCustomImageUploadOutcome.Unchanged;
        }

        StoredObjectReservation reservation;
        await using (var content = new MemoryStream(validated.Bytes, writable: false))
        {
            reservation = await store.ReserveAndWriteAsync(
                NewsFeedCustomImageStorage.FeatureKey, new NewsFeedCustomImageLayout(feedId), originalFileName: null, suffix: null,
                validated.ContentType, content, Math.Max(1, validated.Bytes.LongLength), cancellationToken);
        }

        var now = time.GetUtcNow().UtcDateTime;
        var stored = store.AttachReserved(context, reservation);
        var outcome = NewsFeedCustomImageUploadOutcome.Created;
        if (existing is null)
        {
            context.NewsFeedCustomImages.Add(new NewsFeedCustomImage
            {
                NewsFeedId = feedId,
                StoredObjectId = stored.Id,
                ContentType = validated.ContentType,
                SizeBytes = validated.Bytes.LongLength,
                Width = validated.Width,
                Height = validated.Height,
                Sha256 = sha256,
                ImageVersion = Guid.NewGuid(),
                UploadedAtUtc = now,
                UploadedByUserId = userId,
            });
        }
        else
        {
            // In place, never delete-and-insert: the concurrency token then catches two concurrent replaces.
            await NewsFeedCustomImageRelease.StageAsync(store, context, existing.StoredObjectId, feedId, logger, "replace", cancellationToken);
            existing.StoredObjectId = stored.Id;
            existing.ContentType = validated.ContentType;
            existing.SizeBytes = validated.Bytes.LongLength;
            existing.Width = validated.Width;
            existing.Height = validated.Height;
            existing.Sha256 = sha256;
            existing.ImageVersion = Guid.NewGuid();
            existing.UploadedAtUtc = now;
            existing.UploadedByUserId = userId;
            outcome = NewsFeedCustomImageUploadOutcome.Replaced;
        }

        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            await AbandonAsync(reservation);
            throw NewsErrors.CustomImageChanged(feedId);
        }
        catch (DbUpdateException ex) when (IsMySql(ex, MySqlErrorCode.DuplicateKeyEntry))
        {
            await AbandonAsync(reservation);
            throw NewsErrors.CustomImageChanged(feedId);
        }
        catch (DbUpdateException ex) when (IsMySql(ex, MySqlErrorCode.NoReferencedRow2) || IsMySql(ex, MySqlErrorCode.NoReferencedRow))
        {
            // The feed was purged between the existence check and the insert: the key is what makes that race safe.
            await AbandonAsync(reservation);
            return NewsFeedCustomImageUploadOutcome.FeedNotFound;
        }

        // The VALIDATED content type, never the declared one. No file name, no hash, no bytes.
        logger.LogInformation(
            "News feed {FeedId} custom image {Action} by {UserId} ({ContentType}, {SizeBytes} bytes).",
            feedId, outcome == NewsFeedCustomImageUploadOutcome.Created ? "set" : "replaced", userId, validated.ContentType,
            validated.Bytes.LongLength);
        return outcome;
    }

    /// <summary>
    /// Removes the feed's image (§5.3): the row is deleted and its object released, graced. <c>false</c> when the feed is
    /// missing or pending deletion, or has no image.
    /// </summary>
    /// <exception cref="NewsException"><c>409 news-feed-custom-image-changed</c> when a concurrent replace won.</exception>
    public async Task<bool> RemoveAsync(Guid feedId, string? userId, CancellationToken cancellationToken = default)
    {
        if (!await FeedExistsAsync(feedId, cancellationToken))
        {
            return false;
        }

        var existing = await context.NewsFeedCustomImages.FirstOrDefaultAsync(i => i.NewsFeedId == feedId, cancellationToken);
        if (existing is null)
        {
            return false;
        }

        await NewsFeedCustomImageRelease.StageAsync(store, context, existing.StoredObjectId, feedId, logger, "delete", cancellationToken);
        context.NewsFeedCustomImages.Remove(existing);
        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw NewsErrors.CustomImageChanged(feedId);
        }

        logger.LogInformation(
            "News feed {FeedId} custom image removed by {UserId} ({ContentType}, {SizeBytes} bytes).",
            feedId, userId, existing.ContentType, existing.SizeBytes);
        return true;
    }

    private Task<bool> FeedExistsAsync(Guid feedId, CancellationToken cancellationToken) =>
        context.NewsFeeds.AsNoTracking().AnyAsync(f => f.NewsFeedId == feedId && f.DeletionRequestedAtUtc == null, cancellationToken);

    /// <summary>
    /// Whether the identical-hash no-op may apply (§3 step 5): the row's type is on the allow-list and its object is a
    /// committed object of this feature. Otherwise the upload goes ahead as a replace, which repairs the row.
    /// </summary>
    private async Task<bool> IsHealthyAsync(NewsFeedCustomImage existing, CancellationToken cancellationToken)
    {
        if (!NewsFeedCustomImageLimits.IsAllowedContentType(existing.ContentType))
        {
            return false;
        }

        return await context.StoredObjects.AsNoTracking().AnyAsync(
            o => o.Id == existing.StoredObjectId
                && o.FeatureKey == NewsFeedCustomImageStorage.FeatureKey
                && o.State == StoredObjectState.Committed,
            cancellationToken);
    }

    /// <summary>
    /// Removes a reservation that will never be attached, through the store's own context: the request context is poisoned
    /// by the failed entities. Best effort; whatever is left, the abandoned-write sweep removes within the hour.
    /// </summary>
    private async Task AbandonAsync(StoredObjectReservation reservation)
    {
        try
        {
            await store.AbandonReservationAsync(reservation, CancellationToken.None);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "The abandoned custom-image reservation {StoredObjectId} is left to the sweep.", reservation.Id);
        }
    }

    private static bool IsMySql(DbUpdateException exception, MySqlErrorCode code) =>
        exception.GetBaseException() is MySqlException mySql && mySql.ErrorCode == code;
}
