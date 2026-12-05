using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Odyssey.Api.Tests.Infrastructure;
using Odyssey.Context;
using Odyssey.Context.Authorization;
using Odyssey.Core.FileStorage;
using Odyssey.Core.Internet.News.CustomImages.Files;
using Odyssey.Core.Internet.News.Podcasts.Files;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Internet;
using Odyssey.Testing.Fixtures;
using Xunit;
using static Odyssey.Api.Tests.News.NewsApiTestSupport;

namespace Odyssey.Api.Tests.News;

/// <summary>
/// The three feed-image endpoints (issue #647 §5): the claim matrix by role, the validation and size surfaces, the
/// inline headers on 200 and 304, the allow-list checked before any 304, replace/no-op/remove, and the precedence the
/// feed, article and episode projections carry. The races and the key behaviour need real MariaDB and live in
/// <c>Odyssey.IntegrationTests</c>; EF InMemory enforces neither keys nor transactions.
/// </summary>
public class NewsFeedCustomImageApiTests(NewsFeedCustomImageApiTests.Host host) : SharedApiHostTests<NewsFeedCustomImageApiTests.Host>(host)
{
    private const string ActorUserId = "feed-image-actor";

    private static readonly string[] Manager = [PermissionClaims.NewsRead, PermissionClaims.NewsFeedsUpdate];

    private static string ImageUrl(Guid feedId) => $"/api/news-feeds/{feedId}/custom-image";

    // ── Claims (§7) ─────────────────────────────────────────────────────────────────────────────────

    public static TheoryData<string, HttpStatusCode, HttpStatusCode, HttpStatusCode> Roles => new()
    {
        { nameof(RolePermissions.AdminClaims), HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.NoContent },
        { nameof(RolePermissions.OwnerClaims), HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.NoContent },
        { nameof(RolePermissions.UserClaims), HttpStatusCode.OK, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden },
        { nameof(RolePermissions.GuestClaims), HttpStatusCode.OK, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden },
    };

    [Theory]
    [MemberData(nameof(Roles))]
    public async Task Each_role_reads_and_writes_as_its_claims_allow(
        string role, HttpStatusCode get, HttpStatusCode post, HttpStatusCode delete)
    {
        var claims = role switch
        {
            nameof(RolePermissions.AdminClaims) => RolePermissions.AdminClaims,
            nameof(RolePermissions.OwnerClaims) => RolePermissions.OwnerClaims,
            nameof(RolePermissions.UserClaims) => RolePermissions.UserClaims,
            _ => RolePermissions.GuestClaims,
        };
        var feedId = await Factory.SeedFeedAsync();
        using (var manager = Factory.ForCaller(Manager).CreateClient())
        {
            Assert.Equal(HttpStatusCode.OK, (await UploadAsync(manager, feedId, ContactImageFixtures.BaselinePng(), "image/png")).StatusCode);
        }

        using var client = Factory.ForCaller(claims).CreateClient();

        Assert.Equal(get, (await client.GetAsync(ImageUrl(feedId))).StatusCode);
        Assert.Equal(post, (await UploadAsync(client, feedId, ContactImageFixtures.BaselineJpeg(), "image/jpeg")).StatusCode);
        Assert.Equal(delete, (await client.DeleteAsync(ImageUrl(feedId))).StatusCode);
    }

