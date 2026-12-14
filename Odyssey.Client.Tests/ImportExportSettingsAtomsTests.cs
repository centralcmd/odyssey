using Bunit;
using Microsoft.AspNetCore.Components;
using MudBlazor.Services;
using Odyssey.Client.Components;
using Odyssey.Client.Pages.Admin;
using Odyssey.Dtos.Application;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// The import/export settings atoms (issue #343 AC 34, 35c, 35d), rendered: <c>OdsFieldShell</c>'s two
/// separately identified Help/Error nodes, the description ids <c>OdsSettingRow</c> and <c>OdsNumberField</c>
/// expose, <c>OdsCapacityField</c>'s always-present "No limit" switch and literal text, and the settings page's
/// group-level round-trip alert. The call-site rules over every page stay in
/// <see cref="ImportExportSettingsSourceTests"/>.
/// </summary>
public sealed class ImportExportSettingsAtomsTests : IAsyncDisposable
{
    private readonly BunitContext ctx = new();

    public ImportExportSettingsAtomsTests()
    {
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();
    }

    public async ValueTask DisposeAsync() => await ctx.DisposeAsync();

    private IRenderedComponent<OdsFieldShell> Shell(string? help, string? error) =>
        ctx.Render<OdsFieldShell>(p => p
            .Add(s => s.Label, "Maximum")
            .Add(s => s.HtmlFor, "f")
            .Add(s => s.Help, help)
            .Add(s => s.Error, error)
            .Add(s => s.ChildContent, (RenderFragment)(b => b.AddMarkupContent(0, "<input id=\"f\" />"))));

    /// <summary>An error no longer suppresses the help: both render, each with its own id, so a control can name both.</summary>
    [Fact]
    public void Help_and_error_render_as_two_separately_identified_nodes()
    {
        var shell = Shell("Between 1 and 10.", "Too large.");

        Assert.Equal("Between 1 and 10.", shell.Find("#f-help").TextContent);
        Assert.Equal("Too large.", shell.Find("#f-help-error").TextContent);
    }

    /// <summary>With no help, the error reuses the help id — the single id every existing consumer points at.</summary>
    [Fact]
    public void A_lone_error_reuses_the_help_id()
    {
        var shell = Shell(help: null, error: "Too large.");

        Assert.Equal("Too large.", shell.Find("#f-help").TextContent);
        Assert.Empty(shell.FindAll("#f-help-error"));
    }

    [Fact]
    public void A_setting_rows_description_carries_the_id_it_is_given()
    {
        var row = ctx.Render<OdsSettingRow>(p => p.Add(r => r.Title, "Maximum").Add(r => r.Desc, "How many.").Add(r => r.DescId, "row-desc"));

        Assert.Equal("How many.", row.Find("#row-desc").TextContent);
    }

    [Fact]
    public void A_number_fields_external_description_reaches_its_input()
    {
        var field = ctx.Render<OdsNumberField>(p => p.Add(f => f.Label, "Maximum").Add(f => f.AriaDescribedBy, "row-desc").Add(f => f.Help, "h"));

        var describedBy = field.Find("input").GetAttribute("aria-describedby")!.Split(' ');
        Assert.Contains("row-desc", describedBy);
        Assert.Equal(2, describedBy.Length);
    }

    /// <summary>
    /// Unlimited replaces the number with the literal text "No limit" (not an icon, colour or empty box), and the
    /// switch is always there — no parameter can hide it.
    /// </summary>
    [Fact]
    public void The_capacity_field_always_offers_No_limit_and_says_it_in_words()
    {
        Assert.Null(typeof(OdsCapacityField).GetProperty("AllowUnlimited"));

        var limited = ctx.Render<OdsCapacityField>(p => p.Add(f => f.Label, "Maximum contacts").Add(f => f.Value, 10m));
        Assert.Single(limited.FindComponents<OdsSwitch>());
        Assert.Empty(limited.FindAll(".odc-capacity-nolimit"));

        var unlimited = ctx.Render<OdsCapacityField>(p => p.Add(f => f.Label, "Maximum contacts").Add(f => f.Unlimited, true));
        Assert.Single(unlimited.FindComponents<OdsSwitch>());
        Assert.Equal("No limit", unlimited.Find(".odc-capacity-nolimit").TextContent.Trim());
    }

    /// <summary>
    /// An export cap above the import cap is a group-level alert, never one on the export row (which is disabled
    /// in the documented flow and so unfocusable): role="alert" and focusable by script.
    /// </summary>
    [Fact]
    public async Task An_export_cap_above_the_import_cap_raises_a_focusable_group_alert()
    {
        var dto = SettingsPageHarness.ValidDto();
        dto.ContactVCardMaxExportRows = 500;
        dto.ContactVCardMaxImportEntries = 100;
        await using var page = SettingsPageHarness.NewPageContext(SettingsPageHarness.SettingsClient(dto).Object);

        var settings = page.Render<SettingsPage>();

        var band = settings.WaitForElement(".ss-sect-band.error");
        Assert.Equal("alert", band.GetAttribute("role"));
        Assert.Equal("-1", band.GetAttribute("tabindex"));
        Assert.Contains("Export limit (500) must not exceed the import limit (100)", band.TextContent, StringComparison.Ordinal);
    }
}
