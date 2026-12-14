using AngleSharp.Dom;
using Bunit;
using Odyssey.Client.Components;
using Odyssey.Client.Pages.Admin;
using Odyssey.Dtos.Application;
using Xunit;
using static Odyssey.Client.Tests.SettingsPageHarness;

namespace Odyssey.Client.Tests;

/// <summary>
/// The System settings page's own wiring of its setting rows, rendered over a valid DTO (issue #727): the problem
/// list, percent scaling, day units and the toggle rows' description. The atoms themselves are rendered in
/// <see cref="SettingFieldRenderTests"/>; the sweeps over every call site and the CSS stay in
/// <see cref="SettingFieldTests"/>.
/// </summary>
public class SettingsPageRowWiringTests
{
    private const string PercentKey = "fileAnalysisMatchAutoLinkThreshold";

    private const string FeedsKey = "newsMaxFeeds";

    /// <summary>The System settings page over a valid DTO, rendered for an administrator.</summary>
    private static IRenderedComponent<SettingsPage> RenderPage(BunitContext ctx) => ctx.Render<SettingsPage>();

    /// <summary>
    /// Every listed problem points at a RENDERED row. A search-filtered row is removed from the DOM
    /// entirely and <c>window.odsFocusById</c> is a bare <c>.focus()</c> that no-ops silently on a
    /// missing id, so an entry built from the whole catalogue would be a dead end presented as a fix.
    /// </summary>
    [Fact]
    public async Task The_problem_list_is_built_from_rendered_sections_only()
    {
        await using var ctx = NewPageContext(SettingsClient(ValidDto()).Object);
        var page = RenderPage(ctx);

        page.Find($"#ss-in-{FeedsKey}").Input("0");
        page.Find($"#ss-in-{PercentKey}").Input("0");
        Assert.Equal(2, page.FindComponent<OdsErrorSummary>().Instance.Problems!.Count);

        var search = page.FindComponent<OdsSearchField>();
        await page.InvokeAsync(() => search.Instance.ValueChanged.InvokeAsync("Maximum feeds"));

        var problems = page.FindComponent<OdsErrorSummary>().Instance.Problems!;
        var problem = Assert.Single(problems);
        Assert.StartsWith("Maximum feeds — ", problem.Label, StringComparison.Ordinal);
        Assert.NotNull(page.Find($"#{problem.TargetId}"));
        Assert.Empty(page.FindAll($"#ss-in-{PercentKey}"));
    }

    /// <summary>
    /// A stored 0.0–1.0 fraction is entered as a whole percent, scaled at the control boundary — never
    /// exposed raw with a two-decimal stepper, which gives the reader no clue the number is a proportion
    /// and is a fiddly target. The bounds and the error message follow the displayed unit, so the field
    /// can never report a range it would refuse.
    /// </summary>
    [Fact]
    public async Task A_percent_row_scales_at_the_control_boundary()
    {
        var dto = ValidDto();
        dto.FileAnalysisMatchAutoLinkThreshold = 0.62m;
        var settings = SettingsClient(dto);
        SystemSettingsUpdate? sent = null;
        settings.Setup(client => client.UpdateAsync(Moq.It.IsAny<SystemSettingsUpdate>(), Moq.It.IsAny<CancellationToken>()))
            .Callback<SystemSettingsUpdate, CancellationToken>((update, _) => sent = update)
            .Returns(Task.FromResult(Odyssey.ApiClient.ApiResult<SystemSettingsDto>.Success(dto, System.Net.HttpStatusCode.OK)));
        await using var ctx = NewPageContext(settings.Object);
        var page = RenderPage(ctx);

        var input = page.Find($"#ss-in-{PercentKey}");
        Assert.Equal("62", input.GetAttribute("value"));
        Assert.Equal("1", input.GetAttribute("min"));
        Assert.Equal("100", input.GetAttribute("max"));
        Assert.Contains("%", input.Closest(".odc-sfield")!.TextContent, StringComparison.Ordinal);

        // The message is phrased in the unit the field shows.
        input.Input("150");
        Assert.Equal("Must be between 1 and 100%", page.Find($"#ss-in-{PercentKey}").Closest(".odc-sfield")!
            .QuerySelector(".odc-sfield-err")!.TextContent.Trim());

        // The stored contract is untouched: the request still carries the fraction.
        page.Find($"#ss-in-{PercentKey}").Input("70");
        page.FindAll("button").Single(b => b.TextContent.Contains("Save changes", StringComparison.Ordinal)).Click();
        page.WaitForAssertion(() => Assert.Equal(0.70m, sent?.FileAnalysisMatchAutoLinkThreshold));
    }

    /// <summary>
    /// A unit-bearing row states its unit in the input rather than in prose (PR #449). Three day-valued
    /// rows shipped without one, rendering a bare number beside siblings reading "30 days".
    /// </summary>
    [Theory]
    [InlineData("calendarMaxWindowDays")]
    [InlineData("calendarMaxEventDurationDays")]
    [InlineData("contractEndingWindowDays")]
    public async Task Day_valued_rows_carry_their_unit(string key)
    {
        var row = SettingsPage.AllItems.SingleOrDefault(item => item.Key == key);
        Assert.True(row is not null, $"Setting row '{key}' is no longer in the catalogue.");
        Assert.Equal("days", row!.Unit);

        await using var ctx = NewPageContext(SettingsClient(ValidDto()).Object);
        var field = RenderPage(ctx).Find($"#ss-in-{key}").Closest(".odc-sfield")!;
        Assert.Contains("days", field.QuerySelector(".odc-sfield-ctrl")!.TextContent, StringComparison.Ordinal);
    }

    /// <summary>
    /// A Toggle row's helper line reaches assistive tech (WCAG 1.3.1 Level A; PR #449, accessibility
    /// review).
    ///
    /// <para>
    /// Every other control type on the page passes <c>AriaDescribedBy</c>; Toggle rows did not, so the
    /// description and any server advisory were visible but unannounced. <c>MudSwitch</c> has no
    /// <c>AriaDescribedBy</c> of its own, which is why <c>OdsSwitch</c> has to expose one. That the parameter wins
    /// over a stray attribute is rendered in <see cref="SettingFieldRenderTests"/>.
    /// </para>
    /// </summary>
    [Fact]
    public async Task Toggle_rows_describe_their_control()
    {
        await using var ctx = NewPageContext(SettingsClient(ValidDto()).Object);
        var page = RenderPage(ctx);

        var field = page.Find("#ss-desc-require2fa").Closest(".odc-sfield")!;
        var toggle = field.QuerySelector("input")!;
        Assert.True(toggle.GetAttribute("aria-describedby") is not null, field.OuterHtml);
        Assert.Contains("ss-desc-require2fa", toggle.GetAttribute("aria-describedby")!.Split(' '));
    }
}
