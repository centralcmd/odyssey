using System.Text.RegularExpressions;
using Bunit;
using MudBlazor.Services;
using Odyssey.Client.Components;
using Odyssey.Dtos.Journal;
using Odyssey.Testing;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// The client surfaces a contact image touches (issue #86 §3, §5.7) — the record card's image mark, the
/// avatar component's move to a plain <c>&lt;img&gt;</c>, the crop dialog's accessibility contract, and
/// the claim/archival gating on the row menu.
///
/// <para>
/// The avatar and the record card's image mark are rendered, so they test what the browser receives. The
/// rest are source lints where the defect IS a literal in source — a cap typed as a number, an
/// <c>OdsModal</c> hand-rolled instead of composed, a call site in a browser-only page.
/// </para>
/// </summary>
[Trait("Category", "SourceLint")]
public class ContactAvatarSurfaceTests
{
    private static string Page(string name) =>
        File.ReadAllText(Path.Combine(ClientSource.Root, "Pages", "Finance", name));

    /// <summary>The SHARED crop dialog (issue #94 §5): only its no-literal-limit rule is read as source here.</summary>
    private static string CropDialog(string name) =>
        File.ReadAllText(Path.Combine(ClientSource.Root, "Components", name));

    // ── OdsAvatar renders an <img>, not MudImage (AC 33) ──────────────────────────────────────────

    private static BunitContext NewContext()
    {
        var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();
        return ctx;
    }

    [Fact]
    public async Task OdsAvatar_renders_a_plain_img_with_lazy_loading_and_an_error_hook()
    {
        using var ctx = NewContext();
        var errors = 0;

        // MudImage exposes none of loading, decoding or onerror naturally; a contact list under no-cache
        // issues one conditional GET per avatar, so the off-screen ones must defer.
        var cut = ctx.Render<OdsAvatar>(p => p
            .Add(a => a.Src, "https://example.test/avatar")
            .Add(a => a.Alt, "")
            .Add(a => a.OnError, () => errors++));

        var img = cut.Find("img");
        Assert.Equal("https://example.test/avatar", img.GetAttribute("src"));
        Assert.Equal("lazy", img.GetAttribute("loading"));
        Assert.Equal("async", img.GetAttribute("decoding"));

        await img.TriggerEventAsync("onerror", new Microsoft.AspNetCore.Components.Web.ErrorEventArgs());
        Assert.Equal(1, errors);
    }

    [Fact]
    public void MudImage_has_no_call_sites_left_in_the_client()
    {
        var offenders = ClientSource.RazorFilesIn("Pages", "Components")
            .Where(file => File.ReadAllText(file).Contains("<MudImage", StringComparison.Ordinal))
            .Select(ClientSource.Relative)
            .ToList();

        Assert.True(offenders.Count == 0,
            "MudImage is back: it exposes no loading/decoding/onerror, which every image surface needs. "
            + string.Join(", ", offenders));
    }

    [Theory]
    [InlineData(false, OdsAvatarFit.Cover, "odc-avatar")]
    [InlineData(true, OdsAvatarFit.Cover, "odc-avatar sq")]
    [InlineData(true, OdsAvatarFit.Contain, "odc-avatar sq contain")]
    public void OdsAvatar_frames_its_image_by_the_square_and_fit_parameters(bool square, OdsAvatarFit fit, string expected)
    {
        using var ctx = NewContext();

        var cut = ctx.Render<OdsAvatar>(p => p
            .Add(a => a.Src, "https://example.test/logo")
            .Add(a => a.Square, square)
            .Add(a => a.Fit, fit));

        var root = cut.Find(".odc-avatar");
        var frame = root.ClassList.Where(c => c is "odc-avatar" or "sq" or "contain");
        Assert.Equal(expected, string.Join(' ', frame));
    }

    // ── The record card's image mark (AC 31, 32) ──────────────────────────────────────────────────

