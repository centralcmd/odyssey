using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using MudBlazor;

namespace Odyssey.Client.Components;

public partial class OdsModal
{
    /// <summary>Controls visibility. Bindable via @bind-Open.</summary>
    [Parameter] public bool Open { get; set; }

    [Parameter] public EventCallback<bool> OpenChanged { get; set; }

    [Parameter] public RenderFragment? Title { get; set; }

    [Parameter] public RenderFragment? Subtitle { get; set; }

    /// <summary>Optional lead-tile glyph left of the title — a Material Icons ligature, or any
    /// non-ligature character (e.g. "§") rendered as a typographic glyph (Odyssey Design System · Modal).</summary>
    [Parameter] public string? Icon { get; set; }

    /// <summary>Lead-tile tint. Warning / Error for destructive or confirm dialogs. Default Brand.</summary>
    [Parameter] public OdsModalTone IconTone { get; set; } = OdsModalTone.Brand;

    /// <summary>Called on Esc, scrim click, and the close button. Omit to hide the close button.</summary>
    [Parameter] public EventCallback OnClose { get; set; }

    /// <summary>
    /// Whether Escape, a scrim click and the header close button may close the dialog (issue #509 §4.1). Default
    /// <c>true</c>, which changes nothing. <c>false</c> passes <c>CloseOnEscapeKey = false</c> and
    /// <c>BackdropClick = false</c> to the dialog and drops the close button, so the dialog cannot close itself
    /// while, for example, an upload is in flight. A change while open is re-applied to the open dialog.
    /// </summary>
    [Parameter] public bool Dismissible { get; set; } = true;

    private bool CanDismiss => OnClose.HasDelegate && Dismissible;

    /// <summary>Right-aligned footer actions (typically OdsButtons).</summary>
    [Parameter] public RenderFragment? Footer { get; set; }

    /// <summary>Grow a muted "* Required" legend in the footer when the body holds a required field
    /// (Odyssey Design System · Modal <c>requiredLegend</c>). Default true.</summary>
    [Parameter] public bool RequiredLegend { get; set; } = true;

    /// <summary>Optional header actions rendered in the title bar, just before the close button
    /// (e.g. a favourite toggle on the photo lightbox). Mirrors the design-system Modal head slot.</summary>
    [Parameter] public RenderFragment? HeaderActions { get; set; }

    /// <summary>Where focus goes on open: the first body field (default) or Cancel — the element marked
    /// <c>data-dialog-cancel</c>, else the footer's first button (Odyssey Design System · Modal).</summary>
    [Parameter] public OdsModalInitialFocus InitialFocus { get; set; } = OdsModalInitialFocus.FirstField;

    /// <summary>
    /// Id of the element to focus on close (or of a container whose first control takes it) — for a
    /// dialog opened from a row-menu item, which unmounts with its popover. Fallbacks: the captured
    /// opener if still in the DOM, then the page's <c>h1</c>.
    /// </summary>
    [Parameter] public string? ReturnFocusToId { get; set; }

    /// <summary>
    /// <see langword="false"/> skips the focus return on close: the dialog is closing because the page is navigating away,
    /// and the route change places focus itself (<c>FocusOnNavigate</c>), so a return to the trigger would race it.
    /// </summary>
    [Parameter] public bool RestoreFocusOnClose { get; set; } = true;

    /// <summary>
    /// Render the title as a heading of this level (2–6) — Odyssey Design System · Modal <c>titleLevel</c>
    /// (centralcmd/odyssey#445). The look is unchanged. Default <c>null</c>: the title keeps the tag it always had,
    /// so no existing dialog changes. A dialog whose body carries its own <c>h3</c> phase headings sets 2, so the
    /// body never outranks the title.
    /// </summary>
    [Parameter] public int? TitleLevel { get; set; }

    // MudText's own default for Typo.h6 when no level is asked for.
    private string? TitleTag => TitleLevel is >= 2 and <= 6 ? $"h{TitleLevel}" : null;

