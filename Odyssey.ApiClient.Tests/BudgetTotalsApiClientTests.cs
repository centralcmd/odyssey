using System.Net;
using Odyssey.ApiClient.Resources;
using Odyssey.Testing.Http;
using Xunit;

namespace Odyssey.ApiClient.Tests;

/// <summary>GET api/budgets/{id}/totals, behind the dashboard budget card.</summary>
public class BudgetTotalsApiClientTests
{
    private const string Body =
        """{"budgetId":"7a2d7a4e-1111-4b8e-9a1a-000000000001","baseCurrencyCode":"NOK","currencyCode":"EUR","rateMissing":false,"itemCount":2,"plannedIncome":100,"actualIncome":90,"plannedExpenses":80,"actualExpenses":20}""";

    private static (IOdysseyApi Api, RecordingHttpHandler Handler) Create()
    {
        var handler = new RecordingHttpHandler(HttpStatusCode.OK, Body);
        return (new OdysseyApi(new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") }), handler);
    }

    [Fact]
    public async Task Without_a_currency_it_sends_no_query()
    {
        var (api, handler) = Create();
        var id = Guid.NewGuid();

        var result = await new BudgetsApiClient(api).GetTotalsAsync(id);

        Assert.True(result.IsSuccess);
        Assert.Equal($"/api/budgets/{id}/totals", handler.LastRequest!.RequestUri!.AbsolutePath);
        Assert.Equal("", handler.LastRequest.RequestUri.Query);
        Assert.Equal(90m, result.Value!.ActualIncome);
        Assert.Equal("EUR", result.Value.CurrencyCode);
    }

    [Fact]
    public async Task A_currency_goes_in_the_query()
    {
        var (api, handler) = Create();
        var id = Guid.NewGuid();

        await new BudgetsApiClient(api).GetTotalsAsync(id, "EUR");

        Assert.Equal("?currency=EUR", handler.LastRequest!.RequestUri!.Query);
    }
}
