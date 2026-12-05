using System.Net;
using System.Net.Http.Headers;
using Odyssey.ApiClient.Resources;
using Odyssey.Testing.Http;
using Xunit;

namespace Odyssey.ApiClient.Tests;

/// <summary>
/// <see cref="NewsApiClient"/>'s feed-image calls (issue #647 §3.9, AC 33): the routes and verbs, the single <c>file</c> part
/// the upload sends, the result mapping, and the version-keyed image URL.
/// </summary>
public class NewsFeedCustomImageApiClientTests
{
    private static readonly Guid FeedId = Guid.Parse("11111111-0000-0000-0000-000000000001");
    private static readonly Guid Version = Guid.Parse("44444444-0000-0000-0000-000000000004");

    private static NewsApiClient Client(RecordingHttpHandler handler) =>
        new(new OdysseyApi(new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") }));

    [Fact]
    public async Task UploadFeedCustomImageAsync_posts_one_file_part_and_reads_the_feed()
    {
        var handler = new RecordingHttpHandler($$"""{"id":"{{FeedId}}","customImageVersion":"{{Version}}"}""");
        var upload = new ApiUpload("crop.png", "image/png", 3, () => new MemoryStream([1, 2, 3]));

        var result = await Client(handler).UploadFeedCustomImageAsync(FeedId, upload);

        Assert.True(result.IsSuccess);
        Assert.Equal(Version, result.Value!.CustomImageVersion);
        Assert.Equal(HttpMethod.Post, handler.LastMethod);
        Assert.Equal($"/api/news-feeds/{FeedId}/custom-image", handler.LastPath);
        Assert.Equal("image/png", Assert.Single(handler.LastPartMediaTypes));
        Assert.Contains("name=file", handler.LastBody, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, "news-feed-custom-image-invalid")]
    [InlineData(HttpStatusCode.RequestEntityTooLarge, "news-feed-custom-image-too-large")]
    [InlineData(HttpStatusCode.Conflict, "news-feed-custom-image-changed")]
    public async Task UploadFeedCustomImageAsync_returns_the_problem_without_throwing(HttpStatusCode status, string code)
    {
        var handler = new RecordingHttpHandler(
            status, $$"""{"status":{{(int)status}},"detail":"No.","code":"{{code}}"}""", RecordingHttpHandler.ProblemMediaType);

        var result = await Client(handler).UploadFeedCustomImageAsync(FeedId, new ApiUpload("a.png", "image/png", 1, () => new MemoryStream([1])));

        Assert.False(result.IsSuccess);
        Assert.Equal((int)status, result.Problem!.Status);
        Assert.Equal(code, result.Problem.Code);
    }

    [Fact]
    public async Task DeleteFeedCustomImageAsync_deletes_the_sub_resource()
    {
        var handler = new RecordingHttpHandler(HttpStatusCode.NoContent);

        var result = await Client(handler).DeleteFeedCustomImageAsync(FeedId);

        Assert.True(result.IsSuccess);
        Assert.Equal(HttpMethod.Delete, handler.LastMethod);
        Assert.Equal($"/api/news-feeds/{FeedId}/custom-image", handler.LastPath);
        Assert.True(string.IsNullOrEmpty(handler.LastBody));
    }

    [Fact]
    public async Task DeleteFeedCustomImageAsync_maps_a_404()
    {
        var handler = new RecordingHttpHandler(HttpStatusCode.NotFound, """{"status":404,"detail":"No image."}""", RecordingHttpHandler.ProblemMediaType);

        var result = await Client(handler).DeleteFeedCustomImageAsync(FeedId);

        Assert.False(result.IsSuccess);
        Assert.Equal(404, result.Problem!.Status);
    }

    [Fact]
    public async Task GetFeedCustomImageAsync_returns_the_bytes_and_type()
    {
        var handler = new RecordingHttpHandler
        {
            Response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent([9, 8, 7]) { Headers = { ContentType = new MediaTypeHeaderValue("image/webp") } },
            },
        };

        var result = await Client(handler).GetFeedCustomImageAsync(FeedId);

        Assert.True(result.IsSuccess);
        Assert.Equal(HttpMethod.Get, handler.LastMethod);
        Assert.Equal($"/api/news-feeds/{FeedId}/custom-image", handler.LastPath);
        Assert.Equal([9, 8, 7], result.Value!.Bytes);
        Assert.Equal("image/webp", result.Value.ContentType);
    }

    [Fact]
    public void FeedCustomImageUrl_is_absolute_and_keyed_by_the_version()
    {
        var url = Client(new RecordingHttpHandler()).FeedCustomImageUrl(FeedId, Version);

        Assert.Equal($"http://localhost/api/news-feeds/{FeedId}/custom-image?v={Version}", url);
        Assert.NotEqual(url, Client(new RecordingHttpHandler()).FeedCustomImageUrl(FeedId, Guid.NewGuid()));
    }
}