    [Fact]
    public async Task The_record_card_falls_back_to_its_type_glyph_when_the_image_fails()
    {
        using var ctx = NewContext();

        var cut = ctx.Render<OdsRecordCard>(p => p
            .Add(c => c.Name, "Acme AS")
            .Add(c => c.Icon, "business")
            .Add(c => c.Image, new OdsRecordImage("https://example.test/logo")));

        // Under no-cache a deleted image 404s on EVERY revalidation rather than hiding behind a cached
        // 200, so the fallback is a mechanism the state needs, not a nicety — and nothing is surfaced.
        Assert.Empty(cut.FindAll(".odc-record-trigger .material-icons"));
        await cut.Find(".odc-record-trigger img").TriggerEventAsync("onerror", new Microsoft.AspNetCore.Components.Web.ErrorEventArgs());

        Assert.Empty(cut.FindAll(".odc-record-trigger img"));
        Assert.Equal("business", cut.Find(".odc-record-trigger .odc-record-mark .material-icons").TextContent);
    }

    [Fact]
    public void The_record_cards_image_mark_is_decorative_and_lazy()
    {
        using var ctx = NewContext();

        var cut = ctx.Render<OdsRecordCard>(p => p
            .Add(c => c.Name, "Kari Nordmann")
            .Add(c => c.Image, new OdsRecordImage("https://example.test/avatar", OdsAvatarFit.Cover, true)));

        // alt="" because the adjacent cell already names the record; lazy because a 50-row view under
        // no-cache would otherwise issue fifty conditional GETs at once.
        var img = cut.Find(".odc-record-trigger img");
        Assert.Equal("", img.GetAttribute("alt"));
        Assert.Equal("lazy", img.GetAttribute("loading"));
        Assert.Equal("async", img.GetAttribute("decoding"));
    }

    [Theory]
    [InlineData(OdsAvatarFit.Cover, true, "odc-record-mark img round")]
    [InlineData(OdsAvatarFit.Contain, false, "odc-record-mark img ground")]
    public void The_marks_class_names_the_framing_and_only_the_framing(OdsAvatarFit fit, bool round, string expected)
    {
        // A person's photo is a circle; an organization's logo is a contained rounded rect on a neutral
        // ground. What changes is the mark's CONTENT and its own ground — never the card's accent.
        var image = new OdsRecordImage("https://example.test/avatar", fit, round);
        var method = typeof(OdsRecordCard).GetMethod(
            "MarkClass",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);

        Assert.Equal(expected, method!.Invoke(null, [image]));
    }

    [Fact]
    public void The_contacts_card_still_passes_the_type_accent_alongside_the_image()
    {
        var markup = Page("ContactsCard.razor");

        // Accent/AccentSoft set --rec/--rec-soft for every icon chip and chart in the card, so they are
        // not the image's to take. Icon is passed too, because it is the fallback.
        Assert.Contains("Image=\"@AvatarImage(c)\"", markup, StringComparison.Ordinal);
        Assert.Contains("Icon=\"@typeMeta.Icon\"", markup, StringComparison.Ordinal);
        Assert.Contains("Accent=\"@typeMeta.Color\"", markup, StringComparison.Ordinal);
        Assert.Contains("AccentSoft=\"@typeMeta.Soft\"", markup, StringComparison.Ordinal);
    }

    // ── The crop dialog's accessibility contract (AC 32, 34, 35) is rendered in ImageCropDialogTests ──────

    // ── No client-side copy of a server cap (AC 38's other half) ──────────────────────────────────

    [Fact]
    public void The_crop_dialog_names_no_limit_as_a_literal()
    {
        var markup = SourceLint.StripComments(CropDialog("OdsImageCropDialog.razor"));
        var code = SourceLint.StripComments(CropDialog("OdsImageCropDialog.razor.cs"));

        foreach (var (name, text) in new[] { ("markup", markup), ("code-behind", code) })
        {
            Assert.False(
                Regex.IsMatch(text, @"\d+ MB", RegexOptions.None),
                $"The crop dialog's {name} states a literal megabyte limit; interpolate the effective cap.");
            Assert.False(
                Regex.IsMatch(text, @"\d+L? \* 1024 \* 1024", RegexOptions.None),
                $"The crop dialog's {name} holds a byte-sized cap; it belongs on ContactAvatarLimits.");
            Assert.DoesNotContain("1024 ×", text, StringComparison.Ordinal);
        }

        // That the stored cap is min(live instance cap, the surface's constant) is rendered in
        // ImageCropDialogTests.The_size_check_names_the_tighter_of_the_live_and_the_surface_cap.

        // And each binding surface supplies its own constant rather than a number. The shared dialog
        // could otherwise satisfy every check above while a call site typed "2".
        foreach (var (surface, expected) in new[]
        {
            (Page("ContactAvatarDialog.razor"), "ContactAvatarLimits.MaxAvatarMegabytes"),
            (File.ReadAllText(Path.Combine(ClientSource.Root, "Pages", "AccountProfileSection.razor")),
                "UserProfileImageLimits.MaxImageMegabytes"),
            (File.ReadAllText(Path.Combine(ClientSource.Root, "Pages", "Internet", "NewsFeedImageDialog.razor")),
                "NewsFeedCustomImageLimits.MaxImageMegabytes"),
        })
        {
            Assert.Contains($"SurfaceMegabytes=\"{expected}\"", surface, StringComparison.Ordinal);
        }
    }

