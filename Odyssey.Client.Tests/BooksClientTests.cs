using System.Net;
using Moq;
using Odyssey.ApiClient;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Components;
using Odyssey.Client.Layout;
using Odyssey.Client.Pages.Library;
using Odyssey.Client.Services;
using Odyssey.Dtos;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Books;
using Odyssey.Dtos.Journal;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// The Books frontend's pure rules (issue #571; design system · docs/components-books.md): the Library nav module,
/// the EPUB upload content type, the display registries, the claim-gated counts, and the one-array link PUT.
/// </summary>
[Trait("Category", "SourceLint")]
public class BooksClientTests
{
    // ── Navigation ────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Library_sits_between_journal_and_user_with_books_before_book_tags()
    {
        var keys = NavModel.All.Select(m => m.Key).ToList();
        Assert.Equal(keys.IndexOf("journal") + 1, keys.IndexOf("library"));
        Assert.Equal(keys.IndexOf("library") + 1, keys.IndexOf("user"));

        var library = NavModel.All.Single(m => m.Key == "library");
        Assert.Equal("local_library", library.Icon);
        Assert.Collection(library.Groups,
            g => Assert.Equal("library-dashboard", Assert.Single(g.Items).Key),
            g =>
            {
                Assert.Null(g.Label);
                // Books follows the news reader; Book Tags sits among the tag pages after it.
                var books = g.Items.Single(p => p.Key == "books");
                Assert.Equal(("books", "auto_stories", PermissionClaims.BooksRead), (books.Href, books.Icon, books.Claim));
                var tags = g.Items.Single(p => p.Key == "book-tags");
                Assert.Equal(("book-tags", PermissionClaims.BookTagsRead), (tags.Href, tags.Claim));
                Assert.True(g.Items.ToList().IndexOf(books) < g.Items.ToList().IndexOf(tags));
            });
    }

    // ── EPUB on upload (§3.10.3) ──────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("book.epub", "")]
    [InlineData("BOOK.EPUB", "")]
    [InlineData("book.epub", null)]
    [InlineData("book.epub", "application/octet-stream")]
    public void An_epub_with_no_useful_type_is_sent_as_epub(string name, string? declared) =>
        Assert.Equal("application/epub+zip", ApiInteropExtensions.UploadContentType(name, declared));

    [Fact]
    public void A_whitespace_type_is_no_useful_type() =>
        Assert.Equal("application/epub+zip", ApiInteropExtensions.UploadContentType("book.epub", "   "));

    [Theory]
    [InlineData("book.epub", "application/epub+zip")]
    [InlineData("x.epub.exe", "")]
    [InlineData("epub", "")]
    [InlineData("book.epub", "application/pdf")]
    [InlineData("book.epub", "application/zip")]
    [InlineData("notes.pdf", "application/octet-stream")]
    public void Every_other_combination_is_sent_as_declared(string name, string declared) =>
        Assert.Equal(declared, ApiInteropExtensions.UploadContentType(name, declared));

    // ── Registries ────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Formats_follow_the_server_ordinals_and_an_unknown_one_is_never_other()
    {
        Assert.Equal(Enum.GetNames<BookFormat>(), OdsTypeRegistries.BookFormats.Select(f => f.Key));
        Assert.Equal("E-book", OdsTypeRegistries.BookFormatOf(BookFormat.Ebook).Label);
        Assert.Equal("Unknown format", OdsTypeRegistries.BookFormatOf((BookFormat)99).Label);
    }

    [Fact]
    public void Statuses_follow_the_server_ordinals_and_an_unknown_one_says_so()
    {
        Assert.Equal(Enum.GetNames<BookStatus>(), BookVisuals.Statuses.Select(s => s.Key));
        Assert.Equal(OdsChipTone.Pending, BookVisuals.StatusOf(BookStatus.LentOut).ChipTone);
        Assert.Equal("Unknown status", BookVisuals.StatusOf((BookStatus)99).Label);
        Assert.True(BookVisuals.OnTheShelf(BookStatus.LentOut));
        Assert.False(BookVisuals.OnTheShelf(BookStatus.Wishlist));
    }

