using Bunit;
using Microsoft.AspNetCore.Components;
using MudBlazor.Services;
using Odyssey.Client.Components;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// A record's own picture (issue #86 §3, §5.7), rendered: <see cref="OdsAvatar"/>'s plain <c>&lt;img&gt;</c> and the
/// record card's image mark. Under no-cache a deleted image 404s on every revalidation rather than hiding behind a
/// cached 200, so the fallback to the type glyph is a mechanism the state needs; and a 50-row list would otherwise
/// issue fifty conditional GETs at once, so every image is lazy.
/// </summary>
public class RecordImageMarkTests
{
    private const string Src = "https://example.test/avatar";

    [Fact]
    public async Task OdsAvatar_renders_a_lazy_plain_img_and_reports_a_load_failure()
    {
        await using var ctx = NewContext();
        var failures = 0;

        var cut = ctx.Render<OdsAvatar>(p => p
            .Add(a => a.Src, Src)
            .Add(a => a.Alt, "Ada")
            .Add(a => a.Square, true)
            .Add(a => a.Fit, OdsAvatarFit.Contain)
            .Add(a => a.OnError, EventCallback.Factory.Create(this, () => failures++)));

        var img = cut.Find("img");
        Assert.Equal(Src, img.GetAttribute("src"));
        Assert.Equal("Ada", img.GetAttribute("alt"));
        Assert.Equal("lazy", img.GetAttribute("loading"));
        Assert.Equal("async", img.GetAttribute("decoding"));
        Assert.DoesNotContain("mud-image", img.ClassName ?? string.Empty, StringComparison.Ordinal);

        await cut.InvokeAsync(() => img.TriggerEventAsync("onerror", new Microsoft.AspNetCore.Components.Web.ErrorEventArgs()));

        Assert.Equal(1, failures);
    }

    /// <summary>The avatar's root class carries its framing: a circle by default, a square, or a contained square.</summary>
    [Theory]
    [InlineData(false, OdsAvatarFit.Cover, "odc-avatar")]
    [InlineData(true, OdsAvatarFit.Cover, "odc-avatar sq")]
    [InlineData(true, OdsAvatarFit.Contain, "odc-avatar sq contain")]
    public async Task OdsAvatar_frames_its_image_by_the_square_and_fit_parameters(bool square, OdsAvatarFit fit, string expected)
    {
        await using var ctx = NewContext();

        var cut = ctx.Render<OdsAvatar>(p => p
            .Add(a => a.Src, Src)
            .Add(a => a.Square, square)
            .Add(a => a.Fit, fit));

        var frame = cut.Find(".odc-avatar").ClassList.Where(c => c is "odc-avatar" or "sq" or "contain");
        Assert.Equal(expected, string.Join(' ', frame));
    }

    /// <summary>Decorative, because the name is in the very next cell; lazy, for the reason above.</summary>
    [Fact]
    public async Task The_record_cards_image_mark_is_decorative_and_lazy()
    {
        await using var ctx = NewContext();

        var cut = RenderCard(ctx, new OdsRecordImage(Src, OdsAvatarFit.Cover, true));

        var img = cut.Find(".odc-record-mark img");
        Assert.Equal(string.Empty, img.GetAttribute("alt"));
        Assert.Equal("lazy", img.GetAttribute("loading"));
        Assert.Equal("async", img.GetAttribute("decoding"));
    }

    /// <summary>
    /// A person's photo is a circle; an organization's logo a contained rounded rect on a neutral ground. What changes
    /// is the mark's content and its own ground, never the card's accent.
    /// </summary>
    [Theory]
    [InlineData(OdsAvatarFit.Cover, true, "odc-record-mark img round")]
    [InlineData(OdsAvatarFit.Contain, false, "odc-record-mark img ground")]
    public async Task The_marks_class_names_the_framing_and_only_the_framing(OdsAvatarFit fit, bool round, string expected)
    {
        await using var ctx = NewContext();

        var cut = RenderCard(ctx, new OdsRecordImage(Src, fit, round));

        Assert.Equal(expected, cut.Find("img").ParentElement!.ClassName);
    }

    [Fact]
    public async Task The_record_card_falls_back_to_its_type_glyph_when_the_image_fails()
    {
        await using var ctx = NewContext();
        var cut = RenderCard(ctx, new OdsRecordImage(Src, OdsAvatarFit.Cover, true));
        Assert.Empty(cut.FindAll(".odc-record-mark .material-icons"));

        await cut.InvokeAsync(() => cut.Find(".odc-record-mark img")
            .TriggerEventAsync("onerror", new Microsoft.AspNetCore.Components.Web.ErrorEventArgs()));

        Assert.Empty(cut.FindAll("img"));
        var glyph = cut.Find(".odc-record-mark .material-icons");
        Assert.Equal("person", glyph.TextContent);
        Assert.Equal("true", glyph.GetAttribute("aria-hidden"));
    }

    private static IRenderedComponent<OdsRecordCard> RenderCard(BunitContext ctx, OdsRecordImage image) =>
        ctx.Render<OdsRecordCard>(p => p
            .Add(c => c.Name, "Ada Lovelace")
            .Add(c => c.Icon, "person")
            .Add(c => c.Image, image));

    private static BunitContext NewContext()
    {
        var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();
        return ctx;
    }
}
