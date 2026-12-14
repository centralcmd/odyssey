using System.Globalization;
using System.Text.RegularExpressions;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using Odyssey.Client.Components;
using Odyssey.Client.Pages.Admin;
using Odyssey.Dtos.Application;
using Odyssey.Testing;
using Xunit;
using static Odyssey.Client.Tests.SettingsPageHarness;

namespace Odyssey.Client.Tests;

/// <summary>
/// The accessibility contract of the non-blocking advisory (issue #434 §3), and the contrast of the two
/// colours that decided its treatment.
///
/// <para>
/// The treatment is <c>.odc-setting-advisory</c>, structured like <c>.alert.warning</c> so it reads as
/// the same family, but with two deliberate departures — each one a contrast failure in the thing it
/// departs from. <c>.alert.warning</c> tints the whole container and only <c>.alert-body</c> returns to
/// text-primary, so the word "Advisory" outside the body would inherit the amber accent and miss 4.5:1;
/// and <c>.ss-grpnote</c>'s icon carries <c>opacity: 0.8</c>, which lands its glyph under 3:1. Both are
/// asserted rather than left as prose, in <see cref="SettingAdvisorySourceLintTests"/>, because a later
/// colour tweak should fail a test rather than ship. The structure and semantics are rendered here.
/// </para>
/// </summary>
public class SettingAdvisoryTests
{
    private const string AdvisedKey = "calendarIcsMaxImportMegabytes";

    private const string Warning = "Above 1 GB the whole upload is buffered to the API's temporary disk.";

    private static BunitContext NewContext()
    {
        var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();
        return ctx;
    }

    private static IRenderedComponent<OdsSettingRow> Row(BunitContext ctx, bool footer, bool control) =>
        ctx.Render<OdsSettingRow>(p =>
        {
            p.Add(c => c.Icon, "mail")
                .Add(c => c.Title, "Correspondence address")
                .Add(c => c.Desc, "Where replies go.")
                .Add(c => c.AdvisoryId, "adv")
                .Add(c => c.Advisory, "This address has never received mail.");
            if (footer)
            {
                p.Add(c => c.Footer, "<input id=\"footer-ctl\" />");
            }

            if (control)
            {
                p.AddChildContent("<input id=\"row-ctl\" />");
            }
        });

