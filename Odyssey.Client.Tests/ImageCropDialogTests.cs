using System.Net;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using Moq;
using MudBlazor;
using MudBlazor.Services;
using Odyssey.ApiClient;
using Odyssey.Client.Components;
using Odyssey.Client.Services;
using Odyssey.Dtos.Application;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// The shared crop dialog's accessibility and limit contract (issue #94 §5, AC 32–35, 38), rendered. The dialog
/// composes <c>OdsFormDialog</c> rather than hand-rolling a dialog; its three controls are native ranges, each
/// labelled and value-texted, with ids generated per instance so a second mount never duplicates them; the
/// canvas is hidden from assistive tech and described in text beside it; a failure on a control is rendered on
/// that control and moves focus there, while a failure no control owns goes to a role="alert" line in the
/// server's own words; and the local size check names the cap in force, min(instance, surface).
/// </summary>
public sealed class ImageCropDialogTests : IAsyncDisposable
{
    private const int SurfaceMegabytes = 2;

    private readonly BunitContext ctx = new();
    private readonly BunitJSModuleInterop module;
    private readonly Mock<IUploadLimitsCache> limits = new();
    private int encodedBytes = 1024;

    public ImageCropDialogTests()
    {
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        module = ctx.JSInterop.SetupModule("./js/image-crop.js");
        module.Mode = JSRuntimeMode.Loose;
        module.Setup<IJSStreamReference>("encode", _ => true).SetResult(new BytesReference(() => encodedBytes));
        ctx.Services.AddMudServices();
        limits.Setup(l => l.GetAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UploadLimitsDto { MaxUploadMegabytes = 10, MaxUploadBytes = 10L * 1024 * 1024 });
        ctx.Services.AddSingleton(limits.Object);
    }

    public async ValueTask DisposeAsync() => await ctx.DisposeAsync();

    private (IRenderedComponent<MudDialogProvider> Host, IRenderedComponent<OdsImageCropDialog> Dialog) Render(
        Func<ApiUpload, Task<ApiResult>>? upload = null)
    {
        var host = ctx.Render<MudDialogProvider>();
        var dialog = ctx.Render<OdsImageCropDialog>(p => p
            .Add(d => d.Open, true)
            .Add(d => d.Title, "Crop image")
            .Add(d => d.Note, "Stored as a square JPEG.")
            .Add(d => d.AllowedContentTypes, new[] { "image/png", "image/jpeg" })
            .Add(d => d.TypeLabel, "PNG or JPEG")
            .Add(d => d.MaxSourceBytes, 20L * 1024 * 1024)
            .Add(d => d.MaxSourceDimension, 8000)
            .Add(d => d.OutputDimension, 512)
            .Add(d => d.SurfaceMegabytes, SurfaceMegabytes)
            .Add(d => d.OnUpload, upload ?? (_ => Task.FromResult(ApiResult.Success(HttpStatusCode.OK)))));
        host.WaitForElement(".odc-crop-body");
        return (host, dialog);
    }

    private static Task<bool> SaveAsync(IRenderedComponent<OdsImageCropDialog> dialog, bool withImage = true) =>
        dialog.InvokeAsync(async () =>
        {
            ComponentState.Set(dialog.Instance, "_hasImage", withImage);
            return await (Task<bool>)ComponentState.Invoke(dialog.Instance, "SaveAsync")!;
        });

    [Fact]
    public void The_dialog_is_the_form_dialogs_one_modal_not_a_hand_rolled_one()
    {
        var (host, dialog) = Render();

        Assert.Single(dialog.FindComponents<OdsFormDialog>());
        Assert.Single(host.FindAll("[role=dialog], [role=alertdialog]"));
        Assert.Empty(host.FindAll(".odc-crop-body [role=dialog]"));
    }

    [Fact]
    public void The_crop_controls_are_three_native_ranges_each_labelled_and_value_texted()
    {
        var (host, dialog) = Render();

        var ranges = host.FindAll(".odc-crop-controls input");
        Assert.Equal(3, ranges.Count);
        Assert.All(ranges, r => Assert.Equal("range", r.GetAttribute("type")));
        Assert.Equal(
            ["Zoom", "Horizontal", "Vertical"],
            ranges.Select(r => host.Find($"label[for='{r.Id}']").QuerySelector(".odc-crop-ctl-l")!.FirstChild!.TextContent.Trim()));
        Assert.All(ranges, r => Assert.False(string.IsNullOrEmpty(r.GetAttribute("aria-valuetext"))));
        Assert.Equal("100 %", ranges[0].GetAttribute("aria-valuetext"));

        // The value text follows the control.
        ComponentState.Set(dialog.Instance, "_hasImage", true);
        host.Find($"#{ranges[0].Id}").Input("150");
        Assert.Equal("150 %", host.Find($"#{ranges[0].Id}").GetAttribute("aria-valuetext"));
    }

