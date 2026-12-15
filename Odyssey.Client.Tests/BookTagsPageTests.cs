using System.Net;
using System.Text.Json;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using MudBlazor;
using Odyssey.ApiClient;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Components;
using Odyssey.Client.Pages.Library;
using Odyssey.Dtos;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Books;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// A book tag in use refuses delete with <c>409 book-tag-in-use</c> and the book count (design system Books.jsx BookTags ·
/// blockers): the page opens the blocked dialog naming how many books carry it instead of a toast.
/// </summary>
[Trait("Category", "SourceLint")]
public class BookTagsPageTests
{
    private static readonly string[] AllTagClaims =
    [
        PermissionClaims.BookTagsRead, PermissionClaims.BookTagsCreate, PermissionClaims.BookTagsUpdate,
        PermissionClaims.BookTagsDelete,
    ];

    private static readonly ExistingBookTag Attic = new() { BookTagId = Guid.NewGuid(), Name = "In the attic", BookCount = 3 };

    private static ApiProblem InUse(int count, string code = BookTagDeleteBlocked.InUseCode) => new()
    {
        Status = 409,
        Detail = "Tag is in use by one or more books; archive it instead of deleting.",
        Code = code,
        Extensions = new Dictionary<string, JsonElement>
        {
            [BookTagDeleteBlocked.BookCountExtension] = JsonSerializer.SerializeToElement(count),
        },
    };

    private static BunitContext Create()
    {
        var ctx = PageTestContext.Create(AllTagClaims);
        ctx.UseInteractivity(false);
        var api = new Mock<ITagsApiClient<ExistingBookTag>>();
        api.Setup(t => t.ListAllAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<List<ExistingBookTag>>.Success([Attic], HttpStatusCode.OK));
        api.Setup(t => t.ListAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<IReadOnlyCollection<string>?>(),
                It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<PagedResult<ExistingBookTag>>.Success(
                new PagedResult<ExistingBookTag> { Items = [Attic], Offset = 0, Limit = 25, TotalCount = 1 }, HttpStatusCode.OK));
        ctx.Services.AddSingleton(api.Object);
        ctx.Render<MudPopoverProvider>();
        return ctx;
    }

    // OdsTagAdmin loads only when interactive (IRenderInteractivity), and these contexts are not, so the delete
    // flow is pinned in its parts: the decision (BlockedClausesOf), the page's reader, and the dialog it opens.

    [Fact]
    public void A_book_tag_in_use_conflict_becomes_the_count_clause()
    {
        var clauses = OdsTagAdmin<ExistingBookTag>.BlockedClausesOf(
            ApiResult.Failure(HttpStatusCode.Conflict, InUse(3)), BookVisuals.TagDeleteBlockedClauses);

        Assert.Equal(["3 books carry this tag. Remove it from those books, or archive the tag."], clauses);
    }

    [Fact]
    public void Another_conflict_a_non_conflict_or_no_reader_is_no_clause_so_the_delete_toasts()
    {
        Assert.Null(OdsTagAdmin<ExistingBookTag>.BlockedClausesOf(
            ApiResult.Failure(HttpStatusCode.Conflict, InUse(3, code: "something-else")), BookVisuals.TagDeleteBlockedClauses));
        Assert.Null(OdsTagAdmin<ExistingBookTag>.BlockedClausesOf(
            ApiResult.Failure(HttpStatusCode.UnprocessableEntity, InUse(3)), BookVisuals.TagDeleteBlockedClauses));
        Assert.Null(OdsTagAdmin<ExistingBookTag>.BlockedClausesOf(ApiResult.Failure(HttpStatusCode.Conflict, InUse(3)), reader: null));
        Assert.Null(OdsTagAdmin<ExistingBookTag>.BlockedClausesOf(ApiResult.Success(HttpStatusCode.NoContent), BookVisuals.TagDeleteBlockedClauses));
    }

