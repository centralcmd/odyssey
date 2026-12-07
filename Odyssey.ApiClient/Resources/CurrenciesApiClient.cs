using System.Globalization;
using Odyssey.Dtos.Finance;
using Odyssey.Dtos;

namespace Odyssey.ApiClient.Resources;

/// <summary>
/// Typed client for the currencies endpoints. Currencies are reference data keyed by their ISO
/// <c>code</c> rather than a surrogate id, so the single-row routes take a <see cref="string"/>.
/// </summary>
/// <remarks>
/// <see cref="ListAllAsync"/> is by far the most-used call — every amount-entry dialog loads it to
/// populate a currency picker. It previously appeared as a hand-written
/// <c>"api/currencies?offset=0&amp;limit=1000"</c> at more than a dozen call sites.
/// </remarks>
public interface ICurrenciesApiClient
{
    /// <summary>
    /// One page of currencies for the Currencies page. <paramref name="statuses"/> takes
    /// <see cref="CurrencyStatus"/> names; every row carries its <see cref="ExistingCurrency.Status"/>, and a
    /// caller holding <c>system-settings.read</c> also gets its <see cref="ExistingCurrency.Sync"/>.
    /// <paramref name="status"/> is the older archival filter (<c>active</c> / <c>archived</c>).
    /// </summary>
    Task<ApiResult<PagedResult<ExistingCurrency>>> ListAsync(
        int page, int pageSize, string? search = null, IReadOnlyCollection<string>? status = null,
        string? sortBy = null, string? sortDir = null, IReadOnlyCollection<string>? statuses = null,
        CancellationToken ct = default);

    /// <summary>Every currency in one window — the currency pickers.</summary>
    Task<ApiResult<List<ExistingCurrency>>> ListAllAsync(
        IReadOnlyCollection<string>? status = null, CancellationToken ct = default);

    /// <summary>Loads one currency by ISO code. Null on failure.</summary>
    Task<ExistingCurrency?> GetAsync(string code, CancellationToken ct = default);

    Task<ApiResult> CreateAsync(NewCurrency currency, CancellationToken ct = default);

    Task<ApiResult> UpdateAsync(string code, NewCurrency currency, CancellationToken ct = default);

    Task<ApiResult> DeleteAsync(string code, CancellationToken ct = default);
}

/// <inheritdoc cref="ICurrenciesApiClient" />
public sealed class CurrenciesApiClient(IOdysseyApi api) : ICurrenciesApiClient
{
    private const string Base = "api/currencies";

    public Task<ApiResult<PagedResult<ExistingCurrency>>> ListAsync(
        int page, int pageSize, string? search = null, IReadOnlyCollection<string>? status = null,
        string? sortBy = null, string? sortDir = null, IReadOnlyCollection<string>? statuses = null,
        CancellationToken ct = default) =>
        api.GetPagedAsync<ExistingCurrency>(
            PagedQuery.For(Base)
                .Window(page, pageSize)
                .Add("search", search)
                .AddSingle("status", status)
                .AddMany("statuses", statuses)
                .Add("sortBy", sortBy)
                .Add("sortDir", sortDir)
                .Build(),
            ct);

    public Task<ApiResult<List<ExistingCurrency>>> ListAllAsync(
        IReadOnlyCollection<string>? status = null, CancellationToken ct = default) =>
        api.GetAllAsync<ExistingCurrency>(PagedQuery.For(Base).AddSingle("status", status).Build(), ct);

    public async Task<ExistingCurrency?> GetAsync(string code, CancellationToken ct = default) =>
        (await api.GetAsync<ExistingCurrency>($"{Base}/{Uri.EscapeDataString(code)}", ct)).Value;

    public Task<ApiResult> CreateAsync(NewCurrency currency, CancellationToken ct = default) =>
        api.SendAsync(HttpMethod.Post, Base, currency, ct);

    public Task<ApiResult> UpdateAsync(string code, NewCurrency currency, CancellationToken ct = default) =>
        api.SendAsync(HttpMethod.Put, $"{Base}/{Uri.EscapeDataString(code)}", currency, ct);

    public Task<ApiResult> DeleteAsync(string code, CancellationToken ct = default) =>
        api.SendAsync(HttpMethod.Delete, $"{Base}/{Uri.EscapeDataString(code)}", null, ct);
}

