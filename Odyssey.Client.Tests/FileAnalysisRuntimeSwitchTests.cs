using System.Net;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using MudBlazor;
using Odyssey.ApiClient;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Pages.Finance;
using Odyssey.Client.Services;
using Odyssey.Dtos.Application;
using Odyssey.Dtos.Finance;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// The Analyze affordance's dependence on the live switch (issue #439, AC 53–54), rendered. With analysis
/// switched off the old sequence let a user pick a document, read the disclosure, affirm it and only then
/// receive a <c>503</c> — collecting a consent for a transfer that could never happen. So the menu item is
/// withheld entirely unless the disclosure resolved AND says the switch is on; an unresolved fetch is never a
/// green light. (The re-prompt after a <c>409 disclosure_changed</c> is rendered in
/// <see cref="FileAnalysisQueuedDialogTests"/>.)
/// </summary>
public sealed class FileAnalysisRuntimeSwitchTests : IAsyncDisposable
{
    static FileAnalysisRuntimeSwitchTests() => BunitContext.DefaultWaitTimeout = TimeSpan.FromSeconds(10);

    private static readonly Guid AccountId = Guid.Parse("43434343-0000-0000-0000-000000000001");

    private readonly BunitContext ctx = FileHostSaveHarness.NewContext();
    private readonly Mock<IAccountsApiClient> accounts = new();
    private readonly Mock<IFileAnalysisDisclosureCache> disclosures = new();

    public FileAnalysisRuntimeSwitchTests()
    {
        ctx.UseInteractivity();
        accounts.Setup(a => a.ListFilesAsync(AccountId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<List<ExistingAccountFile>>.Success([Statement()], HttpStatusCode.OK));
        ctx.Services.AddSingleton(Mock.Of<IFilesApiClient>());
        ctx.Services.AddSingleton(accounts.Object);
        ctx.Services.AddSingleton(disclosures.Object);
        var uploadLimits = new Mock<IUploadLimitsCache>();
        uploadLimits.Setup(u => u.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync(UploadLimitsCache.Fallback);
        ctx.Services.AddSingleton(uploadLimits.Object);
        ctx.Services.AddSingleton(FileHostSaveHarness.SignedInWith());
    }

    public async ValueTask DisposeAsync() => await ctx.DisposeAsync();

    private static ExistingAccountFile Statement() => new()
    {
        Id = Guid.Parse("43434343-0000-0000-0000-000000000003"),
        AccountId = AccountId,
        AttachedAtUtc = new DateTime(2026, 8, 31, 12, 0, 0, DateTimeKind.Utc),
        FileType = AccountFileType.Statement,
        FileMetadata = new ExistingFileMetadata
        {
            Id = Guid.Parse("43434343-0000-0000-0000-000000000002"),
            FileName = "statement.pdf",
            ContentType = "application/pdf",
            SizeBytes = 25_800,
            UploadedAtUtc = new DateTime(2026, 8, 31, 12, 0, 0, DateTimeKind.Utc),
        },
    };

    /// <summary>Renders the section, runs its (browser-gated) availability load, and opens the row's menu.</summary>
    private async Task<List<string>> MenuLabelsAsync(bool resolved, bool enabled)
    {
        disclosures.SetupGet(d => d.IsResolved).Returns(resolved);
        disclosures.Setup(d => d.GetAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(FileAnalysisDisclosureCache.Fallback with { Enabled = enabled });
        ctx.Render<MudDialogProvider>();
        var popover = ctx.Render<MudPopoverProvider>();
        var section = ctx.Render<AccountFilesSection>(p => p
            .Add(s => s.AccountId, AccountId)
            .Add(s => s.Chrome, false)
            .Add(s => s.CanEdit, true)
            .Add(s => s.CanAnalyze, true)
            .Add(s => s.AccountName, "Checking"));
        section.WaitForAssertion(() => Assert.Contains("statement.pdf", section.Markup, StringComparison.Ordinal));
        await section.InvokeAsync(() => ComponentState.Call(section.Instance, "LoadAnalysisAvailabilityAsync"));
        section.Render();

        await section.InvokeAsync(() => section.Find("button[aria-label='Row actions']").Click());
        popover.WaitForElement("div.mud-menu-item");
        Assert.DoesNotContain("turned off", popover.Markup, StringComparison.OrdinalIgnoreCase);
        return popover.FindAll(".odc-menu-item-body > span:first-child").Select(e => e.TextContent.Trim()).ToList();
    }

    [Fact]
    public async Task TheAnalyzeItem_IsOffered_WhenTheResolvedSwitchIsOn()
    {
        var labels = await MenuLabelsAsync(resolved: true, enabled: true);

        Assert.Contains("Analyze", labels);
    }

    /// <summary>
    /// Off means absent, not dimmed with an explanation (Odyssey Design System · components/Menu): the consent
    /// gate is never opened for a transfer that cannot happen.
    /// </summary>
    [Fact]
    public async Task TheAnalyzeItem_IsWithheldEntirely_WhenTheLiveSwitchIsOff()
    {
        var labels = await MenuLabelsAsync(resolved: true, enabled: false);

        Assert.Contains("Edit", labels);
        Assert.DoesNotContain("Analyze", labels);
    }

    /// <summary>An unresolved disclosure leaves the affordance withheld, even if the served object says "on".</summary>
    [Fact]
    public async Task TheAnalyzeItem_IsWithheld_WhenTheDisclosureNeverResolved()
    {
        var labels = await MenuLabelsAsync(resolved: false, enabled: true);

        Assert.DoesNotContain("Analyze", labels);
    }

    /// <summary>
    /// <c>Fallback</c> is the last resort for a failed fetch and supplies display text only. Extending it with
    /// <c>Enabled = true</c> would turn a failed fetch into a green light — a change that would look like a
    /// harmless completeness fix.
    /// </summary>
    [Fact]
    public async Task AFailedFetch_ServesTheFallback_WhichIsNeverOn()
    {
        var api = new Mock<IFileAnalysisDisclosureApiClient>();
        api.Setup(a => a.GetAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<FileAnalysisDisclosureDto>.Failure(new HttpRequestException("offline")));
        var cache = new FileAnalysisDisclosureCache(api.Object);

        var served = await cache.GetAsync();

        Assert.Same(FileAnalysisDisclosureCache.Fallback, served);
        Assert.False(served.Enabled);
        Assert.False(cache.IsResolved);
    }
}
