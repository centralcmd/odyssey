using System.Text.RegularExpressions;
using Odyssey.Testing;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// Source-lints over the client surfaces a contact image touches (issue #86 §3, §5.7) where a render cannot see the
/// rule: a cap or URL typed as a literal, a component that must not come back, and the contacts card, which loads only
/// in a browser (<c>OperatingSystem.IsBrowser()</c>). The avatar's and the record card's image, and the crop dialog's
/// accessibility contract, are rendered in <see cref="RecordImageMarkTests"/> and <see cref="ImageCropDialogTests"/>.
/// </summary>
[Trait("Category", "SourceLint")]
public class ContactAvatarSurfaceTests
{
    private static string Page(string name) =>
        File.ReadAllText(Path.Combine(ClientSource.Root, "Pages", "Contacts", name));

    /// <summary>
    /// The SHARED crop dialog (issue #94 §5). The six tests below used to read
    /// <c>Pages/Finance/ContactAvatarDialog.razor</c> by hardcoded path and assert on literals the
    /// extraction changed — the <c>cav-*</c> element ids among them. Left alone they would have failed
    /// with <c>FileNotFoundException</c>, which is not a readable failure; re-pointed, they keep
    /// testing the contract they were written for, now at the one place it lives.
    /// </summary>
    private static string CropDialog(string name) =>
        File.ReadAllText(Path.Combine(ClientSource.Root, "Components", name));

    // ── No MudImage (AC 33) ──────────────────────────────────────────────────────────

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

    // ── The record card's image mark (AC 31, 32) ──────────────────────────────────────────────────

    [Fact]
    public void The_contacts_card_still_passes_the_type_accent_alongside_the_image()
    {
        var markup = Page("ContactsPage.razor");

        // Accent/AccentSoft set --rec/--rec-soft for every icon chip and chart in the card, so they are
        // not the image's to take. Icon is passed too, because it is the fallback.
        Assert.Contains("Image=\"@AvatarImage(c)\"", markup, StringComparison.Ordinal);
        Assert.Contains("Icon=\"@typeMeta.Icon\"", markup, StringComparison.Ordinal);
        Assert.Contains("Accent=\"@typeMeta.Color\"", markup, StringComparison.Ordinal);
        Assert.Contains("AccentSoft=\"@typeMeta.Soft\"", markup, StringComparison.Ordinal);
    }

    // ── The crop dialog's failure routing (AC 35) ─────────────────────────────────────────────────

    /// <summary>
    /// Reaching a save, and so either failure, needs the JavaScript crop pipeline to have produced an image, which a
    /// render test does not run; the rest of the dialog's contract is rendered in <see cref="ImageCropDialogTests"/>.
    /// </summary>
    [Fact]
    public void A_server_failure_is_announced_in_place_and_a_field_failure_is_not()
    {
        var markup = CropDialog("OdsImageCropDialog.razor");
        var code = CropDialog("OdsImageCropDialog.razor.cs");

        // Not attributable to a control → role="alert", focus stays put, and the text is the server's
        // own ProblemDetails message, which names the actual limit.
        Assert.Contains("class=\"odc-crop-alert\" role=\"alert\"", markup, StringComparison.Ordinal);
        Assert.Contains("result.Problem?.Detail", code, StringComparison.Ordinal);

        // Attributable to a control → rendered on that control and focus MOVES there. Deliberately not
        // role="alert" as well: focusing a control whose description is the error already announces it,
        // and both would announce it twice.
        Assert.Contains("_focusDropzone = true", code, StringComparison.Ordinal);
        Assert.Contains("focusWithin", code, StringComparison.Ordinal);
    }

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

        // The stored cap comes from the live instance value, tightened by the SURFACE's constant, which
        // the caller supplies. min is the only correct direction: a surface may be stricter, but it
        // must never override a cap an administrator has lowered.
        Assert.Contains("UploadLimits.GetAsync()", code, StringComparison.Ordinal);
        Assert.Contains("TightenTo(SurfaceMegabytes)", code, StringComparison.Ordinal);
        Assert.Contains("Math.Min(", code, StringComparison.Ordinal);

        // And each binding surface supplies its own constant rather than a number. The shared dialog
        // could otherwise satisfy every check above while a call site typed "2".
        foreach (var (surface, expected) in new[]
        {
            (Page("ContactAvatarDialog.razor"), "ContactAvatarLimits.MaxAvatarMegabytes"),
            (File.ReadAllText(Path.Combine(ClientSource.Root, "Pages", "Account", "AccountProfileSection.razor")),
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
        var code = File.ReadAllText(Path.Combine(ClientSource.Root, "Pages", "Contacts", "ContactsPage.razor.cs"));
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
        var code = File.ReadAllText(Path.Combine(ClientSource.Root, "Pages", "Contacts", "ContactsPage.razor.cs"));
        var mark = code[code.IndexOf("private OdsRecordImage? AvatarImage(", StringComparison.Ordinal)..];
        mark = mark[..mark.IndexOf("\n\n", StringComparison.Ordinal)];

        // The mark is keyed on AvatarFileId alone. Archival must not reach it — that would DELETE the
        // picture from the UI, which is a lifecycle change dressed up as a display one.
        Assert.DoesNotContain("Archived", mark, StringComparison.Ordinal);
    }

    [Fact]
    public void Removing_an_image_is_confirmed_before_it_happens()
    {
        var markup = Page("ContactsPage.razor");

        // Removal deletes the FILE, not just the reference — the one contact-image action that is not
        // undone by re-picking the same crop.
        Assert.Contains("_avatarRemoveOpen", markup, StringComparison.Ordinal);
        Assert.Contains("RemoveAvatarConfirmedAsync", markup, StringComparison.Ordinal);
        Assert.Contains("OdsButtonVariant.Danger", markup, StringComparison.Ordinal);
    }

    [Fact]
    public void Saving_an_image_invalidates_the_contacts_session_cache()
    {
        var code = File.ReadAllText(Path.Combine(ClientSource.Root, "Pages", "Contacts", "ContactsPage.razor.cs"));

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
