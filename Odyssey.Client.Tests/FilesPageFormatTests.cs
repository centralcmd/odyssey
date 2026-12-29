using System.Net;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using MudBlazor;
using Odyssey.ApiClient;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Components;
using Odyssey.Client.Pages.Files;
using Odyssey.Client.Pages.Finance;
using Odyssey.Client.Services;
using Odyssey.Dtos;
using Odyssey.Dtos.Application;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Finance;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>The Files page tells a file's format from its document type (issue #794): the filter is the format, the preview's chip the type.</summary>
public sealed class FilesPageFormatTests : IAsyncDisposable
{
    private readonly BunitContext ctx = PageTestContext.Create(PermissionClaims.FilesRead);

    static FilesPageFormatTests() => BunitContext.DefaultWaitTimeout = TimeSpan.FromSeconds(10);

    public ValueTask DisposeAsync() => ctx.DisposeAsync();

    private static FileListItem Item(string name, string contentType) => new()
    {
        Id = Guid.NewGuid(),
        FileName = name,
        ContentType = contentType,
        SizeBytes = 10,
        UploadedAtUtc = DateTime.UtcNow,
        FileType = FileType.Deed,
    };

    /// <summary>The filter was saved under the name "Type"; its key and values are the same, so it still applies.</summary>
    [Fact]
    public void A_filter_saved_before_the_rename_still_applies()
    {
        List<FileListItem> items = [Item("deed.pdf", "application/pdf"), Item("scan.png", "image/png")];
        var files = new Mock<IFilesApiClient> { DefaultValueProvider = new PageTestContext.EmptySuccess() };
        files.SetReturnsDefault(Task.FromResult(ApiResult<PagedResult<FileListItem>>.Success(
            new PagedResult<FileListItem> { Items = items, TotalCount = 2 }, HttpStatusCode.OK)));
        files.SetReturnsDefault(Task.FromResult(ApiResult<List<FileListItem>>.Success(items, HttpStatusCode.OK)));
        ctx.Services.AddSingleton(files.Object);
        ctx.Services.AddSingleton<IPageStateService>(new SavedState("""{"kindFilter":["Image"]}"""));
        ctx.Services.AddFileDetails();
        ctx.Render<MudPopoverProvider>();

        var cut = ctx.Render<FilesPage>();

        cut.WaitForAssertion(() =>
        {
            var row = Assert.Single(cut.FindAll(".odc-files tbody tr"));
            Assert.Contains("scan.png", row.TextContent, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void The_preview_shows_the_document_type()
    {
        var dialogs = ctx.Render<MudDialogProvider>();

        ctx.Render<FilePreviewDialog>(p => p
            .Add(d => d.Open, true)
            .Add(d => d.FileName, "deed.pdf")
            .Add(d => d.ContentType, "application/pdf")
            .Add(d => d.FileType, FileType.Deed));

        dialogs.WaitForAssertion(() => Assert.Equal(OdsTypeRegistries.FileTypeOf(FileType.Deed).Label, dialogs.Find(".fvm-head .odc-chip").TextContent.Trim()));
    }

    private sealed class SavedState(string json) : IPageStateService
    {
        public Task<T?> LoadAsync<T>(string pageKey) where T : class =>
            Task.FromResult(System.Text.Json.JsonSerializer.Deserialize<T>(json, System.Text.Json.JsonSerializerOptions.Web));

        public void QueueSave<T>(string pageKey, T state) where T : class
        {
        }
    }
}
