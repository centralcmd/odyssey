using System.Text.RegularExpressions;
using Bunit;
using MudBlazor.Services;
using Odyssey.Client.Components;
using Odyssey.Dtos.Journal;
using Odyssey.Testing;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// The source-reading half of <see cref="ContactAvatarSurfaceTests"/>: the client-wide MudImage and URL
/// scans, the crop dialog's no-literal-limit rule, and the <c>ContactsPage</c> pins whose rows need
/// <c>OdsInfiniteList</c>'s JS observer, which bUnit cannot supply. Kept apart so filtering out
/// <c>Category=SourceLint</c> still runs every render test.
/// </summary>
[Trait("Category", "SourceLint")]
public class ContactAvatarSourceLintTests
{
    private static string Page(string name) =>
        File.ReadAllText(Path.Combine(ClientSource.Root, "Pages", "Contacts", name));

    /// <summary>The SHARED crop dialog (issue #94 §5): only its no-literal-limit rule is read as source here.</summary>
    private static string CropDialog(string name) =>
        File.ReadAllText(Path.Combine(ClientSource.Root, "Components", name));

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
            (File.ReadAllText(Path.Combine(ClientSource.Root, "Pages", "Account", "AccountProfileSection.razor")),
                "UserProfileImageLimits.MaxImageMegabytes"),
            (File.ReadAllText(Path.Combine(ClientSource.Root, "Pages", "Internet", "NewsFeedImageDialog.razor")),
                "NewsFeedCustomImageLimits.MaxImageMegabytes"),
        })
        {
            Assert.Contains($"SurfaceMegabytes=\"{expected}\"", surface, StringComparison.Ordinal);
        }
    }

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
