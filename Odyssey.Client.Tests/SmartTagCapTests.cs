using System.Net;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using MudBlazor;
using Odyssey.ApiClient;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Components;
using Odyssey.Client.Pages.Finance;
using Odyssey.Client.Services;
using Odyssey.Dtos;
using Odyssey.Dtos.Application;
using Odyssey.Dtos.Finance;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// The per-account smart-tag cap (issue #434 key 15, issue #166) on the account host, the adder's popover, and the
/// limits cache, rendered. The contract host's cap, its degraded read and its own cache are covered in
/// <see cref="ContractSmartTagSurfaceTests"/>; the rule that no page restates the cap stays a source-lint in
/// <see cref="SmartTagCapSourceTests"/>.
/// </summary>
public class SmartTagCapTests
{
    private static readonly Guid AccountId = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid RentTagId = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000002");
    private static readonly Guid UtilitiesTagId = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000003");

    /// <summary>
    /// The account host pre-checks against the cap the cache reads from the server, and names it. The cap under test
    /// is deliberately not the shipped default, so a section that assumed the default could not pass.
    /// </summary>
    [Fact]
    public async Task At_the_live_account_cap_the_bar_and_the_adder_name_the_effective_number()
    {
        await using var ctx = PageTestContext.Create();
        var (cut, limits) = RenderAccountSection(ctx, liveCap: 2);

        limits.Verify(l => l.GetAsync(It.IsAny<CancellationToken>()), Times.AtLeastOnce);
        const string Note = "Watching the maximum of 2 tags — remove one to add another.";
        var advisory = cut.Find(".odc-smarttags-advisory");
        Assert.Equal(Note, advisory.TextContent.Trim());
        Assert.Equal("status", advisory.GetAttribute("role"));
        var adder = cut.FindComponent<AccountSmartTagAdder>().Instance;
        Assert.True(adder.AtCap);
        Assert.Equal(Note, adder.FootNote);
    }

    [Fact]
    public async Task Below_the_live_account_cap_the_section_blocks_nothing_and_says_nothing()
    {
        await using var ctx = PageTestContext.Create();
        var (cut, _) = RenderAccountSection(ctx, liveCap: 3);

        Assert.Empty(cut.FindAll(".odc-smarttags-advisory"));
        var adder = cut.FindComponent<AccountSmartTagAdder>().Instance;
        Assert.False(adder.AtCap);
        Assert.Null(adder.FootNote);
    }

    /// <summary>
    /// The adder's popover is a labelled panel of real checkboxes, not a listbox: its rows are reached by Tab with no
    /// roving tabindex, so <c>role="listbox"</c> would name a widget that is not there (WCAG 1.3.1, 4.1.2). It is named
    /// once, on the panel, with no second labelled group inside it to read the name twice (issue #255). Its copy of
    /// the cap advisory appears in response to the add that reached the cap, so it is a status message (WCAG 4.1.3).
    /// </summary>
    [Fact]
    public async Task The_opened_adder_is_a_labelled_checkbox_panel_whose_cap_note_is_a_status()
    {
        await using var ctx = PageTestContext.Create();
        var cut = ctx.Render(b =>
        {
            b.OpenComponent<MudPopoverProvider>(0);
            b.CloseComponent();
            b.OpenComponent<AccountSmartTagAdder>(1);
            b.AddComponentParameter(2, nameof(AccountSmartTagAdder.Options), (IReadOnlyList<OdsOption>)[new("a", "Alpha"), new("b", "Bravo")]);
            b.AddComponentParameter(3, nameof(AccountSmartTagAdder.SelectedIds), (IReadOnlyCollection<string>)["a"]);
            b.AddComponentParameter(4, nameof(AccountSmartTagAdder.AtCap), true);
            b.AddComponentParameter(5, nameof(AccountSmartTagAdder.FootNote), "Watching the maximum of 1 tag.");
            b.AddComponentParameter(6, nameof(AccountSmartTagAdder.GroupLabel), "Tags to watch");
            b.CloseComponent();
        });

        cut.Find("button.odc-smarttags-add").Click();

        var panel = cut.WaitForElement("[role=dialog]");
        Assert.Equal("Tags to watch", panel.GetAttribute("aria-label"));
        Assert.Empty(panel.QuerySelectorAll("[role=listbox], [role=option], [role=group], [aria-multiselectable]"));
        var boxes = panel.QuerySelectorAll("input[type=checkbox]");
        Assert.Equal(2, boxes.Length);
        Assert.True(boxes[1].HasAttribute("disabled"));
        var note = panel.QuerySelector(".odc-smarttags-cap")!;
        Assert.Equal("status", note.GetAttribute("role"));
        Assert.Equal("Watching the maximum of 1 tag.", note.TextContent.Trim());
    }