/// <summary>Typed client for the exchange-rate endpoints.</summary>
public interface IExchangeRatesApiClient
{
    /// <summary>
    /// One page of rates with search, target-currency, status and source filters. Status and source each
    /// take several values; empty means all.
    /// </summary>
    Task<ApiResult<PagedResult<ExistingExchangeRate>>> ListAsync(
        int page, int pageSize, string? search = null, IReadOnlyCollection<string>? toCurrencies = null,
        IReadOnlyCollection<string>? status = null, IReadOnlyCollection<string>? source = null,
        string? sortBy = null, string? sortDir = null, CancellationToken ct = default);

    /// <summary>The unfiltered counts, currencies and attribution (issue #349 §5.10).</summary>
    Task<ApiResult<ExchangeRateSummary>> GetSummaryAsync(CancellationToken ct = default);

    /// <summary>
    /// What each of <paramref name="codes"/> has been worth in <paramref name="mainCurrency"/> over a window, sampled
    /// by its length, plus the currencies the chart can offer. An empty <paramref name="codes"/> returns the list alone.
    /// </summary>
    Task<ApiResult<ExchangeRateHistory>> GetHistoryAsync(
        string mainCurrency, IReadOnlyCollection<string> codes, DateOnly? from, DateOnly? to,
        ExchangeRateHistoryInterval? interval = null, CancellationToken ct = default);

    Task<ApiResult> CreateAsync(NewExchangeRate rate, CancellationToken ct = default);

    Task<ApiResult> UpdateAsync(Guid id, UpdateExchangeRate rate, CancellationToken ct = default);

    Task<ApiResult> DeleteAsync(Guid id, CancellationToken ct = default);
}

/// <inheritdoc cref="IExchangeRatesApiClient" />
public sealed class ExchangeRatesApiClient(IOdysseyApi api) : IExchangeRatesApiClient
{
    private const string Base = "api/exchange-rates";

    public Task<ApiResult<PagedResult<ExistingExchangeRate>>> ListAsync(
        int page, int pageSize, string? search = null, IReadOnlyCollection<string>? toCurrencies = null,
        IReadOnlyCollection<string>? status = null, IReadOnlyCollection<string>? source = null,
        string? sortBy = null, string? sortDir = null, CancellationToken ct = default) =>
        api.GetPagedAsync<ExistingExchangeRate>(
            PagedQuery.For(Base)
                .Window(page, pageSize)
                .Add("search", search)
                .AddMany("toCurrencies", toCurrencies)
                .AddMany("status", status)
                .AddMany("source", source)
                .Add("sortBy", sortBy)
                .Add("sortDir", sortDir)
                .Build(),
            ct);

    public Task<ApiResult<ExchangeRateSummary>> GetSummaryAsync(CancellationToken ct = default) =>
        api.GetAsync<ExchangeRateSummary>($"{Base}/summary", ct);

    public Task<ApiResult<ExchangeRateHistory>> GetHistoryAsync(
        string mainCurrency, IReadOnlyCollection<string> codes, DateOnly? from, DateOnly? to,
        ExchangeRateHistoryInterval? interval = null, CancellationToken ct = default) =>
        api.GetAsync<ExchangeRateHistory>($"{Base}/history?{HistoryQuery(mainCurrency, codes, from, to, interval)}", ct);

    /// <summary>
    /// The history query string: mainCurrency, one codes= per code, the window's ISO dates and the interval's
    /// name (absent leaves the sampling to the server's span rule).
    /// </summary>
    internal static string HistoryQuery(
        string mainCurrency, IReadOnlyCollection<string> codes, DateOnly? from, DateOnly? to,
        ExchangeRateHistoryInterval? interval = null)
    {
        var parts = new List<string> { $"mainCurrency={Uri.EscapeDataString(mainCurrency)}" };
        parts.AddRange(codes.Select(code => $"codes={Uri.EscapeDataString(code)}"));
        if (from is { } lower)
        {
            parts.Add($"from={lower.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}");
        }

        if (to is { } upper)
        {
            parts.Add($"to={upper.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}");
        }

        if (interval is { } sampling)
        {
            parts.Add($"interval={sampling}");
        }

        return string.Join("&", parts);
    }

    public Task<ApiResult> CreateAsync(NewExchangeRate rate, CancellationToken ct = default) =>
        api.SendAsync(HttpMethod.Post, Base, rate, ct);

    public Task<ApiResult> UpdateAsync(Guid id, UpdateExchangeRate rate, CancellationToken ct = default) =>
        api.SendAsync(HttpMethod.Put, $"{Base}/{id}", rate, ct);

    public Task<ApiResult> DeleteAsync(Guid id, CancellationToken ct = default) =>
        api.SendAsync(HttpMethod.Delete, $"{Base}/{id}", null, ct);
}