    [Theory]
    [InlineData("application/epub+zip", "E-book")]
    [InlineData("application/pdf", "PDF")]
    [InlineData("image/png", "Image")]
    [InlineData("application/vnd.openxmlformats-officedocument.wordprocessingml.document", "Word document")]
    [InlineData("application/zip", "ZIP archive")]
    [InlineData("text/plain", "Text")]
    [InlineData("application/octet-stream", "File")]
    [InlineData(null, "File")]
    public void A_file_kind_comes_from_its_content_type(string? contentType, string label) =>
        Assert.Equal(label, OdsTypeRegistries.FileKindOf(contentType).Label);

    [Fact]
    public void An_e_book_wears_the_e_book_format_colour_on_every_surface()
    {
        var ebook = OdsTypeRegistries.BookFormatOf(BookFormat.Ebook);
        Assert.Equal((ebook.Color, ebook.Soft), (OdsTypeRegistries.FileKindOf("application/epub+zip").Color, OdsTypeRegistries.EbookKind.Soft));
    }

    [Fact]
    public void Epub_is_never_previewed_and_pdf_still_is()
    {
        Assert.False(Odyssey.Client.Pages.Files.FilesPage.IsPreviewable("application/epub+zip"));
        Assert.True(Odyssey.Client.Pages.Files.FilesPage.IsPreviewable("application/pdf"));
    }

    // ── The Files page (its own kind labels, not the shared registry) ───────────────────────────

    [Theory]
    [InlineData("application/epub+zip", "E-book")]
    [InlineData("APPLICATION/EPUB+ZIP", "E-book")]
    [InlineData("application/pdf", "PDF")]
    [InlineData("image/png", "Image")]
    [InlineData("application/zip", "File")]
    public void The_files_page_labels_epub_as_an_e_book(string contentType, string label) =>
        Assert.Equal(label, Odyssey.Client.Pages.Files.FilesPage.KindLabel(contentType));

    // ── Contact delete refused (§3.10.1) ─────────────────────────────────────────────────────

    private static Odyssey.ApiClient.ApiResult Refused(System.Net.HttpStatusCode status, string extensionsJson)
    {
        var extensions = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, System.Text.Json.JsonElement>>(extensionsJson)!;
        return Odyssey.ApiClient.ApiResult.Failure(status, new Odyssey.ApiClient.ApiProblem { Status = (int)status, Extensions = extensions });
    }

    [Fact]
    public void A_book_credit_alone_opens_the_blockers_dialog_in_its_books_state()
    {
        var blockers = Odyssey.Client.Pages.Contacts.ContactsPage.BlockersOf(Refused(System.Net.HttpStatusCode.Conflict,
            """{"bookCredits":{"totalCredits":3,"bookCount":2,"books":[{"bookId":"11111111-1111-1111-1111-111111111111","title":"Dune"}]}}"""));

        Assert.NotNull(blockers);
        Assert.True(blockers.BlockedByBooks);
        Assert.False(blockers.BooksUnreadable);
        Assert.Equal((3, 2, "Dune"), (blockers.Books!.TotalCredits, blockers.Books.BookCount, blockers.Books.Books.Single().Title));
        Assert.Equal(0, blockers.Contracts.TotalLinks);
    }

    [Fact]
    public void An_unreadable_book_member_still_opens_the_books_state_without_numbers()
    {
        var blockers = Odyssey.Client.Pages.Contacts.ContactsPage.BlockersOf(Refused(System.Net.HttpStatusCode.Conflict,
            """{"bookCredits":"not an object"}"""));

        Assert.NotNull(blockers);
        Assert.Null(blockers.Books);
        Assert.True(blockers.BooksUnreadable);
        Assert.True(blockers.BlockedByBooks);
    }