    [Fact]
    public async Task An_unauthenticated_caller_is_401_on_every_verb()
    {
        var feedId = await Factory.SeedFeedAsync();
        using var client = Factory.AnonymousClient();

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(ImageUrl(feedId))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await UploadAsync(client, feedId, ContactImageFixtures.BaselinePng(), "image/png")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.DeleteAsync(ImageUrl(feedId))).StatusCode);
    }

    // ── Validation (§6) ─────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("image/gif")]
    [InlineData("image/svg+xml")]
    public async Task A_type_outside_the_allow_list_is_400_naming_the_accepted_types(string contentType)
    {
        var feedId = await Factory.SeedFeedAsync();
        using var client = Factory.ForCaller(Manager).CreateClient();
        var body = contentType == "image/gif" ? ContactImageFixtures.Gif() : "<svg xmlns=\"http://www.w3.org/2000/svg\"/>"u8.ToArray();

        var response = await UploadAsync(client, feedId, body, contentType);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.ProblemAsync();
        Assert.Equal(NewsErrorCodes.CustomImageInvalid, problem.Code());
        Assert.Contains(NewsFeedCustomImageLimits.TypeLabel, problem.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_png_declared_as_jpeg_is_400()
    {
        var feedId = await Factory.SeedFeedAsync();
        using var client = Factory.ForCaller(Manager).CreateClient();

        var response = await UploadAsync(client, feedId, ContactImageFixtures.BaselinePng(), "image/jpeg");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(NewsErrorCodes.CustomImageInvalid, (await response.ProblemAsync()).Code());
    }

    [Fact]
    public async Task An_animated_or_over_dimension_image_is_400()
    {
        var feedId = await Factory.SeedFeedAsync();
        using var client = Factory.ForCaller(Manager).CreateClient();

        Assert.Equal(HttpStatusCode.BadRequest, (await UploadAsync(client, feedId, ContactImageFixtures.AnimatedWebp(), "image/webp")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await UploadAsync(client, feedId, ContactImageFixtures.OverDimensionPng(), "image/png")).StatusCode);
    }

    [Fact]
    public async Task No_file_part_or_two_file_parts_is_400()
    {
        var feedId = await Factory.SeedFeedAsync();
        using var client = Factory.ForCaller(Manager).CreateClient();

        using var none = new MultipartFormDataContent { { new StringContent("x"), "note" } };
        var noneResponse = await client.PostAsync(ImageUrl(feedId), none);

        using var two = new MultipartFormDataContent();
        two.Add(Part(ContactImageFixtures.BaselinePng(), "image/png"), "file", "a.png");
        two.Add(Part(ContactImageFixtures.BaselineJpeg(), "image/jpeg"), "file", "b.jpg");
        var twoResponse = await client.PostAsync(ImageUrl(feedId), two);

        using var misnamed = new MultipartFormDataContent { { Part(ContactImageFixtures.BaselinePng(), "image/png"), "image", "a.png" } };
        var misnamedResponse = await client.PostAsync(ImageUrl(feedId), misnamed);

        Assert.Equal(HttpStatusCode.BadRequest, noneResponse.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, twoResponse.StatusCode);
        Assert.Equal(NewsErrorCodes.CustomImageInvalid, (await twoResponse.ProblemAsync()).Code());
        Assert.Equal(HttpStatusCode.BadRequest, misnamedResponse.StatusCode);
        Assert.Null(await ImageRowAsync(feedId));
    }

    [Fact]
    public async Task One_byte_over_the_cap_is_413_naming_the_cap()
    {
        var feedId = await Factory.SeedFeedAsync();
        using var client = Factory.ForCaller(Manager).CreateClient();
        var body = new byte[NewsFeedCustomImageLimits.MaxImageBytes + 1];

        var response = await UploadAsync(client, feedId, body, "image/png");

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        var problem = await response.ProblemAsync();
        Assert.Equal(NewsErrorCodes.CustomImageTooLarge, problem.Code());
        Assert.Contains($"{NewsFeedCustomImageLimits.MaxImageMegabytes} MB", problem.GetProperty("detail").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Uploading_to_a_missing_or_deleting_feed_is_404()
    {
        var deleting = await Factory.SeedFeedAsync(pendingDeletion: true);
        using var client = Factory.ForCaller(Manager).CreateClient();

        Assert.Equal(HttpStatusCode.NotFound, (await UploadAsync(client, Guid.NewGuid(), ContactImageFixtures.BaselinePng(), "image/png")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await UploadAsync(client, deleting, ContactImageFixtures.BaselinePng(), "image/png")).StatusCode);
    }

    [Fact]
    public async Task An_archived_feed_accepts_an_image()
    {
        var feedId = await Factory.SeedFeedAsync(archived: true);
        using var client = Factory.ForCaller(Manager).CreateClient();

        var response = await UploadAsync(client, feedId, ContactImageFixtures.BaselinePng(), "image/png");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotNull((await response.ReadAsync<ExistingNewsFeed>()).CustomImageVersion);
    }

    // ── The read path (§5.1) ────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_image_is_served_with_the_inline_headers_and_a_matching_etag_is_304_with_the_same_headers()
    {
        var feedId = await Factory.SeedFeedAsync();
        using var client = Factory.ForCaller(Manager).CreateClient();
        await UploadAsync(client, feedId, ContactImageFixtures.BaselinePng(), "image/png");

        var ok = await client.GetAsync(ImageUrl(feedId));
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        AssertImageHeaders(ok);
        Assert.Equal("image/png", ok.Content.Headers.ContentType?.MediaType);
        Assert.False(ok.Headers.ETag!.IsWeak);

        // Make the object unreadable: a 304 that opened it would now fail, so a 304 proves it was never opened.
        await Factory.WithContextAsync(async c =>
        {
            var row = await c.NewsFeedCustomImages.SingleAsync(i => i.NewsFeedId == feedId);
            (await c.StoredObjects.SingleAsync(o => o.Id == row.StoredObjectId)).State = StoredObjectState.PendingDelete;
            await c.SaveChangesAsync();
        });

        using var conditional = new HttpRequestMessage(HttpMethod.Get, ImageUrl(feedId));
        conditional.Headers.IfNoneMatch.Add(ok.Headers.ETag);
        var notModified = await client.SendAsync(conditional);

        Assert.Equal(HttpStatusCode.NotModified, notModified.StatusCode);
        AssertImageHeaders(notModified);
        Assert.Equal(ok.Headers.ETag, notModified.Headers.ETag);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(ImageUrl(feedId))).StatusCode);
    }

    [Fact]
    public async Task A_tampered_content_type_is_404_even_for_a_matching_etag()
    {
        var feedId = await Factory.SeedFeedAsync();
        using var client = Factory.ForCaller(Manager).CreateClient();
        await UploadAsync(client, feedId, ContactImageFixtures.BaselinePng(), "image/png");
        var etag = (await client.GetAsync(ImageUrl(feedId))).Headers.ETag!;
        await Factory.WithContextAsync(async c =>
        {
            (await c.NewsFeedCustomImages.SingleAsync(i => i.NewsFeedId == feedId)).ContentType = "image/svg+xml";
            await c.SaveChangesAsync();
        });

        using var conditional = new HttpRequestMessage(HttpMethod.Get, ImageUrl(feedId));
        conditional.Headers.IfNoneMatch.Add(etag);

        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(conditional)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(ImageUrl(feedId))).StatusCode);
    }

    [Fact]
    public async Task A_feed_without_an_image_or_being_deleted_is_404()
    {
        var plain = await Factory.SeedFeedAsync();
        using var client = Factory.ForCaller(Manager).CreateClient();

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(ImageUrl(plain))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(ImageUrl(Guid.NewGuid()))).StatusCode);

        await UploadAsync(client, plain, ContactImageFixtures.BaselinePng(), "image/png");
        await Factory.WithContextAsync(async c =>
        {
            (await c.NewsFeeds.SingleAsync(f => f.NewsFeedId == plain)).DeletionRequestedAtUtc = Base;
            await c.SaveChangesAsync();
        });
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(ImageUrl(plain))).StatusCode);
    }

    [Fact]
    public async Task The_stored_bytes_are_stripped_not_the_uploaded_ones()
    {
        var feedId = await Factory.SeedFeedAsync();
        using var client = Factory.ForCaller(Manager).CreateClient();
        var source = ContactImageFixtures.JpegWithMpfSecondImage();
        await UploadAsync(client, feedId, source, "image/jpeg");

        var stored = await (await client.GetAsync(ImageUrl(feedId))).Content.ReadAsByteArrayAsync();

        Assert.True(stored.Length < source.Length);
        Assert.DoesNotContain("MPF", System.Text.Encoding.Latin1.GetString(stored), StringComparison.Ordinal);
    }

    // ── Write path (§5.2, §5.3) ─────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Upload_returns_the_feed_with_a_version_and_records_the_row_on_the_feed_feature()
    {
        var feedId = await Factory.SeedFeedAsync();
        using var client = Factory.ForCaller(Manager).CreateClient();
        var before = await (await client.GetAsync($"/api/news-feeds/{feedId}")).ReadAsync<ExistingNewsFeed>();
        Assert.Null(before.CustomImageVersion);

        var response = await UploadAsync(client, feedId, ContactImageFixtures.StillWebp(), "image/webp", fileName: "holiday-snap.webp");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var feed = await response.ReadAsync<ExistingNewsFeed>();
        var row = (await ImageRowAsync(feedId))!;
        Assert.Equal(row.ImageVersion, feed.CustomImageVersion);
        Assert.Equal("image/webp", row.ContentType);
        Assert.Equal(ActorUserId, row.UploadedByUserId);

        // The upload is not a settings edit: a PUT built from the earlier read still applies.
        Assert.Equal(before.Version, feed.Version);
        var stored = await Factory.WithContextAsync(c => c.StoredObjects.AsNoTracking().SingleAsync(o => o.Id == row.StoredObjectId));
        Assert.Equal(NewsFeedCustomImageStorage.FeatureKey, stored.FeatureKey);
        Assert.Equal(StoredObjectState.Committed, stored.State);
        Assert.DoesNotContain("holiday", stored.RelativePath, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Identical_bytes_change_nothing_and_new_bytes_replace_in_place_and_release_the_old_object()
    {
        var feedId = await Factory.SeedFeedAsync();
        using var client = Factory.ForCaller(Manager).CreateClient();
        await UploadAsync(client, feedId, ContactImageFixtures.BaselinePng(), "image/png");
        var first = (await ImageRowAsync(feedId))!;

        var same = await (await UploadAsync(client, feedId, ContactImageFixtures.BaselinePng(), "image/png")).ReadAsync<ExistingNewsFeed>();
        var unchanged = (await ImageRowAsync(feedId))!;
        Assert.Equal(first.ImageVersion, same.CustomImageVersion);
        Assert.Equal(first.StoredObjectId, unchanged.StoredObjectId);
        Assert.Equal(1, await ObjectCountAsync());

        var replaced = await (await UploadAsync(client, feedId, ContactImageFixtures.BaselineJpeg(), "image/jpeg")).ReadAsync<ExistingNewsFeed>();
        var second = (await ImageRowAsync(feedId))!;

        Assert.NotEqual(first.ImageVersion, second.ImageVersion);
        Assert.Equal(second.ImageVersion, replaced.CustomImageVersion);
        Assert.NotEqual(first.StoredObjectId, second.StoredObjectId);
        Assert.Equal(StoredObjectState.PendingDelete, await ObjectStateAsync(first.StoredObjectId));
        Assert.Equal(StoredObjectState.Committed, await ObjectStateAsync(second.StoredObjectId));
        Assert.Equal("image/jpeg", (await client.GetAsync(ImageUrl(feedId))).Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Removing_releases_the_object_and_a_second_remove_is_404()
    {
        var feedId = await Factory.SeedFeedAsync();
        using var client = Factory.ForCaller(Manager).CreateClient();
        await UploadAsync(client, feedId, ContactImageFixtures.BaselinePng(), "image/png");
        var row = (await ImageRowAsync(feedId))!;

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync(ImageUrl(feedId))).StatusCode);
        Assert.Null(await ImageRowAsync(feedId));
        Assert.Equal(StoredObjectState.PendingDelete, await ObjectStateAsync(row.StoredObjectId));
        Assert.Null((await (await client.GetAsync($"/api/news-feeds/{feedId}")).ReadAsync<ExistingNewsFeed>()).CustomImageVersion);
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync(ImageUrl(feedId))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync(ImageUrl(Guid.NewGuid()))).StatusCode);
    }

    [Fact]
    public async Task A_row_mis_pointed_at_another_features_object_is_detached_never_released()
    {
        var feedId = await Factory.SeedFeedAsync();
        using var client = Factory.ForCaller(Manager).CreateClient();
        await UploadAsync(client, feedId, ContactImageFixtures.BaselinePng(), "image/png");
        var foreign = await PutArtworkObjectAsync(feedId);
        await Factory.WithContextAsync(async c =>
        {
            (await c.NewsFeedCustomImages.SingleAsync(i => i.NewsFeedId == feedId)).StoredObjectId = foreign;
            await c.SaveChangesAsync();
        });

        // Replace: the row heals onto a fresh object of its own feature, and the artwork survives.
        Assert.Equal(HttpStatusCode.OK, (await UploadAsync(client, feedId, ContactImageFixtures.BaselineJpeg(), "image/jpeg")).StatusCode);
        Assert.NotEqual(foreign, (await ImageRowAsync(feedId))!.StoredObjectId);
        Assert.Equal(StoredObjectState.Committed, await ObjectStateAsync(foreign));

        // Delete: the same rule.
        await Factory.WithContextAsync(async c =>
        {
            (await c.NewsFeedCustomImages.SingleAsync(i => i.NewsFeedId == feedId)).StoredObjectId = foreign;
            await c.SaveChangesAsync();
        });
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync(ImageUrl(feedId))).StatusCode);
        Assert.Equal(StoredObjectState.Committed, await ObjectStateAsync(foreign));
    }

    [Fact]
    public async Task A_put_carrying_image_members_neither_sets_nor_clears_the_image()
    {
        var feedId = await Factory.SeedFeedAsync();
        using var client = Factory.ForCaller(Manager).CreateClient();
        var uploaded = await (await UploadAsync(client, feedId, ContactImageFixtures.BaselinePng(), "image/png")).ReadAsync<ExistingNewsFeed>();

        var body = JsonBody(new
        {
            version = uploaded.Version,
            url = uploaded.Management!.Url,
            downloadImages = true,
            isActive = true,
            kind = "Article",
            autoDownload = false,
            autoDeleteEnabled = false,
            autoDeleteAfterDays = 30,
            customImageVersion = Guid.NewGuid(),
            customImage = (string?)null,
            storedObjectId = Guid.NewGuid(),
        });
        var response = await client.PutAsync($"/api/news-feeds/{feedId}", body);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(uploaded.CustomImageVersion, (await response.ReadAsync<ExistingNewsFeed>()).CustomImageVersion);
        Assert.Equal(uploaded.CustomImageVersion, (await ImageRowAsync(feedId))!.ImageVersion);
    }

    // ── Precedence (§4) ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Articles_carry_the_feed_image_version_in_the_list_and_the_detail()
    {
        var feedId = await Factory.SeedFeedAsync();
        var articleId = (await Factory.SeedArticlesAsync(feedId, 1))[0];
        using var client = Factory.ForCaller(Manager).CreateClient();

        var before = await (await client.GetAsync($"/api/news-articles?feedIds={feedId}")).ReadAsync<NewsArticlePage>();
        Assert.Null(Assert.Single(before.Items).FeedCustomImageVersion);

        var version = (await (await UploadAsync(client, feedId, ContactImageFixtures.BaselinePng(), "image/png")).ReadAsync<ExistingNewsFeed>()).CustomImageVersion;
        var after = await (await client.GetAsync($"/api/news-articles?feedIds={feedId}")).ReadAsync<NewsArticlePage>();
        var detail = await (await client.GetAsync($"/api/news-articles/{articleId}")).ReadAsync<NewsArticleDetail>();

        Assert.Equal(version, Assert.Single(after.Items).FeedCustomImageVersion);
        Assert.Equal(version, detail.FeedCustomImageVersion);
    }

    [Fact]
    public async Task An_episode_names_its_image_source_own_artwork_before_the_feed_image()
    {
        var feedId = await Factory.SeedFeedAsync("https://show.example.org/podcast.xml");
        await Factory.WithContextAsync(async c =>
        {
            (await c.NewsFeeds.SingleAsync(f => f.NewsFeedId == feedId)).Kind = NewsFeedKind.Podcast;
            await c.SaveChangesAsync();
        });
        var plain = await PodcastFeedsApiTests.SeedEpisodeAsync(Factory, feedId, PodcastAudioState.None);
        var withArt = await PodcastFeedsApiTests.SeedEpisodeAsync(Factory, feedId, PodcastAudioState.None);
        var artworkId = await SeedStoredArtworkAsync(feedId);
        await Factory.WithContextAsync(async c =>
        {
            (await c.PodcastEpisodes.SingleAsync(e => e.NewsArticleId == withArt)).ArtworkId = artworkId;
            await c.SaveChangesAsync();
        });
        using var client = Factory.ForCaller(Manager).CreateClient();

        var before = await client.GetFromJsonAsync<PodcastEpisodePage>($"/api/podcast-episodes?feedIds={feedId}", Json);
        Assert.Equal(EpisodeArtworkSource.None, before!.Items.Single(i => i.Id == plain).ArtworkSource);
        Assert.Equal(EpisodeArtworkSource.Episode, before.Items.Single(i => i.Id == withArt).ArtworkSource);

        var version = (await (await UploadAsync(client, feedId, ContactImageFixtures.BaselinePng(), "image/png")).ReadAsync<ExistingNewsFeed>()).CustomImageVersion;
        var after = await client.GetFromJsonAsync<PodcastEpisodePage>($"/api/podcast-episodes?feedIds={feedId}", Json);

        var plainAfter = after!.Items.Single(i => i.Id == plain);
        Assert.Equal(EpisodeArtworkSource.FeedCustomImage, plainAfter.ArtworkSource);
        Assert.Equal(version, plainAfter.FeedCustomImageVersion);
        Assert.Null(plainAfter.ArtworkId);
        var ownAfter = after.Items.Single(i => i.Id == withArt);
        Assert.Equal(EpisodeArtworkSource.Episode, ownAfter.ArtworkSource);
        Assert.Equal(artworkId, ownAfter.ArtworkId);
    }

    // ── Helpers ─────────────────────────────────────────────────────────────────────────────────────

    private static void AssertImageHeaders(HttpResponseMessage response)
    {
        Assert.Equal("nosniff", Header(response, "X-Content-Type-Options"));
        Assert.Equal("default-src 'none'; sandbox", Header(response, "Content-Security-Policy"));
        Assert.Equal("same-site", Header(response, "Cross-Origin-Resource-Policy"));
        Assert.True(response.Headers.CacheControl?.Private);
        Assert.True(response.Headers.CacheControl?.NoCache);
        Assert.NotNull(response.Headers.ETag);
    }

    private static string? Header(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) ? values.FirstOrDefault()
        : response.Content.Headers.TryGetValues(name, out var contentValues) ? contentValues.FirstOrDefault()
        : null;

    private static ByteArrayContent Part(byte[] bytes, string contentType)
    {
        var part = new ByteArrayContent(bytes);
        part.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        return part;
    }

    private static Task<HttpResponseMessage> UploadAsync(
        HttpClient client, Guid feedId, byte[] bytes, string contentType, string fileName = "crop.bin")
    {
        var content = new MultipartFormDataContent { { Part(bytes, contentType), "file", fileName } };
        return client.PostAsync(ImageUrl(feedId), content);
    }

    private Task<NewsFeedCustomImage?> ImageRowAsync(Guid feedId) =>
        Factory.WithContextAsync(c => c.NewsFeedCustomImages.AsNoTracking().SingleOrDefaultAsync(i => i.NewsFeedId == feedId));

    private Task<StoredObjectState> ObjectStateAsync(Guid id) =>
        Factory.WithContextAsync(c => c.StoredObjects.AsNoTracking().Where(o => o.Id == id).Select(o => o.State).SingleAsync());

    private Task<int> ObjectCountAsync() =>
        Factory.WithContextAsync(c => c.StoredObjects.AsNoTracking().CountAsync(o => o.FeatureKey == NewsFeedCustomImageStorage.FeatureKey));

    /// <summary>A committed object of the PodcastArtwork feature, the foreign object a mis-pointed row could name.</summary>
    private Task<Guid> PutArtworkObjectAsync(Guid feedId) =>
        Task.Run(async () =>
        {
            using var scope = Factory.Services.CreateScope();
            var context = scope.ServiceProvider.GetRequiredService<OdysseyContext>();
            var store = scope.ServiceProvider.GetRequiredService<IObjectStore>();
            var bytes = ContactImageFixtures.BaselinePng();
            var stored = await store.PutAsync(
                PodcastArtworkStorage.FeatureKey, new PodcastArtworkLayout(feedId), null, "o", "image/png", new MemoryStream(bytes), bytes.Length + 1,
                CancellationToken.None);
            await context.SaveChangesAsync();
            return stored.Id;
        });

    private Task<Guid> SeedStoredArtworkAsync(Guid feedId) =>
        Factory.WithContextAsync(async c =>
        {
            var id = Guid.NewGuid();
            c.PodcastArtwork.Add(new PodcastArtwork
            {
                PodcastArtworkId = id,
                NewsFeedId = feedId,
                SourceUrl = "https://a/episode.png",
                SourceUrlKeyHash = new byte[32],
                State = PodcastArtworkState.Stored,
                CreatedAtUtc = Base,
            });
            await c.SaveChangesAsync();
            return id;
        });

    public sealed class Host() : OdysseyApiFactory([], ActorUserId);
}
