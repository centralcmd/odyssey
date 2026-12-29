using System.Globalization;
using Bunit;
using MudBlazor;
using Odyssey.Client.Components;
using Odyssey.Dtos;
using Odyssey.Dtos.Finance;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// The one files table (design system · FilesTable, issue #794): its columns are the same on every surface, Edit is in the
/// menu exactly when the editor allows it, and its Edit dialog outlives its own close.
/// </summary>
public class OdsFilesTableTests
{
    static OdsFilesTableTests() => BunitContext.DefaultWaitTimeout = TimeSpan.FromSeconds(10);

    private static readonly Guid FileId = Guid.Parse("52525252-0000-0000-0000-000000000001");
    private static readonly Guid IssuerId = Guid.Parse("52525252-0000-0000-0000-000000000002");

    private static readonly OdsFilesRow File = new()
    {
        Id = FileId.ToString(),
        Name = "statement-2026-04.pdf",
        FileType = FileType.PurchaseAgreement,
        ContentType = "application/pdf",
        SizeBytes = 25_800,
        UploadedAtUtc = new DateTime(2026, 8, 31, 12, 0, 0, DateTimeKind.Utc),
        ValidFrom = new DateTime(2026, 8, 25),
        ValidTo = new DateTime(2026, 10, 31),
        IssuedAt = new DateTime(2026, 8, 18),
        IssuedBy = IssuerId,
    };

    private static readonly IReadOnlyList<OdsMenuItem> HostActions = [new() { Icon = "download", Label = "Download" }];

    private static IRenderedComponent<OdsFilesTable> Render(
        BunitContext ctx, FakeFileDetailsEditor? editor = null, OdsFilesRow? file = null,
        Action<ComponentParameterCollectionBuilder<OdsFilesTable>>? extra = null)
    {
        ctx.Render<MudDialogProvider>();
        return ctx.Render<OdsFilesTable>(p =>
        {
            p.Add(t => t.Files, [file ?? File])
                .Add(t => t.AriaLabel, "Account files")
                .Add(t => t.Actions, _ => HostActions)
                .Add(t => t.Editor, editor ?? new FakeFileDetailsEditor { Contacts = [FileDetailsTestServices.Contact(IssuerId, "First National Bank")] });
            extra?.Invoke(p);
        });
    }

    private static IReadOnlyList<string> Headers(IRenderedComponent<OdsFilesTable> cut) =>
        [.. cut.FindAll("thead th").Select(th => th.TextContent
            .Replace("arrow_upward", string.Empty, StringComparison.Ordinal)
            .Replace("arrow_downward", string.Empty, StringComparison.Ordinal).Trim())];

    [Fact]
    public async Task The_columns_are_the_same_with_and_without_the_right_to_edit()
    {
        string[] expected = ["Name", "Type", "Size", "Uploaded", "Valid from", "Valid to", "Issued", "Issued by"];

        foreach (var canEdit in new[] { true, false })
        {
            await using var ctx = FileDetailsTestServices.NewContext();
            var headers = Headers(Render(ctx, new FakeFileDetailsEditor { CanEdit = canEdit }));

            Assert.Equal(expected, headers.Where(expected.Contains));
        }
    }

    [Fact]
    public async Task Every_detail_is_shown_and_the_type_reads_by_its_label()
    {
        await using var ctx = FileDetailsTestServices.NewContext();
        var cells = Render(ctx).FindAll("tbody td, tbody th").Select(c => c.TextContent.Trim()).ToList();

        Assert.Contains("Purchase agreement", cells);
        Assert.Contains("Aug 25, 2026", cells);
        Assert.Contains("Oct 31, 2026", cells);
        Assert.Contains("Aug 18, 2026", cells);
        Assert.Contains("First National Bank", cells);
    }

    /// <summary>An unset detail is a dash for the eye and words for a screen reader.</summary>
    [Fact]
    public async Task An_unset_detail_reads_not_set()
    {
        await using var ctx = FileDetailsTestServices.NewContext();
        var cut = Render(ctx, file: File with { ValidFrom = null, ValidTo = null, IssuedAt = null, IssuedBy = null });

        Assert.Equal(4, cut.FindAll("tbody .sr-only").Count(e => e.TextContent == "Not set"));
        Assert.Equal(4, cut.FindAll("tbody span[aria-hidden=true]").Count(e => e.TextContent == "—"));
    }

