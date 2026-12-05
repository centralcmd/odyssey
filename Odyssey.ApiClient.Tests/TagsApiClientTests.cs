using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Odyssey.ApiClient.Resources;
using Odyssey.Dtos.Books;
using Odyssey.Dtos.Finance;
using Odyssey.Dtos.Internet;
using Odyssey.Dtos.Journal;
using Odyssey.Testing.Http;
using Xunit;

namespace Odyssey.ApiClient.Tests;

/// <summary>
/// The five tag resources share one client closed over their row type and bound to their route at
/// registration. These pin that the binding actually reaches the right route — a
/// <c>ITagsApiClient&lt;ExistingPhotoTag&gt;</c> wired to <c>api/journal-tags</c> would compile,
/// deserialize, and quietly write to the wrong resource.
/// </summary>
public class TagsApiClientTests
{
    private static (ITagsApiClient<T> Client, RecordingHttpHandler Handler) Create<T>(string basePath)
    {
        var handler = new RecordingHttpHandler("""{"items":[],"offset":0,"limit":50,"totalCount":0}""");
        var api = new OdysseyApi(new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") });
        return (new TagsApiClient<T>(api, basePath), handler);
    }

    [Theory]
    [InlineData("api/journal-tags")]
    [InlineData("api/task-tags")]
    [InlineData("api/photo-tags")]
    [InlineData("api/news-tags")]
    public async Task Every_operation_stays_on_the_route_the_client_was_bound_to(string basePath)
    {
        var id = Guid.NewGuid();
        var tag = new TagWrite("Rent", "Monthly", Archived: false, Icon: null, Color: null);

        var (client, handler) = Create<ExistingJournalTag>(basePath);

        await client.ListAllAsync();
        Assert.Equal($"/{basePath}", handler.LastRequest!.RequestUri!.AbsolutePath);

        await client.ListAsync(1, 25);
        Assert.Equal($"/{basePath}", handler.LastRequest!.RequestUri!.AbsolutePath);

        handler.Response = new HttpResponseMessage(HttpStatusCode.Created);
        await client.CreateAsync(tag);
        Assert.Equal($"/{basePath}", handler.LastRequest!.RequestUri!.AbsolutePath);
        Assert.Equal(HttpMethod.Post, handler.LastRequest.Method);

        handler.Response = new HttpResponseMessage(HttpStatusCode.NoContent);
        await client.UpdateAsync(id, tag);
        Assert.Equal($"/{basePath}/{id}", handler.LastRequest!.RequestUri!.AbsolutePath);
        Assert.Equal(HttpMethod.Put, handler.LastRequest.Method);

        await client.DeleteAsync(id);
        Assert.Equal($"/{basePath}/{id}", handler.LastRequest!.RequestUri!.AbsolutePath);
        Assert.Equal(HttpMethod.Delete, handler.LastRequest.Method);
    }

    /// <summary>
    /// Issue #345: journal, task and photo tags carry an icon too, so the shared write sends it to every
    /// route and every row type reads it back. An omitted icon is still left off the wire.
    /// </summary>
    [Theory]
    [InlineData("api/journal-tags")]
    [InlineData("api/task-tags")]
    [InlineData("api/photo-tags")]
    [InlineData("api/news-tags")]
    public async Task The_icon_round_trips_on_every_journal_side_tag_route(string basePath)
    {
        var (client, handler) = Create<ExistingPhotoTag>(basePath);

        handler.Response = new HttpResponseMessage(HttpStatusCode.Created);
        await client.CreateAsync(new TagWrite("Holidays", null, Archived: false, Icon: "beach_access", Color: null));
        Assert.Contains("\"icon\":\"beach_access\"", handler.LastBody);

        handler.Response = new HttpResponseMessage(HttpStatusCode.OK);
        await client.UpdateAsync(Guid.NewGuid(), new TagWrite("Holidays", null, Archived: true, Icon: null, Color: null));
        Assert.DoesNotContain("icon", handler.LastBody);

        handler.Response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                """{"items":[{"photoTagId":"11111111-1111-1111-1111-111111111111","name":"Holidays","icon":"beach_access"}],"offset":0,"limit":50,"totalCount":1}""",
                System.Text.Encoding.UTF8, "application/json"),
        };
        var tags = (await client.ListAllAsync()).ValueOr([]);
        Assert.Equal("beach_access", Assert.Single(tags).Icon);
    }

    [Fact]
    public async Task ListAllAsync_requests_the_full_window()
    {
        var (client, handler) = Create<ExistingJournalTag>("api/journal-tags");

        await client.ListAllAsync();

        Assert.Contains($"offset=0&limit={PagedQuery.LimitAll}", handler.LastRequest!.RequestUri!.Query);
    }

    // Status is the Active/Archived two-value multiselect: filter only when exactly one is chosen.
    [Theory]
    [InlineData("", false)]
    [InlineData("Active,Archived", false)]
    [InlineData("Archived", true)]
    public async Task ListAsync_filters_status_only_when_one_is_selected(string selected, bool expectFilter)
    {
        var (client, handler) = Create<ExistingJournalTag>("api/journal-tags");

        await client.ListAsync(1, 25, status: selected.Split(',', StringSplitOptions.RemoveEmptyEntries));

        Assert.Equal(expectFilter, handler.LastRequest!.RequestUri!.Query.Contains("status="));
    }

    /// <summary>
    /// The real guard. The five tag clients are distinguished only by the base path handed to them at
    /// registration, so the failure mode is a wiring mistake in <c>AddOdysseyApiClient()</c> — a client
    /// closed over one tag type pointed at another's route. That compiles, deserializes, and silently
    /// writes to the wrong resource.
    /// </summary>
    /// <remarks>
    /// This resolves through the real container rather than constructing the client directly. An
    /// earlier version of this file hand-built <c>TagsApiClient&lt;T&gt;</c> and therefore proved
    /// nothing about the registrations: swapping the task-tag and photo-tag bindings left the whole
    /// suite green.
    /// </remarks>
    [Theory]
    [InlineData(typeof(ExistingTransactionTag), "/api/transaction-tags")]
    [InlineData(typeof(ExistingJournalTag), "/api/journal-tags")]
    [InlineData(typeof(ExistingJournalTaskTag), "/api/task-tags")]
    [InlineData(typeof(ExistingPhotoTag), "/api/photo-tags")]
    [InlineData(typeof(ExistingNewsTag), "/api/news-tags")]
    [InlineData(typeof(Odyssey.Dtos.Recipes.ExistingRecipeTag), "/api/recipe-tags")]
    public async Task The_registered_client_for_each_tag_type_targets_that_type_s_route(Type tagType, string expectedPath)
    {
        var handler = new RecordingHttpHandler("""{"items":[],"offset":0,"limit":50,"totalCount":0}""");
        var services = new ServiceCollection();
        services.AddOdysseyApiClient();
        services.AddScoped(_ => new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") });
        using var provider = services.BuildServiceProvider();

        var client = provider.GetRequiredService(typeof(ITagsApiClient<>).MakeGenericType(tagType));
        var listAll = client.GetType().GetMethod(nameof(ITagsApiClient<object>.ListAllAsync))!;
        await (Task)listAll.Invoke(client, [null, CancellationToken.None])!;

        Assert.Equal(expectedPath, handler.LastRequest!.RequestUri!.AbsolutePath);
    }

    /// <summary>
    /// <see cref="TagWrite"/> stands in for nine per-resource DTOs. It is only a valid substitute while
    /// they all agree on their limits — so this asserts against the real DTOs rather than restating
    /// the numbers. If one resource ever diverges, this fails and the generic client should be split.
    /// </summary>
    [Theory]
    [InlineData(typeof(NewTransactionTag))]
    [InlineData(typeof(NewJournalTag))]
    [InlineData(typeof(NewJournalTaskTag))]
    [InlineData(typeof(NewPhotoTag))]
    [InlineData(typeof(UpdateJournalTag))]
    [InlineData(typeof(UpdateJournalTaskTag))]
    [InlineData(typeof(UpdatePhotoTag))]
    [InlineData(typeof(NewNewsTag))]
    [InlineData(typeof(UpdateNewsTag))]
    public void TagWrite_limits_match_the_DTOs_it_substitutes_for(Type dto)
    {
        Assert.Equal(TagWrite.MaxNameLength, MaxLengthOf(dto, "Name"));
        Assert.Equal(TagWrite.MaxDescriptionLength, MaxLengthOf(dto, "Description"));

        static int MaxLengthOf(Type type, string property) =>
            type.GetProperty(property)!.GetCustomAttribute<StringLengthAttribute>()!.MaximumLength;
    }

    [Fact]
    public void TagWrite_requires_a_name()
    {
        var required = typeof(TagWrite).GetProperty(nameof(TagWrite.Name))!
            .GetCustomAttribute<RequiredAttribute>();

        Assert.NotNull(required);
    }

    /// <summary>
    /// Issue #279: <see cref="TagWrite.Icon"/> belongs to transaction tags alone. A write without one
    /// never puts the member on the wire, so the journal, task and photo resources never see it.
    /// </summary>
    [Fact]
    public async Task An_icon_less_write_carries_no_icon_member()
    {
        var (client, handler) = Create<ExistingJournalTag>("api/journal-tags");
        handler.Response = new HttpResponseMessage(HttpStatusCode.NoContent);

        await client.UpdateAsync(Guid.NewGuid(), new TagWrite("Rent", null, Archived: false, Icon: null, Color: null));

        using var body = System.Text.Json.JsonDocument.Parse(handler.LastBody!);
        Assert.False(body.RootElement.TryGetProperty("icon", out _));
    }

    [Fact]
    public async Task A_transaction_tag_write_carries_its_icon()
    {
        var (client, handler) = Create<ExistingTransactionTag>("api/transaction-tags");
        handler.Response = new HttpResponseMessage(HttpStatusCode.NoContent);

        await client.UpdateAsync(Guid.NewGuid(), new TagWrite("Rent", null, Archived: true, Icon: "home", Color: null));

        using var body = System.Text.Json.JsonDocument.Parse(handler.LastBody!);
        Assert.Equal("home", body.RootElement.GetProperty("icon").GetString());
    }

    [Fact]
    public void TagWrite_icon_limit_matches_the_transaction_tag_DTO()
    {
        static int MaxLengthOf(Type type) =>
            type.GetProperty("Icon")!.GetCustomAttribute<StringLengthAttribute>()!.MaximumLength;

        Assert.Equal(MaxLengthOf(typeof(NewTransactionTag)), MaxLengthOf(typeof(TagWrite)));
    }

    // Issue #392: the colour is always on the wire — an explicit null included — so an edit or an
    // archive from a writer that knows the colour can never clear it by omission.
    [Theory]
    [InlineData("api/transaction-tags")]
    [InlineData("api/journal-tags")]
    [InlineData("api/task-tags")]
    [InlineData("api/photo-tags")]
    [InlineData("api/news-tags")]
    public async Task The_color_round_trips_and_a_null_color_is_still_sent(string basePath)
    {
        var (client, handler) = Create<ExistingPhotoTag>(basePath);

        handler.Response = new HttpResponseMessage(HttpStatusCode.NoContent);
        await client.UpdateAsync(Guid.NewGuid(), new TagWrite("Holidays", null, Archived: true, Icon: null, Color: "#15803D"));
        using (var body = System.Text.Json.JsonDocument.Parse(handler.LastBody!))
        {
            Assert.Equal("#15803D", body.RootElement.GetProperty("color").GetString());
        }

        await client.UpdateAsync(Guid.NewGuid(), new TagWrite("Holidays", null, Archived: false, Icon: null, Color: null));
        using (var body = System.Text.Json.JsonDocument.Parse(handler.LastBody!))
        {
            Assert.Equal(System.Text.Json.JsonValueKind.Null, body.RootElement.GetProperty("color").ValueKind);
        }

        handler.Response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                """{"items":[{"photoTagId":"11111111-1111-1111-1111-111111111111","name":"Holidays","color":"#15803D"}],"offset":0,"limit":50,"totalCount":1}""",
                System.Text.Encoding.UTF8, "application/json"),
        };
        var tags = (await client.ListAllAsync()).ValueOr([]);
        Assert.Equal("#15803D", Assert.Single(tags).Color);
    }

    [Fact]
    public void TagWrite_color_limit_matches_the_transaction_tag_DTO()
    {
        static int MaxLengthOf(Type type) =>
            type.GetProperty("Color")!.GetCustomAttribute<StringLengthAttribute>()!.MaximumLength;

        Assert.Equal(MaxLengthOf(typeof(NewTransactionTag)), MaxLengthOf(typeof(TagWrite)));
    }

    [Fact]
    public async Task A_book_tag_in_use_409_carries_its_code_and_book_count_into_the_problem()
    {
        var handler = new RecordingHttpHandler(
            HttpStatusCode.Conflict,
            """{"title":"Conflict","status":409,"detail":"Tag is in use by one or more books; archive it instead of deleting.","code":"book-tag-in-use","bookCount":3}""",
            RecordingHttpHandler.ProblemMediaType);
        var client = new TagsApiClient<ExistingBookTag>(
            new OdysseyApi(new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") }), "api/book-tags");

        var result = await client.DeleteAsync(Guid.NewGuid());

        Assert.Equal(HttpStatusCode.Conflict, result.Status);
        Assert.Equal(BookTagDeleteBlocked.InUseCode, result.Problem!.Code);
        Assert.Equal(3, result.Problem.Extensions![BookTagDeleteBlocked.BookCountExtension].GetInt32());
    }
}
