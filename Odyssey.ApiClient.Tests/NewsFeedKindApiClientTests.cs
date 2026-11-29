using System.Net;
using System.Text;
using Odyssey.ApiClient.Resources;
using Odyssey.Dtos.Internet;
using Odyssey.Testing.Http;
using Xunit;

namespace Odyssey.ApiClient.Tests;

/// <summary>
/// The feed type on the wire through <see cref="NewsApiClient"/> (issue #614 AC 17, over #610 §5): <c>Automatic</c> is
/// sent by its member name, and a <c>kindSource</c> this build does not know reads as <c>Unknown</c>, never a failure.
/// </summary>
public class NewsFeedKindApiClientTests
{
    private static readonly Guid FeedId = Guid.Parse("11111111-0000-0000-0000-000000000001");

    private static (NewsApiClient Client, RecordingHttpHandler Handler) Create(string body)
    {
        var handler = new RecordingHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        });
        return (new NewsApiClient(new OdysseyApi(new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") })), handler);
    }

    [Fact]
    public async Task CreateFeedAsync_sends_automatic_by_name_and_reads_the_pending_source()
    {
        var (client, handler) = Create($$"""{"id":"{{FeedId}}","kind":"Article","kindSource":"Pending"}""");

        var result = await client.CreateFeedAsync(new NewNewsFeed { Url = "https://feed.example/rss", Kind = NewsFeedKindChoice.Automatic });

        Assert.Contains("\"kind\":\"Automatic\"", handler.LastBody, StringComparison.Ordinal);
        Assert.True(result.IsSuccess);
        Assert.Equal(NewsFeedKindSource.Pending, result.Value!.KindSource);
    }

    [Fact]
    public async Task An_unknown_kind_source_reads_as_unknown()
    {
        var (client, _) = Create($$"""{"id":"{{FeedId}}","kind":"Article","kindSource":"Curated"}""");

        var result = await client.GetFeedAsync(FeedId);

        Assert.True(result.IsSuccess);
        Assert.Equal(NewsFeedKindSource.Unknown, result.Value!.KindSource);
    }
}
