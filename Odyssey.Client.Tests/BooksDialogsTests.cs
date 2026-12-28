using System.Net;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using MudBlazor;
using MudBlazor.Services;
using Odyssey.ApiClient;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Components;
using Odyssey.Client.Pages.Finance;
using Odyssey.Client.Pages.Library;
using Odyssey.Client.Services;
using Odyssey.Dtos;
using Odyssey.Dtos.Books;
using Odyssey.Dtos.Finance;
using Odyssey.Dtos.Journal;
using Xunit;
using Odyssey.Client.Pages.Contacts;

namespace Odyssey.Client.Tests;

/// <summary>
/// The book dialog's request (issue #571; design system · AddBookModal.jsx): contributors, images and files are never
/// edited there — empty on POST, null on PUT — and tags follow the claim snapshot. A stale version shows the conflict
/// alert, never an overwrite. And the contact-delete dialog's books state: no detach, Close only.
/// </summary>
public class BooksDialogsTests
{
    private static readonly Guid AuthorId = Guid.NewGuid();

    private static ExistingContact Contact(Guid id, string name) => new()
    {
        ContactId = id,
        Type = ContactType.Person,
        ResolvedDisplayName = name,
        NormalizedName = name.ToUpperInvariant(),
        ExternalUid = id.ToString(),
    };

    private static ExistingBook Existing() => new()
    {
        BookId = Guid.NewGuid(),
        Version = 4,
        Title = "Dune",
        Format = BookFormat.Hardcover,
        Status = BookStatus.LentOut,
        MainAuthor = new BookContactReference { ContactId = AuthorId, Name = "Frank Herbert", Type = ContactType.Person },
        TagIds = [Guid.NewGuid()],
    };

    private static (IRenderedComponent<BookDialogHost> Cut, Mock<IBooksApiClient> Books) Render(
        ExistingBook? book, bool canReadTags, ApiResult<ExistingBook>? updateResult = null)
    {
        var (cut, books, _) = RenderWithTags(book, canReadTags, canCreateTags: false, tags: [], updateResult);
        return (cut, books);
    }

    private static (IRenderedComponent<BookDialogHost> Cut, Mock<IBooksApiClient> Books, Mock<ITagsApiClient<ExistingBookTag>> Tags)
        RenderWithTags(ExistingBook? book, bool canReadTags, bool canCreateTags, IReadOnlyList<ExistingBookTag> tags,
            ApiResult<ExistingBook>? updateResult = null, ApiResult? createTagResult = null, Task? createTagGate = null)
    {
        var (cut, books, bookTags, _) = RenderDialog(book, canReadTags, canCreateTags, tags, updateResult, createTagResult, createTagGate);
        return (cut, books, bookTags);
    }