    [Fact]
    public async Task The_blocked_dialog_names_the_tag_the_clause_and_the_archive_way_out()
    {
        await using var ctx = PageTestContext.Create(AllTagClaims);

        var cut = ctx.Render<BlockedHost>();

        var markup = cut.Markup;
        Assert.Contains("Unable to delete this tag", markup, StringComparison.Ordinal);
        Assert.Contains("&lt;b&gt;In the attic&lt;/b&gt;", markup, StringComparison.Ordinal);
        Assert.Single(cut.FindAll(".tag-block-list li"));
        Assert.Contains("3 books carry this tag.", cut.Find(".tag-block-list li").TextContent, StringComparison.Ordinal);
        Assert.Contains("Archiving it instead keeps every link intact", markup, StringComparison.Ordinal);
        Assert.DoesNotContain(cut.FindAll("button"), b => b.TextContent.Contains("Save", StringComparison.Ordinal));
        Assert.Contains(cut.FindAll("button"), b => b.TextContent.Trim() == "Close");
    }

    [Fact]
    public async Task The_page_passes_the_book_clause_to_the_shared_admin()
    {
        await using var ctx = Create();

        var admin = ctx.Render<BookTagsPage>().FindComponent<OdsTagAdmin<ExistingBookTag>>().Instance;

        Assert.Equal(["1 book carries this tag. Remove it from that book, or archive the tag."], admin.DeleteBlockedClauses!(InUse(1)));
    }

    [Fact]
    public void The_blocked_dialog_is_a_sibling_of_the_form_and_stays_mounted_on_close()
    {
        var markup = File.ReadAllText(Path.Combine(ClientSource.Root, "Components", "OdsTagAdmin.razor"));
        var code = File.ReadAllText(Path.Combine(ClientSource.Root, "Components", "OdsTagAdmin.razor.cs"));

        // Nested in the form's `@if (_formKey != Guid.Empty)`, it would never render before New / Edit was opened.
        var formBlock = markup.IndexOf("@if (_formKey != Guid.Empty)", StringComparison.Ordinal);
        var formEnd = markup.IndexOf("</OdsFormDialog>\n}", formBlock, StringComparison.Ordinal);
        Assert.True(formEnd > formBlock, "the form dialog's @if block should close right after </OdsFormDialog>");
        Assert.True(markup.IndexOf("<OdsTagDeleteBlockedDialog", StringComparison.Ordinal) > formEnd);

        // Unmounting on close would skip OdsModal's focus return to the opener.
        Assert.Contains("private void OnBlockedOpenChanged(bool open) => _blockedOpen = open;", code, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void A_missing_or_non_positive_count_is_not_a_clause(int count) =>
        Assert.Null(BookVisuals.TagDeleteBlockedClause(InUse(count)));

    [Theory]
    [InlineData("\"3\"")]
    [InlineData("3000000000")]
    [InlineData("2.5")]
    [InlineData("null")]
    public void A_count_that_is_not_a_positive_int_is_not_a_clause(string json) =>
        Assert.Null(BookVisuals.TagDeleteBlockedClause(new ApiProblem
        {
            Status = 409,
            Code = BookTagDeleteBlocked.InUseCode,
            Extensions = new Dictionary<string, JsonElement> { [BookTagDeleteBlocked.BookCountExtension] = JsonDocument.Parse(json).RootElement.Clone() },
        }));

    [Fact]
    public void A_problem_without_the_extension_is_not_a_clause() =>
        Assert.Null(BookVisuals.TagDeleteBlockedClause(new ApiProblem { Status = 409, Code = BookTagDeleteBlocked.InUseCode }));

    /// <summary>The dialog under the MudBlazor providers it renders into.</summary>
    public sealed class BlockedHost : ComponentBase
    {
        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenComponent<MudDialogProvider>(0);
            builder.CloseComponent();
            builder.OpenComponent<MudPopoverProvider>(1);
            builder.CloseComponent();
            builder.OpenComponent<OdsTagDeleteBlockedDialog>(2);
            builder.AddComponentParameter(3, nameof(OdsTagDeleteBlockedDialog.Open), true);
            builder.AddComponentParameter(4, nameof(OdsTagDeleteBlockedDialog.TagName), "<b>In the attic</b>");
            builder.AddComponentParameter(5, nameof(OdsTagDeleteBlockedDialog.Clauses),
                (IReadOnlyList<string>)["3 books carry this tag. Remove it from those books, or archive the tag."]);
            builder.CloseComponent();
        }
    }
}
