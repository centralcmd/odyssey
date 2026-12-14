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
/// source lints — where the defect IS a literal in source — are in <see cref="ContactAvatarSourceLintTests"/>,
/// and the crop dialog renders in <see cref="ImageCropDialogTests"/>.
/// </para>
/// </summary>
public class ContactAvatarSurfaceTests
{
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
}
