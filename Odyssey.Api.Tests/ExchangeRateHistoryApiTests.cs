using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Odyssey.Api.Tests.Infrastructure;
using Odyssey.Context;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Finance;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Odyssey.Api.Tests;

/// <summary>
/// The HTTP surface of <c>GET /api/exchange-rates/history</c> (the dashboard's exchange-rate chart): the claim,
/// the binding of repeated <c>codes=</c>, the window and cap rules as an <c>errors</c> dictionary, and the shape.
/// The sampling itself is pinned in <c>ExchangeRateHistoryServiceTests</c>.
/// </summary>
public class ExchangeRateHistoryApiTests(ExchangeRateHistoryApiTests.Host host) : SharedApiHostTests<ExchangeRateHistoryApiTests.Host>(host)
{
    private const string ActorUserId = "exchange-rate-history-actor";

    public class ApiFactory(IReadOnlyCollection<string>? permissions)
        : OdysseyApiFactory(permissions, ActorUserId);

    private static async Task SeedAsync(WebApplicationFactory<Program> factory)
    {
        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<OdysseyContext>();
        await context.Database.EnsureCreatedAsync();

        var asOf = DateTime.UtcNow.Date.AddDays(-20).AddHours(14);
        context.ExchangeRates.AddRange(
            new ExchangeRate
            {
                ExchangeRateId = Guid.NewGuid(),
                FromCurrencyCode = "USD",
                ToCurrencyCode = "NOK",
                Rate = 10.5m,
                AsOf = asOf,
                CreatedAt = asOf,
                Provider = ExchangeRateProvider.NorgesBank,
            },
            new ExchangeRate
            {
                ExchangeRateId = Guid.NewGuid(),
                FromCurrencyCode = "EUR",
                ToCurrencyCode = "NOK",
                Rate = 11.5m,
                AsOf = asOf,
                CreatedAt = asOf,
                Provider = ExchangeRateProvider.NorgesBank,
            });
        await context.SaveChangesAsync();
    }

    [Fact]
    public async Task Requires_the_exchange_rate_read_claim()
    {
        using var client = Factory.ForCaller([PermissionClaims.CurrenciesRead]).CreateClient();

        var response = await client.GetAsync("/api/exchange-rates/history?mainCurrency=NOK");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Returns_one_series_per_repeated_code_and_the_picker_list()
    {
        var factory = Factory.ForCaller([PermissionClaims.ExchangeRatesRead]);
        await SeedAsync(factory);
        using var client = factory.CreateClient();
        var from = DateTime.UtcNow.Date.AddDays(-10).ToString("yyyy-MM-dd");

        var response = await client.GetAsync($"/api/exchange-rates/history?mainCurrency=nok&codes=usd&codes=EUR&from={from}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = (await response.Content.ReadFromJsonAsync<ExchangeRateHistory>())!;
        Assert.Equal("NOK", body.MainCurrencyCode);
        Assert.Equal(ExchangeRateHistoryInterval.Daily, body.Interval);
        Assert.Contains(body.Available, available => available is { CurrencyCode: "USD", LatestRate: 10.5m });
        Assert.Contains(body.Available, available => available.CurrencyCode == "EUR");
        Assert.Equal(["USD", "EUR"], body.Series.Select(series => series.CurrencyCode));
        Assert.All(body.Series[0].Points, point => Assert.Equal(10.5m, point.Rate));
        Assert.NotEmpty(body.Series[0].Points);
        Assert.Equal("Norges Bank (NLOD 2.0)", body.Attribution);

        // Dates are ISO dates and the interval is a number on the wire, like every other enum.
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(JsonValueKind.Number, json.RootElement.GetProperty("interval").ValueKind);
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}$", json.RootElement.GetProperty("from").GetString()!);
    }

    [Theory]
    [InlineData("Daily", ExchangeRateHistoryInterval.Daily)]
    [InlineData("weekly", ExchangeRateHistoryInterval.Weekly)]
    [InlineData("2", ExchangeRateHistoryInterval.Monthly)]
    [InlineData("Yearly", ExchangeRateHistoryInterval.Yearly)]
    public async Task A_requested_interval_is_honoured_whatever_the_window(string interval, ExchangeRateHistoryInterval expected)
    {
        var factory = Factory.ForCaller([PermissionClaims.ExchangeRatesRead]);
        await SeedAsync(factory);
        using var client = factory.CreateClient();
        // Three years: the span rule alone would sample monthly.
        var from = DateTime.UtcNow.Date.AddYears(-3).ToString("yyyy-MM-dd");

        var response = await client.GetAsync($"/api/exchange-rates/history?mainCurrency=NOK&codes=USD&from={from}&interval={interval}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = (await response.Content.ReadFromJsonAsync<ExchangeRateHistory>())!;
        Assert.Equal(expected, body.Interval);
    }

    [Theory]
    [InlineData("codes=US1", "Codes")]
    [InlineData("from=2026-02-01&to=2026-01-01", "From")]
    [InlineData("to=2999-01-01", "To")]
    [InlineData("from=0001-01-01", "From")]
    [InlineData("from=1899-12-31", "From")]
    [InlineData("interval=Hourly", "Interval")]
    [InlineData("interval=7", "Interval")]
    [InlineData("interval=4", "Interval")]
    public async Task Window_and_code_rules_answer_with_an_errors_dictionary(string query, string field)
    {
        using var client = Factory.ForCaller([PermissionClaims.ExchangeRatesRead]).CreateClient();

        var response = await client.GetAsync($"/api/exchange-rates/history?mainCurrency=NOK&{query}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.True(json.RootElement.GetProperty("errors").TryGetProperty(field, out _));
    }

    [Fact]
    public async Task The_code_cap_takes_a_table_of_currencies_and_refuses_one_more()
    {
        using var client = Factory.ForCaller([PermissionClaims.ExchangeRatesRead]).CreateClient();
        // Distinct well-formed codes (AAA, AAB, …); an unknown code is answered with an empty series, not refused.
        static string Codes(int count) => string.Join('&', Enumerable.Range(0, count)
            .Select(i => $"codes=A{(char)('A' + i / 26)}{(char)('A' + i % 26)}"));

        var atCap = await client.GetAsync($"/api/exchange-rates/history?mainCurrency=NOK&{Codes(ExchangeRateHistoryQuery.MaxCurrencies)}");
        var pastCap = await client.GetAsync($"/api/exchange-rates/history?mainCurrency=NOK&{Codes(ExchangeRateHistoryQuery.MaxCurrencies + 1)}");

        Assert.Equal(HttpStatusCode.OK, atCap.StatusCode);
        var body = (await atCap.Content.ReadFromJsonAsync<ExchangeRateHistory>())!;
        Assert.Equal(ExchangeRateHistoryQuery.MaxCurrencies, body.Series.Count);
        Assert.Equal(HttpStatusCode.BadRequest, pastCap.StatusCode);
        using var json = JsonDocument.Parse(await pastCap.Content.ReadAsStringAsync());
        Assert.True(json.RootElement.GetProperty("errors").TryGetProperty("Codes", out _));
    }

    [Fact]
    public async Task An_unknown_main_currency_is_a_400()
    {
        using var client = Factory.ForCaller([PermissionClaims.ExchangeRatesRead]).CreateClient();

        var response = await client.GetAsync("/api/exchange-rates/history?mainCurrency=ZZZ");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    public sealed class Host() : ApiFactory([]);
}
