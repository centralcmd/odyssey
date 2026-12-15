using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using MudBlazor;
using Odyssey.Client.Services;
using Odyssey.Dtos.Authorization;
using Odyssey.Client.Components;
using Odyssey.Client.Pages.Finance;
using Odyssey.Dtos.Finance;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// The Properties page's missing-exchange-rate signal: the Accounts pattern applied to the estimated
/// value total. The rows come from <see cref="PropertyValueSummary.UnconvertedProperties"/>, so these
/// pin what the page does with them — which rows it keeps and what the copy says.
/// </summary>
public class PropertyRateGapTests
{
    private static readonly Guid Cabin = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Boat = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private static PropertySummary Summary(params UnconvertedProperty[] gaps) => new()
    {
        Value = new PropertyValueSummary { BaseCurrency = "USD", UnconvertedProperties = [.. gaps] },
    };

    private static UnconvertedProperty Gap(Guid id, string name, string currency) =>
        new() { PropertyId = id, Name = name, CurrencyCode = currency };

    /// <summary>
    /// A row naming a property the filtered list is not showing is dropped: its View would scroll to
    /// nothing, silently, since the jump's scroll is best-effort.
    /// </summary>
    [Fact]
    public void Rate_gaps_keep_only_properties_the_list_is_showing()
    {
        var summary = Summary(Gap(Cabin, "Cabin", "NOK"), Gap(Boat, "Boat", "EUR"));

        var gaps = PropertiesPage.RateGaps(summary, new HashSet<Guid> { Cabin }).ToList();

        Assert.Equal(["Cabin"], gaps.Select(g => g.Name));
    }

    /// <summary>
    /// Without <c>properties.estimates.read</c> the value block is null, and so is every row: a caller
    /// who cannot see values is never told one is missing. No summary yet reads the same.
    /// </summary>
    [Fact]
    public void Rate_gaps_are_empty_without_a_value_block()
    {
        var listed = new HashSet<Guid> { Cabin };

        Assert.Empty(PropertiesPage.RateGaps(new PropertySummary { Value = null }, listed));
        Assert.Empty(PropertiesPage.RateGaps(null, listed));
    }

    /// <summary>
    /// Each gap becomes one ungrouped WARNING row — the only kind this panel carries — led by the
    /// property's name, with the base-currency copy and a View bound to that property's id.
    /// </summary>
    [Fact]
    public async Task Rate_gap_problems_are_ungrouped_warning_rows()
    {
        Guid? viewed = null;

        var row = Assert.Single(PropertiesPage.RateGapProblems(
            Summary(Gap(Cabin, "Cabin", "NOK")), new HashSet<Guid> { Cabin },
            id => EventCallback.Factory.Create(this, () => viewed = id)));

        Assert.Null(row.Group);
        Assert.Equal(PageHeaderSeverity.Warning, row.Severity);
        Assert.Equal("Cabin", row.Lead);
        Assert.Equal("No NOK → USD rate, so this property is left out of the estimated value total.", row.Message);
        await row.OnView.InvokeAsync();
        Assert.Equal(Cabin, viewed);
    }

    /// <summary>
    /// The page composes the signal: an "Attention" button whose open state persists with the rest of
    /// the page state, a View that opens and scrolls to the record, and the chip and alert on the record
    /// with the fix routed to Exchange rates. Read from source because the page needs a full service
    /// graph to render.
    /// </summary>
    [Fact]
    public async Task The_properties_page_wires_the_missing_rate_signal_chip_and_alert()
    {
        await using var ctx = PageTestContext.Create(PermissionClaims.PropertiesEstimatesRead);
        // The page's own load stays off: the test sets the state that load would have produced.
        ctx.UseInteractivity(false);
        var scroll = new Mock<IScrollManager>();
        ctx.Services.AddSingleton(scroll.Object);
        var pageState = new Mock<IPageStateService>();
        ctx.Services.AddSingleton(pageState.Object);

        // What the browser-only initialiser would have loaded: two properties, the cabin's in a currency with no rate.
        var page = ctx.Render<PropertiesPage>();
        ComponentState.Set(page.Instance, "_isLoading", false);
        ComponentState.Set(page.Instance, "_canReadEstimates", true);
        ComponentState.Set(page.Instance, "_properties", new List<ExistingProperty> { Property(Cabin, "Cabin", "NOK"), Property(Boat, "Boat", "USD") });
        ComponentState.Set(page.Instance, "_summary", Summary(Gap(Cabin, "Cabin", "NOK")));
        page.Render();

        // The header's Attention rollup names the cabin alone.
        var signal = page.Find(".ph-signal-btn");
        Assert.Contains("Attention", signal.TextContent, StringComparison.Ordinal);
        var row = Assert.Single(page.FindAll(".signal-row"));
        Assert.Contains("Cabin.", row.TextContent, StringComparison.Ordinal);

        // Only the cabin's card wears the No rate flag; the open card states the problem and its fix.
        var cabin = page.Find($"#prop-{Cabin}");
        Assert.Contains("No rate", cabin.QuerySelector(".acct-flag")!.TextContent, StringComparison.Ordinal);
        Assert.Null(page.Find($"#prop-{Boat}").QuerySelector(".acct-flag"));

        // View opens the cabin's record and scrolls to it.
        row.QuerySelector("button.alert-fix")!.Click();
        scroll.Verify(s => s.ScrollIntoViewAsync($"#prop-{Cabin}", ScrollBehavior.Smooth), Times.Once);
        page.WaitForAssertion(() => Assert.NotNull(page.Find($"#prop-{Cabin}").QuerySelector(".odc-problem-cta")));

        // The alert's fix goes to the Exchange rates page.
        var cta = page.Find($"#prop-{Cabin} .odc-problem-cta");
        Assert.Contains("Set exchange rate", cta.TextContent, StringComparison.Ordinal);
        cta.Click();
        Assert.EndsWith("/exchange-rates", ctx.Services.GetRequiredService<NavigationManager>().Uri, StringComparison.Ordinal);

        // Closing the rollup is kept in the page state.
        await page.InvokeAsync(() => page.Find(".ph-signal-btn").Click());
        var save = Assert.Single(pageState.Invocations, i => i.Method.Name == nameof(IPageStateService.QueueSave));
        Assert.Equal("properties-page", save.Arguments[0]);
        Assert.False(ComponentState.Property<bool>(save.Arguments[1]!, "ProblemsOpen"));
    }

    private static ExistingProperty Property(Guid id, string name, string currency) =>
        new() { PropertyId = id, Name = name, Description = "", CurrencyCode = currency };

    [Fact]
    public void Rate_gap_copy_names_the_pair_and_what_was_left_out()
    {
        var gap = Gap(Cabin, "Cabin", "NOK");

        Assert.Equal(
            "No NOK → USD rate, so this property is left out of the estimated value total.",
            PropertiesPage.RateGapSummary(gap, "USD"));
        var detail = PropertiesPage.RateGapDetail(gap, "USD");
        Assert.Contains("main currency (USD)", detail, StringComparison.Ordinal);
        Assert.Contains("no NOK → USD rate stored", detail, StringComparison.Ordinal);
    }
}
