using System.Net;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using MudBlazor;
using Odyssey.ApiClient;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Pages.Finance;
using Odyssey.Client.Services;
using Odyssey.Dtos;
using Odyssey.Dtos.Application;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Finance;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// The Analyze affordance's dependence on the live switch (issue #439, AC 53–54), rendered. With analysis
/// switched off the old sequence let a user pick a document, read the disclosure, affirm it and only then
/// receive a <c>503</c> — collecting a consent for a transfer that could never happen. So the menu item is
/// withheld entirely unless the disclosure resolved AND says the switch is on; an unresolved fetch is never a
/// green light. (The re-prompt after a <c>409 disclosure_changed</c> is rendered in
/// <see cref="FileAnalysisQueuedDialogTests"/>, and the cache's fallback in <see cref="FileAnalysisConsentPanelTests"/>.)
/// </summary>
public sealed class FileAnalysisRuntimeSwitchTests : IAsyncDisposable
{
    static FileAnalysisRuntimeSwitchTests() => BunitContext.DefaultWaitTimeout = TimeSpan.FromSeconds(10);

    private static readonly Guid AccountId = Guid.Parse("43434343-0000-0000-0000-000000000001");

    private readonly BunitContext ctx = FileDetailsTestServices.NewContext();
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
        ctx.Services.AddSingleton(FileDetailsTestServices.SignedInWith(PermissionClaims.FilesRead, PermissionClaims.FilesUpdate));
        ctx.Services.AddSingleton(Mock.Of<IClipboardService>());
        ctx.Services.AddFileDetails();
    }

    public async ValueTask DisposeAsync() => await ctx.DisposeAsync();

    private static ExistingAccountFile Statement(FileType type = FileType.Statement) => new()
    {
        Id = Guid.Parse("43434343-0000-0000-0000-000000000003"),
        AccountId = AccountId,
        AttachedAtUtc = new DateTime(2026, 8, 31, 12, 0, 0, DateTimeKind.Utc),
        FileMetadata = new ExistingFileMetadata
        {
            Id = Guid.Parse("43434343-0000-0000-0000-000000000002"),
            FileName = "statement.pdf",
            ContentType = "application/pdf",
            SizeBytes = 25_800,
            UploadedAtUtc = new DateTime(2026, 8, 31, 12, 0, 0, DateTimeKind.Utc),
            FileType = type,
        },
    };

    /// <summary>Renders the section (interactive, so its init loads the availability), runs that load once more, and opens the row's menu.</summary>
    private async Task<List<string>> MenuLabelsAsync(bool resolved, bool enabled, Action? before = null)
    {
        disclosures.SetupGet(d => d.IsResolved).Returns(resolved);
        disclosures.Setup(d => d.GetAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(FileAnalysisDisclosureCache.Fallback with { Enabled = enabled });
        ctx.Render<MudDialogProvider>();
        var popover = ctx.Render<MudPopoverProvider>();
        var section = ctx.Render<AccountFilesSection>(p => p
            .Add(s => s.AccountId, AccountId)
            .Add(s => s.Chrome, false)
            .Add(s => s.CanAnalyze, true)
            .Add(s => s.AccountName, "Checking"));
        section.WaitForAssertion(() => Assert.Contains("statement.pdf", section.Markup, StringComparison.Ordinal));
        await section.InvokeAsync(() => ComponentState.Call(section.Instance, "LoadAnalysisAvailabilityAsync"));
        section.Render();
        if (before is not null)
        {
            await section.InvokeAsync(before);
        }

        await section.InvokeAsync(() => section.Find("button[aria-label^='Actions for file']").Click());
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

    [Fact]
    public async Task TheAnalyzeItem_IsOffered_OnlyForAStatement()
    {
        accounts.Setup(a => a.ListFilesAsync(AccountId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<List<ExistingAccountFile>>.Success([Statement(FileType.Tax)], HttpStatusCode.OK));

        Assert.DoesNotContain("Analyze", await MenuLabelsAsync(resolved: true, enabled: true));
    }

    /// <summary>A statement retyped after its analysis ran keeps the way back to that analysis; only a new one is withheld.</summary>
    [Theory]
    [InlineData(FileAnalysisJobStatus.Running, 0, "View progress")]
    [InlineData(FileAnalysisJobStatus.Completed, 3, "Resume review")]
    [InlineData(FileAnalysisJobStatus.Failed, 0, "View result")]
    public async Task ARetypedFile_KeepsItsAnalysis_WithoutAnalyze(FileAnalysisJobStatus status, int pending, string item)
    {
        accounts.Setup(a => a.ListFilesAsync(AccountId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<List<ExistingAccountFile>>.Success([Statement(FileType.Tax)], HttpStatusCode.OK));
        accounts.Setup(a => a.GetResumableAnalysisJobsAsync(AccountId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<List<ResumableAnalysisSummary>>.Success(
                [new ResumableAnalysisSummary(Statement().FileMetadata.Id, Guid.NewGuid(), status, null, pending, pending)], HttpStatusCode.OK));

        var labels = await MenuLabelsAsync(resolved: true, enabled: true);

        Assert.Contains(item, labels);
        Assert.DoesNotContain("Analyze", labels);
    }

    [Fact]
    public async Task TheAnalyzeItem_Appears_WhenTheFileBecomesAStatement()
    {
        accounts.Setup(a => a.ListFilesAsync(AccountId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<List<ExistingAccountFile>>.Success([Statement(FileType.Tax)], HttpStatusCode.OK));

        var labels = await MenuLabelsAsync(resolved: true, enabled: true, () => ctx.Services.GetRequiredService<FileUpdateFeed>()
            .Publish(FileDetailsTestServices.Metadata(Statement().FileMetadata.Id, "statement.pdf", FileType.Statement)));

        Assert.Contains("Analyze", labels);
    }

    /// <summary>An unresolved disclosure leaves the affordance withheld, even if the served object says "on".</summary>
    [Fact]
    public async Task TheAnalyzeItem_IsWithheld_WhenTheDisclosureNeverResolved()
    {
        var labels = await MenuLabelsAsync(resolved: false, enabled: true);

        Assert.DoesNotContain("Analyze", labels);
    }
}
