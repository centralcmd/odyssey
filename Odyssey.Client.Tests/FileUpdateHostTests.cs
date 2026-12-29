using System.Net;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using MudBlazor;
using Odyssey.ApiClient;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Components;
using Odyssey.Client.Pages.Files;
using Odyssey.Client.Pages.Finance;
using Odyssey.Client.Pages.Journal;
using Odyssey.Client.Pages.Library;
using Odyssey.Client.Services;
using Odyssey.Dtos;
using Odyssey.Dtos.Application;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Books;
using Odyssey.Dtos.Finance;
using Odyssey.Dtos.Journal;
using Odyssey.Dtos.Recipes;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// A file saved on one surface updates every other list that shows it, in place (issue #794). The pages are rendered
/// with the real editor and feed, so what is under test is each host's own wiring.
/// </summary>
public sealed class FileUpdateHostTests : IAsyncDisposable
{
    static FileUpdateHostTests() => BunitContext.DefaultWaitTimeout = TimeSpan.FromSeconds(10);

    private static readonly Guid HostId = Guid.Parse("55555555-0000-0000-0000-000000000001");
    private static readonly Guid FileId = Guid.Parse("55555555-0000-0000-0000-000000000002");
    private static readonly DateTime Added = new(2026, 8, 31, 12, 0, 0, DateTimeKind.Utc);

    private readonly BunitContext ctx = PageTestContext.Create(
        PermissionClaims.FilesRead, PermissionClaims.FilesUpdate, PermissionClaims.FilesDelete);

    public FileUpdateHostTests() => ctx.Services.AddFileDetails();

    public ValueTask DisposeAsync() => ctx.DisposeAsync();

    private static ExistingFileMetadata Stored() => new()
    {
        Id = FileId,
        FileName = "old.pdf",
        ContentType = "application/pdf",
        SizeBytes = 25_800,
        UploadedAtUtc = Added,
        FileType = FileType.Other,
    };

