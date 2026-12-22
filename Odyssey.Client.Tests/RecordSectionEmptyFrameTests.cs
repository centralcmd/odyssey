using System.Net;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Odyssey.ApiClient;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Pages.Finance;
using Odyssey.Client.Pages.Library;
using Odyssey.Dtos.Finance;
using Odyssey.Dtos.Recipes;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// In an expanded record, a section with nothing in it states so as a plain line: the card frame belongs to the rows,
/// so it is there only when they are. The transaction record's Documents section has its own
/// <see cref="TransactionFilesSectionFrameTests"/>.
/// </summary>
public sealed class RecordSectionEmptyFrameTests : IAsyncLifetime
{
    private const string Frame = ".acct-table-frame";

    private readonly BunitContext ctx = PageTestContext.Create();

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await ctx.DisposeAsync();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Account_files(bool any)
    {
        var accounts = new Mock<IAccountsApiClient>();
        accounts.Setup(a => a.ListFilesAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<List<ExistingAccountFile>>.Success(any ? [AccountFile()] : [], HttpStatusCode.OK));
        ctx.Services.AddSingleton(accounts.Object);

        var cut = Host<AccountFilesSection>(p => p.Add(s => s.AccountId, Guid.NewGuid()).Add(s => s.Chrome, false));

        AssertFramedOnlyWithRows(cut, any, "No files attached to this account yet.");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Account_transactions(bool any)
    {
        TransactionsAre(any);

        var cut = Host<AccountTransactionsSection>(p => p.Add(s => s.AccountId, Guid.NewGuid()).Add(s => s.Chrome, false));

        AssertFramedOnlyWithRows(cut, any, "No transactions recorded for this account yet.");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Budget_transactions(bool any)
    {
        TransactionsAre(any);

        var cut = Host<BudgetTransactionsSection>(p => p
            .Add(s => s.StartDate, new DateTime(2026, 3, 1))
            .Add(s => s.EndDate, new DateTime(2026, 3, 31))
            .Add(s => s.TagIds, [Guid.NewGuid()])
            .Add(s => s.Chrome, false));

        AssertFramedOnlyWithRows(cut, any, "No transactions fall within this budget's period yet.");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Tax_statement_documents(bool any)
    {
        var cut = Host<TaxStatementFilesSection>(p => p
            .Add(s => s.StatementId, Guid.NewGuid())
            .Add(s => s.Files, any ? [TaxFile()] : [])
            .Add(s => s.Chrome, false));

        AssertFramedOnlyWithRows(cut, any, "No documents attached yet");
    }

    [Fact]
    public void A_recipe_with_no_lines_keeps_its_titles_without_cards()
    {
        var cut = RenderRecipe([], []);

        Assert.Empty(cut.FindAll(".rc-cook-card"));
        Assert.Equal(
            ["No ingredients listed.", "No steps written yet."],
            cut.FindAll(".rc-cook .odc-empty.line").Select(l => l.TextContent.Trim()));
        var sections = cut.FindAll(".rc-cook section[aria-labelledby]");
        Assert.Equal(2, sections.Count);
        foreach (var section in sections)
        {
            Assert.Equal("H3", cut.Find($"#{section.GetAttribute("aria-labelledby")}").TagName);
        }
    }

    [Fact]
    public void A_recipe_list_takes_its_card_on_its_own()
    {
        var cut = RenderRecipe(
            [new() { RecipeIngredientId = Guid.NewGuid(), Position = 0, Unit = IngredientUnit.ToTaste, Name = "salt" }], []);

        var card = Assert.Single(cut.FindAll(".rc-cook-card"));
        Assert.Contains("Ingredients", card.TextContent, StringComparison.Ordinal);
        Assert.Contains("No steps written yet.", Assert.Single(cut.FindAll(".rc-cook-empty")).TextContent, StringComparison.Ordinal);
    }

    private static void AssertFramedOnlyWithRows(IRenderedComponent<DialogProvidersHost> cut, bool any, string emptyText) =>
        cut.WaitForAssertion(() =>
        {
            if (any)
            {
                Assert.NotNull(Assert.Single(cut.FindAll(Frame)).QuerySelector("table"));
                Assert.Empty(cut.FindAll(".odc-empty.line"));
            }
            else
            {
                Assert.Contains(emptyText, cut.Find(".odc-empty.line").TextContent, StringComparison.Ordinal);
                Assert.Empty(cut.FindAll(Frame));
            }
        });

    // Beside MudBlazor's providers, which the row menus and prompts portal into.
    private IRenderedComponent<DialogProvidersHost> Host<T>(Action<ComponentParameterCollectionBuilder<T>> parameters)
        where T : IComponent =>
        ctx.Render<DialogProvidersHost>(h => h.AddChildContent(parameters));

    private IRenderedComponent<RecipeBody> RenderRecipe(List<RecipeIngredientDto> ingredients, List<RecipeStepDto> steps) =>
        ctx.Render<RecipeBody>(p => p
            .Add(b => b.IdPrefix, "rc")
            .Add(b => b.Cook, new RecipeCookState())
            .Add(b => b.Recipe, new ExistingRecipe
            {
                RecipeId = Guid.NewGuid(),
                Version = 1,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow,
                Title = "Soup",
                Servings = 4,
                DisplayedServings = 4,
                Ingredients = ingredients,
                Steps = steps,
            }));

    private void TransactionsAre(bool any)
    {
        var transactions = new Mock<ITransactionsApiClient>();
        transactions.Setup(t => t.ListAllAsync(
                It.IsAny<string?>(), It.IsAny<IReadOnlyCollection<string>?>(), It.IsAny<IReadOnlyCollection<string>?>(),
                It.IsAny<IReadOnlyCollection<string>?>(), It.IsAny<IReadOnlyCollection<string>?>(), It.IsAny<IReadOnlyCollection<string>?>(),
                It.IsAny<DateTime?>(), It.IsAny<DateTime?>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<List<ExistingTransaction>>.Success(any ? [Transaction()] : [], HttpStatusCode.OK));
        ctx.Services.AddSingleton(transactions.Object);
    }

    private static ExistingTransaction Transaction() => new()
    {
        TransactionId = Guid.NewGuid(),
        Description = "Groceries",
        Amount = -10m,
        TimeStamp = new DateTime(2026, 3, 5, 0, 0, 0, DateTimeKind.Utc),
        AccountId = Guid.NewGuid(),
    };

    private static ExistingFileMetadata Metadata() => new()
    {
        Id = Guid.NewGuid(),
        FileName = "statement.pdf",
        ContentType = "application/pdf",
        SizeBytes = 10,
        UploadedAtUtc = DateTime.UtcNow,
    };

    private static ExistingAccountFile AccountFile() => new()
    {
        Id = Guid.NewGuid(),
        AccountId = Guid.NewGuid(),
        AttachedAtUtc = DateTime.UtcNow,
        FileType = AccountFileType.Statement,
        FileMetadata = Metadata(),
    };

    private static ExistingTaxStatementFile TaxFile() => new()
    {
        Id = Guid.NewGuid(),
        TaxStatementId = Guid.NewGuid(),
        AttachedAtUtc = DateTime.UtcNow,
        FileMetadata = Metadata(),
    };
}