    /// <summary>
    /// The cache cannot fail, so the section has no disable-on-failure branch: a refused read (the API client turns a
    /// transport failure into one too) answers the shipped default, which is the shared constant the migration seeds
    /// and the server's range names.
    /// </summary>
    [Fact]
    public async Task The_account_limits_cache_answers_the_live_value_and_falls_back_to_the_shared_default()
    {
        Assert.Equal(SystemSettingsDefaults.AccountMaxSmartTagsPerAccount, AccountLimitsCache.Fallback.MaxSmartTagsPerAccount);
        Assert.Equal(SystemSettingsDefaults.ContractMaxSmartTagsPerContract, ContractLimitsCache.FallbackMaxSmartTagsPerContract);

        var live = new Mock<IAreaLimitsApiClient<AccountLimitsDto>>();
        live.Setup(a => a.GetAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<AccountLimitsDto>.Success(new AccountLimitsDto { MaxSmartTagsPerAccount = 7 }, HttpStatusCode.OK));
        Assert.Equal(7, (await new AccountLimitsCache(live.Object).GetAsync()).MaxSmartTagsPerAccount);

        var refused = new Mock<IAreaLimitsApiClient<AccountLimitsDto>>();
        refused.Setup(a => a.GetAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<AccountLimitsDto>.Failure(HttpStatusCode.InternalServerError, new ApiProblem { Detail = "boom" }));
        Assert.Same(AccountLimitsCache.Fallback, await new AccountLimitsCache(refused.Object).GetAsync());
    }

    private static (IRenderedComponent<AccountSmartTagsSection> Cut, Mock<IAccountLimitsCache> Limits) RenderAccountSection(
        BunitContext ctx, int liveCap)
    {
        // The section's first load stays off; its public reload is the retry path the tests drive.
        ctx.UseInteractivity(false);
        ExistingTransactionTag[] watched =
        [
            new() { TransactionTagId = RentTagId, Name = "Rent", Archived = null },
            new() { TransactionTagId = UtilitiesTagId, Name = "Utilities", Archived = null },
        ];

        var accounts = new Mock<IAccountsApiClient> { DefaultValueProvider = new PageTestContext.EmptySuccess() };
        accounts.Setup(a => a.ListSmartTagsAsync(AccountId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<List<ExistingTransactionTag>>.Success([.. watched], HttpStatusCode.OK));
        var reference = new Mock<IReferenceDataCache> { DefaultValueProvider = new PageTestContext.EmptySuccess() };
        reference.Setup(r => r.TransactionTagsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(watched);
        var limits = new Mock<IAccountLimitsCache>();
        limits.Setup(l => l.GetAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AccountLimitsDto { MaxSmartTagsPerAccount = liveCap });

        ctx.Services.AddSingleton(accounts.Object);
        ctx.Services.AddSingleton(reference.Object);
        ctx.Services.AddSingleton(limits.Object);

        var cut = ctx.Render<AccountSmartTagsSection>(p => p
            .Add(s => s.Host, SmartTagHost.Account)
            .Add(s => s.SubjectId, AccountId)
            .Add(s => s.Chrome, false)
            .Add(s => s.CanWrite, true)
            .Add(s => s.FormatMoney, (decimal v, string? _) => v.ToString(System.Globalization.CultureInfo.InvariantCulture)));

        // OnInitializedAsync early-returns in a non-interactive render; the section's public reload is its own retry path.
        cut.InvokeAsync(() => cut.Instance.ReloadAsync()).GetAwaiter().GetResult();
        return (cut, limits);
    }
}