    /// <summary>
    /// The dialog's role (Odyssey Design System · Modal <c>role</c>, issue #383): <c>dialog</c> by default,
    /// <c>alertdialog</c> for a destructive confirmation — which then opens on Cancel
    /// (<see cref="InitialFocus"/>).
    /// </summary>
    [Parameter] public OdsModalRole Role { get; set; } = OdsModalRole.Dialog;

    /// <summary>
    /// Id of an element in the body that describes the dialog, read on open as its
    /// <c>aria-describedby</c> (Odyssey Design System · Modal <c>describedById</c>, issue #383).
    /// </summary>
    [Parameter] public string? DescribedById { get; set; }

    /// <summary>
    /// A wizard dialog's step path — normally one <see cref="OdsWizardSteps"/> — rendered in the header under the
    /// title row (Odyssey Design System · Modal <c>steps</c>). Setting it widens the dialog to 760px (the
    /// <c>wizard</c> class) and lets the footer wrap. See the design system's WizardSteps README for the footer
    /// (Cancel · Back · Next / the verb) and per-step validation that go with it.
    /// </summary>
    [Parameter] public RenderFragment? Steps { get; set; }

    /// <summary>Wide variant — for batch grids / file analysis.</summary>
    [Parameter] public bool Wide { get; set; }

    /// <summary>
    /// Suppresses OdsModal's built-in header (title bar + close button) entirely.
    /// For modals whose body brings its own bespoke chrome. Esc/scrim dismissal
    /// still works when <see cref="OnClose"/> is set.
    /// </summary>
    [Parameter] public bool HideHeader { get; set; }

    /// <summary>Extra CSS class(es) forwarded to the underlying dialog — for bespoke width/padding overrides.</summary>
    [Parameter] public string? Class { get; set; }

    /// <summary>Accessible name used when there is no Title (or <see cref="HideHeader"/> suppresses it).</summary>
    [Parameter] public string? AriaLabel { get; set; }

    // A visible title names the dialog through aria-labelledby, so the fallback only goes out when
    // there is none: MudDialog emits aria-label INSTEAD of aria-labelledby whenever one is supplied,
    // and the on-screen title is the name a sighted user and a voice-control user will both say.
    private string? EffectiveAriaLabel => HideHeader || Title is null ? AriaLabel : null;

    [Parameter] public RenderFragment? ChildContent { get; set; }

    private string ToneClass => IconTone switch
    {
        OdsModalTone.Warning => "warning",
        OdsModalTone.Error => "error",
        _ => string.Empty,
    };

