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
using Odyssey.Client.Services;
using Odyssey.Dtos;
using Odyssey.Dtos.Application;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Finance;
using Odyssey.Dtos.Journal;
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
}
