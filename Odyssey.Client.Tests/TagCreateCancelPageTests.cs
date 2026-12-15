using System.Net;
using System.Reflection;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Odyssey.ApiClient;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Components;
using Odyssey.Client.Pages.Finance;
using Odyssey.Client.Pages.Internet;
using Odyssey.Client.Pages.Journal;
using Odyssey.Client.Pages.Library;
using Odyssey.Client.Services;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Books;
using Odyssey.Dtos.Finance;
using Odyssey.Dtos.Internet;
using Odyssey.Dtos.Journal;
using Odyssey.Dtos.Recipes;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// Issue #613, the page half: a host dialog reports the tags it created inline when it closes, Save or Cancel
/// (<see cref="TagCreateCancelTests"/>), and its page re-reads its tag list so the filter, the overview and the
/// next dialog offer the tag. A known id costs no fetch, and a failed re-read keeps the list the page has.
/// </summary>
public sealed class TagCreateCancelPageTests
{
    static TagCreateCancelPageTests() => BunitContext.DefaultWaitTimeout = TimeSpan.FromSeconds(10);

    private static readonly Guid KnownId = Guid.NewGuid();
    private static readonly Guid MintedId = Guid.NewGuid();

    private static readonly string[] AllClaims =
    [
        .. typeof(PermissionClaims).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.Name != nameof(PermissionClaims.Type))
            .Select(f => (string)f.GetRawConstantValue()!),
    ];

    public enum Outcome
    {
        Read,
        Failed,
    }

    // ── Page-held lists: journal, tasks, books, recipes ───────────────────────────────────────

    [Theory]
    [InlineData(Outcome.Read)]
    [InlineData(Outcome.Failed)]
    public async Task Journal(Outcome outcome)
    {
        await using var ctx = PageTestContext.Create(AllClaims);
        var reads = Tags(ctx, outcome, n => new ExistingJournalTag { JournalTagId = n.Id, Name = n.Name });
        var cut = ctx.Render<JournalPage>();

        await Assert(cut, reads, outcome, () => cut.Instance.OnTagsCreatedAsync, () => FilterLabels(cut, "Tag"));
    }

    [Theory]
    [InlineData(Outcome.Read)]
    [InlineData(Outcome.Failed)]
    public async Task Tasks(Outcome outcome)
    {
        await using var ctx = PageTestContext.Create(AllClaims);
        var reads = Tags(ctx, outcome, n => new ExistingJournalTaskTag { JournalTaskTagId = n.Id, Name = n.Name });
        var cut = ctx.Render<TasksPage>();

        await Assert(cut, reads, outcome, () => cut.Instance.OnTagsCreatedAsync, () => FilterLabels(cut, "Tag"));
    }

    [Theory]
    [InlineData(Outcome.Read)]
    [InlineData(Outcome.Failed)]
    public async Task Books(Outcome outcome)
    {
        await using var ctx = PageTestContext.Create(AllClaims);
        var reads = Tags(ctx, outcome, n => new ExistingBookTag { BookTagId = n.Id, Name = n.Name });
        var cut = ctx.Render<BooksPage>();

        await Assert(cut, reads, outcome, () => cut.Instance.OnTagsCreatedAsync, () => FilterLabels(cut, "Has every tag"));
    }

    [Theory]
    [InlineData(Outcome.Read)]
    [InlineData(Outcome.Failed)]
    public async Task Recipes(Outcome outcome)
    {
        await using var ctx = PageTestContext.Create(AllClaims);
        var reads = Tags(ctx, outcome, n => new ExistingRecipeTag { RecipeTagId = n.Id, Name = n.Name });
        var cut = ctx.Render<RecipesPage>();

        await Assert(cut, reads, outcome, () => cut.Instance.OnTagsCreatedAsync, () => FilterLabels(cut, "Has every tag"));
    }

    // ── Transaction tags: the session cache, already dropped by the create ─────────────────────

    [Theory]
    [InlineData(Outcome.Read)]
    [InlineData(Outcome.Failed)]
    public async Task Transactions(Outcome outcome)
    {
        await using var ctx = PageTestContext.Create(AllClaims);
        var reads = TransactionTags(ctx, outcome);
        var cut = ctx.Render<TransactionsPage>();

        await Assert(cut, reads, outcome, () => cut.Instance.OnTagsCreatedAsync, () => FilterLabels(cut, "Tag"));
    }

    // ── News tags: the news catalogue, already dropped by the create ──────────────────────────

    [Theory]
    [InlineData(Outcome.Read)]
    [InlineData(Outcome.Failed)]
    public async Task News(Outcome outcome)
    {
        await using var ctx = PageTestContext.Create(AllClaims);
        ctx.Services.AddScoped<NewsStoreGate>();
        var reads = NewsTags(ctx, outcome);
        var cut = ctx.Render<NewsPage>();

        await Assert(cut, reads, outcome, () => ids => cut.Instance.OnTagsCreatedAsync(ids), () => FilterLabels(cut, "Tag"));
    }

    [Theory]
    [InlineData(Outcome.Read)]
    [InlineData(Outcome.Failed)]
    public async Task NewsFeeds(Outcome outcome)
    {
        await using var ctx = PageTestContext.Create(AllClaims);
        var reads = NewsTags(ctx, outcome);
        var cut = ctx.Render<NewsFeedsPage>();

        await Assert(cut, reads, outcome, () => ids => cut.Instance.OnTagsCreatedAsync(ids), () => FilterLabels(cut, "Tag"));
    }

    // ── Pages with no tag surface of their own until a dialog opens: the re-read itself ───────

    [Theory]
    [InlineData(Outcome.Read)]
    [InlineData(Outcome.Failed)]
    public async Task TaxStatements(Outcome outcome)
    {
        await using var ctx = PageTestContext.Create(AllClaims);
        var reads = TransactionTags(ctx, outcome);
        var cut = ctx.Render<TaxStatementsPage>();
        cut.WaitForAssertion(() => Xunit.Assert.Equal(1, reads()));

        await HeldAfterReread(cut, reads, outcome, () => cut.Instance.OnTagsCreatedAsync);
    }

    [Theory]
    [InlineData(Outcome.Read)]
    [InlineData(Outcome.Failed)]
    public async Task Budgets(Outcome outcome)
    {
        await using var ctx = PageTestContext.Create(AllClaims);
        var reads = TransactionTags(ctx, outcome);
        var cut = ctx.Render<BudgetsPage>();
        cut.WaitForAssertion(() => Xunit.Assert.Equal(1, reads()));

        await HeldAfterReread(cut, reads, outcome, () => cut.Instance.OnTagsCreatedAsync);
    }

    [Theory]
    [InlineData(Outcome.Read)]
    [InlineData(Outcome.Failed)]
    public async Task RecipeImports(Outcome outcome)
    {
        await using var ctx = PageTestContext.Create(AllClaims);
        var reads = Tags(ctx, outcome, n => new ExistingRecipeTag { RecipeTagId = n.Id, Name = n.Name });
        var cut = ctx.Render<RecipeImportsPage>();
        cut.WaitForAssertion(() => Xunit.Assert.Equal(1, reads()));

        await HeldAfterReread(cut, reads, outcome, () => cut.Instance.OnTagsCreatedAsync);
    }

    /// <summary>
    /// For a page whose list shows only in a dialog: the fetches tell what it holds. A known id costs none; after a
    /// good re-read the minted id costs none either, and after a failed one the known id still costs none — the
    /// page kept its list rather than blanking it.
    /// </summary>
    private static async Task HeldAfterReread<TPage>(IRenderedComponent<TPage> cut, Func<int> reads, Outcome outcome,
        Func<Func<IReadOnlyCollection<Guid>, Task>> handler)
        where TPage : class, IComponent
    {
        await cut.InvokeAsync(() => handler()([KnownId]));
        Xunit.Assert.Equal(1, reads());
        await cut.InvokeAsync(() => handler()([MintedId]));
        Xunit.Assert.Equal(2, reads());

        await cut.InvokeAsync(() => handler()([KnownId]));
        Xunit.Assert.Equal(2, reads());
        if (outcome == Outcome.Read)
        {
            await cut.InvokeAsync(() => handler()([MintedId]));
            Xunit.Assert.Equal(2, reads());
        }
    }

    private static async Task Assert<TPage>(IRenderedComponent<TPage> cut, Func<int> reads, Outcome outcome,
        Func<Func<IReadOnlyCollection<Guid>, Task>> handler, Func<IEnumerable<string>> labels)
        where TPage : class, IComponent
    {
        cut.WaitForAssertion(() => Xunit.Assert.Contains("Known", labels()));
        var before = reads();

        // A tag the page already holds — a save that re-read them already — costs no fetch.
        await cut.InvokeAsync(() => handler()([KnownId]));
        Xunit.Assert.Equal(before, reads());

        await cut.InvokeAsync(() => handler()([MintedId]));

        cut.WaitForAssertion(() => Xunit.Assert.Equal(before + 1, reads()));
        if (outcome == Outcome.Read)
        {
            cut.WaitForAssertion(() => Xunit.Assert.Contains("Minted", labels()));
        }
        else
        {
            Xunit.Assert.Contains("Known", labels());
        }
    }

    private static IEnumerable<string> FilterLabels<TPage>(IRenderedComponent<TPage> cut, string label)
        where TPage : class, IComponent =>
        ((IRenderedComponent<IComponent>)cut).FindComponents<OdsMultiSelect>().Where(c => c.Instance.Label == label).SelectMany(c => c.Instance.Options).Select(o => o.Label);

    private sealed record Named(Guid Id, string Name);

    private static List<T> Listed<T>(int read, Func<Named, T> make) =>
        read == 1 ? [make(new(KnownId, "Known"))] : [make(new(KnownId, "Known")), make(new(MintedId, "Minted"))];

    private static ApiResult<List<T>> Answer<T>(int read, Outcome outcome, Func<Named, T> make) =>
        read > 1 && outcome == Outcome.Failed
            ? ApiResult<List<T>>.Failure(HttpStatusCode.InternalServerError, new ApiProblem { Status = 500 })
            : ApiResult<List<T>>.Success(Listed(read, make), HttpStatusCode.OK);

    private static Func<int> Tags<T>(BunitContext ctx, Outcome outcome, Func<Named, T> make)
    {
        var reads = 0;
        var api = new Mock<ITagsApiClient<T>> { DefaultValueProvider = new PageTestContext.EmptySuccess() };
        api.Setup(t => t.ListAllAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => Answer(++reads, outcome, make));
        ctx.Services.AddSingleton(api.Object);
        return () => reads;
    }

    private static Func<int> TransactionTags(BunitContext ctx, Outcome outcome)
    {
        var reads = 0;
        static ExistingTransactionTag Make(Named n) => new() { TransactionTagId = n.Id, Name = n.Name, Archived = null };
        var cache = new Mock<IReferenceDataCache> { DefaultValueProvider = new PageTestContext.EmptySuccess() };
        cache.Setup(c => c.TransactionTagsLoadAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() =>
        {
            var read = ++reads;
            return read > 1 && outcome == Outcome.Failed
                ? new ReferenceDataLoad<ExistingTransactionTag>([], Failed: true)
                : new ReferenceDataLoad<ExistingTransactionTag>(Listed(read, Make), Failed: false);
        });
        cache.Setup(c => c.TransactionTagsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() => Listed(++reads, Make));
        ctx.Services.AddSingleton(cache.Object);
        return () => reads;
    }

    private static Func<int> NewsTags(BunitContext ctx, Outcome outcome)
    {
        var reads = 0;
        var catalogue = new Mock<INewsCatalogueCache> { DefaultValueProvider = new PageTestContext.EmptySuccess() };
        catalogue.Setup(c => c.GetTagsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => Answer(++reads, outcome, n => new ExistingNewsTag { NewsTagId = n.Id, Name = n.Name }));
        ctx.Services.AddSingleton(catalogue.Object);
        return () => reads;
    }
}
