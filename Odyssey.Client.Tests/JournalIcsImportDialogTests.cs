using System.Net;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Odyssey.ApiClient;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Components;
using Odyssey.Client.Pages.Journal;
using Odyssey.Client.Services;
using Odyssey.Dtos.Journal;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// <see cref="ImportJournalEntriesDialog"/> and <see cref="ImportTasksDialog"/> on their shared
/// <see cref="IcsImportDialogBase{TResult}"/> (issue #718 DU-11): the pick, the typed-client fallback, the result, the
/// announcement and the reset, each with its own wording.
/// </summary>
public class JournalIcsImportDialogTests
{
    static JournalIcsImportDialogTests() => BunitContext.DefaultWaitTimeout = TimeSpan.FromSeconds(10);

    private sealed class NoNativeTransfer : INativeTransfer
    {
        public List<string> Forgotten { get; } = [];

        public ValueTask WatchAsync(string containerId) => ValueTask.CompletedTask;

        public Task<bool> HoldsAsync(string containerId, IBrowserFile file, CancellationToken ct = default) => Task.FromResult(false);

        public Task<ApiResult<T>?> TryUploadAsync<T>(string containerId, IBrowserFile file, string url, string? contentType, CancellationToken ct = default) =>
            Task.FromResult<ApiResult<T>?>(null);

        public Task<NativeUploadOutcome<T>?> TryUploadAsync<T>(string containerId, IBrowserFile file, string url, string? contentType,
            IReadOnlyList<KeyValuePair<string, string>>? fields, Action? onUploadComplete, CancellationToken ct = default) =>
            Task.FromResult<NativeUploadOutcome<T>?>(null);

        public ValueTask AbortAsync(string containerId) => ValueTask.CompletedTask;

        public ValueTask ForgetAsync(string containerId)
        {
            Forgotten.Add(containerId);
            return ValueTask.CompletedTask;
        }

        public ValueTask DownloadAsync(string url) => ValueTask.CompletedTask;
    }

    private sealed class Harness<TDialog> : IAsyncDisposable
        where TDialog : IComponent
    {
        public Harness()
        {
            Ctx.Services.AddSingleton<INativeTransfer>(Transfer);
        }

        public BunitContext Ctx { get; } = PageTestContext.Create();

        public NoNativeTransfer Transfer { get; } = new();

        public int Changed { get; private set; }

        public List<bool> OpenChanges { get; } = [];

        public IRenderedComponent<Bunit.Rendering.ContainerFragment> Cut { get; private set; } = default!;

        public void Start()
        {
            Cut = Ctx.Render(b =>
            {
                b.OpenComponent<MudBlazor.MudDialogProvider>(0);
                b.CloseComponent();
                b.OpenComponent<MudBlazor.MudPopoverProvider>(1);
                b.CloseComponent();
                b.OpenComponent<TDialog>(2);
                b.AddComponentParameter(3, "Open", true);
                b.AddComponentParameter(4, "OnChanged", EventCallback.Factory.Create(this, () => Changed++));
                b.AddComponentParameter(5, "OpenChanged", EventCallback.Factory.Create<bool>(this, v => OpenChanges.Add(v)));
                b.CloseComponent();
            });
            Cut.WaitForElement(".cal-imp-form");
        }

        public Task Pick(string name) =>
            Cut.InvokeAsync(() => Cut.FindComponent<OdsFileUpload>().Instance.FilesChanged.InvokeAsync(
                [new OdsUploadFile { Uid = "u", Name = name, Kind = "Document", SizeBytes = 100, Source = new FakeBrowserFile(name, 100, "text/calendar") }]));

        public void Click(string label) =>
            Cut.FindAll(".ods-modal-foot button").Single(b => b.TextContent.Contains(label, StringComparison.Ordinal)).Click();

        public string Announced => Cut.Find(".cal-imp-dialog div.sr-only[aria-live=polite]").TextContent.Trim();

        public ValueTask DisposeAsync() => Ctx.DisposeAsync();
    }

