using System.Net;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Odyssey.ApiClient;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Pages.Finance;
using Odyssey.Dtos.Finance;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// The budget's transaction list bounds its period by whole days (issue #238). The server's budget count reads
/// the whole end day, while <c>GET /api/transactions?to=</c> is an inclusive instant, so the section must ask for
/// the end day's last instant: its midnight would list fewer rows than the header counts. The server half is
/// exercised over HTTP by <c>BudgetPeriodApiTests</c>.
/// </summary>
public class BudgetTransactionsSectionTests
{
    static BudgetTransactionsSectionTests() => BunitContext.DefaultWaitTimeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task The_fetch_covers_the_whole_first_and_last_day_of_the_period()
    {
        DateTime? from = null;
        DateTime? to = null;
        var transactions = new Mock<ITransactionsApiClient>();
        transactions.Setup(t => t.ListAllAsync(
                It.IsAny<string?>(), It.IsAny<IReadOnlyCollection<string>?>(), It.IsAny<IReadOnlyCollection<string>?>(),
                It.IsAny<IReadOnlyCollection<string>?>(), It.IsAny<IReadOnlyCollection<string>?>(), It.IsAny<IReadOnlyCollection<string>?>(),
                It.IsAny<DateTime?>(), It.IsAny<DateTime?>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Callback((string? _, IReadOnlyCollection<string>? _, IReadOnlyCollection<string>? _, IReadOnlyCollection<string>? _,
                IReadOnlyCollection<string>? _, IReadOnlyCollection<string>? _, DateTime? f, DateTime? t, string? _, string? _, CancellationToken _) =>
                (from, to) = (f, t))
            .ReturnsAsync(ApiResult<List<ExistingTransaction>>.Success([], HttpStatusCode.OK));

        await using var ctx = PageTestContext.Create();
        ctx.Services.AddSingleton(transactions.Object);

        // A period picked with a time of day on both ends, as a stored budget can carry.
        ctx.Render<BudgetTransactionsSection>(p => p
            .Add(s => s.StartDate, new DateTime(2026, 3, 1, 9, 30, 0))
            .Add(s => s.EndDate, new DateTime(2026, 3, 31, 0, 0, 0))
            .Add(s => s.TagIds, [Guid.NewGuid()]));

        await WaitUntil(() => to is not null);
        Assert.Equal(new DateTime(2026, 3, 1), from);

        // A transaction at 18:00 on the last day is in the budget's count, so it must be in the list.
        Assert.True(to >= new DateTime(2026, 3, 31, 18, 0, 0));
        Assert.True(to < new DateTime(2026, 4, 1));
        Assert.Equal(new DateTime(2026, 3, 31, 23, 59, 59).AddTicks(TimeSpan.TicksPerSecond - TimeSpan.TicksPerMicrosecond), to);
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + BunitContext.DefaultWaitTimeout;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "The section never asked for its transactions.");
            await Task.Delay(10);
        }
    }
}
