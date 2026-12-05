using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Odyssey.Context;
using Odyssey.Core.FileStorage;
using Odyssey.Core.Internet.News.Reading;
using Odyssey.Core.Internet.News.CustomImages;
using Odyssey.Core.Internet.News.CustomImages.Files;
using Odyssey.Core.Internet.News.Podcasts;
using Odyssey.Core.Internet.News.Podcasts.Files;
using Odyssey.Dtos.Internet;
using Odyssey.Dtos.Journal;
using Odyssey.Testing.Fixtures;
using Xunit;

namespace Odyssey.Core.Tests.Internet;

/// <summary>
/// The feed image's validator, its release rule and the episode image precedence (issue #647 §4, §6, §7.10). The
/// container walk itself is pinned by <c>ContactAvatarValidationTests</c>; here only what the feed caller adds.
/// </summary>
public class NewsFeedCustomImageTests
{
    private const long Cap = NewsFeedCustomImageLimits.MaxImageBytes;

    // ── Limits ──────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void The_limits_are_the_contact_images_by_decision()
    {
        Assert.Equal(ContactAvatarLimits.MaxAvatarBytes, NewsFeedCustomImageLimits.MaxImageBytes);
        Assert.Equal(ContactAvatarLimits.MaxAvatarDimension, NewsFeedCustomImageLimits.MaxImageDimension);
        Assert.Equal(ContactAvatarLimits.TypeLabel, NewsFeedCustomImageLimits.TypeLabel);
        Assert.Equal(["image/png", "image/jpeg", "image/webp"], NewsFeedCustomImageLimits.AllowedContentTypes);
    }

    [Theory]
    [InlineData("image/png", "image/png")]
    [InlineData("IMAGE/PNG", null)]
    [InlineData("image/svg+xml", null)]
    [InlineData(null, null)]
    public void Only_an_exact_allow_list_member_is_canonical(string? stored, string? expected) =>
        Assert.Equal(expected, NewsFeedCustomImageLimits.CanonicalContentType(stored));

    // ── Validator ───────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void A_still_image_validates_and_comes_back_stripped()
    {
        var source = ContactImageFixtures.JpegWithExifAndComment();

        var image = NewsFeedCustomImageValidator.Validate(source, "image/jpeg", Cap);

        Assert.Equal("image/jpeg", image.ContentType);
        Assert.True(image.Bytes.Length < source.Length);
    }

    [Theory]
    [InlineData("gif")]
    [InlineData("animated-webp")]
    [InlineData("apng")]
    [InlineData("over-dimension")]
    [InlineData("truncated-png")]
    [InlineData("truncated-jpeg")]
    [InlineData("mismatch")]
    [InlineData("svg")]
    public void A_rejected_image_is_a_400_with_the_feed_image_code(string kind)
    {
        var (bytes, type) = kind switch
        {
            "gif" => (ContactImageFixtures.Gif(), "image/gif"),
            "animated-webp" => (ContactImageFixtures.AnimatedWebp(), "image/webp"),
            "apng" => (ContactImageFixtures.AnimatedPng(), "image/png"),
            "over-dimension" => (ContactImageFixtures.OverDimensionPng(), "image/png"),
            "truncated-png" => (ContactImageFixtures.BaselinePng()[..(ContactImageFixtures.BaselinePng().Length / 2)], "image/png"),
            "truncated-jpeg" => (ContactImageFixtures.BaselineJpeg()[..(ContactImageFixtures.BaselineJpeg().Length / 2)], "image/jpeg"),
            "mismatch" => (ContactImageFixtures.BaselinePng(), "image/jpeg"),
            _ => ("<svg/>"u8.ToArray(), "image/svg+xml"),
        };

        var error = Assert.Throws<NewsException>(() => NewsFeedCustomImageValidator.Validate(bytes, type, Cap));

        Assert.Equal(400, error.StatusCode);
        Assert.Equal(NewsErrorCodes.CustomImageInvalid, error.Code);
    }

