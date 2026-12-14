using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Odyssey.Api.Tests.Infrastructure;
using Odyssey.Context;
using Odyssey.Core.FileStorage;
using Odyssey.Core.Internet.News.Files;
using Odyssey.Dtos.Internet;
using Xunit;
using static Odyssey.Api.Tests.News.NewsApiTestSupport;

namespace Odyssey.Api.Tests.News;

/// <summary>
/// The article list's <c>textLength</c> paths that need a host of their own or long bodies: the bounded read, a store
/// that fails part-way through a page, and the excerpt fallback's truncation flag.
/// </summary>
public class NewsListTextApiTests(NewsListTextApiTests.Host host) : SharedApiHostTests<NewsListTextApiTests.Host>(host)
{
    private const string Articles = "/api/news-articles";

    [Fact]
    public async Task A_body_far_longer_than_the_read_cap_is_read_only_to_the_cap_and_cut_at_a_word()
    {
        var factory = Factory.ForCaller(AllNewsClaims);
        var feed = await factory.SeedFeedAsync();
        var id = (await factory.SeedArticlesAsync(feed, 1))[0];
        await factory.SeedTextAsync(feed, id, "alpha beta gamma " + string.Concat(Enumerable.Repeat("delta ", 5_000)));
        using var client = factory.CreateClient();

        var item = (await (await client.GetAsync($"{Articles}?feedIds={feed}&textLength=12")).ReadAsync<NewsArticlePage>()).Items.Single();

        Assert.Equal(("alpha beta", true), (item.Text, item.TextTruncated));
    }

    [Fact]
    public async Task A_read_cap_that_ends_inside_a_surrogate_pair_still_cuts_cleanly()
    {
        var factory = Factory.ForCaller(AllNewsClaims);
        var feed = await factory.SeedFeedAsync();
        var id = (await factory.SeedArticlesAsync(feed, 1))[0];
        // textLength 4 reads 2 × 4 + 2 = 10 UTF-16 units: the 10th is the high half of the emoji.
        await factory.SeedTextAsync(feed, id, "ab cd efg😀 more");
        using var client = factory.CreateClient();

        var item = (await (await client.GetAsync($"{Articles}?feedIds={feed}&textLength=4")).ReadAsync<NewsArticlePage>()).Items.Single();

        Assert.Equal(("ab", true), (item.Text, item.TextTruncated));
    }

    [Fact]
    public async Task A_store_that_fails_part_way_stops_further_reads_and_the_rest_of_the_page_gets_its_excerpt()
    {
        var gate = new FailingReads(failFrom: 2);
        using var factory = new OdysseyApiFactory(AllNewsClaims, configureServices: services =>
        {
            services.AddSingleton(gate);
            services.RemoveAll<IObjectStore>();
            services.AddScoped<ObjectStore>();
            services.AddScoped<IObjectStore>(sp => new FailingStore(sp.GetRequiredService<ObjectStore>(), gate));
        });
        var feed = await factory.SeedFeedAsync();
        var ids = await factory.SeedArticlesAsync(feed, 3, step: TimeSpan.FromMinutes(-1));
        foreach (var id in ids)
        {
            await factory.SeedTextAsync(feed, id, $"Body of {id}");
        }

        using var client = factory.CreateClient();

        var response = await client.GetAsync($"{Articles}?feedIds={feed}&textLength=500");

        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        var items = (await response.ReadAsync<NewsArticlePage>()).Items;
        Assert.Equal($"Body of {ids[0]}", items[0].Text);
        Assert.Equal(["Excerpt of Article 1", "Excerpt of Article 2"], items.Skip(1).Select(i => i.Text));
        Assert.Equal(2, gate.Opens);
    }

    [Theory]
    [InlineData(500, true)]
    [InlineData(5, false)]
    public async Task The_excerpt_fallback_is_truncated_when_the_body_is_longer_than_the_excerpt(int bodyLength, bool truncated)
    {
        var factory = Factory.ForCaller(AllNewsClaims);
        var feed = await factory.SeedFeedAsync();
        var id = (await factory.SeedArticlesAsync(feed, 1))[0];
        await factory.WithContextAsync(async context =>
        {
            var article = await context.NewsArticles.FindAsync(id);
            article!.BodyLength = bodyLength;
            await context.SaveChangesAsync();
        });
        using var client = factory.CreateClient();

        // No plain-text file row: the item falls back to its excerpt, which fits the length uncut.
        var item = (await (await client.GetAsync($"{Articles}?feedIds={feed}&textLength=500")).ReadAsync<NewsArticlePage>()).Items.Single();

        Assert.Equal(("Excerpt of Article 0", truncated), (item.Text, item.TextTruncated));
    }

    private sealed class FailingReads(int failFrom)
    {
        private int opens;

        public int Opens => opens;

        public bool Fails() => Interlocked.Increment(ref opens) >= failFrom;
    }

    /// <summary>The real store, except that news text reads fail as an unavailable store from the Nth on.</summary>
    private sealed class FailingStore(IObjectStore inner, FailingReads gate) : IObjectStore
    {
        public Task<StoredObject> PutAsync(
            string featureKey, object? layoutArgs, string? originalFileName, string? suffix, string contentType,
            Stream content, long maxBytes, CancellationToken cancellationToken) =>
            inner.PutAsync(featureKey, layoutArgs, originalFileName, suffix, contentType, content, maxBytes, cancellationToken);

        public Task<StoredObjectReservation> ReserveAndWriteAsync(
            string featureKey, object? layoutArgs, string? originalFileName, string? suffix, string contentType,
            Stream content, long maxBytes, CancellationToken cancellationToken) =>
            inner.ReserveAndWriteAsync(featureKey, layoutArgs, originalFileName, suffix, contentType, content, maxBytes, cancellationToken);

        public StoredObject AttachReserved(OdysseyContext context, StoredObjectReservation reservation) =>
            inner.AttachReserved(context, reservation);

        public Task AbandonReservationAsync(StoredObjectReservation reservation, CancellationToken cancellationToken) =>
            inner.AbandonReservationAsync(reservation, cancellationToken);

        public Task<StoredObjectContent> OpenReadAsync(string featureKey, Guid storedObjectId, CancellationToken cancellationToken) =>
            featureKey == NewsArticleStorage.FeatureKey && gate.Fails()
                ? throw new FileStorageUnavailableException("test: the volume went away")
                : inner.OpenReadAsync(featureKey, storedObjectId, cancellationToken);

        public void StageRelease(StoredObject storedObject, bool immediate = false) => inner.StageRelease(storedObject, immediate);

        public Task StageReleaseAsync(Guid storedObjectId, bool immediate, CancellationToken cancellationToken) =>
            inner.StageReleaseAsync(storedObjectId, immediate, cancellationToken);

        public Task<string> ReadBackHashAsync(StoredObject storedObject, CancellationToken cancellationToken) =>
            inner.ReadBackHashAsync(storedObject, cancellationToken);
    }

    /// <summary>The class's shared host: every caller's claims travel per request (<see cref="SharedApiHostClients"/>).</summary>
    public sealed class Host() : OdysseyApiFactory([]);
}