    // ── Row-menu gating (AC 39) ───────────────────────────────────────────────────────────────────

    [Fact]
    public void Avatar_actions_are_gated_on_contacts_update_and_hidden_on_an_archived_contact()
    {
        var code = File.ReadAllText(Path.Combine(ClientSource.Root, "Pages", "Finance", "ContactsCard.razor.cs"));
        var block = code[code.IndexOf("if (_canUpdate && c.Archived is null)", StringComparison.Ordinal)..];
        block = block[..block.IndexOf("\n        }\n", StringComparison.Ordinal)];

        // Archival is a DISPLAY state: the image keeps rendering, but it stops being editable like
        // everything else on the record.
        Assert.Contains("OpenAvatarDialog", block, StringComparison.Ordinal);
        Assert.Contains("RequestAvatarRemoval", block, StringComparison.Ordinal);
    }

    [Fact]
    public void An_archived_contacts_image_still_renders()
    {
        var code = File.ReadAllText(Path.Combine(ClientSource.Root, "Pages", "Finance", "ContactsCard.razor.cs"));
        var mark = code[code.IndexOf("private OdsRecordImage? AvatarImage(", StringComparison.Ordinal)..];
        mark = mark[..mark.IndexOf("\n\n", StringComparison.Ordinal)];

        // The mark is keyed on AvatarFileId alone. Archival must not reach it — that would DELETE the
        // picture from the UI, which is a lifecycle change dressed up as a display one.
        Assert.DoesNotContain("Archived", mark, StringComparison.Ordinal);
    }

    [Fact]
    public void Removing_an_image_is_confirmed_before_it_happens()
    {
        var markup = Page("ContactsCard.razor");

        // Removal deletes the FILE, not just the reference — the one contact-image action that is not
        // undone by re-picking the same crop.
        Assert.Contains("_avatarRemoveOpen", markup, StringComparison.Ordinal);
        Assert.Contains("RemoveAvatarConfirmedAsync", markup, StringComparison.Ordinal);
        Assert.Contains("OdsButtonVariant.Danger", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void Saving_an_image_invalidates_the_contacts_session_cache()
    {
        var code = File.ReadAllText(Path.Combine(ClientSource.Root, "Pages", "Finance", "ContactsCard.razor.cs"));

        // AC 41: a second open surface showing the same contact has to pick up the new AvatarFileId
        // without a manual reload. AvatarSavedAsync goes through RefreshContactAsync, which invalidates.
        var saved = code[code.IndexOf("private async Task AvatarSavedAsync()", StringComparison.Ordinal)..];
        Assert.Contains("RefreshContactAsync", saved[..200], StringComparison.Ordinal);

        var refresh = code[code.IndexOf("private async Task RefreshContactAsync(", StringComparison.Ordinal)..];
        Assert.Contains("ReferenceData.InvalidateContacts()", refresh[..600], StringComparison.Ordinal);
    }

    // ── The image URL is never hand-built ─────────────────────────────────────────────────────────

    [Fact]
    public void No_surface_hand_builds_an_avatar_url()
    {
        // The key (?v={avatarFileId}) is what makes revalidation after a replace a guaranteed 304
        // rather than a full re-download, so the URL belongs to the typed client.
        var offenders = ClientSource.RazorFilesIn("Pages", "Components")
            .Where(file => Regex.IsMatch(File.ReadAllText(file), @"""[^""]*api/contacts/[^""]*avatar"))
            .Select(ClientSource.Relative)
            .ToList();

        Assert.True(offenders.Count == 0,
            "Avatar URLs must come from IContactsApiClient.AvatarUrl: " + string.Join(", ", offenders));
    }
}
