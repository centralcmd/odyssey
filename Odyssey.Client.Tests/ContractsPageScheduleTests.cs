using System.Net;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Odyssey.ApiClient;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Components;
using Odyssey.Client.Pages.Finance;
using Odyssey.Dtos;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Finance;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>Scheduled transactions on the contracts page itself: when the schedule is read and who gets which item (issue #777).</summary>
public sealed class ContractsPageScheduleTests
{
    static ContractsPageScheduleTests() => BunitContext.DefaultWaitTimeout = TimeSpan.FromSeconds(10);

    private static readonly Guid ContractId = Guid.NewGuid();

    private const string Schedule = "Scheduled transactions";
    private const string Again = "Create payments again";

    private static (IRenderedComponent<DialogProvidersHost> Cut, Mock<IContractsApiClient> Client) Render(
        BunitContext ctx, ExistingContractTransactionSchedule schedule)
    {
        var client = new Mock<IContractsApiClient> { DefaultValueProvider = new PageTestContext.EmptySuccess() };
        var row = new ContractListItem { ContractId = ContractId, Name = "Apartment Lease", Status = ContractStatus.Active };
        client.SetReturnsDefault(Task.FromResult(ApiResult<List<ContractListItem>>.Success([row], HttpStatusCode.OK)));
        client.SetReturnsDefault(Task.FromResult(ApiResult<PagedResult<ContractListItem>>.Success(
            new PagedResult<ContractListItem> { Items = [row], TotalCount = 1, Limit = 50 }, HttpStatusCode.OK)));
        client.Setup(c => c.GetAsync(ContractId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ExistingContract { ContractId = ContractId, Name = "Apartment Lease", Status = ContractStatus.Active, CreatedAtUtc = DateTime.UtcNow });
        client.Setup(c => c.GetTransactionScheduleAsync(ContractId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<ExistingContractTransactionSchedule>.Success(schedule, HttpStatusCode.OK));
        ctx.Services.AddSingleton(client.Object);

        var cut = ctx.Render<DialogProvidersHost>(p => p.AddChildContent<ContractsPage>());
        cut.WaitForAssertion(() => Assert.Contains("Copy ID", Labels(cut)));
        return (cut, client);
    }

    private static OdsMenu Menu(IRenderedComponent<DialogProvidersHost> cut) =>
        cut.FindComponents<OdsMenu>().Single(m => m.Instance.TriggerId == $"con-{ContractId}-menu").Instance;

    private static IReadOnlyList<string?> Labels(IRenderedComponent<DialogProvidersHost> cut) =>
        cut.FindComponents<OdsMenu>().Any(m => m.Instance.TriggerId == $"con-{ContractId}-menu")
            ? [.. Menu(cut).Items.Select(i => i.Label)]
            : [];

    private static Task Choose(IRenderedComponent<DialogProvidersHost> cut, string label) =>
        cut.InvokeAsync(() => Menu(cut).Items.Single(i => i.Label == label).OnClick.InvokeAsync());

    private static ExistingContractTransactionSchedule On(bool more = true) => new()
    {
        ContractId = ContractId,
        Enabled = true,
        GeneratedThrough = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(more ? 30 : 0),
        Version = Guid.NewGuid(),
        Series = [new ContractScheduleSeries { TermId = Guid.NewGuid(), Label = "Rent" }],
    };

    [Fact]
    public async Task The_schedule_is_read_when_the_record_opens_and_not_before()
    {
        await using var ctx = PageTestContext.Create(PermissionClaims.ContractsRead, PermissionClaims.ContractsUpdate, PermissionClaims.TransactionsCreate);
        var (cut, client) = Render(ctx, On());

        client.Verify(c => c.GetTransactionScheduleAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        Assert.Contains(Schedule, Labels(cut));
        // The list does not carry the schedule, so what can be created again is not known yet.
        Assert.DoesNotContain(Again, Labels(cut));

        await Choose(cut, Schedule);

        cut.WaitForAssertion(() => Assert.Single(cut.FindComponents<ContractScheduleSection>()));
        cut.WaitForAssertion(() => Assert.Contains(Again, Labels(cut)));
        var dialog = Assert.Single(cut.FindComponents<ContractScheduleDialog>()).Instance;
        Assert.True(dialog.Open);
        Assert.Equal($"con-{ContractId}-menu con-{ContractId}-schedule", dialog.ReturnFocusToId);
    }

    [Theory]
    [InlineData(PermissionClaims.ContractsUpdate)]
    [InlineData(PermissionClaims.TransactionsCreate)]
    public async Task One_of_the_two_claims_is_not_enough(string claim)
    {
        await using var ctx = PageTestContext.Create(PermissionClaims.ContractsRead, claim);
        var (cut, _) = Render(ctx, On());

        Assert.DoesNotContain(Schedule, Labels(cut));
        Assert.DoesNotContain(Again, Labels(cut));
    }

    [Fact]
    public async Task With_nothing_left_to_come_nothing_can_be_created_again()
    {
        await using var ctx = PageTestContext.Create(PermissionClaims.ContractsRead, PermissionClaims.ContractsUpdate, PermissionClaims.TransactionsCreate);
        var (cut, _) = Render(ctx, On(more: false));

        await Choose(cut, Schedule);

        cut.WaitForAssertion(() => Assert.Equal("On", cut.FindComponent<ContractScheduleSection>().FindComponent<OdsSectionDivider>().Instance.Meta));
        Assert.DoesNotContain(Again, Labels(cut));
    }

    [Fact]
    public async Task A_save_shows_in_the_section_without_another_read()
    {
        await using var ctx = PageTestContext.Create(PermissionClaims.ContractsRead, PermissionClaims.ContractsUpdate, PermissionClaims.TransactionsCreate);
        var (cut, _) = Render(ctx, On());
        await Choose(cut, Schedule);
        var saved = On();
        saved.AheadDays = 365;

        await cut.InvokeAsync(() => cut.FindComponent<ContractScheduleDialog>().Instance.OnApplied.InvokeAsync(saved));

        cut.WaitForAssertion(() =>
        {
            var text = cut.FindComponent<ContractScheduleSection>().Markup;
            Assert.Contains("365 days", text, StringComparison.Ordinal);
            Assert.Contains("Creating transactions. This can take a minute.", text, StringComparison.Ordinal);
        });
        cut.WaitForAssertion(() => Assert.Contains("Apartment Lease. Creating transactions.", cut.Markup, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Deleting_asks_first_and_takes_the_record_off_the_list()
    {
        await using var ctx = PageTestContext.Create(PermissionClaims.ContractsRead, PermissionClaims.ContractsDelete);
        var (cut, client) = Render(ctx, On());

        await Choose(cut, "Delete");
        cut.WaitForAssertion(() => Assert.True(cut.FindComponent<DeleteContractDialog>().Instance.Open));
        client.Verify(c => c.DeleteAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);

        cut.FindAll(".con-del-dialog button").Single(b => b.TextContent.Trim().EndsWith("Delete contract", StringComparison.Ordinal)).Click();

        cut.WaitForAssertion(() => client.Verify(c => c.DeleteAsync(ContractId, It.IsAny<CancellationToken>()), Times.Once));
        cut.WaitForAssertion(() => Assert.Empty(Labels(cut)));
    }
}