    [Fact]
    public async Task A_journal_import_shows_its_result_and_announces_the_counts_and_attached_content()
    {
        await using var h = new Harness<ImportJournalEntriesDialog>();
        var api = new Mock<IJournalIcsApiClient>();
        api.Setup(a => a.ImportAsync(It.IsAny<ApiUpload>(), It.IsAny<CancellationToken>())).ReturnsAsync(ApiResult<JournalEntryIcsImportResult>.Success(new()
        {
            ImportedCount = 2,
            UpdatedCount = 1,
            Skipped = [new() { Reason = "No date", Count = 3, SampleTitles = [" "] }],
            SkippedTagLinkCount = 1,
            SkippedPhotoCount = 2,
            StoredFileCount = 1,
            ReusedPhotoCount = 1,
        }, HttpStatusCode.OK));
        h.Ctx.Services.AddSingleton(api.Object);
        h.Start();

        await h.Pick("entries.ics");
        h.Click("Import");

        h.Cut.WaitForElement(".cal-imp-result");
        Assert.Equal(1, h.Changed);
        Assert.Equal("entries.ics", h.Cut.Find(".cal-imp-result-cal").TextContent);
        Assert.Equal("note_add", h.Cut.Find(".cal-imp-stat.ok .material-icons").TextContent);
        Assert.Equal("Skipped entries, by reason", h.Cut.Find(".cal-imp-skips-head").TextContent);
        h.Cut.Find(".cal-imp-skip-head").Click();
        Assert.Equal("Untitled entry", h.Cut.Find(".cal-imp-skip-item span:last-child").TextContent);
        var notes = h.Cut.FindAll(".cal-imp-result .cal-imp-note").Select(n => n.Children[1].TextContent).ToList();
        Assert.Equal(
            [
                "1 attached file stored; 1 matched to a file or photo already stored, so not stored again.",
                "1 tag link and 2 photos couldn't be resolved and were left off — the entries themselves imported. See reasons above.",
            ],
            notes);
        Assert.Equal("2 imported, 1 updated, 3 skipped. 1 attached file stored; 1 matched to a file or photo already stored, so not stored again.",
            h.Announced);

        h.Click("Import another file");
        h.Cut.WaitForElement(".cal-imp-form");
        Assert.Equal(string.Empty, h.Announced);
    }

    [Fact]
    public async Task A_task_import_shows_its_own_wording()
    {
        await using var h = new Harness<ImportTasksDialog>();
        var api = new Mock<ITaskApiClient>();
        api.Setup(a => a.ImportIcsAsync(It.IsAny<ApiUpload>(), It.IsAny<CancellationToken>())).ReturnsAsync(ApiResult<TaskIcsImportResult>.Success(new()
        {
            ImportedCount = 0,
            UpdatedCount = 0,
            SkippedAttachmentCount = 1,
            ReusedFileCount = 2,
        }, HttpStatusCode.OK));
        h.Ctx.Services.AddSingleton(api.Object);
        h.Start();

        await h.Pick("tasks.ics");
        h.Click("Import");

        h.Cut.WaitForElement(".cal-imp-result");
        Assert.Equal(0, h.Changed);
        Assert.Equal("add_task", h.Cut.Find(".cal-imp-stat.ok .material-icons").TextContent);
        Assert.Contains("Every task in the file imported cleanly.", h.Cut.Find(".cal-imp-clean").TextContent, StringComparison.Ordinal);
        var notes = h.Cut.FindAll(".cal-imp-result .cal-imp-note").Select(n => n.Children[1].TextContent).ToList();
        Assert.Equal(["2 matched to files already stored, so not stored again.", "1 attachment couldn't be linked — left off, but the tasks themselves imported."],
            notes);
        Assert.Equal("0 imported, 0 updated, 0 skipped. 2 matched to files already stored, so not stored again.", h.Announced);

        h.Click("Done");
        Assert.Equal([false], h.OpenChanges);
        Assert.Equal(["task-import-upload"], h.Transfer.Forgotten);
    }

    [Fact]
    public async Task A_file_that_is_not_ics_is_refused_before_any_request()
    {
        await using var h = new Harness<ImportJournalEntriesDialog>();
        var api = new Mock<IJournalIcsApiClient>();
        h.Ctx.Services.AddSingleton(api.Object);
        h.Start();

        await h.Pick("entries.txt");
        h.Click("Import");

        h.Cut.WaitForAssertion(() => Assert.Contains("That isn't a .ics file.", h.Cut.Markup, StringComparison.Ordinal));
        api.Verify(a => a.ImportAsync(It.IsAny<ApiUpload>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task A_failed_journal_import_shows_the_error_and_clears_the_announcement()
    {
        await using var h = new Harness<ImportJournalEntriesDialog>();
        var api = new Mock<IJournalIcsApiClient>();
        api.Setup(a => a.ImportAsync(It.IsAny<ApiUpload>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<JournalEntryIcsImportResult>.Failure(HttpStatusCode.BadRequest, new ApiProblem { Status = 400, Detail = "Not a calendar." }));
        h.Ctx.Services.AddSingleton(api.Object);
        h.Start();

        await h.Pick("entries.ics");
        h.Click("Import");

        h.Cut.WaitForAssertion(() => Assert.Contains("Not a calendar.", h.Cut.Markup, StringComparison.Ordinal));
        Assert.Equal(string.Empty, h.Announced);
    }

    [Fact]
    public async Task A_failed_task_import_shows_the_error_and_clears_the_announcement()
    {
        await using var h = new Harness<ImportTasksDialog>();
        var api = new Mock<ITaskApiClient>();
        api.Setup(a => a.ImportIcsAsync(It.IsAny<ApiUpload>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<TaskIcsImportResult>.Failure(HttpStatusCode.BadRequest, new ApiProblem { Status = 400, Detail = "Not a calendar." }));
        h.Ctx.Services.AddSingleton(api.Object);
        h.Start();

        await h.Pick("tasks.ics");
        h.Click("Import");

        h.Cut.WaitForAssertion(() => Assert.Contains("Not a calendar.", h.Cut.Markup, StringComparison.Ordinal));
        Assert.Equal(string.Empty, h.Announced);
    }
}
