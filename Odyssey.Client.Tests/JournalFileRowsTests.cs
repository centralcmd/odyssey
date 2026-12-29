using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using MudBlazor;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Components;
using Odyssey.Client.Pages.Journal;
using Odyssey.Client.Services;
using Odyssey.Dtos.Finance;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>A journal entry's, task's or calendar event's file rows and their Edit item (issue #794).</summary>
public sealed class JournalFileRowsTests : IAsyncDisposable
{
    static JournalFileRowsTests() => BunitContext.DefaultWaitTimeout = TimeSpan.FromSeconds(10);

    private static readonly Guid FileId = Guid.Parse("56565656-0000-0000-0000-000000000001");

    private readonly BunitContext ctx = FileDetailsTestServices.NewContext();
    private readonly FakeFileDetailsEditor editor = new();

    public ValueTask DisposeAsync() => ctx.DisposeAsync();

    private (IRenderedComponent<JournalFileRows> Rows, IRenderedComponent<MudPopoverProvider> Popover) Render(
        Action<FileMetadataResponse>? file = null, Action<ComponentParameterCollectionBuilder<JournalFileRows>>? extra = null)
    {
        ctx.Services.AddSingleton<IFileDetailsEditor>(editor);
        ctx.Services.AddSingleton(Mock.Of<IFilesApiClient>());
        ctx.Services.AddSingleton(Mock.Of<IClipboardService>());
        ctx.Render<MudDialogProvider>();
        var popover = ctx.Render<MudPopoverProvider>();
        var row = FileDetailsTestServices.Metadata(FileId, "ticket.pdf");
        file?.Invoke(row);
        return (ctx.Render<JournalFileRows>(p =>
        {
            p.Add(r => r.Id, "rows").Add(r => r.Attachments, [row]).Add(r => r.CanDownload, true);
            extra?.Invoke(p);
        }), popover);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Edit_comes_first_and_only_for_whoever_may_edit_files(bool canEdit)
    {
        editor.CanEdit = canEdit;
        var (rows, popover) = Render(extra: p => p.Add(r => r.OnRemove, EventCallback.Factory.Create<Guid>(this, _ => { })));

        string[] rest = ["Download", "Copy ID", "Remove from entry"];
        Assert.Equal(canEdit ? ["Edit", .. rest] : rest, FileDetailsTestServices.OpenFileMenu(rows, popover));
    }

    [Fact]
    public void The_details_line_is_there_only_when_a_detail_is_set()
    {
        Assert.Empty(Render().Rows.FindAll(".odc-filedetails"));
    }

    [Fact]
    public void A_set_detail_is_a_second_line()
    {
        var (rows, _) = Render(f => f.ValidTo = new DateTime(2026, 12, 31));

        Assert.Equal("Valid until Dec 31, 2026", rows.Find(".jec-file-details").TextContent.Trim());
        Assert.Equal(0, editor.ContactLoads);
    }

    /// <summary>Inside a dialog a toast would land outside the modal, so the host's own live region says it.</summary>
    [Fact]
    public async Task Inside_a_dialog_a_save_is_announced_there_and_not_toasted()
    {
        var announced = new List<string>();
        var (rows, popover) = Render(extra: p => p.Add(r => r.OnAnnounce, EventCallback.Factory.Create<string>(this, announced.Add)));
        Assert.False(editor.ToastOnSave);

        FileDetailsTestServices.ClickFileAction(rows, popover, "Edit");
        var dialog = rows.WaitForComponent<OdsFilesEditDialog>();
        await rows.InvokeAsync(() => dialog.Instance.OnSaved.InvokeAsync(FileDetailsTestServices.Metadata(FileId, "x.pdf")));

        Assert.Equal([FileDetailsEditor.SavedText], announced);
    }

    [Fact]
    public async Task A_file_that_is_gone_is_reported_to_the_host()
    {
        var gone = new List<Guid>();
        var (rows, popover) = Render(extra: p => p.Add(r => r.OnFileGone, EventCallback.Factory.Create<Guid>(this, gone.Add)));
        Assert.True(editor.ToastOnSave);

        FileDetailsTestServices.ClickFileAction(rows, popover, "Edit");
        var dialog = rows.WaitForComponent<OdsFilesEditDialog>();
        Assert.StartsWith(JournalFileRows.MenuId("rows", FileId), dialog.Instance.ReturnFocusToId, StringComparison.Ordinal);
        await rows.InvokeAsync(() => dialog.Instance.OnMissing.InvokeAsync());

        Assert.Equal([FileId], gone);
    }
}
