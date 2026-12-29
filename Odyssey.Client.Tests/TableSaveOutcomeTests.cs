using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using MudBlazor.Services;
using Odyssey.Client.Components;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// Issue #252: OdsRecordTable must not close the editor and flash "Saved" whatever
/// the host's save did, or a failed write shows an error toast and a green "Saved" chip at the same
/// moment and discards the user's edits. The host reports the outcome through
/// <see cref="OdsRecordSaveEventArgs.Fail"/>; these tests pin all three outcomes —
/// success closes and flashes, a reported failure keeps the editor open and does not flash, and a
/// throwing handler is surfaced rather than swallowed and does not flash either.
/// </summary>
public class TableSaveOutcomeTests
{
    static TableSaveOutcomeTests() => BunitContext.DefaultWaitTimeout = TimeSpan.FromSeconds(10);

    private static BunitContext NewContext(out IRenderedComponent<MudDialogProvider> dialogs)
    {
        var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();
        dialogs = ctx.Render<MudDialogProvider>();
        return ctx;
    }

    private static readonly IReadOnlyList<OdsMenuItem> HostActions =
        [new() { Icon = "download", Label = "Download" }];

    // ── OdsRecordTable ───────────────────────────────────────────────────────

    private sealed record Row(string Id, string Name);

    private static readonly Row[] Rows = [new("a", "Alpha")];

    private static readonly List<OdsRecordColumn<Row>> Columns =
    [
        new()
        {
            Key = "name",
            HeaderText = "Name",
            Cell = (r, c) => b => b.AddContent(0, c.JustSaved ? $"{r.Name} [saved]" : r.Name),
        },
    ];

    private sealed class Captured
    {
        public OdsRecordActionContext? Actions { get; set; }

        public OdsRecordEditContext? Edit { get; set; }
    }

    private static IRenderedComponent<OdsRecordTable<Row>> RenderRecordTable(
        BunitContext ctx, Captured captured, Action<OdsRecordSaveEventArgs> onSave) =>
        ctx.Render<OdsRecordTable<Row>>(p => p
            .Add(t => t.Rows, Rows)
            .Add(t => t.Columns, Columns)
            .Add(t => t.RowKey, r => (object)r.Id)
            .Add(t => t.AriaLabel, "Records")
            .Add(t => t.SavedFlashMs, 60_000)
            .Add(t => t.Actions, (_, a) =>
            {
                captured.Actions = a;
                return HostActions;
            })
            .Add(t => t.RenderDetail, (RenderFragment<Row>)(row => b => b.AddContent(0, $"detail:{row.Id}")))
            .Add(t => t.RenderEdit, (row, e) =>
            {
                captured.Edit = e;
                return b => b.AddContent(0, $"editing:{row.Id}");
            })
            .Add(t => t.OnSave, EventCallback.Factory.Create(new object(), onSave)));

    private static async Task StartEditAsync(IRenderedComponent<OdsRecordTable<Row>> cut, Captured captured)
    {
        await cut.InvokeAsync(() => captured.Actions!.StartEdit());
        cut.Render(_ => { });
        cut.WaitForAssertion(() => Assert.Contains("editing:a", cut.Markup, StringComparison.Ordinal));
    }

    [Fact]
    public async Task RecordTable_Success_LeavesEditMode_AndFlashesSaved()
    {
        await using var ctx = NewContext(out _);
        var captured = new Captured();
        OdsRecordSaveEventArgs? raised = null;
        var cut = RenderRecordTable(ctx, captured, args => raised = args);
        await StartEditAsync(cut, captured);

        await cut.InvokeAsync(() => captured.Edit!.Save("patch"));

        cut.WaitForAssertion(() =>
        {
            Assert.DoesNotContain("editing:a", cut.Markup, StringComparison.Ordinal);
            Assert.Contains("Alpha [saved]", cut.Markup, StringComparison.Ordinal);
        });
        Assert.Equal("patch", raised!.Patch);
    }

    [Fact]
    public async Task RecordTable_ReportedFailure_StaysInEditMode_AndDoesNotFlash()
    {
        await using var ctx = NewContext(out _);
        var captured = new Captured();
        var cut = RenderRecordTable(ctx, captured, args => args.Fail());
        await StartEditAsync(cut, captured);

        await cut.InvokeAsync(() => captured.Edit!.Save("patch"));

        Assert.Contains("editing:a", cut.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("[saved]", cut.Markup, StringComparison.Ordinal);
    }

    /// <summary>
    /// The save is not a discarded task: a throwing OnSave reaches the renderer's error handling
    /// rather than vanishing, and the flash is skipped by design, not by accident.
    /// </summary>
    [Fact]
    public async Task RecordTable_ThrowingHandler_ReachesTheRenderer_AndDoesNotFlash()
    {
        await using var ctx = NewContext(out _);
        var captured = new Captured();
        var cut = RenderRecordTable(ctx, captured, _ => throw new InvalidOperationException("boom"));
        await StartEditAsync(cut, captured);

        // Discard the task the way an Action-style template would: the exception must still surface.
        await cut.InvokeAsync(() => { _ = captured.Edit!.Save("patch"); });

        var unhandled = await ctx.Renderer.UnhandledException.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Contains("boom", unhandled.ToString(), StringComparison.Ordinal);
        Assert.Contains("editing:a", cut.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("[saved]", cut.Markup, StringComparison.Ordinal);
    }
}
