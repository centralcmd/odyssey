using System.Net;
using Odyssey.ApiClient.Resources;
using Odyssey.Dtos.Finance;
using Odyssey.Testing.Http;
using Xunit;

namespace Odyssey.ApiClient.Tests;

public class CurrenciesApiClientTests
{
    private static (T Client, RecordingHttpHandler Handler) Create<T>(Func<IOdysseyApi, T> factory)
    {
        var handler = new RecordingHttpHandler("""{"items":[],"offset":0,"limit":50,"totalCount":0}""");
        var api = new OdysseyApi(new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") });
        return (factory(api), handler);
    }

    // ── Currencies ────────────────────────────────────────────────────────────

    [Fact]
    public async Task ListAllAsync_requests_the_full_window()
    {
        var (client, handler) = Create(api => new CurrenciesApiClient(api));

        await client.ListAllAsync();

        Assert.Contains($"offset=0&limit={PagedQuery.LimitAll}", handler.LastRequest!.RequestUri!.Query);
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("Active,Archived", false)]
    [InlineData("Archived", true)]
    public async Task ListAsync_filters_status_only_when_one_is_selected(string selected, bool expectFilter)
    {
        var (client, handler) = Create(api => new CurrenciesApiClient(api));
        var status = selected.Split(',', StringSplitOptions.RemoveEmptyEntries);

        await client.ListAsync(1, 25, status: status);

        Assert.Equal(expectFilter, handler.LastRequest!.RequestUri!.Query.Contains("status="));
    }

    // Currencies are keyed by ISO code, not a surrogate id — the single-row routes must carry the code.
    [Fact]
    public async Task DeleteAsync_targets_the_currency_code_route()
    {
        var (client, handler) = Create(api => new CurrenciesApiClient(api));
        handler.Response = new HttpResponseMessage(HttpStatusCode.NoContent);

        await client.DeleteAsync("NOK");

        Assert.Equal("/api/currencies/NOK", handler.LastRequest!.RequestUri!.AbsolutePath);
        Assert.Equal(HttpMethod.Delete, handler.LastRequest.Method);
    }

    // ── Exchange rates ────────────────────────────────────────────────────────

    [Fact]
    public async Task Rates_GetHistoryAsync_repeats_codes_and_sends_iso_dates_without_paging_keys()
    {
        var (client, handler) = Create(api => new ExchangeRatesApiClient(api));
        handler.Response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") };

        await client.GetHistoryAsync("NOK", ["USD", "EUR"], new DateOnly(2025, 12, 6), new DateOnly(2026, 12, 6));

        Assert.Equal("/api/exchange-rates/history", handler.LastRequest!.RequestUri!.AbsolutePath);
        Assert.Equal(
            "?mainCurrency=NOK&codes=USD&codes=EUR&from=2025-12-06&to=2026-12-06",
            handler.LastRequest.RequestUri.Query);
    }

    [Theory]
    [InlineData(ExchangeRateHistoryInterval.Daily)]
    [InlineData(ExchangeRateHistoryInterval.Weekly)]
    [InlineData(ExchangeRateHistoryInterval.Monthly)]
    [InlineData(ExchangeRateHistoryInterval.Yearly)]
    public async Task Rates_GetHistoryAsync_sends_a_named_interval_by_name(ExchangeRateHistoryInterval interval)
    {
        var (client, handler) = Create(api => new ExchangeRatesApiClient(api));
        handler.Response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") };

        await client.GetHistoryAsync("NOK", ["USD"], new DateOnly(2025, 12, 6), null, interval);

        Assert.Equal($"?mainCurrency=NOK&codes=USD&from=2025-12-06&interval={interval}", handler.LastRequest!.RequestUri!.Query);
    }

    [Fact]
    public async Task Rates_GetHistoryAsync_omits_an_open_window()
    {
        var (client, handler) = Create(api => new ExchangeRatesApiClient(api));
        handler.Response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") };

        await client.GetHistoryAsync("NOK", [], null, null);

        Assert.Equal("?mainCurrency=NOK", handler.LastRequest!.RequestUri!.Query);
    }

    [Fact]
    public async Task Rates_GetHistoryAsync_reads_the_body()
    {
        var (client, handler) = Create(api => new ExchangeRatesApiClient(api));
        handler.Response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""
                {"mainCurrencyCode":"NOK","from":"2026-01-01","to":"2026-12-06","interval":1,
                 "available":[{"currencyCode":"USD","latestRate":10.488}],
                 "series":[{"currencyCode":"USD","points":[{"date":"2026-12-06","rate":10.488}]}],
                 "attribution":"Norges Bank (NLOD 2.0)"}
                """, System.Text.Encoding.UTF8, "application/json"),
        };

        var result = await client.GetHistoryAsync("NOK", ["USD"], null, null);

        Assert.True(result.IsSuccess);
        var history = result.Value!;
        Assert.Equal(ExchangeRateHistoryInterval.Weekly, history.Interval);
        Assert.Equal(new DateOnly(2026, 1, 1), history.From);
        Assert.Equal(("USD", 10.488m), (history.Available[0].CurrencyCode, history.Available[0].LatestRate));
        Assert.Equal((new DateOnly(2026, 12, 6), 10.488m), (history.Series[0].Points[0].Date, history.Series[0].Points[0].Rate));
    }

    [Fact]
    public async Task Rates_GetHistoryAsync_keeps_a_400_and_its_field_errors()
    {
        var (client, handler) = Create(api => new ExchangeRatesApiClient(api));
        handler.Response = new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent("""{"title":"One or more validation errors occurred.","errors":{"From":["'from' must not be after 'to'."]}}""",
                                        System.Text.Encoding.UTF8, "application/problem+json"),
        };

        var result = await client.GetHistoryAsync("NOK", ["USD"], new DateOnly(2026, 2, 1), new DateOnly(2026, 1, 1));

        Assert.False(result.IsSuccess);
        Assert.Equal(HttpStatusCode.BadRequest, result.Status);
        Assert.NotNull(result.Problem?.ErrorFor("From"));
    }

    [Fact]
    public async Task Rates_ListAsync_composes_target_and_status_filters()
    {
        var (client, handler) = Create(api => new ExchangeRatesApiClient(api));

        await client.ListAsync(2, 50, search: "nok", toCurrencies: ["USD", "EUR"], status: ["Current"],
                               sortBy: "asOf", sortDir: "desc");

        var query = handler.LastRequest!.RequestUri!.Query;
        Assert.Contains("offset=50&limit=50", query);
        Assert.Contains("search=nok", query);
        Assert.Contains("toCurrencies=USD", query);
        Assert.Contains("toCurrencies=EUR", query);
        Assert.Contains("status=Current", query);
        Assert.Contains("sortBy=asOf", query);
    }

    // Issue #349: status and source each repeat their key, the shape the server binds into an array.
    [Fact]
    public async Task Rates_ListAsync_repeats_the_status_and_source_keys_for_several_values()
    {
        var (client, handler) = Create(api => new ExchangeRatesApiClient(api));

        await client.ListAsync(1, 50, status: ["Current", "Upcoming"], source: ["Fetched", "Manual"]);

        var query = handler.LastRequest!.RequestUri!.Query;
        Assert.Contains("status=Current", query);
        Assert.Contains("status=Upcoming", query);
        Assert.Contains("source=Fetched", query);
        Assert.Contains("source=Manual", query);
    }

    [Fact]
    public async Task Rates_ListAsync_sends_no_status_or_source_when_none_is_chosen()
    {
        var (client, handler) = Create(api => new ExchangeRatesApiClient(api));

        await client.ListAsync(1, 50, status: null, source: []);

        var query = handler.LastRequest!.RequestUri!.Query;
        Assert.DoesNotContain("status=", query);
        Assert.DoesNotContain("source=", query);
    }

    [Fact]
    public async Task Rates_GetSummaryAsync_hits_the_summary_route()
    {
        var (client, handler) = Create(api => new ExchangeRatesApiClient(api));
        handler.Response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                """{"totalCount":5,"byStatus":{"current":3,"historical":1,"upcoming":1},"bySource":{"manual":2,"fetched":3},"pairCount":3,"attribution":"Norges Bank (NLOD 2.0)"}""",
                System.Text.Encoding.UTF8, "application/json"),
        };

        var summary = await client.GetSummaryAsync();

        Assert.Equal("/api/exchange-rates/summary", handler.LastRequest!.RequestUri!.AbsolutePath);
        Assert.Equal(HttpMethod.Get, handler.LastRequest.Method);
        Assert.Equal(1, summary.Value!.ByStatus.Upcoming);
        Assert.Equal(3, summary.Value.BySource.Fetched);
    }
}
