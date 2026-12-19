using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using MudBlazor.Services;
using Odyssey.Client.Components;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// <see cref="OdsConfirm"/>: the yes/no prompt twenty delete and detach actions await. Every path that
/// is not the danger button must answer <c>false</c>, or a dismissed prompt would delete.
/// </summary>
public class OdsConfirmTests
{
    private const string Title = "Delete account";
    private const string Body = "Delete 'Main'? This cannot be undone.";

    [Fact]
    public async Task The_danger_button_answers_true_and_closes()
    {
        await using var ctx = NewContext();
        var cut = ctx.Render<Host>();
        var answer = await Ask(cut);

        Danger(cut).Click();

        Assert.True(await answer.WaitAsync(TimeSpan.FromSeconds(5)));
        cut.WaitForAssertion(() => Assert.False(Dialog(cut).Open));
    }

    [Fact]
    public async Task Cancel_answers_false()
    {
        await using var ctx = NewContext();
        var cut = ctx.Render<Host>();
        var answer = await Ask(cut);

        cut.FindAll("button").Single(b => b.TextContent.Trim() == "Cancel").Click();

        Assert.False(await answer.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    public enum Dismissal
    {
        Escape,
        Scrim,
        CloseButton,
    }

    /// <summary>
    /// Issue #545 §2: Esc, the scrim and the close button each answer <c>false</c> and close the prompt, raised as the
    /// browser raises them rather than as <c>OpenChanged(false)</c>, so a change in how <see cref="OdsModal"/> or
    /// MudDialog maps them to a close is caught here. Esc goes through MudBlazor's key interceptor, the entry point
    /// its own JavaScript calls with the dialog container's id; the scrim and the close button are clicked.
    /// </summary>
    [Theory]
    [InlineData(Dismissal.Escape)]
    [InlineData(Dismissal.Scrim)]
    [InlineData(Dismissal.CloseButton)]
    public async Task Every_other_dismissal_answers_false_and_closes(Dismissal how)
    {
        await using var ctx = NewContext();
        var cut = ctx.Render<Host>();
        var answer = await Ask(cut);

        switch (how)
        {
            case Dismissal.Escape:
                var container = cut.Find(".mud-dialog-container").Id!;
                await cut.InvokeAsync(() => ctx.Services.GetRequiredService<IKeyInterceptorService>()
                    .DispatchAsync(container, KeyEventKind.Down, new KeyboardEventArgs { Key = "Escape", Type = "keydown" }));
                break;
            case Dismissal.Scrim:
                cut.Find(".mud-overlay").Click();
                break;
            case Dismissal.CloseButton:
                cut.Find(".ods-modal button[aria-label='Close']").Click();
                break;
        }

        Assert.False(await answer.WaitAsync(TimeSpan.FromSeconds(5)));
        cut.WaitForAssertion(() => Assert.False(Dialog(cut).Open));
    }

    [Fact]
    public async Task A_second_question_answers_the_first_false()
    {
        await using var ctx = NewContext();
        var cut = ctx.Render<Host>();
        var first = await Ask(cut);

        var second = await Ask(cut, "Detach file", "Detach 'deed.pdf'?", "Detach", "link_off");

        Assert.False(await first.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.False(second.IsCompleted);
        Assert.Equal("Detach file", Dialog(cut).Title);
    }

    [Fact]
    public async Task Disposing_answers_an_open_question_false()
    {
        await using var ctx = NewContext();
        var cut = ctx.Render<Host>();
        var answer = await Ask(cut);

        await cut.InvokeAsync(() => cut.Instance.Confirm.Dispose());

        Assert.False(await answer.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task The_prompt_shows_the_question_and_reads_as_a_described_alertdialog()
    {
        await using var ctx = NewContext();
        var cut = ctx.Render<Host>();
        await Ask(cut, Title, Body, "Detach", "link_off");

        var dialog = Dialog(cut);
        Assert.Equal(Title, dialog.Title);
        Assert.Equal("Detach", dialog.ConfirmLabel);
        Assert.Equal("link_off", dialog.Icon);
        Assert.Equal("link_off", dialog.SubmitIcon);

        var body = cut.Find(".odc-confirm-body");
        Assert.Equal(Body, body.TextContent);
        var modal = cut.FindComponent<OdsModal>().Instance;
        Assert.Equal(OdsModalRole.AlertDialog, modal.Role);
        Assert.Equal(body.Id, modal.DescribedById);
        Assert.False(string.IsNullOrEmpty(body.Id));
    }

    [Fact]
    public async Task BodyContent_renders_in_place_of_Body_inside_the_described_paragraph()
    {
        await using var ctx = NewContext();
        var cut = ctx.Render<MarkupHost>();

        var body = cut.WaitForElement(".odc-confirm-body");
        Assert.Equal("Logbooks", body.QuerySelector("strong > bdi")!.TextContent);
        Assert.Equal("Logbooks. The audio goes.", body.TextContent);
        Assert.DoesNotContain("plain fallback", cut.Markup, StringComparison.Ordinal);
        Assert.Equal(body.Id, cut.FindComponent<OdsModal>().Instance.DescribedById);
    }

    private static async Task<Task<bool>> Ask(
        IRenderedComponent<Host> cut, string title = Title, string body = Body, string label = "Delete", string icon = "delete")
    {
        Task<bool> answer = null!;
        await cut.InvokeAsync(() => { answer = cut.Instance.Confirm.AskAsync(title, body, label, icon); });
        cut.WaitForAssertion(() => Assert.True(Dialog(cut).Open));
        return answer;
    }

    private static OdsConfirmDialog Dialog(IRenderedComponent<Host> cut) => cut.FindComponent<OdsConfirmDialog>().Instance;

    private static AngleSharp.Dom.IElement Danger(IRenderedComponent<Host> cut) =>
        cut.FindAll(".ods-modal button").Single(b => b.TextContent.Trim().EndsWith(Dialog(cut).ConfirmLabel, StringComparison.Ordinal)
                                                   && b.TextContent.Trim() != "Cancel");

    private static BunitContext NewContext()
    {
        var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();
        return ctx;
    }

    /// <summary>OdsConfirm beside MudBlazor's providers, which portal the modal it renders into.</summary>
    public sealed class Host : ComponentBase
    {
        public OdsConfirm Confirm { get; private set; } = default!;

        protected override void BuildRenderTree(Microsoft.AspNetCore.Components.Rendering.RenderTreeBuilder builder)
        {
            builder.OpenComponent<MudDialogProvider>(0);
            builder.CloseComponent();
            builder.OpenComponent<MudPopoverProvider>(1);
            builder.CloseComponent();
            builder.OpenComponent<OdsConfirm>(2);
            builder.AddComponentReferenceCapture(3, r => Confirm = (OdsConfirm)r);
            builder.CloseComponent();
        }
    }

    /// <summary>An open OdsConfirmDialog given both a text Body and BodyContent.</summary>
    public sealed class MarkupHost : ComponentBase
    {
        protected override void BuildRenderTree(Microsoft.AspNetCore.Components.Rendering.RenderTreeBuilder builder)
        {
            builder.OpenComponent<MudDialogProvider>(0);
            builder.CloseComponent();
            builder.OpenComponent<MudPopoverProvider>(1);
            builder.CloseComponent();
            builder.OpenComponent<OdsConfirmDialog>(2);
            builder.AddComponentParameter(3, nameof(OdsConfirmDialog.Open), true);
            builder.AddComponentParameter(4, nameof(OdsConfirmDialog.Title), "Remove audio?");
            builder.AddComponentParameter(5, nameof(OdsConfirmDialog.Body), "plain fallback");
            builder.AddComponentParameter(6, nameof(OdsConfirmDialog.ConfirmLabel), "Remove");
            builder.AddComponentParameter(7, nameof(OdsConfirmDialog.OnConfirm), (Func<Task<string?>>)(() => Task.FromResult<string?>(null)));
            builder.AddComponentParameter(8, nameof(OdsConfirmDialog.BodyContent), (RenderFragment)(b =>
            {
                b.OpenElement(0, "strong");
                b.OpenElement(1, "bdi");
                b.AddContent(2, "Logbooks");
                b.CloseElement();
                b.CloseElement();
                b.AddContent(3, ". The audio goes.");
            }));
            builder.CloseComponent();
        }
    }
}
