using System.Text.RegularExpressions;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using Odyssey.Client.Components;
using Odyssey.Client.Pages.Finance;
using Odyssey.Dtos.Finance;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// The contract record card's derived tone: the headline figure reads one colour, taken from the
/// headline's own urgency where it has one and from the status chip otherwise. The header mark does NOT
/// follow it — the design system retired that tint, so the mark reads the type accent.
/// </summary>
[Trait("Category", "SourceLint")]
public class ContractCardToneTests
{
    [Theory]
    [InlineData(ContractStatus.Active, OdsRecordFigureTone.Income)]
    [InlineData(ContractStatus.Upcoming, OdsRecordFigureTone.Info)]
    [InlineData(ContractStatus.Expired, OdsRecordFigureTone.Expense)]
    [InlineData(ContractStatus.Paused, OdsRecordFigureTone.Pending)]
    [InlineData(ContractStatus.Ready, OdsRecordFigureTone.Pending)]
    // An outline status has no hue of its own, so it reads muted rather than in the default ink.
    [InlineData(ContractStatus.Draft, OdsRecordFigureTone.Muted)]
    [InlineData(ContractStatus.Archived, OdsRecordFigureTone.Muted)]
    public void Without_a_headline_urgency_the_figure_takes_the_status_tone(ContractStatus status, OdsRecordFigureTone expected)
    {
        Assert.Equal(expected, ContractCardTone.Headline("", status));
    }

    [Theory]
    [InlineData("expired", OdsRecordFigureTone.Expense)]
    [InlineData("soon", OdsRecordFigureTone.Pending)]
    [InlineData("paused", OdsRecordFigureTone.Pending)]
    public void A_headline_urgency_outranks_the_status_tone(string cls, OdsRecordFigureTone expected)
    {
        // Active would otherwise read income: the headline's own reading wins.
        Assert.Equal(expected, ContractCardTone.Headline(cls, ContractStatus.Active));
    }

    [Fact]
    public void An_unknown_status_falls_back_to_muted()
    {
        Assert.Equal(OdsRecordFigureTone.Muted, ContractCardTone.Headline("", (ContractStatus)999));
    }

    [Theory]
    [InlineData(false, "con-card")]
    [InlineData(true, "con-card con-unsigned")]
    public void The_card_class_carries_only_the_unsigned_modifier(bool unsigned, string expected)
    {
        Assert.Equal(expected, ContractCardTone.CardClass(unsigned));
    }

    [Fact]
    public void The_header_mark_takes_no_status_tint()
    {
        // The design system dropped the rule that repainted the mark with the figure's tone; a returning
        // con-tone rule would silently override the type accent the mark now reads.
        var css = File.ReadAllText(Path.Combine(ClientSource.Root, "wwwroot", "css", "odyssey-components.css"));
        Assert.DoesNotContain("con-tone", css, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(ContractStatus.Active, OdsInfoTileTone.Income)]
    [InlineData(ContractStatus.Paused, OdsInfoTileTone.Income)]
    [InlineData(ContractStatus.Upcoming, OdsInfoTileTone.Income)]
    // A signature on an agreement that has ended is history, not good news.
    [InlineData(ContractStatus.Expired, OdsInfoTileTone.Default)]
    [InlineData(ContractStatus.Archived, OdsInfoTileTone.Default)]
    public void The_signed_tile_drops_its_tone_once_the_contract_has_ended(ContractStatus status, OdsInfoTileTone expected)
    {
        Assert.Equal(expected, ContractCardTone.Signed(status));
    }

    [Fact]
    public void The_card_reads_its_tones_from_the_helper()
    {
        var markup = File.ReadAllText(Path.Combine(ClientSource.Root, "Pages", "Finance", "ContractsPage.razor"));
        Assert.Contains("ContractCardTone.Headline(headline.Cls, c.Status)", markup);
        Assert.Contains("FigureTone=\"@figureTone\"", markup);
        Assert.Contains("Tone=\"@ContractCardTone.Signed(detail.Status)\"", markup);
    }

    [Theory]
    [InlineData(OdsRecordFigureTone.Info, "info")]
    [InlineData(OdsRecordFigureTone.Muted, "muted")]
    public void The_new_figure_tones_reach_the_rendered_figure(OdsRecordFigureTone tone, string cssClass)
    {
        using var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();

        var cut = ctx.Render<OdsRecordCard>(p => p
            .Add(c => c.Name, "Record")
            .Add(c => c.FigureTone, tone)
            .Add(c => c.Figure, b => b.AddContent(0, "Dec 19, 2026")));

        Assert.Contains(cssClass, cut.Find(".odc-record-value").ClassList);
    }
}
