using System.Net;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using MudBlazor;
using Odyssey.ApiClient;
using Odyssey.Client.Components;
using Odyssey.Client.Services;
using Odyssey.Dtos.Application;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// The shared crop dialog's accessibility contract (issue #86 AC 34, 35; issue #94 AC 32), rendered with two instances
/// open at once: the contact and account surfaces are different pages today, but nothing stops a page from mounting
/// it twice, and a hardcoded id would then break every <c>&lt;label for&gt;</c> without failing anything else.
/// </summary>
public class ImageCropDialogTests
{
    [Fact]
    public async Task The_dialog_is_one_modal_dialog_whose_crop_controls_are_labelled_native_ranges()
    {
        await using var ctx = NewContext();

        var cut = RenderTwo(ctx);

        // Composed on the form dialog, which owns focus trapping, focus return and Escape: one dialog per instance,
        // and no hand-rolled second one inside it.
        var dialogs = cut.FindAll("[role=dialog]");
        Assert.Equal(2, dialogs.Count);
        foreach (var dialog in dialogs)
        {
            Assert.Empty(dialog.QuerySelectorAll("[role=dialog]"));

            // Arrow, Home and End work by construction on a native range, which is why the widget is three of them.
            var ranges = dialog.QuerySelectorAll("input[type=range]");
            Assert.Equal(3, ranges.Length);
            foreach (var range in ranges)
            {
                Assert.False(string.IsNullOrEmpty(range.GetAttribute("aria-valuetext")));
                var label = dialog.QuerySelector($"label[for='{range.Id}']");
                Assert.NotNull(label);
                Assert.Contains(range, label!.QuerySelectorAll("input"));
            }
        }
    }

    [Fact]
    public async Task Two_open_dialogs_share_no_element_id()
    {
        await using var ctx = NewContext();

        var cut = RenderTwo(ctx);

        var ids = cut.FindAll(".odc-crop-body [id]").Select(e => e.Id).ToList();
        Assert.NotEmpty(ids);
        Assert.Equal(ids.Count, ids.Distinct(StringComparer.Ordinal).Count());
    }

    /// <summary>A canvas exposes no accessible structure, so it is hidden and described in text beside it.</summary>
    [Fact]
    public async Task The_preview_canvas_is_hidden_and_described_in_text_beside_it()
    {
        await using var ctx = NewContext();

        var cut = RenderTwo(ctx);

        var dialog = cut.FindAll("[role=dialog]")[0];
        Assert.Equal("true", dialog.QuerySelector("canvas")!.GetAttribute("aria-hidden"));
        var state = dialog.QuerySelector(".odc-crop-state")!;
        Assert.Equal("No image chosen yet. The photo is cropped to a square and shown as a circle.", state.TextContent.Trim());
        Assert.Null(state.Closest("[aria-hidden=true]"));
    }

    /// <summary>
    /// A failure attributable to the upload field reaches assistive tech through the dropzone a caller moves focus to:
    /// invalid, and described by the error. Deliberately not <c>role="alert"</c> as well, which would announce it twice.
    /// </summary>
    [Fact]
    public async Task The_upload_fields_error_describes_its_dropzone()
    {
        await using var ctx = NewContext();

        var clean = ctx.Render<OdsFileUpload>(p => p.Add(u => u.Id, "pick"));
        Assert.Null(clean.Find(".odc-upload-drop").GetAttribute("aria-invalid"));

        var cut = ctx.Render<OdsFileUpload>(p => p
            .Add(u => u.Id, "pick")
            .Add(u => u.Error, "That image is over 2 MB."));

        var drop = cut.Find(".odc-upload-drop");
        Assert.Equal("true", drop.GetAttribute("aria-invalid"));
        var described = drop.GetAttribute("aria-describedby")!.Split(' ');
        var error = Assert.Single(described.Select(id => cut.FindAll($"[id='{id}']").SingleOrDefault()), e => e is not null);
        Assert.Equal("That image is over 2 MB.", error!.TextContent.Trim());
        Assert.Empty(cut.FindAll("[role=alert]"));
    }

    private static BunitContext NewContext()
    {
        var ctx = PageTestContext.Create();
        var limits = new Mock<IUploadLimitsCache>();
        limits.Setup(l => l.GetAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UploadLimitsDto { MaxUploadBytes = 10 * 1024 * 1024, MaxUploadMegabytes = 10 });
        ctx.Services.AddSingleton(limits.Object);
        return ctx;
    }

    private static IRenderedComponent<Bunit.Rendering.ContainerFragment> RenderTwo(BunitContext ctx) =>
        ctx.Render(b =>
        {
            b.OpenComponent<MudDialogProvider>(0);
            b.CloseComponent();
            b.OpenComponent<MudPopoverProvider>(1);
            b.CloseComponent();
            for (var i = 0; i < 2; i++)
            {
                b.OpenComponent<OdsImageCropDialog>(10);
                b.AddComponentParameter(11, nameof(OdsImageCropDialog.Open), true);
                b.AddComponentParameter(12, nameof(OdsImageCropDialog.Title), "Crop photo");
                b.AddComponentParameter(13, nameof(OdsImageCropDialog.Subject), "photo");
                b.AddComponentParameter(14, nameof(OdsImageCropDialog.Note), "Stored without metadata.");
                b.AddComponentParameter(15, nameof(OdsImageCropDialog.AllowedContentTypes), (IReadOnlyList<string>)["image/jpeg"]);
                b.AddComponentParameter(16, nameof(OdsImageCropDialog.TypeLabel), "JPEG");
                b.AddComponentParameter(17, nameof(OdsImageCropDialog.MaxSourceBytes), 10L * 1024 * 1024);
                b.AddComponentParameter(18, nameof(OdsImageCropDialog.MaxSourceDimension), 4096);
                b.AddComponentParameter(19, nameof(OdsImageCropDialog.OutputDimension), 512);
                b.AddComponentParameter(20, nameof(OdsImageCropDialog.SurfaceMegabytes), 2);
                b.AddComponentParameter(21, nameof(OdsImageCropDialog.OnUpload),
                    (Func<ApiUpload, Task<ApiResult>>)(_ => Task.FromResult(ApiResult.Success(HttpStatusCode.OK))));
                b.CloseComponent();
            }
        });
}