    [Fact]
    public void Beneficiaries_alone_keep_the_detach_state()
    {
        var blockers = Odyssey.Client.Pages.Contacts.ContactsPage.BlockersOf(Refused(System.Net.HttpStatusCode.Conflict,
            """{"contractBeneficiaries":{"totalLinks":2,"contractCount":1,"contracts":[]}}"""));

        Assert.NotNull(blockers);
        Assert.False(blockers.BlockedByBooks);
        Assert.Equal(2, blockers.Contracts.TotalLinks);
    }

    [Theory]
    [InlineData(System.Net.HttpStatusCode.Conflict, """{"code":"something-else"}""")]
    [InlineData(System.Net.HttpStatusCode.Conflict, """{"contractBeneficiaries":{"totalLinks":0}}""")]
    [InlineData(System.Net.HttpStatusCode.BadRequest, """{"bookCredits":{"totalCredits":1,"bookCount":1,"books":[]}}""")]
    public void Any_other_refusal_falls_through_to_the_toast(System.Net.HttpStatusCode status, string extensions) =>
        Assert.Null(Odyssey.Client.Pages.Contacts.ContactsPage.BlockersOf(Refused(status, extensions)));

    // ── Year and ISBN ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public void The_year_field_fits_the_servers_widest_year() => Assert.Equal("-9999".Length, BookVisuals.YearMaxLength);

    [Theory]
    [InlineData(1965, "1965")]
    [InlineData(-44, "44 BC")]
    public void A_year_reads_bc_when_negative(int year, string shown) => Assert.Equal(shown, BookVisuals.Year(year));

