using Bunit;
using MudBlazor.Services;
using Odyssey.Client.Components;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// Dropping a file on <see cref="OdsFileUpload"/> must reach MudFileUpload's file input. MudBlazor keeps
/// that input <c>hidden</c> until its <c>Dragging</c> flag is raised, and only its own drag area raises it;
/// with custom content nothing did, so the drop landed on a plain div and the browser opened the file in
/// a new tab instead of uploading it.
/// </summary>
public class OdsFileUploadDragDropTests
{
    private static IRenderedComponent<OdsFileUpload> Render(BunitContext ctx)
    {
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();
        return ctx.Render<OdsFileUpload>();
    }

    [Fact]
    public void The_file_input_is_hidden_until_a_drag_enters()
    {
        using var ctx = new BunitContext();
        var cut = Render(ctx);

        Assert.True(cut.Find("input[type=file]").HasAttribute("hidden"));
    }

    [Fact]
    public void Dragging_over_the_dropzone_unhides_the_file_input_as_the_drop_target()
    {
        using var ctx = new BunitContext();
        var cut = Render(ctx);

        cut.Find(".odc-upload-drop").DragEnter();

        var input = cut.Find("input[type=file]");
        Assert.False(input.HasAttribute("hidden"));
        Assert.Contains("mud-file-upload-dragover", input.ClassList);
        Assert.Contains("drag", cut.Find(".odc-upload-drop").ClassList);
    }

    [Fact]
    public void Leaving_the_drop_target_hides_the_input_again()
    {
        using var ctx = new BunitContext();
        var cut = Render(ctx);

        cut.Find(".odc-upload-drop").DragEnter();
        cut.Find("input[type=file]").DragLeave();

        Assert.True(cut.Find("input[type=file]").HasAttribute("hidden"));
        Assert.DoesNotContain("drag", cut.Find(".odc-upload-drop").ClassList);
    }
}