    /// <summary>A second mount on one page must not duplicate a single id, or every label-for and aria-describedby breaks silently.</summary>
    [Fact]
    public void Two_mounts_on_one_page_share_no_element_id()
    {
        var (first, _) = Render();
        var firstIds = first.FindAll(".odc-crop-body [id]").Select(e => e.Id!).ToList();
        var second = ctx.Render<OdsImageCropDialog>(p => p
            .Add(d => d.Open, true)
            .Add(d => d.Note, "n")
            .Add(d => d.SurfaceMegabytes, SurfaceMegabytes));
        first.WaitForAssertion(() => Assert.Equal(2, first.FindAll(".odc-crop-body").Count));

        var all = first.FindAll(".odc-crop-body [id]").Select(e => e.Id!).ToList();
        Assert.Equal(2 * firstIds.Count, all.Count);
        Assert.Equal(all.Count, all.Distinct(StringComparer.Ordinal).Count());
        Assert.DoesNotContain(all, id => id.StartsWith("cav-", StringComparison.Ordinal));
        Assert.NotNull(second);
    }

    [Fact]
    public void The_preview_canvas_is_hidden_from_assistive_tech_and_described_in_text_beside_it()
    {
        var (host, _) = Render();

        Assert.Equal("true", host.Find(".odc-crop-frame canvas").GetAttribute("aria-hidden"));
        Assert.False(string.IsNullOrWhiteSpace(host.Find(".odc-crop-controls .odc-crop-state").TextContent));
    }

    /// <summary>
    /// Not attributable to a control: the server's own ProblemDetails text, on a role="alert" line, and focus
    /// stays where it is.
    /// </summary>
    [Fact]
    public async Task A_server_refusal_is_announced_in_place_in_the_servers_words_and_focus_stays()
    {
        var problem = new ApiProblem { Status = 400, Detail = "The image must be a PNG or JPEG of 2 MB or less." };
        var (host, dialog) = Render(_ => Task.FromResult(ApiResult.Failure(HttpStatusCode.BadRequest, problem)));

        Assert.False(await SaveAsync(dialog));
        dialog.Render();

        var alert = host.Find(".odc-crop-alert");
        Assert.Equal("alert", alert.GetAttribute("role"));
        Assert.Contains(problem.Detail, alert.TextContent, StringComparison.Ordinal);
        Assert.Null(host.Find(".odc-upload-drop").GetAttribute("aria-invalid"));
        Assert.DoesNotContain(module.Invocations, i => i.Identifier == "focusWithin");
    }

    /// <summary>
    /// Attributable to the source field: the message renders on the dropzone (aria-invalid + aria-describedby
    /// naming it) and focus moves there — deliberately not role="alert" as well, which would announce it twice.
    /// </summary>
    [Fact]
    public async Task A_field_failure_is_rendered_on_the_dropzone_and_focus_moves_there()
    {
        var (host, dialog) = Render();

        Assert.False(await SaveAsync(dialog, withImage: false));
        dialog.Render();

        var drop = host.Find(".odc-upload-drop");
        Assert.Equal("true", drop.GetAttribute("aria-invalid"));
        var error = host.Find($"#{drop.GetAttribute("aria-describedby")!.Split(' ').Last()}");
        Assert.Equal("Choose an image to use as your image.", error.TextContent.Trim());
        Assert.Empty(host.FindAll(".odc-crop-alert"));
        Assert.Empty(host.FindAll(".odc-crop-body [role=alert]"));
        dialog.WaitForAssertion(() => Assert.Contains(module.Invocations, i => i.Identifier == "focusWithin"));
    }

    /// <summary>
    /// The local pre-check names the cap in force: min(the live instance cap, the surface's constant). A surface
    /// may be stricter than the instance, never looser than a cap an administrator lowered.
    /// </summary>
    [Theory]
    [InlineData(10, "2 MB")]
    [InlineData(1, "1 MB")]
    public async Task The_size_check_names_the_tighter_of_the_live_and_the_surface_cap(int instanceMegabytes, string named)
    {
        limits.Setup(l => l.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new UploadLimitsDto
        {
            MaxUploadMegabytes = instanceMegabytes,
            MaxUploadBytes = instanceMegabytes * 1024L * 1024,
        });
        encodedBytes = 3 * 1024 * 1024;
        var uploads = 0;
        var (host, dialog) = Render(_ =>
        {
            uploads++;
            return Task.FromResult(ApiResult.Success(HttpStatusCode.OK));
        });

        Assert.False(await SaveAsync(dialog));
        dialog.Render();

        Assert.Contains($"The image must be {named} or smaller.", host.Find(".odc-crop-alert").TextContent, StringComparison.Ordinal);
        Assert.Equal(0, uploads);
    }

    private sealed class BytesReference(Func<int> length) : IJSStreamReference
    {
        public long Length => length();

        public ValueTask<Stream> OpenReadStreamAsync(long maxAllowedSize = 512000, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<Stream>(new MemoryStream(new byte[length()]));

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
