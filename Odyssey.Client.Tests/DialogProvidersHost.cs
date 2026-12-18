using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using MudBlazor;

namespace Odyssey.Client.Tests;

/// <summary>
/// The component under test beside MudBlazor's dialog, popover and snackbar providers, which portal the modals, the
/// menus and the toasts it opens. Render it with <c>AddChildContent&lt;TComponent&gt;(…)</c>.
/// </summary>
public sealed class DialogProvidersHost : ComponentBase
{
    [Parameter] public RenderFragment? ChildContent { get; set; }

    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        builder.OpenComponent<MudDialogProvider>(0);
        builder.CloseComponent();
        builder.OpenComponent<MudPopoverProvider>(1);
        builder.CloseComponent();
        builder.OpenComponent<MudSnackbarProvider>(2);
        builder.CloseComponent();
        builder.AddContent(3, ChildContent);
    }
}