    private static (IRenderedComponent<BookDialogHost> Cut, Mock<IBooksApiClient> Books, Mock<ITagsApiClient<ExistingBookTag>> Tags, BunitContext Ctx)
        RenderDialog(ExistingBook? book, bool canReadTags, bool canCreateTags = false, IReadOnlyList<ExistingBookTag>? tags = null,
            ApiResult<ExistingBook>? updateResult = null, ApiResult? createTagResult = null, Task? createTagGate = null)
    {
        tags ??= [];
        var bookTags = new Mock<ITagsApiClient<ExistingBookTag>>();
        // With a gate the POST answers only once the test opens it, as an HTTP call does: the option is added
        // first and a failure then rolls it back.
        bookTags.Setup(t => t.CreateAsync(It.IsAny<TagWrite>(), It.IsAny<CancellationToken>()))
            .Returns(async (TagWrite _, CancellationToken _) =>
            {
                if (createTagGate is not null)
                {
                    await createTagGate;
                }

                return createTagResult ?? ApiResult.Success(HttpStatusCode.Created, new Uri($"http://localhost/api/book-tags/{CreatedTagId}"));
            });
        var ctx = new BunitContext();
        ctx.UseInteractivity(false);
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();
        var books = new Mock<IBooksApiClient>();
        books.Setup(b => b.CreateAsync(It.IsAny<NewBook>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((NewBook body, CancellationToken _) => ApiResult<ExistingBook>.Success(new ExistingBook
            {
                BookId = Guid.NewGuid(),
                Title = body.Title,
                MainAuthor = new BookContactReference { ContactId = body.MainAuthorContactId!.Value },
            }, HttpStatusCode.Created));
        books.Setup(b => b.UpdateAsync(It.IsAny<Guid>(), It.IsAny<UpdateBook>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(updateResult ?? ApiResult<ExistingBook>.Success(book ?? Existing(), HttpStatusCode.OK));
        ctx.Services.AddSingleton(books.Object);
        ctx.Services.AddSingleton(Mock.Of<IReferenceDataCache>());
        ctx.Services.AddSingleton(Mock.Of<INewsCatalogueCache>());
        ctx.Services.AddSingleton(bookTags.Object);
        ctx.Services.AddTransient(typeof(ITagQuickCreate<>), typeof(TagQuickCreate<>));
        ctx.Services.AddSingleton<Microsoft.AspNetCore.Components.Authorization.AuthenticationStateProvider>(new SignedInWith([]));

        var cut = ctx.Render<BookDialogHost>(p => p.Add(h => h.Book, book).Add(h => h.Tags, tags));
        var dialog = cut.FindComponent<BookDialog>();
        cut.InvokeAsync(() => dialog.Instance.UseContext(canReadTags, [Contact(AuthorId, "Frank Herbert")], canCreateTags));
        return (cut, books, bookTags, ctx);
    }

    private static readonly Guid CreatedTagId = Guid.NewGuid();

    private static void OpenTags(IRenderedComponent<BookDialogHost> cut, string search)
    {
        cut.WaitForAssertion(() => Assert.Single(cut.FindComponents<OdsTagMultiSelect>()));
        cut.FindComponent<OdsTagMultiSelect>().Find("button.odc-tagms-trigger").Click();
        cut.WaitForElement(".odc-tagms-search input").Input(search);
    }

    [Fact]
    public void A_tag_created_inline_is_posted_and_the_book_saves_with_its_real_id()
    {
        var book = Existing();
        book.TagIds = [];
        var (cut, books, tags) = RenderWithTags(book, canReadTags: true, canCreateTags: true, tags: []);

        OpenTags(cut, "  Signed copy ");
        var create = cut.Find("button.odc-tagms-create");
        Assert.Contains("Book tag", create.TextContent, StringComparison.Ordinal);
        create.Click();
        cut.WaitForAssertion(() => Assert.Contains("Signed copy", cut.FindComponent<OdsTagMultiSelect>().Markup, StringComparison.Ordinal));

        Submit(cut, "Save");

        cut.WaitForAssertion(() => books.Verify(b => b.UpdateAsync(book.BookId,
            It.Is<UpdateBook>(u => u.TagIds!.Count == 1 && u.TagIds[0] == CreatedTagId), It.IsAny<CancellationToken>()), Times.Once));
        tags.Verify(t => t.CreateAsync(It.Is<TagWrite>(w => w.Name == "Signed copy"), It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>
    /// Issue #613, through the real creator: the save's close reports the minted tag once, so the page's
    /// <c>NeedsTagReload</c> test sees it (and, having re-read on the save, fetches nothing more).
    /// </summary>
    [Fact]
    public void A_save_reports_the_tag_created_inline_once()
    {
        var book = Existing();
        book.TagIds = [];
        var (cut, _, _) = RenderWithTags(book, canReadTags: true, canCreateTags: true, tags: []);

        OpenTags(cut, "Signed copy");
        cut.Find("button.odc-tagms-create").Click();
        cut.WaitForAssertion(() => Assert.Contains("Signed copy", cut.FindComponent<OdsTagMultiSelect>().Markup, StringComparison.Ordinal));
        Submit(cut, "Save");

        cut.WaitForAssertion(() => Assert.Equal([CreatedTagId], Assert.Single(cut.Instance.TagReports)));
    }

    [Fact]
    public void A_cancel_after_an_inline_create_reports_the_tag_the_server_kept()
    {
        var book = Existing();
        book.TagIds = [];
        var (cut, books, _) = RenderWithTags(book, canReadTags: true, canCreateTags: true, tags: []);

        OpenTags(cut, "Signed copy");
        cut.Find("button.odc-tagms-create").Click();
        cut.WaitForAssertion(() => Assert.Contains("Signed copy", cut.FindComponent<OdsTagMultiSelect>().Markup, StringComparison.Ordinal));
        // The tag changed the draft, so Cancel asks first; Discard closes.
        cut.FindAll("button").First(b => b.TextContent.Trim() == "Cancel").Click();
        cut.WaitForAssertion(() => Assert.Contains(cut.FindAll("button"), b => b.TextContent.Trim().EndsWith("Discard changes", StringComparison.Ordinal)));
        Submit(cut, "Discard changes");

        cut.WaitForAssertion(() => Assert.Equal([CreatedTagId], Assert.Single(cut.Instance.TagReports)));
        books.Verify(b => b.UpdateAsync(It.IsAny<Guid>(), It.IsAny<UpdateBook>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public void A_failed_inline_create_drops_the_chip_and_the_save_sends_no_phantom_id()
    {
        var book = Existing();
        book.TagIds = [];
        var refused = ApiResult.Failure(HttpStatusCode.BadRequest, new ApiProblem { Status = 400, Detail = "no" });
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var (cut, books, _) = RenderWithTags(book, canReadTags: true, canCreateTags: true, tags: [], createTagResult: refused, createTagGate: gate.Task);

        OpenTags(cut, "Signed copy");
        cut.Find("button.odc-tagms-create").Click();
        // The picker selects the option while the POST is in flight; the failure then takes it out.
        cut.WaitForAssertion(() => Assert.Single(cut.FindComponent<OdsTagMultiSelect>().Instance.Value));
        gate.SetResult();
        cut.WaitForAssertion(() => Assert.Empty(cut.FindComponent<OdsTagMultiSelect>().Instance.Value));
        Assert.DoesNotContain("Signed copy", cut.FindComponent<OdsTagMultiSelect>().Find(".odc-tagms-chips").TextContent, StringComparison.Ordinal);

        Submit(cut, "Save");

        cut.WaitForAssertion(() => books.Verify(b => b.UpdateAsync(book.BookId,
            It.Is<UpdateBook>(u => u.TagIds!.Count == 0), It.IsAny<CancellationToken>()), Times.Once));
    }

    [Fact]
    public void After_a_failed_save_a_tag_created_inline_still_reads_by_name_and_can_be_removed()
    {
        var book = Existing();
        book.TagIds = [];
        var refused = ApiResult<ExistingBook>.Failure(HttpStatusCode.BadRequest, new ApiProblem { Status = 400, Detail = "no" });
        var (cut, _, _) = RenderWithTags(book, canReadTags: true, canCreateTags: true, tags: [], updateResult: refused);

        OpenTags(cut, "Signed copy");
        cut.Find("button.odc-tagms-create").Click();
        Submit(cut, "Save");

        // The selection now carries the real id: the picker still offers it under its name, not "Unavailable tag",
        // and the chip keeps its remove control.
        cut.WaitForAssertion(() =>
        {
            var picker = cut.FindComponent<OdsTagMultiSelect>();
            Assert.Equal([CreatedTagId.ToString()], picker.Instance.Value);
            Assert.Contains("Signed copy", picker.Find(".odc-tagms-chips").TextContent, StringComparison.Ordinal);
            Assert.DoesNotContain("Unavailable tag", picker.Markup, StringComparison.Ordinal);
            Assert.Single(picker.FindAll("button.odc-tagms-x"));
        });
    }

    [Fact]
    public void The_create_claim_without_the_read_claim_shows_no_tags_field_and_no_create()
    {
        var (cut, _, _) = RenderWithTags(Existing(), canReadTags: false, canCreateTags: true, tags: []);

        Assert.Empty(cut.FindComponents<OdsTagMultiSelect>());
        Assert.False(cut.FindComponent<BookDialog>().Instance.OffersTagCreate);
    }

    [Fact]
    public void Without_the_create_claim_the_tags_field_only_picks()
    {
        var (cut, _, _) = RenderWithTags(Existing(), canReadTags: true, canCreateTags: false, tags: []);

        OpenTags(cut, "Signed copy");

        Assert.Empty(cut.FindAll("button.odc-tagms-create"));
    }

    [Fact]
    public void A_name_held_by_an_archived_book_tag_is_refused_at_the_field()
    {
        var archived = new ExistingBookTag { BookTagId = Guid.NewGuid(), Name = "In the attic", Archived = DateTime.UtcNow };
        var (cut, _, tags) = RenderWithTags(Existing(), canReadTags: true, canCreateTags: true, tags: [archived]);

        OpenTags(cut, "in the attic");

        Assert.Empty(cut.FindAll("button.odc-tagms-create"));
        Assert.Contains("“In the attic” is an archived tag. Restore it on the Book tags page to use it.",
            cut.Find(".odc-tagms-blocked").TextContent, StringComparison.Ordinal);
        tags.Verify(t => t.CreateAsync(It.IsAny<TagWrite>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    private static Task SetField(IRenderedComponent<BookDialogHost> cut, string label, string value)
    {
        var field = cut.FindComponents<OdsField>().Single(f => f.Instance.Label == label);
        return cut.InvokeAsync(() => field.Instance.ValueChanged.InvokeAsync(value));
    }

    private static void Submit(IRenderedComponent<BookDialogHost> cut, string label) =>
        cut.FindAll("button").Single(b => b.TextContent.Trim().EndsWith(label, StringComparison.Ordinal)).Click();

    [Fact]
    public async Task A_new_book_posts_empty_link_arrays_and_defaults_to_paperback_owned()
    {
        var (cut, books) = Render(null, canReadTags: false);
        await SetField(cut, "Title", "  The Dispossessed ");
        await SetField(cut, "Year", "−44");
        var author = cut.FindComponent<OdsContactSelect>();
        await cut.InvokeAsync(() => author.Instance.ValueChanged.InvokeAsync(AuthorId.ToString()));

        Submit(cut, "Create book");

        cut.WaitForAssertion(() => books.Verify(b => b.CreateAsync(It.Is<NewBook>(n =>
            n.Title == "The Dispossessed" && n.Year == -44
            && n.Format == BookFormat.Paperback && n.Status == BookStatus.Owned
            && n.MainAuthorContactId == AuthorId
            && n.Contributors!.Count == 0 && n.PhotoIds!.Count == 0 && n.AttachmentFileIds!.Count == 0
            && n.CoverPhotoId == null && n.TagIds!.Count == 0), It.IsAny<CancellationToken>()), Times.Once));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_edit_leaves_every_link_array_unchanged_and_tags_follow_the_claim(bool canReadTags)
    {
        var book = Existing();
        var (cut, books) = Render(book, canReadTags);
        await SetField(cut, "Title", "Dune Messiah");

        Submit(cut, "Save");

        cut.WaitForAssertion(() => books.Verify(b => b.UpdateAsync(book.BookId, It.Is<UpdateBook>(u =>
            u.Version == 4 && u.Title == "Dune Messiah" && u.Format == BookFormat.Hardcover && u.Status == BookStatus.LentOut
            && u.Contributors == null && u.PhotoIds == null && u.CoverPhotoId == null && u.AttachmentFileIds == null
            && (canReadTags ? u.TagIds!.SequenceEqual(book.TagIds) : u.TagIds == null)), It.IsAny<CancellationToken>()), Times.Once));
    }

    [Fact]
    public async Task A_bad_year_or_isbn_is_an_inline_error_and_nothing_is_sent()
    {
        var (cut, books) = Render(Existing(), canReadTags: true);
        await SetField(cut, "Year", "0");
        await SetField(cut, "ISBN", "978-0-441-17271-8");

        Submit(cut, "Save");

        Assert.Contains("There is no year 0", cut.Markup, StringComparison.Ordinal);
        Assert.Contains("That ISBN-13’s check digit doesn’t match. Check for a typo.", cut.Markup, StringComparison.Ordinal);
        books.Verify(b => b.UpdateAsync(It.IsAny<Guid>(), It.IsAny<UpdateBook>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task A_stale_version_shows_the_conflict_alert_with_reload_and_keeps_the_draft()
    {
        var conflict = ApiResult<ExistingBook>.Failure(HttpStatusCode.Conflict,
            new ApiProblem { Status = 409, Code = BookRecord.VersionConflictCode, Title = "Conflict" });
        var (cut, _) = Render(Existing(), canReadTags: true, conflict);
        await SetField(cut, "Title", "My draft title");

        Submit(cut, "Save");

        cut.WaitForAssertion(() => Assert.Contains("Someone else changed this book while you were editing", cut.Markup, StringComparison.Ordinal));
        Assert.Contains(cut.FindAll("button"), b => b.TextContent.Trim().EndsWith("Reload", StringComparison.Ordinal));
        Assert.Equal("My draft title", cut.FindComponents<OdsField>().Single(f => f.Instance.Label == "Title").Instance.Value);
    }

    [Fact]
    public async Task A_stale_version_keeps_save_available_and_offers_reload_as_the_alerts_fix_link()
    {
        var conflict = ApiResult<ExistingBook>.Failure(HttpStatusCode.Conflict,
            new ApiProblem { Status = 409, Code = BookRecord.VersionConflictCode, Title = "Conflict" });
        var (cut, books) = Render(Existing(), canReadTags: true, conflict);

        Submit(cut, "Save");

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll($"button.alert-fix#{BookDialog.ReloadId}")));
        Assert.Equal("Reload", cut.Find($"#{BookDialog.ReloadId}").TextContent.Trim());
        var save = cut.FindAll("button").Single(b => b.TextContent.Trim().EndsWith("Save", StringComparison.Ordinal));
        Assert.False(save.HasAttribute("disabled"));

        Submit(cut, "Save");
        cut.WaitForAssertion(() => books.Verify(b => b.UpdateAsync(It.IsAny<Guid>(), It.IsAny<UpdateBook>(), It.IsAny<CancellationToken>()), Times.Exactly(2)));
    }

    [Fact]
    public void A_failed_save_lists_each_problem_in_the_footer_error_summary_in_form_order()
    {
        var (cut, books) = Render(null, canReadTags: false);
        Assert.Empty(cut.FindComponents<OdsErrorSummary>());

        Submit(cut, "Create book");

        var summary = cut.WaitForElement(".odc-errsum");
        Assert.Equal("2 problems, review", summary.GetAttribute("aria-label"));
        var problems = cut.FindComponent<OdsErrorSummary>().Instance.Problems!;
        Assert.Equal(["Give the book a title.", "Pick the main author."], problems.Select(p => p.Label));
        Assert.Equal(["bk-f-title", "bk-f-mainAuthorContactId"], problems.Select(p => p.TargetId));
        Assert.NotEmpty(cut.FindAll("#bk-f-title"));
        books.Verify(b => b.CreateAsync(It.IsAny<NewBook>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // ── The tag counter and cap, the announcements and the focus moves ───────────────────────

    private static ExistingBook WithTags(int count) => Existing() with { TagIds = [.. Enumerable.Range(0, count).Select(_ => Guid.NewGuid())] };

    private static readonly int TagsHelpThreshold = (int)Math.Ceiling(BookLimits.MaxTags * 0.8);

    [Fact]
    public void The_tags_counter_shows_from_80_percent_of_the_cap()
    {
        var (below, _) = Render(WithTags(TagsHelpThreshold - 1), canReadTags: true);
        Assert.Null(below.FindComponent<BookDialog>().Instance.TagsHelp);

        var (at, _) = Render(WithTags(TagsHelpThreshold), canReadTags: true);
        Assert.Equal($"{TagsHelpThreshold} of 20 tags", at.FindComponent<BookDialog>().Instance.TagsHelp);
        Assert.Contains(at.FindAll(".odc-field-help"), m => m.TextContent == $"{TagsHelpThreshold} of 20 tags");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_fields_follow_one_another_with_no_section_dividers(bool editing)
    {
        var (cut, _) = Render(editing ? Existing() : null, canReadTags: true);

        Assert.Empty(cut.FindComponents<OdsSectionDivider>());
        Assert.Single(cut.FindComponents<OdsContactSelect>());
        Assert.Single(cut.FindComponents<OdsTagMultiSelect>());
    }

    [Fact]
    public void Over_the_tag_cap_the_save_says_how_many_to_remove_and_sends_nothing()
    {
        var (cut, books) = Render(WithTags(BookLimits.MaxTags + 1), canReadTags: true);

        Submit(cut, "Save");

        cut.WaitForAssertion(() => Assert.Contains(cut.FindComponent<OdsErrorSummary>().Instance.Problems!,
            p => p.Label == "A book can have 20 tags. Remove 1." && p.TargetId == "bk-f-tagIds"));
        books.Verify(b => b.UpdateAsync(It.IsAny<Guid>(), It.IsAny<UpdateBook>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    private static void AssertAnnounced(IRenderedComponent<BookDialogHost> cut, string message) =>
        cut.WaitForAssertion(() => Assert.Contains(cut.FindComponents<OdsLiveAnnouncer>(), a => a.Markup.Contains(message, StringComparison.Ordinal)));

    private static string? LastFocusFirstIn(BunitContext ctx) =>
        ctx.JSInterop.Invocations["odsFocusFirstIn"].LastOrDefault().Arguments?[0] as string;

    [Fact]
    public void A_failed_save_announces_how_many_problems_and_an_entry_focuses_its_field()
    {
        var (cut, _, _, ctx) = RenderDialog(null, canReadTags: false);

        Submit(cut, "Create book");

        AssertAnnounced(cut, "2 problems to fix before saving.");
        cut.Find("button.odc-errsum").Click();
        cut.WaitForElements("button.odc-errsum-item", 2)[1].Click();
        cut.WaitForAssertion(() => Assert.Equal("bk-f-mainAuthorContactId", LastFocusFirstIn(ctx)));
    }

    private static readonly ApiResult<ExistingBook> Conflict = ApiResult<ExistingBook>.Failure(HttpStatusCode.Conflict,
        new ApiProblem { Status = 409, Code = BookRecord.VersionConflictCode, Title = "Conflict" });

    [Fact]
    public void After_a_conflict_focus_goes_to_reload_and_after_reload_to_the_title_with_an_announcement()
    {
        var book = Existing();
        var (cut, books, _, ctx) = RenderDialog(book, canReadTags: true, updateResult: Conflict);
        books.Setup(b => b.GetAsync(book.BookId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<ExistingBook>.Success(book with { Version = 5, Title = "Dune (revised)" }, HttpStatusCode.OK));

        Submit(cut, "Save");
        cut.WaitForAssertion(() => Assert.Equal(BookDialog.ReloadId, LastFocusFirstIn(ctx)));
        Assert.Equal("bk-dlg-reload", BookDialog.ReloadId);

        cut.Find($"#{BookDialog.ReloadId}").Click();
        // The confirm's own Reload (its submit), not the alert's fix link.
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("button"), IsConfirmReload));
        cut.FindAll("button").Single(IsConfirmReload).Click();

        AssertAnnounced(cut, "Loaded the latest version.");
        cut.WaitForAssertion(() => Assert.Equal("bk-f-title", LastFocusFirstIn(ctx)));
        Assert.Equal("Dune (revised)", cut.FindComponents<OdsField>().Single(f => f.Instance.Label == "Title").Instance.Value);

        static bool IsConfirmReload(AngleSharp.Dom.IElement b) =>
            b.Id != BookDialog.ReloadId && b.TextContent.Trim().EndsWith("Reload", StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_year_and_isbn_help_keep_their_rule_and_append_the_preview()
    {
        var (cut, _) = Render(null, canReadTags: false);
        OdsField Field(string label) => cut.FindComponents<OdsField>().Single(f => f.Instance.Label == label).Instance;

        Assert.Equal("Use a minus sign for BC — −44 is 44 BC.", Field("Year").Help);
        Assert.Equal("ISBN-10 or ISBN-13; hyphens and spaces are fine.", Field("ISBN").Help);
        Assert.Null(Field("ISBN").Placeholder);

        await SetField(cut, "Year", "−44");
        await SetField(cut, "ISBN", "978-0-441-17271-9");

        Assert.Equal("Use a minus sign for BC — −44 is 44 BC. Shown as 44 BC.", Field("Year").Help);
        Assert.Equal("ISBN-10 or ISBN-13; hyphens and spaces are fine. Saved as 9780441172719.", Field("ISBN").Help);
    }

    // ── The record's link removals act at once (design system · Books.jsx BookDetail) ─────────

    private static readonly Guid ContributorContactId = Guid.NewGuid();

    private static ExistingBook LinkedBook(Guid photoId, Guid fileId) => new()
    {
        BookId = Guid.NewGuid(),
        Version = 3,
        Title = "Dune",
        Format = BookFormat.Paperback,
        Status = BookStatus.Owned,
        MainAuthor = new BookContactReference { ContactId = AuthorId, Name = "Frank Herbert", Type = ContactType.Person },
        Contributors =
        [
            new ExistingBookContributor
            {
                BookContributorId = Guid.NewGuid(),
                Position = 0,
                Role = "Translator",
                Contact = new BookContactReference { ContactId = ContributorContactId, Name = "Ursula Le Guin", Type = ContactType.Person },
            },
        ],
        Images = [new BookImageDto { BookImageId = Guid.NewGuid(), PhotoId = photoId, Title = "Front", IsCover = true, ThumbnailsReady = true }],
        CoverPhotoId = photoId,
        Attachments =
        [
            new BookAttachmentDto { BookAttachmentId = Guid.NewGuid(), FileId = fileId, FileName = "dune.epub", ContentType = "application/epub+zip", SizeBytes = 10 },
        ],
        TagIds = [],
    };

    private static Task<(IRenderedComponent<BookRecord> Cut, Mock<IBooksApiClient> Books, ExistingBook Book)> RenderRecord(
        BunitContext ctx, Guid photoId, Guid fileId) => RenderRecord(ctx, LinkedBook(photoId, fileId));

    private static async Task<(IRenderedComponent<BookRecord> Cut, Mock<IBooksApiClient> Books, ExistingBook Book)> RenderRecord(
        BunitContext ctx, ExistingBook book, Func<UpdateBook, ExistingBook>? saved = null)
    {
        // The record's own fetch stays off: UseBook hands it the book below.
        ctx.UseInteractivity(false);
        var books = new Mock<IBooksApiClient>();
        books.Setup(b => b.UpdateAsync(It.IsAny<Guid>(), It.IsAny<UpdateBook>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid _, UpdateBook u, CancellationToken _) => ApiResult<ExistingBook>.Success(saved?.Invoke(u) ?? book, HttpStatusCode.OK));
        ctx.Services.AddSingleton(books.Object);
        ctx.Render<MudDialogProvider>();
        ctx.Render<MudPopoverProvider>();
        var cut = ctx.Render<BookRecord>(p => p
            .Add(r => r.BookId, book.BookId)
            .Add(r => r.CanUpdate, true)
            .Add(r => r.CanReadContacts, true)
            .Add(r => r.CanReadPhotos, true)
            .Add(r => r.CanReadFiles, true));
        await cut.InvokeAsync(() => cut.Instance.UseBook(book));
        cut.Render();
        return (cut, books, book);
    }

    [Fact]
    public async Task Remove_contributor_saves_at_once_with_no_confirm_and_names_the_contributor()
    {
        await using var ctx = PageTestContext.Create();
        var (cut, books, book) = await RenderRecord(ctx, Guid.NewGuid(), Guid.NewGuid());

        var menu = cut.FindComponents<BookPersonTile>().Select(t => t.Instance.Menu).Single(m => m is not null)!;
        var remove = menu.Single(i => i.Label == "Remove contributor");
        Assert.Equal("Remove contributor Ursula Le Guin", remove.AriaLabel);

        await cut.InvokeAsync(() => remove.OnClick.InvokeAsync());

        books.Verify(b => b.UpdateAsync(book.BookId, It.Is<UpdateBook>(u =>
            u.Version == 3 && u.Contributors!.Count == 0 && u.PhotoIds == null && u.AttachmentFileIds == null), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Detaching_an_image_or_a_file_saves_at_once_with_no_confirm()
    {
        await using var ctx = PageTestContext.Create();
        var photoId = Guid.NewGuid();
        var fileId = Guid.NewGuid();
        var (cut, books, book) = await RenderRecord(ctx, photoId, fileId);

        await cut.InvokeAsync(() => cut.FindComponent<BookImageGrid>().Instance.OnDetach.InvokeAsync(photoId));
        books.Verify(b => b.UpdateAsync(book.BookId, It.Is<UpdateBook>(u =>
            u.PhotoIds != null && u.PhotoIds.Count == 0 && u.CoverPhotoId == null && u.Contributors == null), It.IsAny<CancellationToken>()), Times.Once);

        var files = cut.FindComponent<OdsFilesTable>().Instance;
        await cut.InvokeAsync(() => files.OnDelete.InvokeAsync(files.Files.Single()));
        books.Verify(b => b.UpdateAsync(book.BookId, It.Is<UpdateBook>(u =>
            u.AttachmentFileIds != null && u.AttachmentFileIds.Count == 0 && u.PhotoIds == null), It.IsAny<CancellationToken>()), Times.Once);
    }

    // ── Focus after an immediate removal (WCAG 2.4.3): the row and its ⋯ trigger are gone with the PUT ──

    private static ExistingBook WithContributors(params string[] names)
    {
        var book = LinkedBook(Guid.NewGuid(), Guid.NewGuid());
        book.Contributors = [.. names.Select((n, i) => new ExistingBookContributor
        {
            BookContributorId = Guid.NewGuid(),
            Position = i,
            Role = "Translator",
            Contact = new BookContactReference { ContactId = Guid.NewGuid(), Name = n, Type = ContactType.Person },
        })];
        return book;
    }

    // The saved book answers with exactly the contributors the PUT kept, as the server does.
    private static ExistingBook Kept(ExistingBook book, UpdateBook u) => book with
    {
        Contributors = [.. book.Contributors.Where(c => u.Contributors!.Any(r => r.ContactId == c.Contact.ContactId))
            .Select((c, i) => c with { Position = i })],
    };

    private static IReadOnlyList<string?> FocusChain(BunitJSModuleInterop module) =>
        [.. module.Invocations["focusFirst"].Last().Arguments.Select(a => a as string)];

    private static Task RemoveContributor(IRenderedComponent<BookRecord> cut, string name)
    {
        var item = cut.FindComponents<BookPersonTile>().Select(t => t.Instance.Menu).Where(m => m is not null)
            .Select(m => m!.Single(i => i.Label == "Remove contributor")).Single(i => i.AriaLabel == $"Remove contributor {name}");
        return cut.InvokeAsync(() => item.OnClick.InvokeAsync());
    }

    [Theory]
    [InlineData(0, "Ann")]
    [InlineData(1, "Bea")]
    [InlineData(2, "Cy")]
    public async Task Removing_a_contributor_focuses_the_next_rows_menu_else_the_previous_rows(int index, string removed)
    {
        await using var ctx = PageTestContext.Create();
        var module = ctx.JSInterop.SetupModule(BookRecord.FocusReturnModule);
        var book = WithContributors("Ann", "Bea", "Cy");
        var (cut, _, _) = await RenderRecord(ctx, book, u => Kept(book, u));
        var record = cut.Instance;

        await RemoveContributor(cut, removed);

        // Positional ids: the row after the removed one has taken its index; the last row has no next.
        cut.WaitForAssertion(() => Assert.Single(module.Invocations["focusFirst"]));
        Assert.Equal(
            [
                index < 2 ? BookRecord.MenuSelector(record.ContributorMenuId(index)) : null,
                index > 0 ? BookRecord.MenuSelector(record.ContributorMenuId(index - 1)) : null,
                $"#{record.PeopleHeadingId}",
            ],
            FocusChain(module));
        // The ids the chain names are the ones the remaining tiles render.
        Assert.NotEmpty(cut.FindAll(BookRecord.MenuSelector(record.ContributorMenuId(0))));
        Assert.NotEmpty(cut.FindAll(BookRecord.MenuSelector(record.ContributorMenuId(1))));
        Assert.Empty(cut.FindAll($"#{record.ContributorMenuId(2)}"));
    }

    [Fact]
    public async Task Removing_the_last_contributor_focuses_the_people_heading()
    {
        await using var ctx = PageTestContext.Create();
        var module = ctx.JSInterop.SetupModule(BookRecord.FocusReturnModule);
        var book = WithContributors("Ann");
        var (cut, _, _) = await RenderRecord(ctx, book, u => Kept(book, u));

        await RemoveContributor(cut, "Ann");

        cut.WaitForAssertion(() => Assert.Single(module.Invocations["focusFirst"]));
        Assert.Equal([null, null, $"#{cut.Instance.PeopleHeadingId}"], FocusChain(module));
        var heading = cut.Find($"#{cut.Instance.PeopleHeadingId}");
        Assert.Equal("-1", heading.GetAttribute("tabindex"));
    }

    [Fact]
    public async Task A_failed_removal_moves_no_focus()
    {
        await using var ctx = PageTestContext.Create();
        var module = ctx.JSInterop.SetupModule(BookRecord.FocusReturnModule);
        var (cut, books, _) = await RenderRecord(ctx, WithContributors("Ann", "Bea"));
        books.Setup(b => b.UpdateAsync(It.IsAny<Guid>(), It.IsAny<UpdateBook>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<ExistingBook>.Failure(HttpStatusCode.BadRequest, new ApiProblem { Status = 400, Title = "Bad" }));

        await RemoveContributor(cut, "Ann");

        Assert.Empty(module.Invocations["focusFirst"]);
    }

    [Fact]
    public async Task Detaching_an_image_focuses_the_next_tiles_menu_else_the_previous_else_the_images_heading()
    {
        await using var ctx = PageTestContext.Create();
        var module = ctx.JSInterop.SetupModule(BookRecord.FocusReturnModule);
        var book = LinkedBook(Guid.NewGuid(), Guid.NewGuid());
        var cover = book.Images![0].PhotoId;
        var second = Guid.NewGuid();
        book.Images = [.. book.Images, new BookImageDto { BookImageId = Guid.NewGuid(), PhotoId = second, Title = "Back", ThumbnailsReady = true }];
        var (cut, _, _) = await RenderRecord(ctx, book);
        var grid = cut.FindComponent<BookImageGrid>().Instance;
        var record = cut.Instance;

        // The selector reaches a tile's real ⋯ trigger.
        Assert.NotEmpty(cut.FindAll($"#{grid.ItemId(second)} .odc-phototile-menu button"));

        await cut.InvokeAsync(() => grid.OnDetach.InvokeAsync(cover));
        cut.WaitForAssertion(() => Assert.Single(module.Invocations["focusFirst"]));
        Assert.Equal([record.ImageMenuSelector(second), null, $"#{record.ImagesHeadingId}"], FocusChain(module));
        Assert.Equal($"#{grid.ItemId(second)} .odc-phototile-menu button", record.ImageMenuSelector(second));

        await cut.InvokeAsync(() => grid.OnDetach.InvokeAsync(second));
        cut.WaitForAssertion(() => Assert.Equal(2, module.Invocations["focusFirst"].Count));
        Assert.Equal([null, record.ImageMenuSelector(cover), $"#{record.ImagesHeadingId}"], FocusChain(module));
    }

    [Fact]
    public async Task Detaching_a_file_focuses_a_neighbours_menu_else_any_remaining_row_else_the_files_heading()
    {
        await using var ctx = PageTestContext.Create();
        var module = ctx.JSInterop.SetupModule(BookRecord.FocusReturnModule);
        var book = LinkedBook(Guid.NewGuid(), Guid.NewGuid());
        var only = book.Attachments![0].FileId;
        var other = Guid.NewGuid();
        book.Attachments = [.. book.Attachments,
            new BookAttachmentDto { BookAttachmentId = Guid.NewGuid(), FileId = other, FileName = "notes.pdf", ContentType = "application/pdf", SizeBytes = 5 }];
        var (cut, _, _) = await RenderRecord(ctx, book);
        var record = cut.Instance;

        // The table renders the trigger wrappers the chain names.
        Assert.NotEmpty(cut.FindAll(BookRecord.MenuSelector(record.FileMenuId(other))));

        var files = cut.FindComponent<OdsFilesTable>().Instance;
        await cut.InvokeAsync(() => files.OnDelete.InvokeAsync(files.Files.Single(f => f.Id == only.ToString())));

        // dune.epub sorts before notes.pdf: the next row by name takes focus.
        cut.WaitForAssertion(() => Assert.Single(module.Invocations["focusFirst"]));
        Assert.Equal(
            [BookRecord.MenuSelector(record.FileMenuId(other)), null, $"#{record.FilesSectionId} .odc-rec-menu button", $"#{record.FilesHeadingId}"],
            FocusChain(module));
    }

    public sealed class BookDialogHost : ComponentBase
    {
        [Parameter] public ExistingBook? Book { get; set; }

        [Parameter] public IReadOnlyList<ExistingBookTag> Tags { get; set; } = [];

        /// <summary>Every <see cref="BookDialog.OnTagsCreated"/> the dialog raised.</summary>
        public List<IReadOnlyCollection<Guid>> TagReports { get; } = [];

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenComponent<MudDialogProvider>(0);
            builder.CloseComponent();
            builder.OpenComponent<MudPopoverProvider>(1);
            builder.CloseComponent();
            builder.OpenComponent<BookDialog>(2);
            builder.AddComponentParameter(3, nameof(BookDialog.Open), true);
            builder.AddComponentParameter(4, nameof(BookDialog.Book), Book);
            builder.AddComponentParameter(5, nameof(BookDialog.Tags), Tags);
            builder.AddComponentParameter(6, nameof(BookDialog.OnTagsCreated),
                EventCallback.Factory.Create<IReadOnlyCollection<Guid>>(this, TagReports.Add));
            builder.CloseComponent();
        }
    }

    // ── Contact delete blocked by book credits (§3.10.1) ─────────────────────────────────────

    private static IRenderedComponent<BlockersHost> RenderBlockers(
        ContactBookCreditBlockers? books, bool unreadable = false, int contractLinks = 0, bool detachRefused = false)
    {
        var ctx = new BunitContext();
        ctx.UseInteractivity(false);
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();
        return ctx.Render<BlockersHost>(p => p
            .Add(h => h.Books, books)
            .Add(h => h.Unreadable, unreadable)
            .Add(h => h.ContractLinks, contractLinks)
            .Add(h => h.DetachRefused, detachRefused));
    }

    [Fact]
    public void Book_credits_show_the_books_state_with_close_only_and_the_titles()
    {
        var cut = RenderBlockers(new ContactBookCreditBlockers
        {
            TotalCredits = 3,
            BookCount = 2,
            Books = [new BookCreditReference { BookId = Guid.NewGuid(), Title = "Dune" }],
        });

        Assert.Contains("Unable to delete this contact", cut.Markup, StringComparison.Ordinal);
        Assert.Contains("is credited on 2 books", cut.Markup, StringComparison.Ordinal);
        Assert.Contains("(3 credits)", cut.Markup, StringComparison.Ordinal);
        Assert.Contains("Dune", cut.Markup, StringComparison.Ordinal);
        Assert.Contains("And 1 more.", cut.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain(cut.FindAll("button"), b => b.TextContent.Contains("Detach", StringComparison.Ordinal));
        Assert.Contains(cut.FindAll("button"), b => b.TextContent.Trim() == "Close");
        Assert.DoesNotContain("permission to edit contracts", cut.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_books_read_the_titles_are_withheld_and_it_says_why()
    {
        var cut = RenderBlockers(new ContactBookCreditBlockers { TotalCredits = 1, BookCount = 1, Books = [] });

        Assert.Contains("Which books these are is not shown, because you do not have access to book records.", cut.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void A_malformed_member_falls_back_to_one_or_more_books_with_no_numbers()
    {
        var cut = RenderBlockers(null, unreadable: true);

        Assert.Contains("is credited on one or more books.", cut.Markup, StringComparison.Ordinal);
        Assert.Empty(cut.FindAll(".cpl-kind-count"));
    }

    [Fact]
    public void Mixed_with_beneficiaries_the_books_come_first_and_a_refused_detach_says_nothing_was_deleted()
    {
        var cut = RenderBlockers(new ContactBookCreditBlockers { TotalCredits = 1, BookCount = 1, Books = [] }, contractLinks: 2, detachRefused: true);

        Assert.Contains("Remove it from those books first; the contract links can then be detached here.", cut.Markup, StringComparison.Ordinal);
        Assert.Contains("Contract beneficiary", cut.Markup, StringComparison.Ordinal);
        // The books come first: nothing here releases a credit, so the detach is not offered even with beneficiary links.
        Assert.DoesNotContain(cut.FindAll("button"), b => b.TextContent.Contains("Detach", StringComparison.Ordinal));
        var alert = cut.Find("[role=alert]");
        Assert.StartsWith("Nothing was deleted. This contact is also credited on books.", alert.TextContent.Trim(), StringComparison.Ordinal);
    }

    public sealed class BlockersHost : ComponentBase
    {
        [Parameter] public ContactBookCreditBlockers? Books { get; set; }

        [Parameter] public bool Unreadable { get; set; }

        [Parameter] public int ContractLinks { get; set; }

        [Parameter] public bool DetachRefused { get; set; }

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenComponent<MudDialogProvider>(0);
            builder.CloseComponent();
            builder.OpenComponent<MudPopoverProvider>(1);
            builder.CloseComponent();
            builder.OpenComponent<ContactDeleteBlockersDialog>(2);
            builder.AddComponentParameter(3, nameof(ContactDeleteBlockersDialog.Open), true);
            builder.AddComponentParameter(4, nameof(ContactDeleteBlockersDialog.ContactName), "Ursula Le Guin");
            builder.AddComponentParameter(5, nameof(ContactDeleteBlockersDialog.ContractBeneficiaries),
                new ContactContractBeneficiaryBlockers { TotalLinks = ContractLinks, ContractCount = ContractLinks > 0 ? 1 : 0 });
            builder.AddComponentParameter(6, nameof(ContactDeleteBlockersDialog.BookCredits), Books);
            builder.AddComponentParameter(7, nameof(ContactDeleteBlockersDialog.BookCreditsUnreadable), Unreadable);
            builder.AddComponentParameter(8, nameof(ContactDeleteBlockersDialog.DetachRefused), DetachRefused);
            builder.AddComponentParameter(9, nameof(ContactDeleteBlockersDialog.OnDetachAndDelete),
                (Func<Task<DetachedContactLinks?>>)(() => Task.FromResult<DetachedContactLinks?>(null)));
            builder.CloseComponent();
        }
    }
}