    [Fact]
    public async Task Contacts_are_read_only_when_a_file_has_an_issuer()
    {
        await using var ctx = FileDetailsTestServices.NewContext();
        var none = new FakeFileDetailsEditor { ContactsState = OdsContactsState.Pending };
        Render(ctx, none, File with { IssuedBy = null });
        Assert.Equal(0, none.ContactLoads);

        var some = new FakeFileDetailsEditor { ContactsState = OdsContactsState.Pending };
        Render(ctx, some);
        Assert.NotEqual(0, some.ContactLoads);
    }

    [Fact]
    public async Task The_format_column_appears_only_where_the_host_gives_formats()
    {
        await using var ctx = FileDetailsTestServices.NewContext();
        Assert.DoesNotContain("Format", Headers(Render(ctx)));

        var cut = Render(ctx, extra: p => p.Add(t => t.FormatFor, OdsTypeRegistries.FileKindOf));

        Assert.Contains("Format", Headers(cut));
        Assert.Contains("PDF", cut.Find(".odc-files-format").TextContent, StringComparison.Ordinal);
    }

    /// <summary>A column the server can't sort by has a plain header, not a disabled button.</summary>
    [Fact]
    public async Task An_unsortable_column_has_no_sort_button()
    {
        await using var ctx = FileDetailsTestServices.NewContext();
        var cut = Render(ctx, extra: p => p.Add(t => t.Unsortable, OdsFilesTable.DetailColumnKeys));

        foreach (var header in cut.FindAll("thead th"))
        {
            var plain = header.TextContent.Trim() is "Type" or "Valid from" or "Valid to" or "Issued" or "Issued by";
            if (plain)
            {
                Assert.Null(header.QuerySelector("button"));
            }
        }

        Assert.NotNull(cut.FindAll("thead th").Single(h => h.TextContent.Contains("Name", StringComparison.Ordinal)).QuerySelector("button"));
    }

    // ── The menu ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_menu_is_edit_then_the_hosts_items_then_delete()
    {
        await using var ctx = FileDetailsTestServices.NewContext();
        var popover = ctx.Render<MudPopoverProvider>();
        var cut = Render(ctx, extra: p => p.Add(t => t.OnDelete, (OdsFilesRow _) => { }));

        Assert.Equal(["Edit", "Download", "Delete"], FileDetailsTestServices.OpenFileMenu(cut, popover));
        Assert.NotNull(cut.Find("button[aria-label='Actions for file statement-2026-04.pdf']"));
    }

