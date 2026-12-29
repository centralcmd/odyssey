using System.Net;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using MudBlazor.Services;
using Odyssey.ApiClient;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Pages.Finance;
using Odyssey.Client.Services;
using Odyssey.Dtos;
using Odyssey.Dtos.Finance;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// "Contract added" and "Property added" stand on exactly one page of the event log. A page that holds only
/// older events cannot tell on its own whether the origin was already drawn, so it asks for the event before it.
/// </summary>
public class OwnedEventTrackPagingTests : IAsyncLifetime
{
    private const int Total = 60;

    private static readonly DateTime Newest = new(2025, 12, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly BunitContext _ctx = new();

    public Task InitializeAsync()
    {
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        _ctx.Services.AddMudServices();
        _ctx.Services.AddSingleton<IRenderInteractivity>(new Interactive());
        return Task.CompletedTask;
    }

    public async Task DisposeAsync() => await _ctx.DisposeAsync();

    /// <summary>Event <c>n</c> is <c>n</c> days before the newest; the origin falls just above event <c>above</c>.</summary>
    [Theory]
    [InlineData(0, 1)]
    [InlineData(10, 1)]
    [InlineData(25, 2)]
    [InlineData(26, 2)]
    [InlineData(50, 3)]
    [InlineData(Total, 3)]
    public void The_contract_origin_is_on_one_page_only(int above, int expectedPage)
    {
        var client = new Mock<IContractsApiClient>();
        client
            .Setup(c => c.ListEventsAsync(It.IsAny<Guid>(), null, null, null, null, null, null,
                It.IsAny<int>(), It.IsAny<int>(), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid _, string? _, IReadOnlyCollection<string>? _, DateTime? _, DateTime? _, string? _, string? _,
                int page, int size, ContractEventSource? _, CancellationToken _) =>
                Page(page, size, at => new ExistingContractEvent { ContractId = Guid.Empty, ContractEventId = Guid.NewGuid(), Title = "Event", OccurredAt = at }));
        _ctx.Services.AddSingleton(client.Object);

        var cut = _ctx.Render<ContractEventsSection>(p => p.Add(s => s.Contract, new ExistingContract
        {
            ContractId = Guid.NewGuid(),
            Name = "Lease",
            CreatedAtUtc = OriginAbove(above),
        }));

        Assert.Equal([expectedPage], PagesWithOrigin(cut, "Contract added"));
    }

    [Theory]
    [InlineData(10, 1)]
    [InlineData(25, 2)]
    [InlineData(Total, 3)]
    public void The_property_origin_is_on_one_page_only(int above, int expectedPage)
    {
        var client = new Mock<IPropertiesApiClient>();
        client
            .Setup(c => c.ListEventsAsync(It.IsAny<Guid>(), null, null, null, null, null, null,
                It.IsAny<int>(), It.IsAny<int>(), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid _, string? _, IReadOnlyCollection<string>? _, DateTime? _, DateTime? _, string? _, string? _,
                int page, int size, ContractEventSource? _, CancellationToken _) =>
                Page(page, size, at => new ExistingPropertyEvent { PropertyId = Guid.Empty, PropertyEventId = Guid.NewGuid(), Title = "Event", OccurredAt = at }));
        _ctx.Services.AddSingleton(client.Object);

        var cut = _ctx.Render<PropertyEventsSection>(p => p.Add(s => s.Property, new ExistingProperty
        {
            PropertyId = Guid.NewGuid(),
            Name = "Car",
            Description = string.Empty,
            CurrencyCode = "NOK",
            CreatedAt = OriginAbove(above),
        }));

        Assert.Equal([expectedPage], PagesWithOrigin(cut, "Property added"));
    }

    private static DateTime OriginAbove(int index) => Newest.AddDays(-index).AddHours(12);

    private static ApiResult<PagedResult<TEvent>> Page<TEvent>(int page, int size, Func<DateTime, TEvent> create) =>
        ApiResult<PagedResult<TEvent>>.Success(
            new PagedResult<TEvent>
            {
                Items = [.. Enumerable.Range(0, Total).Skip((page - 1) * size).Take(size).Select(n => create(Newest.AddDays(-n)))],
                Offset = (page - 1) * size,
                Limit = size,
                TotalCount = Total,
            },
            HttpStatusCode.OK);

    private static List<int> PagesWithOrigin<TSection>(IRenderedComponent<TSection> cut, string text)
        where TSection : Microsoft.AspNetCore.Components.IComponent
    {
        var pages = new List<int>();
        for (var page = 1; page <= 3; page++)
        {
            cut.WaitForAssertion(() => Assert.Equal(page == 3 ? 10 : 25, cut.FindAll(".odc-er-item").Count));
            var origins = cut.FindAll(".odc-er-marker").Count(m => m.TextContent.Contains(text, StringComparison.Ordinal));
            pages.AddRange(Enumerable.Repeat(page, origins));
            if (page < 3)
            {
                cut.Find("button[aria-label='Next page']").Click();
            }
        }

        return pages;
    }

    private sealed class Interactive : IRenderInteractivity
    {
        public bool IsInteractive => true;
    }
}