    /// <summary>The System settings page with the server's advisory on <see cref="AdvisedKey"/>.</summary>
    private static (BunitContext Context, IRenderedComponent<SettingsPage> Page) AdvisedPage()
    {
        var dto = ValidDto();
        dto.CalendarIcsMaxImportMegabytes = 4096;
        dto.Warnings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [nameof(SystemSettingsUpdate.CalendarIcsMaxImportMegabytes)] = Warning,
        };
        var ctx = NewPageContext(SettingsClient(dto).Object);
        return (ctx, ctx.Render<SettingsPage>());
    }

    // ── Structure and semantics ──────────────────────────────────────────────────────────────────

    /// <summary>
    /// The advisory renders in its OWN slot, after both <c>ChildContent</c> and <c>Footer</c> and
    /// independent of either. That is the point: the two existing slots are strictly either/or, and the
    /// one row the correspondence heuristic targets is a <c>Text</c> row that already occupies
    /// <c>Footer</c>.
    /// </summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task The_advisory_is_a_third_independent_slot(bool footer, bool control)
    {
        await using var ctx = NewContext();
        var row = Row(ctx, footer, control);

        var advisory = row.Find(".odc-setting-advisory");
        Assert.Contains("This address has never received mail.", advisory.TextContent, StringComparison.Ordinal);
        Assert.Equal(footer, row.FindAll("#footer-ctl").Count == 1);
        Assert.Equal(control, row.FindAll("#row-ctl").Count == 1);

        // Rendered AFTER the footer, so an advisory and a footer control coexist on one row.
        if (footer)
        {
            var nodes = row.FindAll(".odc-setting-footer, .odc-setting-advisory").Select(e => e.ClassName).ToList();
            Assert.Equal(["odc-setting-footer", "odc-setting-advisory"], nodes);
        }
    }

    /// <summary>
    /// Meaning as TEXT, never colour or icon alone (WCAG 1.1.1 / 1.3.3 / 1.4.1): the literal word
    /// "Advisory" precedes the message and the icon is <c>aria-hidden</c>. This is also what makes it
    /// distinguishable from a field error by more than hue — a different icon and a different prefix.
    /// </summary>
    [Fact]
    public async Task The_advisory_states_its_meaning_in_text_with_a_hidden_icon()
    {
        await using var ctx = NewContext();
        var advisory = Row(ctx, footer: true, control: false).Find("#adv");

        Assert.Equal("Advisory", advisory.QuerySelector("strong")!.TextContent);
        Assert.StartsWith("Advisory", advisory.QuerySelector(".odc-setting-advisory-body")!.TextContent.Trim(), StringComparison.Ordinal);
        var icon = advisory.QuerySelector(".material-icons")!;
        Assert.Equal("true", icon.GetAttribute("aria-hidden"));

        // A different glyph from the error path's error_outline.
        Assert.Equal("info_outline", icon.TextContent);
    }

    /// <summary>
    /// An advisory is not a validation error. It must never set <c>aria-invalid</c>, and it must not be a
    /// live region of its own — a live region inserted into the DOM at the same time as its content is
    /// frequently not announced at all, and <c>role="alert"</c> stays reserved for the field-error path
    /// because an advisory must not interrupt.
    /// </summary>
    [Fact]
    public async Task The_advisory_is_neither_invalid_nor_a_live_region()
    {
        await using var ctx = NewContext();
        var advisory = Row(ctx, footer: true, control: false).Find(".odc-setting-advisory");

        foreach (var element in new[] { advisory }.Concat(advisory.QuerySelectorAll("*")))
        {
            Assert.Null(element.GetAttribute("aria-invalid"));
            Assert.Null(element.GetAttribute("role"));
            Assert.Null(element.GetAttribute("aria-live"));
        }
    }

    /// <summary>
    /// Programmatic association: the advisory's id is appended to the control's
    /// <c>aria-describedby</c>, so a screen-reader user reaching the field hears the advisory as part of
    /// the field's description rather than only if they navigate past it. And the page announces through
    /// the announcer it already hosts.
    /// </summary>
    [Fact]
    public async Task The_advisory_is_referenced_from_the_controls_describedby()
    {
        var (ctx, page) = AdvisedPage();
        await using (ctx)
        {
            var describedBy = page.Find($"#ss-in-{AdvisedKey}").GetAttribute("aria-describedby")!.Split(' ');

            Assert.Contains($"ss-desc-{AdvisedKey}", describedBy);
            Assert.Contains($"ss-advisory-{AdvisedKey}", describedBy);
            Assert.Contains(Warning, page.Find($"#ss-advisory-{AdvisedKey}").TextContent, StringComparison.Ordinal);

            // A row with no advisory names none.
            Assert.DoesNotContain(
                "ss-advisory-calendarIcsMaxExportMegabytes",
                page.Find("#ss-in-calendarIcsMaxExportMegabytes").GetAttribute("aria-describedby")!.Split(' '));

            // Announced through the existing OdsLiveAnnouncer, not a freshly-inserted live region.
            Assert.NotEmpty(page.FindComponents<OdsLiveAnnouncer>());
            Assert.Null(page.Find($"#ss-advisory-{AdvisedKey}").GetAttribute("aria-live"));
        }
    }

    /// <summary>
    /// An advisory must not participate in validation state: it cannot appear as a field error, count
    /// toward the blocking summary, or disable the Save button.
    /// </summary>
    [Fact]
    public async Task The_advisory_does_not_block_saving()
    {
        var (ctx, page) = AdvisedPage();
        await using (ctx)
        {
            page.Find("#ss-in-newsMaxFeeds").Input("150");

            var field = page.Find($"#ss-in-{AdvisedKey}").Closest(".odc-sfield")!;
            Assert.Null(field.QuerySelector(".odc-sfield-err"));
            Assert.Null(page.Find($"#ss-in-{AdvisedKey}").GetAttribute("aria-invalid"));
            Assert.DoesNotContain(page.FindComponents<OdsErrorSummary>(), summary => summary.Instance.Problems is { Count: > 0 });
            var save = page.FindAll("button").Single(b => b.TextContent.Contains("Save changes", StringComparison.Ordinal));
            Assert.False(save.HasAttribute("disabled"));
        }
    }
}