    // ── Release rule ────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(NewsFeedCustomImageStorage.FeatureKey, StoredObjectState.Committed, true)]
    [InlineData(NewsFeedCustomImageStorage.FeatureKey, StoredObjectState.PendingDelete, true)]
    [InlineData(NewsFeedCustomImageStorage.FeatureKey, StoredObjectState.Pending, false)]
    [InlineData(PodcastArtworkStorage.FeatureKey, StoredObjectState.Committed, false)]
    [InlineData("FinanceFiles", StoredObjectState.Committed, false)]
    [InlineData("ContactAvatars", StoredObjectState.Committed, false)]
    public async Task Only_an_object_of_the_feed_image_feature_is_released(string featureKey, StoredObjectState state, bool released)
    {
        await using var context = NewContext();
        var id = Guid.NewGuid();
        context.StoredObjects.Add(new StoredObject
        {
            Id = id,
            VolumeId = Guid.NewGuid(),
            FeatureKey = featureKey,
            RelativePath = "x/y.png",
            State = state,
        });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();
        var store = new RecordingStore();

        var staged = await NewsFeedCustomImageRelease.StageAsync(store, context, id, Guid.NewGuid(), NullLogger.Instance, "delete", CancellationToken.None);

        Assert.Equal(released, staged);
        Assert.Equal(released ? [id] : [], store.Released);
    }

    [Fact]
    public async Task A_missing_object_releases_nothing()
    {
        await using var context = NewContext();
        var store = new RecordingStore();

        Assert.False(await NewsFeedCustomImageRelease.StageAsync(store, context, Guid.NewGuid(), Guid.NewGuid(), NullLogger.Instance, "purge", CancellationToken.None));
        Assert.Empty(store.Released);
    }

    // ── Precedence ──────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(true, true, true, EpisodeArtworkSource.Episode)]
    [InlineData(true, false, true, EpisodeArtworkSource.Episode)]
    [InlineData(false, true, true, EpisodeArtworkSource.FeedCustomImage)]
    [InlineData(false, true, false, EpisodeArtworkSource.FeedCustomImage)]
    [InlineData(false, false, true, EpisodeArtworkSource.Show)]
    [InlineData(false, false, false, EpisodeArtworkSource.None)]
    public void Own_artwork_wins_then_the_feed_image_then_the_show_artwork(bool own, bool custom, bool show, EpisodeArtworkSource expected) =>
        Assert.Equal(expected, PodcastEpisodeService.ArtworkSourceOf(
            own ? Guid.NewGuid() : null, custom ? Guid.NewGuid() : null, show ? Guid.NewGuid() : null));

    [Fact]
    public void The_storage_feature_is_graced_opaque_and_laid_out_by_feed()
    {
        var feature = NewsFeedCustomImageStorage.Feature;

        Assert.Equal(NewsFeedCustomImageStorage.FeatureKey, feature.Key);
        Assert.Equal("news-feed-custom-images", feature.RootFolder);
        Assert.Equal(StorageReleaseMode.Graced, feature.ReleaseMode);
    }

    private static OdysseyContext NewContext() =>
        new(new DbContextOptionsBuilder<OdysseyContext>().UseInMemoryDatabase($"feed-image-{Guid.NewGuid():N}").Options);

    /// <summary>Records <see cref="IObjectStore.StageRelease"/> and nothing else; the rule touches no other member.</summary>
    private sealed class RecordingStore : IObjectStore
    {
        public List<Guid> Released { get; } = [];

        public void StageRelease(StoredObject storedObject, bool immediate = false) => Released.Add(storedObject.Id);

        public Task<StoredObject> PutAsync(string featureKey, object? layoutArgs, string? originalFileName, string? suffix,
            string contentType, Stream content, long maxBytes, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<StoredObjectContent> OpenReadAsync(string featureKey, Guid storedObjectId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<StoredObjectReservation> ReserveAndWriteAsync(string featureKey, object? layoutArgs, string? originalFileName,
            string? suffix, string contentType, Stream content, long maxBytes, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public StoredObject AttachReserved(OdysseyContext context, StoredObjectReservation reservation) => throw new NotSupportedException();

        public Task AbandonReservationAsync(StoredObjectReservation reservation, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task StageReleaseAsync(Guid storedObjectId, bool immediate, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<string> ReadBackHashAsync(StoredObject storedObject, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