    // A Material Icons ligature is all-lowercase letters/digits/underscores (e.g.
    // "edit", "account_balance"); anything else (e.g. "§") is a typographic glyph.
    private static bool IsLigature(string? icon) =>
        !string.IsNullOrEmpty(icon) && icon.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '_');

    private DialogOptions _options = new();

    // An inline MudDialog renders nothing in place — when Visible flips true it
    // teleports itself into MudDialogProvider, and it only dismisses that teleported
    // instance when it re-renders with Visible=false (or via CloseAsync). Hosts must
    // therefore keep us mounted through the close (toggle Open, don't @if us away mid-
    // open) so that re-render happens; a changing @key gives fresh per-open state. The
    // teleported instance also snapshots its width Options at teleport time, so a host that
    // flips Wide mid-open (e.g. the file-analysis dialog widening from its consent gate to
    // the review grid) would otherwise stay at the original width — keying the dialog on
    // Wide re-teleports it with the new frame size. This disposal hook is the safety net for
    // the one case left — teardown while still open (e.g. navigating away) — so the
    // teleported dialog never lingers.
    private MudDialog? _dialog;

    public async ValueTask DisposeAsync()
    {
        if (_dialog is not null)
        {
            try
            { await _dialog.CloseAsync(); }
            catch { /* host tree is tearing down — best-effort dismiss */ }
        }
    }

    // Tracks the open→closed edge so we autofocus the first body field exactly once per open,
    // and the closed edge so we restore focus to whatever triggered the open (WCAG 2.4.3) —
    // without either, focus silently drops to <body> when the dialog closes.
    private bool wasOpen;
    /// <summary>
    /// This modal's own class token, so the open-edge script finds THIS dialog rather than whichever
    /// <c>.ods-modal</c> happens to be last in the DOM — an older dialog still closing, or none yet while
    /// MudDialog's portal renders (frontend review N5).
    /// </summary>
    internal string ModalKey { get; } = $"ods-modal-{Guid.NewGuid():N}";

    private bool focusPending;
    private bool restorePending;

    protected override void OnParametersSet()
    {
        if (Open && !wasOpen)
        {
            focusPending = true;
        }
        else if (!Open && wasOpen)
        {
            restorePending = true;
        }

        wasOpen = Open;

        _options = new DialogOptions
        {
            // A wizard's 760px cap is CSS (.mud-dialog.ods-modal.wizard); Medium lifts MudBlazor's own 600px cap.
            MaxWidth = Wide ? MaxWidth.ExtraExtraLarge : Steps is not null ? MaxWidth.Medium : MaxWidth.Small,
            FullWidth = true,
            CloseOnEscapeKey = CanDismiss,
            BackdropClick = CanDismiss,
            // Without it MudDialog still renders an empty title element and points aria-labelledby
            // at it, so a header-less dialog is named "" and AriaLabel never reaches the reader.
            NoHeader = HideHeader,
        };
    }

    // The open dialog snapshots its options when it is shown (MudDialog.ShowAsync), so a later change to
    // Dismissible has to be pushed to the live instance; the probe in the dialog body hands it over, and the
    // instance's own effective options say whether it is out of date.
    private IMudDialogInstance? _instance;

    private void OnInstance(IMudDialogInstance? instance) => _instance = instance;

    private async Task ApplyDismissalAsync()
    {
        if (_instance is not { } instance || !Open)
        {
            return;
        }

        var live = instance.Options;
        if ((live.CloseOnEscapeKey ?? false) == CanDismiss && (live.BackdropClick ?? false) == CanDismiss)
        {
            return;
        }

        try
        { await instance.SetOptionsAsync(_options); }
        catch (ObjectDisposedException) { /* closed meanwhile */ }
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        await ApplyDismissalAsync();

        // The teleported dialog body is in the DOM by now — focus its first field (DS Modal behavior).
        if (focusPending)
        {
            focusPending = false;
            try
            {
                // Capture (synchronously, before MudBlazor's own deferred focus-trap can run) whatever
                // had focus — the row action that opened us — so the close edge below can restore it.
                await Js.InvokeVoidAsync("odsCaptureFocusOwner");
                // Role and description go on before focus moves, so the name, role and description are
                // what a screen reader reads as focus lands (WCAG 4.1.2).
                if (Role != OdsModalRole.Dialog || !string.IsNullOrEmpty(DescribedById))
                {
                    await Js.InvokeVoidAsync("odsDialogA11y", ModalKey, RoleAttribute(Role), DescribedById);
                }

                await Js.InvokeVoidAsync(InitialFocus == OdsModalInitialFocus.Cancel ? "odsFocusDialogCancel" : "odsFocusFirstField");
            }
            catch { /* JS unavailable (e.g. prerender / teardown) */ }
        }

        // A close that is navigating away (RestoreFocusOnClose false) clears the pending restore without one.
        var restoreDue = restorePending;
        restorePending = false;
        if (restoreDue && RestoreFocusOnClose)
        {
            try
            {
                if (string.IsNullOrEmpty(ReturnFocusToId))
                {
                    await Js.InvokeVoidAsync("odsRestoreFocusOwner");
                }
                else
                {
                    await Js.InvokeVoidAsync("odsRestoreFocusOwner", ReturnFocusToId);
                }
            }
            catch { /* JS unavailable (e.g. teardown) */ }
        }
    }

    /// <summary>The ARIA role value for <paramref name="role"/>.</summary>
    internal static string RoleAttribute(OdsModalRole role) => role == OdsModalRole.AlertDialog ? "alertdialog" : "dialog";

    private async Task OnVisibleChanged(bool visible)
    {
        Open = visible;
        await OpenChanged.InvokeAsync(visible);
        if (!visible)
        {
            await OnClose.InvokeAsync();
        }
    }

    private Task CloseAsync() => OnVisibleChanged(false);
}
