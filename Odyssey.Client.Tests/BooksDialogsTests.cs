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
        return (cut, books, bookTags);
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
        Assert.Contains("valid ISBN-10 or ISBN-13", cut.Markup, StringComparison.Ordinal);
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

    private static async Task<(IRenderedComponent<BookRecord> Cut, Mock<IBooksApiClient> Books, ExistingBook Book)> RenderRecord(
        BunitContext ctx, Guid photoId, Guid fileId)
    {
        var book = LinkedBook(photoId, fileId);
        var books = new Mock<IBooksApiClient>();
        books.Setup(b => b.UpdateAsync(It.IsAny<Guid>(), It.IsAny<UpdateBook>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<ExistingBook>.Success(book, HttpStatusCode.OK));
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
        Assert.Empty(cut.FindComponents<OdsConfirm>());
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
        Assert.Empty(cut.FindComponents<OdsConfirm>());
    }

    public sealed class BookDialogHost : ComponentBase
    {
        [Parameter] public ExistingBook? Book { get; set; }

        [Parameter] public IReadOnlyList<ExistingBookTag> Tags { get; set; } = [];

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
            builder.CloseComponent();
        }
    }

    // ── Contact delete blocked by book credits (§3.10.1) ─────────────────────────────────────

    private static IRenderedComponent<BlockersHost> RenderBlockers(
        ContactBookCreditBlockers? books, bool unreadable = false, int contractLinks = 0, bool detachRefused = false)
    {
        var ctx = new BunitContext();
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
