using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using MudBlazor.Services;
using Odyssey.Client.Components;
using Odyssey.Client.Pages.Finance;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// CurrencySettingsDialog (design system · Dashboard · CurrencyDialog), the allocation donuts' settings: it
/// opens on the currency in force, names the main currency as the default, and Apply hands the pick back.
/// </summary>
public class CurrencySettingsDialogTests
{
    public sealed class Host : ComponentBase
    {
        [Parameter] public string Value { get; set; } = "NOK";
        [Parameter] public string? MainCurrency { get; set; } = "NOK";
        [Parameter] public List<string> Applied { get; set; } = [];
        [Parameter] public List<bool> OpenChanges { get; set; } = [];
        [Parameter] public bool Open { get; set; } = true;

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenComponent<MudDialogProvider>(0);
            builder.CloseComponent();
            builder.OpenComponent<MudPopoverProvider>(1);
            builder.CloseComponent();
            builder.OpenComponent<CurrencySettingsDialog>(2);
            builder.AddComponentParameter(3, nameof(CurrencySettingsDialog.Title), "Allocation settings");
            builder.AddComponentParameter(4, nameof(CurrencySettingsDialog.Open), Open);
            builder.AddComponentParameter(5, nameof(CurrencySettingsDialog.Value), Value);
            builder.AddComponentParameter(6, nameof(CurrencySettingsDialog.Options),
                (IReadOnlyList<OdsOption>)[new OdsOption("NOK", "Norwegian krone"), new OdsOption("EUR", "Euro")]);
            builder.AddComponentParameter(7, nameof(CurrencySettingsDialog.MainCurrencyCode), MainCurrency);
            builder.AddComponentParameter(8, nameof(CurrencySettingsDialog.OnApply),
                EventCallback.Factory.Create<string>(this, c => Applied.Add(c)));
            builder.AddComponentParameter(9, nameof(CurrencySettingsDialog.OpenChanged),
                EventCallback.Factory.Create<bool>(this, o => OpenChanges.Add(o)));
            builder.CloseComponent();
        }
    }

    private static BunitContext NewContext()
    {
        var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();
        return ctx;
    }

    private static void Click(IRenderedComponent<Host> cut, string text) =>
        cut.FindAll("button").First(b => b.TextContent.Contains(text, StringComparison.Ordinal)).Click();

    [Fact]
    public async Task It_opens_on_the_currency_in_force_and_names_the_main_currency_as_the_default()
    {
        var ctx = NewContext();
        await using var _ = ctx;
        var cut = ctx.Render<Host>(p => p.Add(h => h.Value, "EUR"));

        var select = cut.FindComponent<OdsCurrencySelect>();
        Assert.Equal("Currency", select.Instance.Label);
        Assert.Equal("EUR", select.Instance.Value);
        Assert.Equal("Amounts are shown in this currency. Defaults to your main currency (NOK).", select.Instance.Help);
        Assert.Contains("Allocation settings", cut.Markup);
    }

    [Fact]
    public async Task Apply_hands_back_the_pick_and_closes()
    {
        var ctx = NewContext();
        await using var _ = ctx;
        var applied = new List<string>();
        var open = new List<bool>();
        var cut = ctx.Render<Host>(p => p.Add(h => h.Applied, applied).Add(h => h.OpenChanges, open));

        var select = cut.FindComponent<OdsCurrencySelect>();
        await cut.InvokeAsync(() => select.Instance.ValueChanged.InvokeAsync("EUR"));
        Click(cut, "Apply");

        Assert.Equal(["EUR"], applied);
        Assert.Equal([false], open);
    }

    [Fact]
    public async Task Cancel_hands_back_nothing()
    {
        var ctx = NewContext();
        await using var _ = ctx;
        var applied = new List<string>();
        var open = new List<bool>();
        var cut = ctx.Render<Host>(p => p.Add(h => h.Applied, applied).Add(h => h.OpenChanges, open));

        var select = cut.FindComponent<OdsCurrencySelect>();
        await cut.InvokeAsync(() => select.Instance.ValueChanged.InvokeAsync("EUR"));
        Click(cut, "Cancel");

        Assert.Empty(applied);
        Assert.Equal([false], open);
    }

    [Fact]
    public async Task Without_a_main_currency_the_help_names_no_default()
    {
        var ctx = NewContext();
        await using var _ = ctx;
        var cut = ctx.Render<Host>(p => p.Add(h => h.MainCurrency, null));

        Assert.Equal("Amounts are shown in this currency.", cut.FindComponent<OdsCurrencySelect>().Instance.Help);
    }

    // Cancel discards the draft because the dialog re-seeds it from Value each time it opens.
    [Fact]
    public async Task Reopening_after_a_cancelled_draft_starts_again_from_the_currency_in_force()
    {
        var ctx = NewContext();
        await using var _ = ctx;
        var cut = ctx.Render<Host>(p => p.Add(h => h.Value, "NOK"));

        var select = cut.FindComponent<OdsCurrencySelect>();
        await cut.InvokeAsync(() => select.Instance.ValueChanged.InvokeAsync("EUR"));
        Assert.Equal("EUR", cut.FindComponent<OdsCurrencySelect>().Instance.Value);

        cut.Render(p => p.Add(h => h.Open, false));
        cut.Render(p => p.Add(h => h.Open, true));

        Assert.Equal("NOK", cut.FindComponent<OdsCurrencySelect>().Instance.Value);
    }

    [Fact]
    public async Task Apply_with_no_currency_hands_back_nothing_and_closes()
    {
        var ctx = NewContext();
        await using var _ = ctx;
        var applied = new List<string>();
        var open = new List<bool>();
        var cut = ctx.Render<Host>(p => p.Add(h => h.Value, "").Add(h => h.Applied, applied).Add(h => h.OpenChanges, open));

        Click(cut, "Apply");

        Assert.Empty(applied);
        Assert.Equal([false], open);
    }
}
