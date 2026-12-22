using System.Net;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using MudBlazor;
using MudBlazor.Services;
using Odyssey.ApiClient;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Pages.Finance;
using Odyssey.Client.Services;
using Odyssey.Dtos.Finance;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// The budget record's items section (issue #728 §4): the view grouped income-then-expenses with actual-vs-planned,
/// the row menu's delete behind a confirm, and the "edit multiple" grid's save-on-change and its Done. The boundary is
/// <see cref="IBudgetItemsApiClient"/>; the host's reload is the <c>OnChanged</c> callback.
/// </summary>
public class BudgetItemsSectionTests
{
    static BudgetItemsSectionTests() => BunitContext.DefaultWaitTimeout = TimeSpan.FromSeconds(10);

    private static readonly Guid BudgetId = Guid.Parse("b0000000-0000-4000-8000-000000000001");

    private readonly Mock<IBudgetItemsApiClient> client = new();
    private readonly Mock<ISnackbar> snackbar = new();
    private int changed;
    private bool? editingChangedTo;

    private static ExistingBudgetItem Item(
        string name, BudgetCategoryType category, decimal planned, string? description = null, DateTime? archived = null)
    {
        var tagId = Guid.NewGuid();
        return new ExistingBudgetItem
        {
            BudgetItemId = Guid.NewGuid(),
            BudgetId = BudgetId,
            CategoryType = category,
            PlannedAmount = planned,
            TransactionTagId = tagId,
            Tag = new ExistingTransactionTag { TransactionTagId = tagId, Name = name, Description = description, Archived = archived },
        };
    }

    [Fact]
    public void No_items_render_the_empty_line_and_no_table()
    {
        var cut = Render([]);

        Assert.Contains("No budget items yet.", cut.Markup, StringComparison.Ordinal);
        Assert.Empty(cut.FindAll(".bi-row"));
    }

