using System.Net;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Moq;
using MudBlazor.Services;
using Odyssey.ApiClient;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Components;
using Odyssey.Dtos.Finance;
using Xunit;
using DialogHost = Odyssey.Client.Tests.ContractSignatureSurfaceTests.DialogHost;

namespace Odyssey.Client.Tests;

/// <summary>The edit dialog's "Contract added" date and time, which moves the events timeline's origin.</summary>
public class ContractCreatedAtDialogTests : IAsyncLifetime
{
    private static readonly DateTime Created = new(2026, 3, 1, 14, 5, 37, DateTimeKind.Utc);

    private static readonly DateTime Now = new(2026, 6, 10, 12, 0, 0, DateTimeKind.Utc);

    private const string FutureMessage = "This can’t be in the future.";

    private readonly BunitContext _ctx = new();

    public Task InitializeAsync()
    {
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        _ctx.Services.AddMudServices();
        _ctx.Services.AddSingleton<TimeProvider>(new FakeTimeProvider(Now));
        return Task.CompletedTask;
    }

    public async Task DisposeAsync() => await _ctx.DisposeAsync();

    /// <summary>The field shows minutes, so an unrelated save must still write the stored seconds back.</summary>
    [Fact]
    public void An_unrelated_edit_sends_the_same_instant_back()
    {
        var (dialog, client) = RenderDialog(Contract());

        Assert.Equal(Created.Date, DatePicker(dialog).Instance.Value);
        Assert.Equal(Created.TimeOfDay, TimeField(dialog).Instance.Value);
        ClickSave(dialog);

        VerifySaved(client, Created);
    }

    [Fact]
    public async Task A_picked_date_and_time_are_sent_as_utc()
    {
        var (dialog, client) = RenderDialog(Contract());

        await dialog.InvokeAsync(() => DatePicker(dialog).Instance.ValueChanged.InvokeAsync(new DateTime(2024, 1, 15)));
        await dialog.InvokeAsync(() => TimeField(dialog).Instance.ValueChanged.InvokeAsync(new TimeSpan(9, 30, 0)));
        ClickSave(dialog);

        VerifySaved(client, new DateTime(2024, 1, 15, 9, 30, 0, DateTimeKind.Utc));
    }

    /// <summary>The picker reports text it cannot read as null: it must be refused, not saved as midnight.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("25:99")]
    public void An_unreadable_time_blocks_the_save_and_marks_the_time(string typed)
    {
        var (dialog, client) = RenderDialog(Contract());

        TimeField(dialog).Find("input").Change(typed);
        ClickSave(dialog);

        VerifyNotSaved(client);
        AssertTimeError(dialog, "Enter the time as HH:mm.");
    }

    /// <summary>A contract just added looks ahead of a slow browser clock; it must stay editable.</summary>
    [Fact]
    public void An_untouched_value_ahead_of_the_browser_clock_still_saves()
    {
        var created = Now.AddMinutes(5);
        var (dialog, client) = RenderDialog(Contract() with { CreatedAtUtc = created });

        ClickSave(dialog);

        VerifySaved(client, created);
    }

