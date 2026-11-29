using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Odyssey.Api.Tests.Infrastructure;
using Odyssey.Dtos.Internet;
using Xunit;
using static Odyssey.Api.Tests.News.NewsApiTestSupport;

namespace Odyssey.Api.Tests.News;

/// <summary>
/// Feed type provenance on the feed endpoints (issue #610 §5.1–§5.3): <c>Automatic</c> on create and update, the
/// update table for undecided and decided feeds, and <c>kindSource</c> on every read. Names carry the AC they pin.
/// </summary>
public class NewsFeedKindSourceApiTests(NewsFeedKindSourceApiTests.Host host) : SharedApiHostTests<NewsFeedKindSourceApiTests.Host>(host)
{
    private const string Feeds = "/api/news-feeds";

    private static UpdateNewsFeed Put(ExistingNewsFeed feed, NewsFeedKindChoice kind, bool autoDownload = false, bool autoDelete = false) => new()
    {
        Version = feed.Version,
        Url = feed.Management!.Url,
        CustomTitle = "Renamed",
        DownloadImages = feed.DownloadImages,
        IsActive = feed.IsActive,
        Kind = kind,
        AutoDownload = autoDownload,
        AutoDeleteEnabled = autoDelete,
        AutoDeleteAfterDays = 30,
    };

    private static async Task<ExistingNewsFeed> CreateAsync(HttpClient client, NewsFeedKindChoice kind)
    {
        var response = await client.PostAsJsonAsync(Feeds, new NewNewsFeed { Url = $"https://kind-{Guid.NewGuid():N}.example.org/rss", Kind = kind });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await response.ReadAsync<ExistingNewsFeed>();
    }

    private async Task<ExistingNewsFeed> WithSourceAsync(HttpClient client, NewsFeedKind kind, NewsFeedKindSource source)
    {
        var feed = await CreateAsync(client, kind.ToChoice());
        await Factory.WithContextAsync(async context =>
        {
            var row = await context.NewsFeeds.SingleAsync(f => f.NewsFeedId == feed.Id);
            row.KindSource = source;
            await context.SaveChangesAsync();
        });
        return await (await client.GetAsync($"{Feeds}/{feed.Id}")).ReadAsync<ExistingNewsFeed>();
    }

    [Fact]
    public async Task AC15_Automatic_creates_a_pending_article_feed_and_an_absent_kind_is_the_users_article()
    {
        using var client = Factory.ForCaller(AllNewsClaims).CreateClient();

        var automatic = await CreateAsync(client, NewsFeedKindChoice.Automatic);
        var plain = await (await client.PostAsJsonAsync(Feeds, new { url = "https://absent-kind.example.org/rss" })).ReadAsync<ExistingNewsFeed>();
        var podcast = await CreateAsync(client, NewsFeedKindChoice.Podcast);

        Assert.Equal((NewsFeedKind.Article, NewsFeedKindSource.Pending), (automatic.Kind, automatic.KindSource));
        Assert.Equal((NewsFeedKind.Article, NewsFeedKindSource.User), (plain.Kind, plain.KindSource));
        Assert.Equal((NewsFeedKind.Podcast, NewsFeedKindSource.User), (podcast.Kind, podcast.KindSource));
    }

    [Theory]
    [InlineData(true, false, "autoDownload")]
    [InlineData(false, true, "autoDeleteEnabled")]
    public async Task AC15_Automatic_with_automation_is_422_keyed_by_the_switch(bool autoDownload, bool autoDelete, string field)
    {
        using var client = Factory.ForCaller(AllNewsClaims).CreateClient();

        var response = await client.PostAsJsonAsync(Feeds, new NewNewsFeed
        {
            Url = $"https://auto-{field}-kind.example.org/rss",
            Kind = NewsFeedKindChoice.Automatic,
            AutoDownload = autoDownload,
            AutoDeleteEnabled = autoDelete,
        });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var problem = await response.ProblemAsync();
        Assert.Equal(NewsErrorCodes.FeedAutomationNotPodcast, problem.Code());
        Assert.True(problem.HasError(field));
    }

    [Fact]
    public async Task AC13_A_posted_kind_source_is_ignored()
    {
        using var client = Factory.ForCaller(AllNewsClaims).CreateClient();

        var created = await (await client.PostAsync(Feeds, JsonBody(new { url = "https://posted-source.example.org/rss", kind = "Podcast", kindSource = "Detected" })))
            .ReadAsync<ExistingNewsFeed>();
        var response = await client.PutAsync($"{Feeds}/{created.Id}", JsonBody(new
        {
            version = created.Version,
            url = created.Management!.Url,
            downloadImages = true,
            isActive = true,
            kind = "Podcast",
            kindSource = "Pending",
            autoDownload = false,
            autoDeleteEnabled = false,
            autoDeleteAfterDays = 30,
        }));

        Assert.Equal(NewsFeedKindSource.User, created.KindSource);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(NewsFeedKindSource.User, (await response.ReadAsync<ExistingNewsFeed>()).KindSource);
    }