    [Fact]
    public async Task A_link_surface_renames_the_danger_item_to_detach()
    {
        await using var ctx = FileDetailsTestServices.NewContext();
        var popover = ctx.Render<MudPopoverProvider>();
        var cut = Render(ctx, extra: p => p
            .Add(t => t.OnDelete, (OdsFilesRow _) => { })
            .Add(t => t.DeleteLabel, "Detach")
            .Add(t => t.DeleteIcon, "link_off"));

        Assert.Equal("Detach", FileDetailsTestServices.OpenFileMenu(cut, popover)[^1]);
        Assert.Contains(">link_off<", popover.FindAll(".odc-menu-item").Last().OuterHtml, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Edit_is_absent_when_the_editor_does_not_allow_it()
    {
        await using var ctx = FileDetailsTestServices.NewContext();
        var popover = ctx.Render<MudPopoverProvider>();
        var cut = Render(ctx, new FakeFileDetailsEditor { CanEdit = false });

        Assert.Equal(["Download"], FileDetailsTestServices.OpenFileMenu(cut, popover));
    }

    // ── The dialog ──────────────────────────────────────────────────────────────

    /// <summary>
    /// Closing toggles the dialog's Open and never unmounts it: a dialog gone in the same render never gets the closed
    /// render its focus return hangs off, and focus drops to the page body (WCAG 2.4.3).
    /// </summary>
    [Fact]
    public async Task The_edit_dialog_stays_mounted_after_it_closes()
    {
        await using var ctx = FileDetailsTestServices.NewContext();
        var popover = ctx.Render<MudPopoverProvider>();
        var cut = Render(ctx, extra: p => p.Add(t => t.ReturnFocusFallbackId, "heading"));
        Assert.Empty(cut.FindComponents<OdsFilesEditDialog>());

        FileDetailsTestServices.ClickFileAction(cut, popover, "Edit");
        var dialog = cut.WaitForComponent<OdsFilesEditDialog>();
        Assert.True(dialog.Instance.Open);
        Assert.EndsWith(" heading", dialog.Instance.ReturnFocusToId, StringComparison.Ordinal);

        await cut.InvokeAsync(() => dialog.Instance.OpenChanged.InvokeAsync(false));

        Assert.False(cut.FindComponent<OdsFilesEditDialog>().Instance.Open);
    }

    [Fact]
    public async Task A_save_flashes_saved_on_the_row()
    {
        await using var ctx = FileDetailsTestServices.NewContext();
        var popover = ctx.Render<MudPopoverProvider>();
        var cut = Render(ctx);
        FileDetailsTestServices.ClickFileAction(cut, popover, "Edit");
        var dialog = cut.WaitForComponent<OdsFilesEditDialog>();
        Assert.DoesNotContain("Saved", cut.Find("tbody").TextContent, StringComparison.Ordinal);

        await cut.InvokeAsync(() => dialog.Instance.OnSaved.InvokeAsync(FileDetailsTestServices.Metadata(FileId, "x.pdf")));

        Assert.Contains("Saved", cut.Find("tbody").TextContent, StringComparison.Ordinal);
    }

    /// <summary>The host updates its copy whichever surface saved the file.</summary>
    [Fact]
    public async Task A_file_saved_elsewhere_reaches_the_host()
    {
        await using var ctx = FileDetailsTestServices.NewContext();
        var editor = new FakeFileDetailsEditor();
        var updates = new List<FileMetadataResponse>();
        var cut = Render(ctx, editor, extra: p => p.Add(t => t.OnUpdated, (FileMetadataResponse f) => updates.Add(f)));

        await cut.InvokeAsync(() => editor.Publish(FileDetailsTestServices.Metadata(FileId, "renamed.pdf")));

        Assert.Equal("renamed.pdf", Assert.Single(updates).FileName);
    }

    // ── Scrolling, dates and the avatar ─────────────────────────────────────────

    /// <summary>One element scrolls, takes focus and carries the name, so arrow keys reach the off-screen columns (WCAG 2.1.1).</summary>
    [Fact]
    public async Task The_table_scrolls_in_one_focusable_named_region()
    {
        await using var ctx = FileDetailsTestServices.NewContext();
        var region = Render(ctx).FindAll("[role=region]").Single();

        Assert.Contains("odc-files-scroll", region.ClassList);
        Assert.Equal("0", region.GetAttribute("tabindex"));
        Assert.Equal("Account files", region.GetAttribute("aria-label"));
    }

    /// <summary>Dates read "Apr 2, 2026" whatever the browser's locale. A local-kind instant keeps this free of the time zone.</summary>
    [Fact]
    public async Task Uploaded_reads_in_the_invariant_short_month_form()
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("nb-NO");
        try
        {
            await using var ctx = FileDetailsTestServices.NewContext();
            var cut = Render(ctx, file: File with { UploadedAtUtc = new DateTime(2026, 4, 2, 9, 30, 0, DateTimeKind.Local) });

            Assert.Contains("Apr 2, 2026", cut.FindAll("tbody td").Select(td => td.TextContent.Trim()));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public async Task The_leading_avatar_is_decorative()
    {
        await using var ctx = FileDetailsTestServices.NewContext();
        var avatar = Render(ctx).Find("tbody tr td:first-child .odc-avatar");

        Assert.Equal("true", avatar.GetAttribute("aria-hidden"));
        Assert.Null(avatar.GetAttribute("role"));
    }
}