    [Fact]
    public async Task A_later_time_today_is_refused_on_the_time_and_an_edit_clears_it()
    {
        var (dialog, client) = RenderDialog(Contract());
        await dialog.InvokeAsync(() => DatePicker(dialog).Instance.ValueChanged.InvokeAsync(Now.Date));
        await dialog.InvokeAsync(() => TimeField(dialog).Instance.ValueChanged.InvokeAsync(new TimeSpan(12, 5, 0)));

        ClickSave(dialog);

        VerifyNotSaved(client);
        AssertTimeError(dialog, FutureMessage);

        await dialog.InvokeAsync(() => TimeField(dialog).Instance.ValueChanged.InvokeAsync(TimeSpan.Zero));
        Assert.DoesNotContain(FutureMessage, dialog.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_date_before_1900_is_refused()
    {
        var (dialog, client) = RenderDialog(Contract());

        await dialog.InvokeAsync(() => DatePicker(dialog).Instance.ValueChanged.InvokeAsync(new DateTime(1899, 12, 31)));
        ClickSave(dialog);

        VerifyNotSaved(client);
        Assert.Contains(SmartTagScopeRules.OutOfRangeMessage, dialog.Markup, StringComparison.Ordinal);
    }

    /// <summary>The server reads an absent value as "unchanged", so an emptied field must not be sent.</summary>
    [Fact]
    public async Task A_cleared_date_blocks_the_save()
    {
        var (dialog, client) = RenderDialog(Contract());

        await dialog.InvokeAsync(() => DatePicker(dialog).Instance.ValueChanged.InvokeAsync(null));
        ClickSave(dialog);

        VerifyNotSaved(client);
        Assert.Contains("Say when the contract was added.", dialog.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_future_time_blocks_the_save_and_an_edit_clears_the_error()
    {
        var (dialog, client) = RenderDialog(Contract());

        await dialog.InvokeAsync(() => DatePicker(dialog).Instance.ValueChanged.InvokeAsync(Now.Date.AddDays(1)));
        ClickSave(dialog);

        VerifyNotSaved(client);
        Assert.Contains(FutureMessage, dialog.Markup, StringComparison.Ordinal);

        await dialog.InvokeAsync(() => DatePicker(dialog).Instance.ValueChanged.InvokeAsync(Created.Date));
        Assert.DoesNotContain(FutureMessage, dialog.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void A_new_contract_does_not_offer_the_field()
    {
        var (dialog, _) = RenderDialog(null);

        Assert.DoesNotContain("Contract added", dialog.Markup, StringComparison.Ordinal);
        Assert.Empty(dialog.FindComponents<OdsTimeField>());
    }

    private static IRenderedComponent<OdsDatePicker> DatePicker(IRenderedComponent<DialogHost> cut) =>
        cut.FindComponents<OdsDatePicker>().Single(p => p.Instance.Placeholder == "Pick a date");

    private static IRenderedComponent<OdsTimeField> TimeField(IRenderedComponent<DialogHost> cut) =>
        cut.FindComponent<OdsTimeField>();

    private static void AssertTimeError(IRenderedComponent<DialogHost> cut, string message)
    {
        var field = TimeField(cut);
        var input = field.Find("input");
        Assert.Equal("true", input.GetAttribute("aria-invalid"));
        Assert.Equal(message, field.Find($"[id='{input.GetAttribute("aria-describedby")}']").TextContent.Trim());
    }

    private static void ClickSave(IRenderedComponent<DialogHost> cut) =>
        cut.FindAll("button").Single(b => b.TextContent.Contains("Save changes", StringComparison.Ordinal)).Click();

    private static void VerifySaved(Mock<IContractsApiClient> client, DateTime expected) =>
        client.Verify(c => c.UpdateAsync(It.IsAny<Guid>(),
            It.Is<UpdateContract>(u => u.CreatedAtUtc == expected && u.CreatedAtUtc.Value.Kind == DateTimeKind.Utc),
            It.IsAny<CancellationToken>()), Times.Once);

    private static void VerifyNotSaved(Mock<IContractsApiClient> client) =>
        client.Verify(c => c.UpdateAsync(It.IsAny<Guid>(), It.IsAny<UpdateContract>(), It.IsAny<CancellationToken>()), Times.Never);

    private static ExistingContract Contract() => new()
    {
        ContractId = Guid.NewGuid(),
        Name = "Fibre broadband",
        Type = ContractType.Service,
        Status = ContractStatus.Active,
        StartDate = new DateTime(2026, 4, 1, 0, 0, 0, DateTimeKind.Utc),
        CreatedAtUtc = Created,
    };

    private (IRenderedComponent<DialogHost> Cut, Mock<IContractsApiClient> Client) RenderDialog(ExistingContract? contract)
    {
        var client = new Mock<IContractsApiClient>();
        client
            .Setup(c => c.UpdateAsync(It.IsAny<Guid>(), It.IsAny<UpdateContract>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult.Success(HttpStatusCode.OK));
        _ctx.Services.AddSingleton(client.Object);

        return (_ctx.Render<DialogHost>(p => p.Add(h => h.Contract, contract)), client);
    }
}