    [Theory]
    // §5.2, one row each: stored kind, stored source, request → resulting kind and source.
    [InlineData(NewsFeedKind.Article, NewsFeedKindSource.Pending, NewsFeedKindChoice.Automatic, NewsFeedKind.Article, NewsFeedKindSource.Pending)]
    [InlineData(NewsFeedKind.Article, NewsFeedKindSource.Pending, NewsFeedKindChoice.Article, NewsFeedKind.Article, NewsFeedKindSource.Pending)]
    [InlineData(NewsFeedKind.Article, NewsFeedKindSource.Pending, NewsFeedKindChoice.Podcast, NewsFeedKind.Podcast, NewsFeedKindSource.User)]
    [InlineData(NewsFeedKind.Podcast, NewsFeedKindSource.Detected, NewsFeedKindChoice.Automatic, NewsFeedKind.Podcast, NewsFeedKindSource.Detected)]
    [InlineData(NewsFeedKind.Podcast, NewsFeedKindSource.Import, NewsFeedKindChoice.Podcast, NewsFeedKind.Podcast, NewsFeedKindSource.Import)]
    [InlineData(NewsFeedKind.Article, NewsFeedKindSource.Detected, NewsFeedKindChoice.Article, NewsFeedKind.Article, NewsFeedKindSource.Detected)]
    [InlineData(NewsFeedKind.Article, NewsFeedKindSource.Detected, NewsFeedKindChoice.Podcast, NewsFeedKind.Podcast, NewsFeedKindSource.User)]
    [InlineData(NewsFeedKind.Podcast, NewsFeedKindSource.Import, NewsFeedKindChoice.Article, NewsFeedKind.Article, NewsFeedKindSource.User)]
    public async Task AC16_The_update_table(
        NewsFeedKind storedKind, NewsFeedKindSource storedSource, NewsFeedKindChoice request, NewsFeedKind expectedKind, NewsFeedKindSource expectedSource)
    {
        using var client = Factory.ForCaller(AllNewsClaims).CreateClient();
        var feed = await WithSourceAsync(client, storedKind, storedSource);

        var response = await client.PutAsJsonAsync($"{Feeds}/{feed.Id}", Put(feed, request));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var updated = await response.ReadAsync<ExistingNewsFeed>();
        Assert.Equal((expectedKind, expectedSource, "Renamed"), (updated.Kind, updated.KindSource, updated.CustomTitle));
    }

    [Theory]
    [InlineData(NewsFeedKind.Article, NewsFeedKindSource.Pending, NewsFeedKindChoice.Automatic)]
    [InlineData(NewsFeedKind.Article, NewsFeedKindSource.Pending, NewsFeedKindChoice.Article)]
    [InlineData(NewsFeedKind.Article, NewsFeedKindSource.Detected, NewsFeedKindChoice.Automatic)]
    public async Task AC16_Automation_on_a_resulting_article_feed_is_422(NewsFeedKind storedKind, NewsFeedKindSource storedSource, NewsFeedKindChoice request)
    {
        using var client = Factory.ForCaller(AllNewsClaims).CreateClient();
        var feed = await WithSourceAsync(client, storedKind, storedSource);

        var response = await client.PutAsJsonAsync($"{Feeds}/{feed.Id}", Put(feed, request, autoDelete: true));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.True((await response.ProblemAsync()).HasError("autoDeleteEnabled"));
    }

    [Fact]
    public async Task Automatic_on_a_decided_podcast_keeps_its_automation()
    {
        using var client = Factory.ForCaller(AllNewsClaims).CreateClient();
        var feed = await WithSourceAsync(client, NewsFeedKind.Podcast, NewsFeedKindSource.Detected);

        var response = await client.PutAsJsonAsync($"{Feeds}/{feed.Id}", Put(feed, NewsFeedKindChoice.Automatic, autoDownload: true));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True((await response.ReadAsync<ExistingNewsFeed>()).Podcast!.AutoDownload);
    }

    [Fact]
    public async Task AC11_A_put_from_a_read_before_detection_is_409()
    {
        using var client = Factory.ForCaller(AllNewsClaims).CreateClient();
        var feed = await CreateAsync(client, NewsFeedKindChoice.Automatic);
        // The worker's decision (#610 §3) rotates the settings version.
        await Factory.WithContextAsync(async context =>
        {
            var row = await context.NewsFeeds.SingleAsync(f => f.NewsFeedId == feed.Id);
            row.Kind = NewsFeedKind.Podcast;
            row.KindSource = NewsFeedKindSource.Detected;
            row.SettingsVersion = Guid.NewGuid();
            await context.SaveChangesAsync();
        });

        var response = await client.PutAsJsonAsync($"{Feeds}/{feed.Id}", Put(feed, NewsFeedKindChoice.Article));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(NewsErrorCodes.FeedChanged, (await response.ProblemAsync()).Code());
    }

    [Fact]
    public async Task AC18_The_list_catalogue_and_filter_carry_the_source_and_pending_feeds_count_as_articles()
    {
        using var client = Factory.ForCaller(AllNewsClaims).CreateClient();
        var pending = await CreateAsync(client, NewsFeedKindChoice.Automatic);

        var catalogue = await (await client.GetAsync($"{Feeds}/catalogue")).ReadAsync<List<NewsFeedCatalogueEntry>>();
        var articles = await client.GetStringAsync($"{Feeds}?kind=Article&limit=100");
        var podcasts = await client.GetStringAsync($"{Feeds}?kind=Podcast&limit=100");

        Assert.Equal(NewsFeedKindSource.Pending, catalogue.Single(c => c.Id == pending.Id).KindSource);
        Assert.Contains(pending.Id.ToString(), articles, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(pending.Id.ToString(), podcasts, StringComparison.OrdinalIgnoreCase);
    }

    public sealed class Host() : OdysseyApiFactory([]);

    [Fact]
    public async Task A_put_with_an_unknown_kind_name_is_400_keyed_kind()
    {
        using var client = Factory.ForCaller(AllNewsClaims).CreateClient();
        var feed = await CreateAsync(client, NewsFeedKindChoice.Article);

        var response = await client.PutAsync($"{Feeds}/{feed.Id}", JsonBody(new
        {
            version = feed.Version,
            url = feed.Management!.Url,
            downloadImages = true,
            isActive = true,
            kind = "Video",
            autoDownload = false,
            autoDeleteEnabled = false,
            autoDeleteAfterDays = 30,
        }));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True((await response.ProblemAsync()).HasError("kind"));
    }
}
