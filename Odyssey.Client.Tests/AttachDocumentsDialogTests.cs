using System.Net;
using System.Security.Claims;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using MudBlazor;
using MudBlazor.Services;
using Odyssey.ApiClient;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Components;
using Odyssey.Client.Pages.Attachments;
using Odyssey.Client.Pages.Finance;
using Odyssey.Client.Services;
using Odyssey.Dtos;
using Odyssey.Dtos.Application;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Finance;
using Odyssey.Dtos.Journal;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// The shared "Attach documents" dialog (design system · AttachDocumentsModal.jsx): "Upload new" and
/// "From Files" tabs over the one Files store, a type and details stored with each upload, and one
/// <see cref="AttachDocumentItem"/> handed to the host per file. Driven here in its strictest
/// configuration — the property one (issue #210 §5.1), with the document allow-list on.
/// </summary>
/// <remarks>
/// The library's disabled states are the client half of two server refusals — the <c>409</c> for a file
/// already linked and the <c>400</c> for a content type off <see cref="DocumentContentTypes"/> — and each
/// has to say why in text, not colour alone. The allow-list is the server's own symbol, never a copy.
/// The tabs follow the caller's claims: <c>files.create</c> for Upload new, <c>files.read</c> for From Files.
/// </remarks>
public class AttachDocumentsDialogTests
{
    static AttachDocumentsDialogTests() => BunitContext.DefaultWaitTimeout = TimeSpan.FromSeconds(10);

    private static readonly DateTime Base = new(2026, 9, 1, 12, 0, 0, DateTimeKind.Utc);

    private static FileListItem Stored(string name, string? contentType, long size, DateTime uploaded) => new()
    {
        Id = Guid.NewGuid(),
        FileName = name,
        ContentType = contentType!,
        SizeBytes = size,
        UploadedAtUtc = uploaded,
    };

    private static readonly FileListItem Deed = Stored("skjøte-storgata.pdf", "application/pdf", 40_000, Base);
    private static readonly FileListItem Vognkort = Stored("vognkort.jpg", "image/jpeg", 90_000, Base.AddDays(-1));
    private static readonly FileListItem Linked = Stored("linked-already.pdf", "application/pdf", 10_000, Base.AddDays(-2));
    private static readonly FileListItem Html = Stored("listing.html", "text/html", 5_000, Base.AddDays(-3));
    private static readonly FileListItem Scan = Stored("scan001.pdf", "application/pdf", 12_000, Base.AddDays(-4));

    private static readonly List<FileListItem> Library = [Scan, Html, Linked, Vognkort, Deed];

    private sealed record Harness(
        IRenderedComponent<DialogHost> Host,
        Mock<IFilesApiClient> Files,
        List<AttachDocumentItem> Posted,
        List<bool> OpenChanges,
        Func<int> AttachedRaised,
        ISnackbar Snackbar,
        BunitJSInterop Js)
    {
        public IReadOnlyList<string> FocusedIds => [.. Js.Invocations["odsFocusById"].Select(i => (string)i.Arguments[0]!)];

        public IEnumerable<string> Toasts => Snackbar.ShownSnackbars.Select(t => t.Message ?? string.Empty);

        /// <summary>Hands the upload field a picked file, as the browser picker would.</summary>
        public Task Pick(params OdsUploadFile[] files) =>
            Host.InvokeAsync(() => Host.FindComponent<OdsFileUpload>().Instance.FilesChanged.InvokeAsync(files));

        public IReadOnlyList<OdsUploadFile> Uploads => Host.FindComponent<OdsFileUpload>().Instance.Files ?? [];

        public IRenderedComponent<AttachDocumentsDialog> Dialog => Host.FindComponent<AttachDocumentsDialog>();

        /// <summary>The upload tab's document-type pickers.</summary>
        public IReadOnlyList<IRenderedComponent<OdsTypeSelect>> TypePickers => Host.FindComponents<OdsTypeSelect>();

        public string Markup => Host.Markup;

        public AngleSharp.Dom.IElement Row(FileListItem file) =>
            Host.FindAll(".prop-lib-row").Single(r => r.TextContent.Contains(file.FileName, StringComparison.Ordinal));

        public void Pick(FileListItem file) => Row(file).QuerySelector("button.prop-lib-main")!.Click();

        // The footer's primary action — found by position in the dialog's own footer, not by its label,
        // which changes with the tab and the count.
        public AngleSharp.Dom.IElement SubmitButton => Host.FindAll(".ods-modal-foot button").Last();
    }