    [Theory]
    [InlineData("1965", 1965)]
    [InlineData("-44", -44)]
    [InlineData("−44", -44)]
    [InlineData(" 7 ", 7)]
    [InlineData("", null)]
    public void A_typed_year_parses(string text, int? expected)
    {
        Assert.Null(BookVisuals.ParseYear(text, out var year));
        Assert.Equal(expected, year);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-")]
    [InlineData("19.5")]
    [InlineData("MCM")]
    [InlineData("12345")]
    public void A_bad_year_is_an_error_never_a_silent_empty(string text)
    {
        Assert.NotNull(BookVisuals.ParseYear(text, out var year));
        Assert.Null(year);
    }

    [Fact]
    public void The_isbn_check_is_the_servers_own_rule()
    {
        Assert.Equal(("9780441172719", null), BookVisuals.Isbn("978-0-441-17271-9"));
        Assert.Equal(("080442957X", null), BookVisuals.Isbn("0-8044-2957-x"));
        Assert.Equal((null, "That ISBN-13’s check digit doesn’t match. Check for a typo."), BookVisuals.Isbn("978-0-441-17271-8"));
        Assert.Equal((null, "That ISBN-10’s check digit doesn’t match. Check for a typo."), BookVisuals.Isbn("0-8044-2957-1"));
        Assert.Equal((null, "An ISBN has 10 or 13 digits (ISBN-10 may end in X)."), BookVisuals.Isbn("978-0-441"));
        Assert.Equal((null, "An ISBN-13 starts with 978 or 979."), BookVisuals.Isbn("123-4-567-89012-8"));
        Assert.Equal((null, null), BookVisuals.Isbn("  "));
    }

    // ── The Author filter ─────────────────────────────────────────────────────────────────────

    private static ExistingContact Contact(string name) => new()
    {
        ContactId = Guid.NewGuid(),
        ExternalUid = $"urn:uuid:{Guid.NewGuid()}",
        NormalizedName = name.ToUpperInvariant(),
        ResolvedDisplayName = name,
        Type = ContactType.Person,
    };

    [Fact]
    public void The_author_filter_offers_only_credited_contacts_by_name()
    {
        var (le_guin, herbert, stranger) = (Contact("Ursula Le Guin"), Contact("Frank Herbert"), Contact("Stranger"));

        var options = BooksPage.AuthorOptions([le_guin, stranger, herbert], [le_guin.ContactId, herbert.ContactId], selected: null);

        Assert.Equal([herbert.ContactId.ToString(), le_guin.ContactId.ToString()], options.Select(o => o.Value));
    }

    [Fact]
    public void A_restored_selection_stays_offered_even_when_no_longer_credited()
    {
        var (credited, former) = (Contact("Credited"), Contact("Former"));

        var options = BooksPage.AuthorOptions([credited, former], [credited.ContactId], selected: former.ContactId.ToString());

        Assert.Equal(2, options.Count);
    }

    private static (Mock<IReferenceDataCache> Reference, Mock<IBooksApiClient> Books) AuthorSources(
        IReadOnlyList<ExistingContact> contacts, ApiResult<List<Guid>> credited)
    {
        var reference = new Mock<IReferenceDataCache>();
        reference.Setup(r => r.ContactsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(contacts);
        var books = new Mock<IBooksApiClient>();
        books.Setup(b => b.CreditedContactIdsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(credited);
        return (reference, books);
    }

    [Fact]
    public async Task The_author_read_intersects_the_credited_ids_with_the_readers_contacts()
    {
        var (credited, other) = (Contact("Credited"), Contact("Other"));
        var (reference, books) = AuthorSources([credited, other], ApiResult<List<Guid>>.Success([credited.ContactId], HttpStatusCode.OK));

        var options = await BooksPage.ReadAuthorOptionsAsync(reference.Object, books.Object, selected: null);

        Assert.Equal([credited.ContactId.ToString()], options.Select(o => o.Value));
    }

    [Fact]
    public async Task A_failed_credited_id_read_offers_every_contact()
    {
        var (a, b) = (Contact("A"), Contact("B"));
        var (reference, books) = AuthorSources(
            [a, b], ApiResult<List<Guid>>.Failure(HttpStatusCode.InternalServerError, new ApiProblem { Status = 500, Detail = "boom" }));

        var options = await BooksPage.ReadAuthorOptionsAsync(reference.Object, books.Object, selected: null);

        Assert.Equal(2, options.Count);
    }

    [Fact]
    public void The_author_options_refresh_after_a_save_a_changed_load_and_a_delete()
    {
        var code = File.ReadAllText(Path.Combine(ClientSource.Root, "Pages", "Library", "BooksPage.razor.cs"));

        // BooksPage loads only in a browser, so the refresh wiring is pinned at the source: each write path re-reads.
        foreach (var method in new[] { "private async Task OnBookSaved(", "private async Task OnBookLoaded(", "private async Task<bool> DeleteAsync(" })
        {
            var start = code.IndexOf(method, StringComparison.Ordinal);
            Assert.True(start >= 0, $"{method} not found");
            var end = code.IndexOf("\n    }\n", start, StringComparison.Ordinal);
            Assert.Contains("await LoadAuthorsAsync();", code[start..end], StringComparison.Ordinal);
        }
    }

    [Fact]
    public void A_failed_credit_read_falls_back_to_every_contact()
    {
        var options = BooksPage.AuthorOptions([Contact("A"), Contact("B")], creditedIds: null, selected: null);

        Assert.Equal(2, options.Count);
    }

    // ── The list row ──────────────────────────────────────────────────────────────────────────

    private static readonly Guid AuthorId = Guid.NewGuid();

    private static ExistingBook Book(int images = 1, int files = 2) => new()
    {
        BookId = Guid.NewGuid(),
        Version = 3,
        Title = "Dune",
        Year = 1965,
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
                Contact = new BookContactReference { ContactId = Guid.NewGuid(), Name = "Jay Rubin" },
            },
        ],
        Images = [.. Enumerable.Range(0, images).Select(i => new BookImageDto { BookImageId = Guid.NewGuid(), PhotoId = Guid.NewGuid(), IsCover = i == 0, ThumbnailsReady = true })],
        Attachments = [.. Enumerable.Range(0, files).Select(_ => new BookAttachmentDto { BookAttachmentId = Guid.NewGuid(), FileId = Guid.NewGuid(), FileName = "dune.epub", ContentType = "application/epub+zip" })],
        TagIds = [Guid.NewGuid()],
    };

    [Fact]
    public void Counts_are_absent_without_their_claim_and_at_zero()
    {
        var withheld = BooksPage.ToSummary(Book(), canReadPhotos: false, canReadFiles: false);
        Assert.Null(withheld.ImageCount);
        Assert.Null(withheld.AttachmentCount);
        Assert.Null(withheld.CoverPhotoId);
        Assert.Empty(BooksPage.CountsFor(withheld));

        Assert.Empty(BooksPage.CountsFor(BooksPage.ToSummary(Book(images: 0, files: 0), true, true)));

        var counts = BooksPage.CountsFor(BooksPage.ToSummary(Book(images: 1, files: 2), true, true));
        Assert.Equal([("Images", "1"), ("Files", "2")], counts.Select(c => (c.Label, c.Value)));
    }

    [Theory]
    [InlineData(true, 0, false)]
    [InlineData(true, 3, false)]
    [InlineData(false, 0, false)]
    [InlineData(false, 3, true)]
    public void A_failed_tag_reread_keeps_the_list_the_page_already_has(bool succeeded, int held, bool keeps) =>
        Assert.Equal(keeps, BooksPage.KeepsTagsOnFailedRead(succeeded, held));

    [Theory]
    [InlineData("title", nameof(BookSortBy.Title))]
    [InlineData("author", nameof(BookSortBy.Author))]
    [InlineData("year", nameof(BookSortBy.Year))]
    [InlineData("created", nameof(BookSortBy.CreatedAt))]
    [InlineData("updated", nameof(BookSortBy.UpdatedAt))]
    public void Sort_keys_map_to_the_servers_sort(string key, string sortBy) => Assert.Equal(sortBy, BooksPage.SortByOf(key));

    // ── Link changes ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public void A_link_change_starts_from_a_put_that_changes_nothing()
    {
        var book = Book();
        var request = BookRecord.Unchanged(book);

        Assert.Equal(book.Version, request.Version);
        Assert.Equal(AuthorId, request.MainAuthorContactId);
        Assert.Equal((book.Title, book.Year, book.Format, book.Status), (request.Title, request.Year, request.Format, request.Status));
        // Every array null — unchanged — so one link change sends one array.
        Assert.Null(request.Contributors);
        Assert.Null(request.PhotoIds);
        Assert.Null(request.CoverPhotoId);
        Assert.Null(request.AttachmentFileIds);
        Assert.Null(request.TagIds);
    }

    // ── Pickers ───────────────────────────────────────────────────────────────────────────────

    private static ExistingContact Contact(Guid id, string name, bool archived = false) => new()
    {
        ContactId = id,
        Type = ContactType.Person,
        ResolvedDisplayName = name,
        NormalizedName = name.ToUpperInvariant(),
        ExternalUid = id.ToString(),
        Archived = archived ? DateTime.UtcNow : null,
    };

    [Fact]
    public void The_contributor_picker_leaves_out_everyone_already_credited_and_archived_contacts()
    {
        var book = Book();
        var contributorId = book.Contributors[0].Contact.ContactId;
        var free = Guid.NewGuid();
        var archived = Guid.NewGuid();
        var contacts = new[] { Contact(AuthorId, "Frank Herbert"), Contact(contributorId, "Jay Rubin"), Contact(free, "Homer"), Contact(archived, "Old", archived: true) };

        Assert.Equal([free], BookContributorDialog.Candidates(book, null, contacts).Select(c => c.ContactId));
        // Editing a contributor keeps that contributor as a choice.
        Assert.Equal([free, contributorId],
            BookContributorDialog.Candidates(book, book.Contributors[0], contacts).Select(c => c.ContactId));
    }

    [Fact]
    public void The_main_author_picker_leaves_out_contributors_but_keeps_the_current_author_when_archived()
    {
        var book = Book();
        var contributorId = book.Contributors[0].Contact.ContactId;
        var contacts = new[] { Contact(AuthorId, "Frank Herbert", archived: true), Contact(contributorId, "Jay Rubin") };

        Assert.Equal([AuthorId], BookDialog.AuthorCandidates(book, contacts).Select(c => c.ContactId));
    }
}