    private async Task SaveElsewhereShowsUp<T>(IRenderedComponent<T> cut) where T : class, IComponent
    {
        cut.WaitForAssertion(() => Assert.Contains("old.pdf", cut.Markup, StringComparison.Ordinal));

        await cut.InvokeAsync(() => ctx.Services.GetRequiredService<FileUpdateFeed>()
            .Publish(FileDetailsTestServices.Metadata(FileId, "new.pdf", FileType.Signed)));

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("new.pdf", cut.Markup, StringComparison.Ordinal);
            Assert.DoesNotContain("old.pdf", cut.Markup, StringComparison.Ordinal);
            Assert.Contains(OdsTypeRegistries.FileTypeOf(FileType.Signed).Label, cut.Markup, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task The_files_page_updates_its_row()
    {
        var files = new Mock<IFilesApiClient> { DefaultValueProvider = new PageTestContext.EmptySuccess() };
        files.SetReturnsDefault(Task.FromResult(ApiResult<PagedResult<FileListItem>>.Success(new PagedResult<FileListItem>
        {
            Items =
            [
                new FileListItem { Id = FileId, FileName = "old.pdf", ContentType = "application/pdf", SizeBytes = 25_800, UploadedAtUtc = Added },
            ],
            TotalCount = 1,
        }, HttpStatusCode.OK)));
        ctx.Services.AddSingleton(files.Object);
        ctx.Render<MudPopoverProvider>();

        await SaveElsewhereShowsUp(ctx.Render<FilesPage>());
    }

    [Fact]
    public async Task An_account_updates_its_row()
    {
        var accounts = new Mock<IAccountsApiClient> { DefaultValueProvider = new PageTestContext.EmptySuccess() };
        accounts.Setup(a => a.ListFilesAsync(HostId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<List<ExistingAccountFile>>.Success(
                [new ExistingAccountFile { Id = Guid.NewGuid(), AccountId = HostId, AttachedAtUtc = Added, FileMetadata = Stored() }], HttpStatusCode.OK));
        ctx.Services.AddSingleton(accounts.Object);
        ctx.Render<MudPopoverProvider>();

        await SaveElsewhereShowsUp(ctx.Render<AccountFilesSection>(p => p.Add(s => s.AccountId, HostId).Add(s => s.Chrome, false)));
    }

    [Fact]
    public async Task A_contract_updates_its_row()
    {
        ctx.Render<MudPopoverProvider>();

        await SaveElsewhereShowsUp(ctx.Render<ContractFilesTable>(p => p
            .Add(t => t.ContractId, HostId)
            .Add(t => t.Files, [new ExistingContractFile { ContractFileId = Guid.NewGuid(), ContractId = HostId, AttachedAtUtc = Added, FileMetadata = Stored() }])));
    }

    [Fact]
    public async Task A_tax_statement_updates_its_row()
    {
        ctx.Render<MudPopoverProvider>();

        await SaveElsewhereShowsUp(ctx.Render<TaxStatementFilesSection>(p => p
            .Add(t => t.StatementId, HostId)
            .Add(t => t.Chrome, false)
            .Add(t => t.Files, [new ExistingTaxStatementFile { Id = Guid.NewGuid(), TaxStatementId = HostId, AttachedAtUtc = Added, FileMetadata = Stored() }])));
    }

    [Fact]
    public async Task A_journal_file_row_updates_itself()
    {
        ctx.Render<MudPopoverProvider>();

        await SaveElsewhereShowsUp(ctx.Render<JournalFileRows>(p => p
            .Add(r => r.Attachments, [FileDetailsTestServices.Metadata(FileId, "old.pdf")])));
    }

    [Fact]
    public async Task A_transaction_updates_its_row()
    {
        var transactions = new Mock<ITransactionsApiClient> { DefaultValueProvider = new PageTestContext.EmptySuccess() };
        transactions.Setup(t => t.ListFilesAsync(HostId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<List<ExistingTransactionFile>>.Success(
                [new ExistingTransactionFile { Id = Guid.NewGuid(), TransactionId = HostId, AttachedAtUtc = Added, FileMetadata = Stored() }], HttpStatusCode.OK));
        ctx.Services.AddSingleton(transactions.Object);
        ctx.Render<MudPopoverProvider>();

        await SaveElsewhereShowsUp(ctx.Render<TransactionFilesSection>(p => p.Add(s => s.TransactionId, HostId).Add(s => s.Chrome, false)));
    }

    [Fact]
    public async Task A_property_updates_its_row()
    {
        var properties = new Mock<IPropertiesApiClient> { DefaultValueProvider = new PageTestContext.EmptySuccess() };
        properties.Setup(p => p.ListFilesAsync(HostId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<List<ExistingPropertyFile>>.Success(
                [new ExistingPropertyFile { PropertyFileId = Guid.NewGuid(), PropertyId = HostId, AttachedAtUtc = Added, FileMetadata = Stored() }], HttpStatusCode.OK));
        ctx.Services.AddSingleton(properties.Object);
        ctx.Render<MudPopoverProvider>();

        await SaveElsewhereShowsUp(ctx.Render<PropertyDocumentsSection>(p => p
            .Add(s => s.Property, new ExistingProperty { PropertyId = HostId, Name = "House", Description = string.Empty, CurrencyCode = "NOK" })));
    }

    [Fact]
    public async Task A_book_shows_the_details_and_updates_its_row()
    {
        ctx.UseInteractivity(false);
        ctx.Render<MudPopoverProvider>();
        var book = new ExistingBook
        {
            BookId = HostId,
            Title = "Dune",
            MainAuthor = new BookContactReference { ContactId = Guid.NewGuid(), Name = "Frank Herbert" },
            Attachments =
            [
                new BookAttachmentDto { BookAttachmentId = Guid.NewGuid(), FileId = FileId, FileName = "old.pdf", ContentType = "application/pdf", FileType = FileType.Tax, ValidFrom = ValidFrom },
            ],
        };
        var cut = ctx.Render<BookRecord>(p => p.Add(r => r.BookId, HostId).Add(r => r.CanReadFiles, true));
        await cut.InvokeAsync(() => cut.Instance.UseBook(book));
        cut.Render();

        AssertShowsTaxDetails(cut);
        await SaveElsewhereShowsUp(cut);
    }

    [Fact]
    public async Task A_recipe_shows_the_details_and_updates_its_row()
    {
        ctx.Render<MudPopoverProvider>();
        var recipe = new ExistingRecipe
        {
            RecipeId = HostId,
            Title = "Soup",
            Version = 1,
            Servings = 2,
            DisplayedServings = 2,
            CreatedAt = Added,
            UpdatedAt = Added,
            Attachments =
            [
                new RecipeAttachmentDto { RecipeAttachmentId = Guid.NewGuid(), CreatedAt = Added, FileId = FileId, FileName = "old.pdf", ContentType = "application/pdf", FileType = FileType.Tax, ValidFrom = ValidFrom },
            ],
        };
        var cut = ctx.Render<RecipeBody>(p => p
            .Add(r => r.Recipe, recipe)
            .Add(r => r.Cook, new RecipeCookState())
            .Add(r => r.IdPrefix, "rc")
            .Add(r => r.CanFiles, true));

        AssertShowsTaxDetails(cut);
        await SaveElsewhereShowsUp(cut);
    }

    private static readonly DateTime ValidFrom = new(2026, 1, 15, 0, 0, 0, DateTimeKind.Utc);

    private static void AssertShowsTaxDetails<T>(IRenderedComponent<T> cut) where T : class, IComponent
    {
        var row = cut.Find(".odc-files tbody tr").TextContent;
        Assert.Contains(OdsTypeRegistries.FileTypeOf(FileType.Tax).Label, row, StringComparison.Ordinal);
        Assert.Contains("Jan 15, 2026", row, StringComparison.Ordinal);
    }

    // ── Copies a page keeps for records that are closed ─────────────────────────

    [Fact]
    public async Task The_contracts_page_updates_a_contract_that_is_closed()
    {
        var file = Stored();
        await HeldCopyIsUpdated<ContractsPage>("_details", new Dictionary<Guid, ExistingContract>
        {
            [HostId] = new()
            {
                ContractId = HostId,
                Name = "Lease",
                CreatedAtUtc = Added,
                Files = [new ExistingContractFile { ContractFileId = Guid.NewGuid(), ContractId = HostId, AttachedAtUtc = Added, FileMetadata = file }],
            },
        }, () => file.FileName);
    }

    [Fact]
    public async Task The_tax_statements_page_updates_a_statement_that_is_closed()
    {
        var file = Stored();
        await HeldCopyIsUpdated<TaxStatementsPage>("_statements", new List<ExistingTaxStatement>
        {
            new()
            {
                TaxStatementId = HostId,
                Name = "2026",
                FiscalYear = 2026,
                StartDate = Added,
                EndDate = Added,
                Files = [new ExistingTaxStatementFile { Id = Guid.NewGuid(), TaxStatementId = HostId, AttachedAtUtc = Added, FileMetadata = file }],
            },
        }, () => file.FileName);
    }

    [Fact]
    public async Task The_journal_page_updates_a_file_of_a_closed_entry()
    {
        var file = FileDetailsTestServices.Metadata(FileId, "old.pdf");
        await HeldCopyIsUpdated<JournalPage>("_fileMeta", new Dictionary<Guid, FileMetadataResponse?> { [FileId] = file }, () => file.FileName);
    }

    [Fact]
    public async Task The_tasks_page_updates_a_file_of_a_closed_task()
    {
        var file = FileDetailsTestServices.Metadata(FileId, "old.pdf");
        await HeldCopyIsUpdated<TasksPage>("_fileMeta", new Dictionary<Guid, FileMetadataResponse?> { [FileId] = file }, () => file.FileName);
    }

    /// <summary>The page holds the copy with no table drawn for it, so only the page's own subscription can update it.</summary>
    private async Task HeldCopyIsUpdated<TPage>(string field, object held, Func<string> name) where TPage : class, IComponent
    {
        ctx.Render<MudPopoverProvider>();
        var cut = ctx.Render<TPage>();
        ComponentState.Set(cut.Instance, field, held);
        var feed = ctx.Services.GetRequiredService<FileUpdateFeed>();

        await cut.InvokeAsync(() => feed.Publish(FileDetailsTestServices.Metadata(FileId, "new.pdf", FileType.Signed)));
        Assert.Equal("new.pdf", name());

        await (cut.Instance is IAsyncDisposable page ? page.DisposeAsync().AsTask() : Task.Run(((IDisposable)cut.Instance).Dispose));
        await cut.InvokeAsync(() => feed.Publish(FileDetailsTestServices.Metadata(FileId, "later.pdf")));
        Assert.Equal("new.pdf", name());
    }

    // ── Detach follows the record's own permission ──────────────────────────────

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_contract_offers_detach_only_with_its_permission(bool canDelete)
    {
        var popover = ctx.Render<MudPopoverProvider>();
        var cut = ctx.Render<ContractFilesTable>(p => p
            .Add(t => t.ContractId, HostId)
            .Add(t => t.CanDelete, canDelete)
            .Add(t => t.Files, [new ExistingContractFile { ContractFileId = Guid.NewGuid(), ContractId = HostId, AttachedAtUtc = Added, FileMetadata = Stored() }]));

        Assert.Equal(canDelete, FileDetailsTestServices.OpenFileMenu(cut, popover).Contains("Delete"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_account_offers_detach_only_with_its_permission(bool canDelete)
    {
        var accounts = new Mock<IAccountsApiClient> { DefaultValueProvider = new PageTestContext.EmptySuccess() };
        accounts.Setup(a => a.ListFilesAsync(HostId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<List<ExistingAccountFile>>.Success(
                [new ExistingAccountFile { Id = Guid.NewGuid(), AccountId = HostId, AttachedAtUtc = Added, FileMetadata = Stored() }], HttpStatusCode.OK));
        ctx.Services.AddSingleton(accounts.Object);
        var popover = ctx.Render<MudPopoverProvider>();
        var cut = ctx.Render<AccountFilesSection>(p => p
            .Add(s => s.AccountId, HostId).Add(s => s.Chrome, false).Add(s => s.CanDelete, canDelete));
        cut.WaitForElement("button[aria-label^='Actions for file']");

        Assert.Equal(canDelete, FileDetailsTestServices.OpenFileMenu(cut, popover).Contains("Delete"));
    }
}