    [Fact]
    public void Income_rows_come_first_and_each_row_reads_its_tag_actual_and_plan()
    {
        var groceries = Item("Groceries", BudgetCategoryType.Expense, 400m, description: "Food and household");
        var salary = Item("Salary", BudgetCategoryType.Income, 3000m);
        var gym = Item("Gym", BudgetCategoryType.Expense, 50m, archived: new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var actuals = new Dictionary<Guid, decimal>
        {
            [groceries.TransactionTagId] = -450m,
            [salary.TransactionTagId] = 2500m,
        };

        var cut = Render([groceries, salary, gym], actuals, hasReport: true);

        var rows = cut.FindAll(".bi-row");
        Assert.Equal(["Salary", "Groceries", "Gym"], rows.Select(r => r.QuerySelector(".bi-item-name")!.TextContent));
        Assert.Contains("income", rows[0].ClassList);
        Assert.Contains("expense", rows[1].ClassList);

        Assert.Equal("2500.00 NOK", rows[0].QuerySelector(".bi-actual")!.TextContent);
        Assert.Equal("3000.00 NOK", rows[0].QuerySelector(".bi-planned")!.TextContent);
        // An expense's actual is money out, and past its plan the row says by how much.
        Assert.Equal("450.00 NOK", rows[1].QuerySelector(".bi-actual")!.TextContent);
        Assert.Equal("over by 50.00 NOK", rows[1].QuerySelector(".bi-over")!.TextContent);
        Assert.Equal("Food and household", rows[1].QuerySelector(".bi-item-desc")!.TextContent);
        Assert.Null(rows[0].QuerySelector(".bi-over"));
        Assert.Null(rows[0].QuerySelector(".bi-item-desc"));
        // A tag with no transactions this period reads 0, and "Archived" is a word.
        Assert.Equal("0.00 NOK", rows[2].QuerySelector(".bi-actual")!.TextContent);
        Assert.Equal("Archived", rows[2].QuerySelector(".bi-item-archived")!.TextContent);
    }

    [Fact]
    public void An_expense_tag_that_netted_positive_reads_as_net_income_and_is_not_over_plan()
    {
        var item = Item("Refunds", BudgetCategoryType.Expense, 50m);

        // 200 in and 50 out: 150 in, against a plan of 50 out.
        var cut = Render([item], new Dictionary<Guid, decimal> { [item.TransactionTagId] = 150m }, hasReport: true);

        var row = cut.Find(".bi-row");
        Assert.Equal("-150.00 NOK", row.QuerySelector(".bi-actual")!.TextContent);
        Assert.Equal("net income of 150.00 NOK", row.QuerySelector(".bi-net")!.TextContent);
        Assert.Null(row.QuerySelector(".bi-over"));
        var bar = row.QuerySelector("[role=progressbar]")!;
        Assert.Equal("0", bar.GetAttribute("aria-valuenow"));
        Assert.Equal("Refunds: actual vs planned", bar.GetAttribute("aria-label"));
    }

    [Fact]
    public void An_income_tag_that_netted_negative_reads_as_net_expense()
    {
        var item = Item("Salary", BudgetCategoryType.Income, 3000m);

        var cut = Render([item], new Dictionary<Guid, decimal> { [item.TransactionTagId] = -150m }, hasReport: true);

        Assert.Equal("-150.00 NOK", cut.Find(".bi-actual").TextContent);
        Assert.Equal("net expense of 150.00 NOK", cut.Find(".bi-net").TextContent);
    }

    [Fact]
    public void Before_the_report_loads_every_actual_reads_as_a_dash()
    {
        var cut = Render([Item("Salary", BudgetCategoryType.Income, 3000m)], hasReport: false);

        Assert.Equal("—", cut.Find(".bi-actual").TextContent);
    }

    [Fact]
    public void Delete_asks_first_then_deletes_and_tells_the_host()
    {
        var item = Item("Groceries", BudgetCategoryType.Expense, 400m);
        client.Setup(c => c.DeleteAsync(item.BudgetItemId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult.Success(HttpStatusCode.NoContent));
        var cut = Render([item], canDelete: true);

        OpenMenuItem(cut, "Delete");
        cut.WaitForAssertion(() => Assert.Contains("Delete 'Groceries'? This cannot be undone.", cut.Markup, StringComparison.Ordinal));
        client.Verify(c => c.DeleteAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        cut.FindAll(".ods-modal button").Single(b => b.TextContent.Trim().EndsWith("Delete", StringComparison.Ordinal)).Click();

        cut.WaitForAssertion(() => Assert.Equal(1, changed));
        client.Verify(c => c.DeleteAsync(item.BudgetItemId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public void A_cancelled_delete_sends_nothing()
    {
        var item = Item("Groceries", BudgetCategoryType.Expense, 400m);
        var cut = Render([item], canDelete: true);

        OpenMenuItem(cut, "Delete");
        cut.WaitForAssertion(() => Assert.Contains("Delete 'Groceries'?", cut.Markup, StringComparison.Ordinal));
        cut.FindAll(".ods-modal button").Single(b => b.TextContent.Trim() == "Cancel").Click();

        cut.WaitForAssertion(() => Assert.DoesNotContain("Delete 'Groceries'?", cut.Markup, StringComparison.Ordinal));
        client.Verify(c => c.DeleteAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        Assert.Equal(0, changed);
    }

    [Fact]
    public void Without_the_write_claims_the_row_menu_offers_only_copy()
    {
        var cut = Render([Item("Groceries", BudgetCategoryType.Expense, 400m)]);

        cut.Find(".bi-actions button").Click();
        cut.WaitForElement("div.mud-menu-item");
        var only = Assert.Single(cut.FindAll(".mud-menu-item"));
        Assert.Contains("Copy ID", only.TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void The_edit_grid_saves_a_planned_change_with_the_rows_tag_and_tells_the_host()
    {
        var item = Item("Groceries", BudgetCategoryType.Expense, 400m);
        NewBudgetItem? sent = null;
        client.Setup(c => c.UpdateAsync(item.BudgetItemId, It.IsAny<NewBudgetItem>(), It.IsAny<CancellationToken>()))
            .Callback<Guid, NewBudgetItem, CancellationToken>((_, update, _) => sent = update)
            .ReturnsAsync(ApiResult.Success(HttpStatusCode.NoContent));
        var cut = Render([item], canUpdate: true, editing: true);

        Assert.Single(cut.FindAll(".bi-edit-row"));
        cut.Find(".bi-planned-input input").Change("425.5");

        cut.WaitForAssertion(() => Assert.Equal(1, changed));
        Assert.Equal(new NewBudgetItem
        {
            BudgetId = BudgetId,
            CategoryType = BudgetCategoryType.Expense,
            PlannedAmount = 425.5m,
            TransactionTagId = item.TransactionTagId,
        }, sent);
    }

    [Fact]
    public async Task The_edit_grid_without_the_update_claim_saves_nothing()
    {
        var item = Item("Groceries", BudgetCategoryType.Expense, 400m);
        // Were the claim guard gone, this save would succeed — after a yield, so only a settled wait sees it.
        client.Setup(c => c.UpdateAsync(item.BudgetItemId, It.IsAny<NewBudgetItem>(), It.IsAny<CancellationToken>()))
            .Returns(async () =>
            {
                await Task.Yield();
                return ApiResult.Success(HttpStatusCode.NoContent);
            });
        var cut = Render([item], editing: true);

        // ChangeAsync completes only when the change handler's whole task has — the save and the host's reload included.
        await cut.Find(".bi-planned-input input").ChangeAsync(new ChangeEventArgs { Value = "425.5" });

        client.Verify(c => c.UpdateAsync(It.IsAny<Guid>(), It.IsAny<NewBudgetItem>(), It.IsAny<CancellationToken>()), Times.Never);
        Assert.Equal(0, changed);
    }

    /// <summary>The control for the test above: the same yielding save, with the claim, IS seen by the same settled wait.</summary>
    [Fact]
    public async Task The_settled_wait_sees_a_save_that_lands_after_a_yield()
    {
        var item = Item("Groceries", BudgetCategoryType.Expense, 400m);
        client.Setup(c => c.UpdateAsync(item.BudgetItemId, It.IsAny<NewBudgetItem>(), It.IsAny<CancellationToken>()))
            .Returns(async () =>
            {
                await Task.Yield();
                return ApiResult.Success(HttpStatusCode.NoContent);
            });
        var cut = Render([item], canUpdate: true, editing: true);

        await cut.Find(".bi-planned-input input").ChangeAsync(new ChangeEventArgs { Value = "425.5" });

        client.Verify(c => c.UpdateAsync(item.BudgetItemId, It.IsAny<NewBudgetItem>(), It.IsAny<CancellationToken>()), Times.Once);
        Assert.Equal(1, changed);
    }

    [Fact]
    public async Task A_rejected_grid_save_toasts_and_does_not_reload_the_host()
    {
        var item = Item("Groceries", BudgetCategoryType.Expense, 400m);
        client.Setup(c => c.UpdateAsync(item.BudgetItemId, It.IsAny<NewBudgetItem>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult.Failure(HttpStatusCode.Conflict, new ApiProblem { Detail = "budget is closed" }));
        var cut = Render([item], canUpdate: true, editing: true);

        await cut.Find(".bi-planned-input input").ChangeAsync(new ChangeEventArgs { Value = "425.5" });

        snackbar.Verify(s => s.Add(
            It.Is<string>(m => m.StartsWith("Unable to save item", StringComparison.Ordinal)),
            Severity.Error, It.IsAny<Action<SnackbarOptions>>(), It.IsAny<string>()), Times.Once);
        Assert.Equal(0, changed);
    }

    [Fact]
    public void A_failed_delete_toasts_and_does_not_reload_the_host()
    {
        var item = Item("Groceries", BudgetCategoryType.Expense, 400m);
        client.Setup(c => c.DeleteAsync(item.BudgetItemId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult.Failure(new HttpRequestException("offline")));
        var cut = Render([item], canDelete: true);

        OpenMenuItem(cut, "Delete");
        cut.WaitForAssertion(() => Assert.Contains("Delete 'Groceries'?", cut.Markup, StringComparison.Ordinal));
        cut.FindAll(".ods-modal button").Single(b => b.TextContent.Trim().EndsWith("Delete", StringComparison.Ordinal)).Click();

        cut.WaitForAssertion(() => snackbar.Verify(s => s.Add(
            It.Is<string>(m => m.StartsWith("Unable to delete item", StringComparison.Ordinal)),
            Severity.Error, It.IsAny<Action<SnackbarOptions>>(), It.IsAny<string>()), Times.Once));
        client.Verify(c => c.DeleteAsync(item.BudgetItemId, It.IsAny<CancellationToken>()), Times.Once);
        Assert.Equal(0, changed);
        snackbar.Verify(s => s.Add("Budget item deleted.", It.IsAny<Severity>(), It.IsAny<Action<SnackbarOptions>>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public void Done_hands_the_edit_mode_back_to_the_host()
    {
        var cut = Render([Item("Groceries", BudgetCategoryType.Expense, 400m)], canUpdate: true, editing: true);

        cut.FindAll(".bi-edit-foot button").Single(b => b.TextContent.Trim().EndsWith("Done", StringComparison.Ordinal)).Click();

        Assert.False(editingChangedTo);
    }

    private IRenderedComponent<Host> Render(
        List<ExistingBudgetItem> items,
        Dictionary<Guid, decimal>? actuals = null,
        bool hasReport = true,
        bool canUpdate = false,
        bool canDelete = false,
        bool editing = false)
    {
        var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();
        ctx.Services.AddSingleton(Mock.Of<IClipboardService>());
        ctx.Services.AddSingleton(client.Object);
        ctx.Services.AddSingleton(snackbar.Object);
        ctx.UseInteractivity();

        return ctx.Render<Host>(host => host.AddChildContent<BudgetItemsSection>(section => section
            .Add(s => s.BudgetId, BudgetId)
            .Add(s => s.BudgetName, "Household")
            .Add(s => s.Items, items)
            .Add(s => s.ActualByTag, actuals ?? [])
            .Add(s => s.HasReport, hasReport)
            .Add(s => s.CurrencyCode, "NOK")
            .Add(s => s.Format, (value, code) => $"{value.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)} {code}")
            .Add(s => s.CanUpdate, canUpdate)
            .Add(s => s.CanDelete, canDelete)
            .Add(s => s.Editing, editing)
            .Add(s => s.EditingChanged, EventCallback.Factory.Create<bool>(this, value => editingChangedTo = value))
            .Add(s => s.OnChanged, EventCallback.Factory.Create(this, () => changed++))));
    }

    private static void OpenMenuItem(IRenderedComponent<Host> cut, string label)
    {
        cut.Find(".bi-actions button").Click();
        cut.WaitForElement("div.mud-menu-item");
        cut.FindAll(".mud-menu-item").Single(i => i.TextContent.Trim() == label).Click();
    }

    /// <summary>The section beside MudBlazor's providers, which its row menu and its confirm portal into.</summary>
    public sealed class Host : ComponentBase
    {
        [Parameter] public RenderFragment? ChildContent { get; set; }

        protected override void BuildRenderTree(Microsoft.AspNetCore.Components.Rendering.RenderTreeBuilder builder)
        {
            builder.OpenComponent<MudDialogProvider>(0);
            builder.CloseComponent();
            builder.OpenComponent<MudPopoverProvider>(1);
            builder.CloseComponent();
            builder.AddContent(2, ChildContent);
        }
    }
}