    private static Harness Render(
        bool canUpload = false,
        bool canBrowse = true,
        IReadOnlyList<Guid>? attached = null,
        bool libraryFails = false,
        bool attachFails = false,
        bool restrict = true,
        IReadOnlyList<FileListItem>? library = null,
        Func<Task<IReadOnlyCollection<Guid>>>? loadAttached = null,
        Func<AttachDocumentItem, bool>? attachWhen = null,
        UploadLimitsDto? limits = null,
        int? surfaceMegabytes = null,
        IReadOnlyList<string>? extensions = null,
        bool canReadContacts = false,
        params ExistingContact[] contacts)
    {
        var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();

        var files = new Mock<IFilesApiClient>();
        files.Setup(f => f.ListAllAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => libraryFails
                ? ApiResult<List<FileListItem>>.Failure(HttpStatusCode.InternalServerError, new ApiProblem { Detail = "boom" })
                : ApiResult<List<FileListItem>>.Success([.. library ?? Library], HttpStatusCode.OK));
        ctx.Services.AddSingleton(files.Object);

        var uploadLimits = new Mock<IUploadLimitsCache>();
        uploadLimits.Setup(l => l.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync(limits ?? UploadLimitsCache.Fallback);
        ctx.Services.AddSingleton(uploadLimits.Object);

        string?[] claims =
        [
            canUpload ? PermissionClaims.FilesCreate : null,
            canBrowse ? PermissionClaims.FilesRead : null,
            canReadContacts ? PermissionClaims.ContactsRead : null,
        ];
        ctx.Services.AddSingleton(FileDetailsTestServices.SignedInWith([.. claims.OfType<string>()]));
        ctx.Services.AddFileDetails(contacts);

        var posted = new List<AttachDocumentItem>();
        var openChanges = new List<bool>();
        var attachedRaised = 0;
        var cut = ctx.Render<DialogHost>(p => p
            .Add(h => h.AttachedIds, attached ?? [])
            .Add(h => h.Restrict, restrict)
            .Add(h => h.LoadAttached, loadAttached)
            .Add(h => h.Attach, item =>
            {
                posted.Add(item);
                return Task.FromResult(!attachFails && (attachWhen?.Invoke(item) ?? true));
            })
            .Add(h => h.OnOpenChanged, (bool open) => openChanges.Add(open))
            .Add(h => h.SurfaceMaxMegabytes, surfaceMegabytes)
            .Add(h => h.UploadExtensions, extensions)
            .Add(h => h.OnAttached, () => attachedRaised++));

        var harness = new Harness(cut, files, posted, openChanges, () => attachedRaised, ctx.Services.GetRequiredService<ISnackbar>(), ctx.JSInterop);
        cut.WaitForState(() => canUpload || !canBrowse || libraryFails || cut.FindAll(".prop-lib-row").Count > 0);
        return harness;
    }

    // ── Tabs ────────────────────────────────────────────────────────────────────

    /// <summary>Without files.create there is no upload tab: the dialog opens straight onto the library.</summary>
    [Fact]
    public void Without_files_create_it_opens_on_the_library_with_no_tabs()
    {
        var h = Render(canUpload: false);

        Assert.Empty(h.Host.FindComponents<OdsSegmentedControl>());
        Assert.Empty(h.Host.FindComponents<OdsFileUpload>());
        Assert.DoesNotContain("Upload new", h.Markup, StringComparison.Ordinal);
        Assert.Contains("Choose from Files", h.Markup, StringComparison.Ordinal);
        Assert.NotEmpty(h.Host.FindAll(".prop-lib-row"));
    }

    /// <summary>Without files.read there is no library to browse: upload only, and Files is never listed.</summary>
    [Fact]
    public void Without_files_read_it_offers_upload_only()
    {
        var h = Render(canUpload: true, canBrowse: false);

        Assert.Empty(h.Host.FindComponents<OdsSegmentedControl>());
        Assert.Single(h.Host.FindComponents<OdsFileUpload>());
        Assert.Contains("Attach documents", h.Markup, StringComparison.Ordinal);
        h.Files.Verify(f => f.ListAllAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task With_files_create_it_opens_on_upload_and_the_library_loads_on_switching()
    {
        var h = Render(canUpload: true);

        var tabs = h.Host.FindComponent<OdsSegmentedControl>();
        Assert.Equal(["Upload new", "From Files"], tabs.Instance.Options.Select(o => o.Label));
        Assert.Single(h.Host.FindComponents<OdsFileUpload>());
        Assert.Contains("Upload and attach", h.Markup, StringComparison.Ordinal);
        h.Files.Verify(f => f.ListAllAsync(It.IsAny<CancellationToken>()), Times.Never);

        await h.Host.InvokeAsync(() => tabs.Instance.ValueChanged.InvokeAsync(AttachDocumentsDialog.LibraryTab));

        h.Files.Verify(f => f.ListAllAsync(It.IsAny<CancellationToken>()), Times.Once);
        Assert.Empty(h.Host.FindComponents<OdsFileUpload>());
        Assert.NotEmpty(h.Host.FindAll(".prop-lib-row"));
    }

    /// <summary>The upload tab guesses each file's type with the surface's own rule.</summary>
    [Fact]
    public void The_upload_tab_guesses_with_the_surfaces_rule()
    {
        var upload = Render(canUpload: true).Host.FindComponent<OdsFileUpload>().Instance;

        Assert.True(upload.ShowKinds);
        Assert.Equal("Registration", upload.GuessKind!("vognkort.jpg"));
        Assert.Equal("Other", upload.GuessKind!("IMG_0042.jpg"));
        Assert.Contains(DocumentContentTypes.Label, upload.Hint, StringComparison.Ordinal);
    }

    // ── The library ─────────────────────────────────────────────────────────────

    [Fact]
    public void The_library_reads_newest_first()
    {
        var h = Render();

        Assert.Equal(
            [Deed.FileName, Vognkort.FileName, Linked.FileName, Html.FileName, Scan.FileName],
            h.Host.FindAll(".prop-lib-name").Select(n => n.TextContent));
    }

    /// <summary>A file already linked is shown but disabled, and says why — the 409 the server would answer.</summary>
    [Fact]
    public void An_already_attached_file_is_disabled_and_says_so()
    {
        var h = Render(attached: [Linked.Id]);

        var row = h.Row(Linked);
        Assert.True(row.QuerySelector("button.prop-lib-main")!.HasAttribute("disabled"));
        Assert.Equal("Already attached", row.QuerySelector(".prop-lib-reason")!.TextContent);
        Assert.Equal(AttachDocumentsDialog.LibraryState.AlreadyAttached, h.Dialog.Instance.StateOf(Linked));
    }

    /// <summary>A server-recorded content type off the shared allow-list is disabled with the reason in text.</summary>
    [Fact]
    public void A_file_off_the_allow_list_is_disabled_with_its_type_named()
    {
        var h = Render();

        var row = h.Row(Html);
        Assert.True(row.QuerySelector("button.prop-lib-main")!.HasAttribute("disabled"));
        Assert.Equal("HTML not accepted", row.QuerySelector(".prop-lib-reason")!.TextContent);
        Assert.Equal(AttachDocumentsDialog.LibraryState.TypeNotAllowed, h.Dialog.Instance.StateOf(Html));
    }

    /// <summary>A host that does not hold its linked ids (an account row) reads them, and they disable the same way.</summary>
    [Fact]
    public void Loaded_attached_ids_disable_their_rows_too()
    {
        var h = Render(loadAttached: () => Task.FromResult<IReadOnlyCollection<Guid>>([Linked.Id]));

        Assert.Equal(AttachDocumentsDialog.LibraryState.AlreadyAttached, h.Dialog.Instance.StateOf(Linked));
        Assert.Equal("Already attached", h.Row(Linked).QuerySelector(".prop-lib-reason")!.TextContent);
    }

    /// <summary>Without the allow-list (accounts, transactions, tax, journal, tasks) any stored type is attachable.</summary>
    [Fact]
    public void Without_the_allow_list_an_html_file_is_available()
    {
        var h = Render(restrict: false);

        Assert.Equal(AttachDocumentsDialog.LibraryState.Available, h.Dialog.Instance.StateOf(Html));
        Assert.Null(h.Row(Html).QuerySelector(".prop-lib-reason"));
        Assert.DoesNotContain("files can be attached", h.Markup, StringComparison.Ordinal);
    }

    /// <summary>Every allow-listed type is attachable — the state reads the server's symbol, not a copy.</summary>
    [Fact]
    public void Every_allow_listed_content_type_is_available()
    {
        var h = Render();

        foreach (var type in DocumentContentTypes.Allowed)
        {
            var file = Stored("x", type, 1, Base);
            Assert.Equal(AttachDocumentsDialog.LibraryState.Available, h.Dialog.Instance.StateOf(file));
        }

        Assert.Null(h.Row(Deed).QuerySelector(".prop-lib-reason"));
        Assert.False(h.Row(Deed).QuerySelector("button.prop-lib-main")!.HasAttribute("disabled"));
    }

    [Theory]
    [InlineData("application/pdf", "PDF")]
    [InlineData("image/png", "PNG")]
    [InlineData("image/jpeg", "JPEG")]
    [InlineData("image/webp", "WebP")]
    [InlineData("text/html", "HTML")]
    [InlineData("text/plain", "PLAIN")]
    [InlineData("application/vnd.ms-excel", "MS-EXCEL")]
    [InlineData(null, "Unknown type")]
    [InlineData("", "Unknown type")]
    public void Content_types_read_as_a_short_name(string? contentType, string expected) =>
        Assert.Equal(expected, AttachDocumentsDialog.ContentTypeShort(contentType));

    [Fact]
    public void A_disabled_row_cannot_be_picked()
    {
        var h = Render();

        h.Pick(Html);

        Assert.True(h.SubmitButton.HasAttribute("disabled"));
    }

    [Fact]
    public async Task The_search_filters_by_name()
    {
        var h = Render();

        await h.Host.InvokeAsync(() => h.Host.FindComponent<OdsSearchField>().Instance.ValueChanged.InvokeAsync("VOGN"));

        Assert.Equal([Vognkort.FileName], h.Host.FindAll(".prop-lib-name").Select(n => n.TextContent));

        await h.Host.InvokeAsync(() => h.Host.FindComponent<OdsSearchField>().Instance.ValueChanged.InvokeAsync("nothing-like-it"));
        Assert.Contains("No files match “nothing-like-it”.", h.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void A_failed_library_read_offers_a_retry()
    {
        var h = Render(libraryFails: true);

        Assert.Contains("Couldn’t load your files.", h.Markup, StringComparison.Ordinal);
        Assert.Empty(h.Host.FindAll(".prop-lib-row"));
    }

    // ── Picking and submitting ──────────────────────────────────────────────────

    [Fact]
    public void Nothing_picked_leaves_the_submit_disabled()
    {
        var h = Render();

        Assert.True(h.SubmitButton.HasAttribute("disabled"));
        Assert.Contains("Attach document", h.SubmitButton.TextContent, StringComparison.Ordinal);
    }

    /// <summary>
    /// The row button's name is the file, its meta and any reason — every icon glyph inside it is
    /// aria-hidden itself (OdsMIcon), so no ligature ("check_box_outline_blank") is read as a word.
    /// </summary>
    [Fact]
    public void Every_glyph_inside_a_library_row_button_is_hidden_from_assistive_tech()
    {
        var h = Render();

        var button = h.Row(Deed).QuerySelector("button.prop-lib-main")!;
        var glyphs = button.QuerySelectorAll(".material-icons, .material-symbols-rounded");

        Assert.NotEmpty(glyphs);
        Assert.All(glyphs, g => Assert.Equal("true", g.GetAttribute("aria-hidden")));
    }

    [Fact]
    public void Picking_rows_marks_them_and_counts_them_on_the_submit()
    {
        var h = Render();

        h.Pick(Deed);
        h.Pick(Scan);

        Assert.Equal("true", h.Row(Deed).QuerySelector("button.prop-lib-main")!.GetAttribute("aria-pressed"));
        Assert.Contains("Attach 2 documents", h.SubmitButton.TextContent, StringComparison.Ordinal);
        Assert.False(h.SubmitButton.HasAttribute("disabled"));
    }

    /// <summary>
    /// A stored file shows what is saved with it and nothing to change: attaching never edits a file, so a guess from
    /// its name can't overwrite what someone set.
    /// </summary>
    [Fact]
    public void A_stored_file_shows_its_own_details_as_text()
    {
        var issuer = Guid.NewGuid();
        var policy = Stored("deed-like-name.pdf", "application/pdf", 1_000, Base.AddDays(1)) with
        {
            FileType = FileType.InsurancePolicy,
            ValidFrom = new DateTime(2026, 1, 1),
            IssuedBy = issuer,
        };
        var h = Render(library: [policy], canReadContacts: true, contacts: FileDetailsTestServices.Contact(issuer, "Gjensidige"));

        h.Pick(policy);

        Assert.StartsWith("Insurance policy · PDF · ", h.Row(policy).QuerySelector(".prop-lib-meta")!.TextContent, StringComparison.Ordinal);
        Assert.Equal("Valid from Jan 1, 2026 · Issued by Gjensidige", h.Row(policy).QuerySelector(".odc-filedetails")!.TextContent.Trim());
        Assert.Empty(h.TypePickers);
        Assert.Empty(h.Host.FindComponents<OdsDateField>());
        Assert.Empty(h.Host.FindAll("button.afm-meta-toggle"));
    }

    [Fact]
    public void Picking_a_row_twice_unpicks_it()
    {
        var h = Render();

        h.Pick(Deed);
        h.Pick(Deed);

        Assert.Equal("false", h.Row(Deed).QuerySelector("button.prop-lib-main")!.GetAttribute("aria-pressed"));
    }

    /// <summary>One item per picked file, and not one write to the files themselves.</summary>
    [Fact]
    public void Submit_hands_one_item_per_picked_file_then_closes()
    {
        var h = Render();

        h.Pick(Deed);
        h.Pick(Vognkort);
        h.SubmitButton.Click();

        h.Host.WaitForAssertion(() => Assert.Equal(1, h.AttachedRaised()));
        Assert.Equal(
            [new(AttachDocumentSource.Library, Deed.Id, Deed.FileName), new(AttachDocumentSource.Library, Vognkort.Id, Vognkort.FileName)],
            h.Posted);
        Assert.Contains(false, h.OpenChanges);
        VerifyEdits(h, Times.Never());
    }

    /// <summary>A refused attach neither reports success upward nor closes the dialog.</summary>
    [Fact]
    public void A_refused_attach_keeps_the_dialog_open()
    {
        var h = Render(attachFails: true);

        h.Pick(Deed);
        h.SubmitButton.Click();

        h.Host.WaitForAssertion(() => Assert.Single(h.Posted));
        Assert.Equal(0, h.AttachedRaised());
        Assert.DoesNotContain(false, h.OpenChanges);
    }

    // ── Upload new ──────────────────────────────────────────────────────────────

    private static long Megabytes(int n) => n * 1024L * 1024L;

    private static OdsUploadFile Upload(string name, long size = 10_000, string? rename = null) => new()
    {
        Uid = Guid.NewGuid().ToString(),
        Name = rename ?? name,
        Kind = PropertyFileTypeGuess.GuessKey(name),
        SizeBytes = size,
        Source = new FakeBrowserFile(name, size),
    };

    /// <summary>Answers uploads with these ids, and records the details each was sent with.</summary>
    private static List<FileDetails?> Stores(Harness h, params Guid[] ids)
    {
        var queue = new Queue<Guid>(ids);
        var sent = new List<FileDetails?>();
        h.Files.Setup(f => f.UploadAsync(It.IsAny<ApiUpload>(), It.IsAny<FileUploadArea>(), It.IsAny<string?>(), It.IsAny<FileDetails?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ApiUpload u, FileUploadArea _, string? _, FileDetails? details, CancellationToken _) =>
            {
                sent.Add(details);
                return ApiResult<FileUploadResponse>.Success(new FileUploadResponse
                {
                    Id = queue.Dequeue(),
                    FileName = u.FileName,
                    ContentType = "application/pdf",
                    SizeBytes = 10,
                    Sha256Hash = "hash",
                    UploadedAtUtc = Base,
                }, HttpStatusCode.Created);
            });
        return sent;
    }

    private static void VerifyUploads(Harness h, Times times) => h.Files.Verify(
        f => f.UploadAsync(It.IsAny<ApiUpload>(), It.IsAny<FileUploadArea>(), It.IsAny<string?>(), It.IsAny<FileDetails?>(), It.IsAny<CancellationToken>()), times);

    private static void VerifyEdits(Harness h, Times times) => h.Files.Verify(
        f => f.UpdateMetadataAsync(It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<FileDetails?>(), It.IsAny<CancellationToken>()), times);

    private static void EditsSucceed(Harness h) =>
        h.Files.Setup(f => f.UpdateMetadataAsync(It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<FileDetails?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, string? _, string name, FileDetails? _, CancellationToken _) =>
                ApiResult<FileMetadataResponse>.Success(FileDetailsTestServices.Metadata(id, name), HttpStatusCode.OK));

    /// <summary>An upload is stored, then with its type and details in the same request, then handed to the host by its stored id.</summary>
    [Fact]
    public async Task An_upload_is_stored_with_its_details_then_handed_to_the_host()
    {
        var h = Render(canUpload: true);
        var stored = Guid.NewGuid();
        var sent = Stores(h, stored);

        await h.Pick(Upload("skjøte.pdf"));
        h.SubmitButton.Click();

        h.Host.WaitForAssertion(() => Assert.Single(h.Posted));
        Assert.Equal(AttachDocumentSource.Upload, h.Posted[0].Source);
        Assert.Equal(stored, h.Posted[0].FileId);
        Assert.Equal(new FileDetails { FileType = FileType.Deed }, Assert.Single(sent));
        VerifyEdits(h, Times.Never());
        Assert.Contains(false, h.OpenChanges);
    }

    /// <summary>A rename in the dropzone is applied; if it fails the file is still attached, under its own name, and the reader is told.</summary>
    [Fact]
    public async Task A_failed_rename_still_attaches_and_says_so()
    {
        var h = Render(canUpload: true);
        var stored = Guid.NewGuid();
        Stores(h, stored);
        h.Files.Setup(f => f.UpdateMetadataAsync(stored, null, "Deed 2026.pdf", null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<FileMetadataResponse>.Failure(
                HttpStatusCode.Conflict, new ApiProblem { Detail = "A file with that name already exists." }));

        await h.Pick(Upload("scan001.pdf", rename: "Deed 2026.pdf"));
        h.SubmitButton.Click();

        h.Host.WaitForAssertion(() => Assert.Single(h.Posted));
        Assert.Equal("scan001.pdf", h.Posted[0].Name);
        Assert.Contains(h.Host.FindAll("[role=alert]").Select(e => e.TextContent), t => t.Contains("couldn’t be renamed", StringComparison.Ordinal)
            && t.Contains("A file with that name already exists.", StringComparison.Ordinal));
        Assert.DoesNotContain(false, h.OpenChanges);
        Assert.DoesNotContain(h.Toasts, t => t.Contains("renamed", StringComparison.Ordinal));
    }

    /// <summary>
    /// A partly failed batch reports what linked, keeps only the failures, and stays open — and the retry
    /// links the stored file again rather than storing a second copy.
    /// </summary>
    [Fact]
    public async Task A_retry_after_a_failed_link_does_not_store_the_file_again()
    {
        var failOnce = true;
        var deedId = Guid.NewGuid();
        var h = Render(canUpload: true, attachWhen: item =>
        {
            if (item.FileId != deedId || !failOnce)
            {
                return true;
            }

            failOnce = false;
            return false;
        });
        Stores(h, deedId, Guid.NewGuid());

        await h.Pick(Upload("deed.pdf"), Upload("valuation.pdf"));
        h.SubmitButton.Click();

        h.Host.WaitForAssertion(() => Assert.Equal(1, h.AttachedRaised()));
        Assert.DoesNotContain(false, h.OpenChanges);
        Assert.Equal(["deed.pdf"], h.Uploads.Select(u => u.Name));
        Assert.Contains("One document wasn’t attached.", h.Markup, StringComparison.Ordinal);

        h.SubmitButton.Click();

        h.Host.WaitForAssertion(() => Assert.Contains(false, h.OpenChanges));
        VerifyUploads(h, Times.Exactly(2));
        Assert.Equal(2, h.Posted.Count(p => p.FileId == deedId));
    }

    /// <summary>A rename edited between tries is applied on the retry, not lost with the first store.</summary>
    [Fact]
    public async Task A_rename_edited_before_a_retry_is_applied()
    {
        var failOnce = true;
        var stored = Guid.NewGuid();
        var h = Render(canUpload: true, attachWhen: _ =>
        {
            if (!failOnce)
            {
                return true;
            }

            failOnce = false;
            return false;
        });
        Stores(h, stored);
        EditsSucceed(h);

        await h.Pick(Upload("scan001.pdf"));
        h.SubmitButton.Click();
        h.Host.WaitForAssertion(() => Assert.Contains("One document wasn’t attached.", h.Markup, StringComparison.Ordinal));

        h.Uploads[0].Name = "Deed 2026.pdf";
        h.SubmitButton.Click();

        h.Host.WaitForAssertion(() => Assert.Contains(false, h.OpenChanges));
        h.Files.Verify(f => f.UpdateMetadataAsync(stored, null, "Deed 2026.pdf", null, It.IsAny<CancellationToken>()), Times.Once);
        VerifyUploads(h, Times.Once());
        Assert.Equal("Deed 2026.pdf", h.Posted.Last().Name);
    }

    /// <summary>Details changed between tries are saved on the stored file, with no second copy of its bytes.</summary>
    [Fact]
    public async Task Details_edited_before_a_retry_are_saved_without_storing_again()
    {
        var failOnce = true;
        var stored = Guid.NewGuid();
        var h = Render(canUpload: true, attachWhen: _ => !failOnce || (failOnce = false));
        Stores(h, stored);
        EditsSucceed(h);
        await h.Pick(Upload("scan001.pdf"));
        h.SubmitButton.Click();
        h.Host.WaitForAssertion(() => Assert.Contains("One document wasn’t attached.", h.Markup, StringComparison.Ordinal));
        VerifyEdits(h, Times.Never());

        h.Uploads[0].Kind = nameof(FileType.Tax);
        h.SubmitButton.Click();

        h.Host.WaitForAssertion(() => Assert.Contains(false, h.OpenChanges));
        VerifyUploads(h, Times.Once());
        h.Files.Verify(f => f.UpdateMetadataAsync(stored, null, "scan001.pdf", new FileDetails { FileType = FileType.Tax }, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task A_retry_that_cannot_save_a_name_and_details_says_both()
    {
        var failOnce = true;
        var h = Render(canUpload: true, attachWhen: _ => !failOnce || (failOnce = false));
        Stores(h, Guid.NewGuid());
        h.Files.Setup(f => f.UpdateMetadataAsync(It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<FileDetails?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<FileMetadataResponse>.Failure(HttpStatusCode.InternalServerError, new ApiProblem { Detail = "boom" }));
        await h.Pick(Upload("scan001.pdf"));
        h.SubmitButton.Click();
        h.Host.WaitForAssertion(() => Assert.Contains("One document wasn’t attached.", h.Markup, StringComparison.Ordinal));

        h.Uploads[0].Name = "Deed 2026.pdf";
        h.Uploads[0].Kind = nameof(FileType.Tax);
        h.SubmitButton.Click();

        h.Host.WaitForAssertion(() => Assert.Contains(h.Toasts.Concat(h.Host.FindAll("[role=alert]").Select(e => e.TextContent)),
            t => t.Contains("couldn’t be renamed", StringComparison.Ordinal) && t.Contains("new details weren’t saved", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task The_validity_toggle_names_its_file_and_closes_over_an_error()
    {
        var h = Render(canUpload: true);
        await h.Pick(Upload("deed.pdf"));
        Assert.Equal("Add validity for deed.pdf", h.Host.Find("button.afm-meta-toggle").GetAttribute("aria-label"));
        h.Host.Find("button.afm-meta-toggle").Click();
        await SetDate(h, "Valid from", new DateTime(2027, 1, 1));
        await SetDate(h, "Valid to", new DateTime(2026, 1, 1));
        h.SubmitButton.Click();

        Assert.Equal("Hide validity for deed.pdf", h.Host.Find("button.afm-meta-toggle").GetAttribute("aria-label"));
        h.Host.Find("button.afm-meta-toggle").Click();

        Assert.Equal("false", h.Host.Find("button.afm-meta-toggle").GetAttribute("aria-expanded"));
        Assert.Empty(h.Host.FindAll(".afm-meta-grid"));
    }

    [Fact]
    public async Task The_detail_fields_go_up_with_the_upload()
    {
        var h = Render(canUpload: true);
        var sent = Stores(h, Guid.NewGuid());
        await h.Pick(Upload("deed.pdf"));

        h.Host.Find("button.afm-meta-toggle").Click();
        await SetDate(h, "Valid from", new DateTime(2026, 1, 1));
        await SetDate(h, "Valid to", new DateTime(2027, 1, 1));
        await SetDate(h, "Issued", new DateTime(2025, 12, 15));
        h.SubmitButton.Click();

        h.Host.WaitForAssertion(() => Assert.Single(sent));
        Assert.Equal(new FileDetails
        {
            FileType = FileType.Deed,
            ValidFrom = new DateTime(2026, 1, 1),
            ValidTo = new DateTime(2027, 1, 1),
            IssuedAt = new DateTime(2025, 12, 15),
        }, sent[0]);
    }

    /// <summary>A date in error opens the fields if they are closed, says so on the field and takes focus; nothing is sent.</summary>
    [Fact]
    public async Task A_wrong_date_is_said_on_its_field_even_when_the_fields_are_closed()
    {
        var h = Render(canUpload: true);
        await h.Pick(Upload("deed.pdf"));
        h.Host.Find("button.afm-meta-toggle").Click();
        await SetDate(h, "Valid from", new DateTime(2027, 1, 1));
        await SetDate(h, "Valid to", new DateTime(2026, 1, 1));
        h.Host.Find("button.afm-meta-toggle").Click();
        Assert.Empty(h.Host.FindComponents<OdsDateField>());

        h.SubmitButton.Click();

        var field = h.Host.FindComponents<OdsDateField>().Single(f => f.Instance.Label == "Valid to").Instance;
        Assert.Equal("“Valid to” can’t be before “Valid from”.", field.Error);
        Assert.Equal("true", h.Host.Find("button.afm-meta-toggle").GetAttribute("aria-expanded"));
        Assert.Equal(field.Id, h.FocusedIds.Last());
        VerifyUploads(h, Times.Never());

        await SetDate(h, "Valid to", new DateTime(2028, 1, 1));
        Assert.Null(h.Host.FindComponents<OdsDateField>().Single(f => f.Instance.Label == "Valid to").Instance.Error);
    }

    /// <summary>The issuer is offered only to whoever can read contacts.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_issuer_field_needs_contacts_read(bool canReadContacts)
    {
        var h = Render(canUpload: true, canReadContacts: canReadContacts);
        await h.Pick(Upload("deed.pdf"));
        h.Host.Find("button.afm-meta-toggle").Click();

        Assert.Equal(canReadContacts ? 1 : 0, h.Host.FindComponents<OdsContactSelect>().Count);
    }

    [Fact]
    public async Task An_upload_that_fails_to_store_is_kept_for_a_retry_and_named()
    {
        var h = Render(canUpload: true);
        h.Files.Setup(f => f.UploadAsync(It.IsAny<ApiUpload>(), It.IsAny<FileUploadArea>(), It.IsAny<string?>(), It.IsAny<FileDetails?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<FileUploadResponse>.Failure(HttpStatusCode.InternalServerError, new ApiProblem { Detail = "boom" }));

        await h.Pick(Upload("deed.pdf"));
        h.SubmitButton.Click();

        // Issue #449: inside the dialog the reason is on its alert line, never a toast.
        h.Host.WaitForAssertion(() => Assert.Contains("Couldn’t upload “deed.pdf”", h.Host.Find("[role=alert]").TextContent, StringComparison.Ordinal));
        Assert.Empty(h.Toasts);
        Assert.Empty(h.Posted);
        Assert.Single(h.Uploads);
        Assert.DoesNotContain(false, h.OpenChanges);
    }

    /// <summary>With the allow-list on, a type the server would refuse never lands in the list.</summary>
    [Fact]
    public async Task An_upload_off_the_allow_list_is_refused_before_it_lands()
    {
        var h = Render(canUpload: true);

        await h.Pick(Upload("listing.html"), Upload("deed.pdf"));

        Assert.Equal(["deed.pdf"], h.Uploads.Select(u => u.Name));
        Assert.Contains(h.Host.FindAll("[role=alert]").Select(e => e.TextContent), t => t.Contains(DocumentContentTypes.Label, StringComparison.Ordinal));
        Assert.Empty(h.Toasts);
    }

    /// <summary>Every rejection of one pick is in the one alert, not just the last (accessibility review, WCAG 3.3.1).</summary>
    [Fact]
    public async Task Every_rejected_file_of_a_pick_is_named_in_one_alert()
    {
        var h = Render(canUpload: true);

        await h.Pick(Upload("listing.html"), Upload("notes.exe"), Upload("deed.pdf"));

        var alert = h.Host.Find("[role=alert]").TextContent;
        Assert.Contains("2 files can’t be added.", alert, StringComparison.Ordinal);
        Assert.Contains("listing.html", alert, StringComparison.Ordinal);
        Assert.Contains("notes.exe", alert, StringComparison.Ordinal);
        Assert.Equal(["deed.pdf"], h.Uploads.Select(u => u.Name));
    }

    /// <summary>A pick with nothing rejected, or a tab change, clears a stale alert (accessibility review, WCAG 3.3.1).</summary>
    [Fact]
    public async Task A_corrected_pick_or_a_tab_change_clears_the_alert()
    {
        var h = Render(canUpload: true, canBrowse: true);

        await h.Pick(Upload("listing.html"));
        Assert.NotEmpty(h.Host.FindAll("[role=alert]"));

        await h.Pick(Upload("deed.pdf"));
        Assert.Empty(h.Host.FindAll("[role=alert]"));

        await h.Pick(Upload("listing.html"));
        var tabs = h.Host.FindComponent<OdsSegmentedControl>();
        await h.Host.InvokeAsync(() => tabs.Instance.ValueChanged.InvokeAsync(AttachDocumentsDialog.LibraryTab));
        Assert.Empty(h.Host.FindAll("[role=alert]"));
    }

    /// <summary>A surface without the allow-list filters by its own extensions instead.</summary>
    [Fact]
    public async Task A_surface_filters_uploads_by_its_own_extensions()
    {
        var h = Render(canUpload: true, restrict: false, extensions: [".pdf", ".jpg", ".jpeg", ".png"]);

        await h.Pick(Upload("receipt.webp"), Upload("receipt.png"));

        Assert.Equal(["receipt.png"], h.Uploads.Select(u => u.Name));
        Assert.Contains(h.Host.FindAll("[role=alert]").Select(e => e.TextContent), t => t.Contains("Allowed: PDF, JPG, PNG", StringComparison.Ordinal));
        Assert.Empty(h.Toasts);
    }

    /// <summary>
    /// The cap is min(global, surface): a surface may tighten the admin's cap and must never loosen it,
    /// or a lowered global cap would not reach it.
    /// </summary>
    [Theory]
    [InlineData(64, 25, 25)]
    [InlineData(10, 25, 10)]
    [InlineData(64, null, 64)]
    public async Task The_upload_cap_is_the_smaller_of_the_global_and_the_surface_cap(int global, int? surface, int effective)
    {
        var limits = new UploadLimitsDto { MaxUploadMegabytes = global, MaxUploadBytes = Megabytes(global) };
        var h = Render(canUpload: true, limits: limits, surfaceMegabytes: surface);

        await h.Pick(Upload("fits.pdf", Megabytes(effective)), Upload("too-big.pdf", Megabytes(effective) + 1));

        Assert.Equal(["fits.pdf"], h.Uploads.Select(u => u.Name));
        Assert.Contains(h.Host.FindAll("[role=alert]").Select(e => e.TextContent), t => t.Contains($"exceeds the {effective} MB limit", StringComparison.Ordinal));
        Assert.Empty(h.Toasts);
        Assert.Contains($"up to {effective} MB each", h.Host.FindComponent<OdsFileUpload>().Instance.Hint, StringComparison.Ordinal);
    }

    /// <summary>A failed read of the linked ids leaves the rows enabled rather than breaking the dialog.</summary>
    [Fact]
    public void A_failed_linked_ids_read_leaves_the_rows_enabled()
    {
        var h = Render(loadAttached: () => throw new HttpRequestException("down"));

        Assert.Equal(AttachDocumentsDialog.LibraryState.Available, h.Dialog.Instance.StateOf(Linked));
    }

    /// <summary>The library's "Try again" reads Files again and shows the rows once it succeeds.</summary>
    [Fact]
    public async Task Try_again_rereads_a_library_that_failed_to_load()
    {
        var fail = true;
        var h = Render(libraryFails: false, canBrowse: true, attached: null);
        h.Files.Setup(f => f.ListAllAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => fail
                ? ApiResult<List<FileListItem>>.Failure(HttpStatusCode.InternalServerError, new ApiProblem { Detail = "boom" })
                : ApiResult<List<FileListItem>>.Success([.. Library], HttpStatusCode.OK));
        await h.Host.InvokeAsync(() => h.Dialog.Instance.LoadLibraryAsync());
        Assert.Contains("Couldn’t load your files.", h.Markup, StringComparison.Ordinal);

        fail = false;
        h.Host.FindAll("button").Single(b => b.TextContent.Contains("Try again", StringComparison.Ordinal)).Click();

        h.Host.WaitForAssertion(() => Assert.Equal(Library.Count, h.Host.FindAll(".prop-lib-row").Count));
    }

    /// <summary>A partly failed library batch keeps only the picks that did not link, and stays open.</summary>
    [Fact]
    public void A_partly_failed_library_batch_keeps_only_the_failed_picks()
    {
        var h = Render(attachWhen: item => item.FileId != Vognkort.Id);

        h.Pick(Deed);
        h.Pick(Vognkort);
        h.SubmitButton.Click();

        h.Host.WaitForAssertion(() => Assert.Equal(1, h.AttachedRaised()));
        Assert.DoesNotContain(false, h.OpenChanges);
        Assert.Equal("false", h.Row(Deed).QuerySelector("button.prop-lib-main")!.GetAttribute("aria-pressed"));
        Assert.Equal("true", h.Row(Vognkort).QuerySelector("button.prop-lib-main")!.GetAttribute("aria-pressed"));
    }

    private static async Task SetDate(Harness h, string label, DateTime value)
    {
        var field = h.Host.FindComponents<OdsDateField>().Single(f => f.Instance.Label == label);
        await h.Host.InvokeAsync(() => field.Instance.ValueChanged.InvokeAsync(value));
    }

    /// <summary>The dialog beside its providers, in one render tree so the teleported body is the host's markup.</summary>
    public sealed class DialogHost : ComponentBase
    {
        [Parameter] public IReadOnlyList<Guid> AttachedIds { get; set; } = [];
        [Parameter] public bool Restrict { get; set; }
        [Parameter] public Func<Task<IReadOnlyCollection<Guid>>>? LoadAttached { get; set; }
        [Parameter] public int? SurfaceMaxMegabytes { get; set; }
        [Parameter] public IReadOnlyList<string>? UploadExtensions { get; set; }
        [Parameter] public Func<AttachDocumentItem, Task<bool>> Attach { get; set; } = default!;
        [Parameter] public Action<bool>? OnOpenChanged { get; set; }
        [Parameter] public Action? OnAttached { get; set; }

        private bool _open = true;

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenComponent<MudDialogProvider>(0);
            builder.CloseComponent();
            builder.OpenComponent<MudPopoverProvider>(1);
            builder.CloseComponent();
            builder.OpenComponent<AttachDocumentsDialog>(2);
            builder.AddComponentParameter(3, nameof(AttachDocumentsDialog.Subtitle), "Keep the deed with Storgata 14.");
            builder.AddComponentParameter(5, nameof(AttachDocumentsDialog.GuessKind), (Func<string, string>)PropertyFileTypeGuess.GuessKey);
            builder.AddComponentParameter(7, nameof(AttachDocumentsDialog.RestrictToDocumentTypes), Restrict);
            builder.AddComponentParameter(8, nameof(AttachDocumentsDialog.AttachedIds), AttachedIds);
            builder.AddComponentParameter(9, nameof(AttachDocumentsDialog.LoadAttachedIds), LoadAttached);
            builder.AddComponentParameter(10, nameof(AttachDocumentsDialog.Attach), Attach);
            builder.AddComponentParameter(11, nameof(AttachDocumentsDialog.Open), _open);
            builder.AddComponentParameter(12, nameof(AttachDocumentsDialog.OpenChanged),
                EventCallback.Factory.Create<bool>(this, open =>
                {
                    _open = open;
                    OnOpenChanged?.Invoke(open);
                }));
            builder.AddComponentParameter(13, nameof(AttachDocumentsDialog.OnAttached),
                EventCallback.Factory.Create<IReadOnlyList<AttachDocumentItem>>(this, _ => OnAttached?.Invoke()));
            builder.AddComponentParameter(14, nameof(AttachDocumentsDialog.SurfaceMaxMegabytes), SurfaceMaxMegabytes);
            builder.AddComponentParameter(15, nameof(AttachDocumentsDialog.UploadExtensions), UploadExtensions);
            builder.AddComponentParameter(16, nameof(AttachDocumentsDialog.Area), Odyssey.Dtos.FileUploadArea.Finance);
            builder.CloseComponent();
        }
    }
}
