using Odyssey.Context;
using Odyssey.Core.FileStorage;

namespace Odyssey.Core.Internet.News.CustomImages.Files;

/// <summary>
/// The feed custom-image feature (issue #647 §3): <c>news-feed-custom-images/&lt;feedId:N&gt;/&lt;storedObjectId:N&gt;.&lt;ext&gt;</c>.
/// Opaque names, so nothing from the client's file name reaches the disk. Graced like every production feature: a removed
/// or replaced image stays on disk for the deletion grace. <see cref="NewsFeedCustomImage"/> is its one referencing table,
/// and every host with volumes must bind it (check B1).
/// </summary>
public static class NewsFeedCustomImageStorage
{
    public const string FeatureKey = "NewsFeedCustomImages";

    public const string RootFolder = "news-feed-custom-images";

    public static readonly StorageFeature Feature = StorageFeature.Create<NewsFeedCustomImageLayout>(
        FeatureKey,
        RootFolder,
        args => [args.FeedId.ToString("N")],
        StorageReleaseMode.Graced,
        StorageFeatureReference.To<NewsFeedCustomImage>(i => (Guid?)i.StoredObjectId),
        StorageNamingMode.Opaque);
}

/// <summary>Where one feed's custom image is written.</summary>
public sealed record NewsFeedCustomImageLayout(Guid FeedId);
