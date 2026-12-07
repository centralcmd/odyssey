using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Finance;
using Odyssey.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using System.ComponentModel;

using Odyssey.Core.Finance;

namespace Odyssey.Api.Controllers;

[ApiController]
[Route("api/exchange-rates")]
public sealed class ExchangeRatesController : ControllerBase
{
    private readonly ILogger<ExchangeRatesController> logger;
    private readonly ExchangeRateService exchangeRateService;
    private readonly ExchangeRateHistoryService historyService;
    private readonly TimeProvider timeProvider;

    public ExchangeRatesController(
        ILogger<ExchangeRatesController> logger,
        ExchangeRateService exchangeRateService,
        ExchangeRateHistoryService historyService,
        TimeProvider timeProvider)
    {
        this.logger = logger;
        this.exchangeRateService = exchangeRateService;
        this.historyService = historyService;
        this.timeProvider = timeProvider;
    }

    [HttpGet(Name = "GetExchangeRates")]
    [Authorize(Policy = PermissionClaims.ExchangeRatesRead)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(PagedResult<ExistingExchangeRate>))]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status500InternalServerError, Type = typeof(ProblemDetails))]
    [EndpointSummary("List exchange rates.")]
    [EndpointDescription(@"List exchange rates with search, sorting and pagination.")]
    public async Task<IActionResult> Get(
        [FromQuery] ExchangeRatesQueryParams query,
        CancellationToken cancellationToken = default)
    {
        var result = await exchangeRateService.ListAsync(query, cancellationToken);
        return Ok(result);
    }

    [HttpGet("latest", Name = "GetLatestExchangeRate")]
    [Authorize(Policy = PermissionClaims.ExchangeRatesRead)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(ExistingExchangeRate))]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status500InternalServerError, Type = typeof(ProblemDetails))]
    [EndpointSummary("Get the latest rate for a currency pair.")]
    [EndpointDescription(@"Returns the newest row in force for from -> to: a stored from -> to row, or a fetched to -> from row returned as its inverse. An inverted response has inverted = true, the codes swapped and rate = 1 / the stored rate, unrounded, so it can carry more than 8 decimals (a JavaScript Number keeps about 15-17 significant digits). Its exchangeRateId, asOf, createdAt and updatedAt are the STORED row's, so GET /api/exchange-rates/{id} with that id returns the to -> from row; a caller that follows ids must check inverted. No NOK hop: use /api/exchange-rates/resolved for the rate a conversion would use. 400 for a code that is not exactly three letters; 404 when nothing is in force, a currency does not exist, or from equals to.")]
    public async Task<IActionResult> GetLatest(
        [FromQuery] CurrencyPairQuery query, CancellationToken cancellationToken = default)
    {
        var rate = await exchangeRateService.GetLatest(query.From!, query.To!, cancellationToken);
        if (rate is null)
        {
            return this.NotFoundProblem($"No exchange rate found for {query.From!.ToUpperInvariant()} -> {query.To!.ToUpperInvariant()}.");
        }

        return Ok(rate);
    }

    [HttpGet("resolved", Name = "GetResolvedExchangeRate")]
    [Authorize(Policy = PermissionClaims.ExchangeRatesRead)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(ResolvedExchangeRate))]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status500InternalServerError, Type = typeof(ProblemDetails))]
    [EndpointSummary("Get the rate a conversion would use right now, and how it was built.")]
    [EndpointDescription(@"The same resolution the account totals use: a direct row, a fetched reverse row inverted, or a hop through NOK (method 0 SameCurrency, 1 Direct, 2 Inverted, 3 ViaNok). Each leg is shown in the logical direction with the rate actually multiplied in; its exchangeRateId names the stored row, whose own pair is the reverse when inverted is true. Rates are unrounded and can carry more than 8 decimals (a JavaScript Number keeps about 15-17 significant digits). asOf is the older leg's date for a hop. 400 for a code that is not exactly three letters; 404 when a currency does not exist or nothing resolves.")]
    public async Task<IActionResult> GetResolved(
        [FromQuery] CurrencyPairQuery query, CancellationToken cancellationToken = default)
    {
        var resolved = await exchangeRateService.ResolveAsync(query.From!, query.To!, cancellationToken);
        if (resolved is null)
        {
            return this.NotFoundProblem($"No exchange rate resolves {query.From!.ToUpperInvariant()} -> {query.To!.ToUpperInvariant()}.");
        }

        return Ok(resolved);
    }

    [HttpGet("summary", Name = "GetExchangeRateSummary")]
    [Authorize(Policy = PermissionClaims.ExchangeRatesRead)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(ExchangeRateSummary))]
    [ProducesResponseType(StatusCodes.Status500InternalServerError, Type = typeof(ProblemDetails))]
    [EndpointSummary("Counts by status and source, the currencies in use and the attribution.")]
    public async Task<IActionResult> GetSummary(CancellationToken cancellationToken = default) =>
        Ok(await exchangeRateService.GetSummaryAsync(cancellationToken));

    [HttpGet("history", Name = "GetExchangeRateHistory")]
    [Authorize(Policy = PermissionClaims.ExchangeRatesRead)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(ExchangeRateHistory))]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status500InternalServerError, Type = typeof(ProblemDetails))]
    [EndpointSummary("What each currency has been worth in a main currency over time.")]
    [EndpointDescription(@"Per requested code (repeated codes=, at most 4), the rate in force at the close of each
                        sampled period as units of mainCurrency (default NOK) per 1 unit of that code, resolved
                        exactly as conversions are: a stored row, a fetched reverse row inverted, or a hop via NOK.
                        The window is from..to (ISO dates, UTC; from no earlier than 1900-01-01; to defaults to
                        today and must not be in the future; an absent from starts at the earliest rate any
                        requested code has). interval (Daily, Weekly, Monthly or Yearly) picks the sampling whatever
                        the window's length: one point per business day, per ISO week (dated its Sunday), per month
                        (dated its last day) or per year (dated 31 December); the last period closes on to. Absent, it follows the window's
                        length: up to 92 days Daily, up to 731 days Weekly, longer Monthly. A period before a
                        code's first rate has no point. Rates are unrounded. available lists every active currency other than the
                        main one with a rate into it in force now, as {currencyCode, latestRate}, also when no
                        code is requested. 400 for an unknown or archived main currency, a malformed code, more
                        than 4 codes, an inverted window, a from before 1900-01-01, or an unknown interval.")]
    public async Task<IActionResult> GetHistory(
        [FromQuery] ExchangeRateHistoryQuery query, CancellationToken cancellationToken = default)
    {
        // The window and code rules need several fields together, so they join ModelState rather than throw and
        // answer with the same `errors` dictionary as a malformed date (the net-worth history's pattern).
        var today = DateOnly.FromDateTime(timeProvider.GetUtcNow().UtcDateTime);
        foreach (var (field, message) in query.Validate(today))
        {
            ModelState.AddModelError(field, message);
        }

        if (!ModelState.IsValid)
        {
            return ValidationProblem(ModelState);
        }

        return Ok(await historyService.GetAsync(query, cancellationToken));
    }

    [HttpGet("{id}", Name = "GetExchangeRate")]
    [Authorize(Policy = PermissionClaims.ExchangeRatesRead)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(ExistingExchangeRate))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status500InternalServerError, Type = typeof(ProblemDetails))]
    [EndpointSummary("Get a single exchange rate record.")]
    public async Task<IActionResult> Get(
        [FromRoute(Name = "id")][Description(@"The ID of the exchange rate record to get.")] Guid id, CancellationToken cancellationToken = default)
    {
        var rate = await exchangeRateService.Get(id, cancellationToken);
        if (rate is null)
        {
            return this.NotFoundProblem($"Exchange rate {id} not found.");
        }

        return Ok(rate);
    }

    [HttpPost(Name = "PostExchangeRate")]
    [Authorize(Policy = PermissionClaims.ExchangeRatesCreate)]
    [ProducesResponseType(StatusCodes.Status201Created, Type = typeof(ExistingExchangeRate))]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status409Conflict, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status500InternalServerError, Type = typeof(ProblemDetails))]
    [EndpointSummary("Add a new exchange rate. To correct an existing entry, use PUT instead.")]
    public async Task<IActionResult> Post(
        [FromBody][Description(@"The new exchange rate to record.")] NewExchangeRate newExchangeRate, CancellationToken cancellationToken = default)
    {
        var rate = await exchangeRateService.Create(newExchangeRate, cancellationToken);
        return CreatedAtRoute("GetExchangeRate", new { id = rate.ExchangeRateId }, rate);
    }

    [HttpPut("{id}", Name = "PutExchangeRate")]
    [Authorize(Policy = PermissionClaims.ExchangeRatesUpdate)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(ExistingExchangeRate))]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status500InternalServerError, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity, Type = typeof(ProblemDetails))]
    [EndpointSummary("Correct a rate's Rate/AsOf.")]
    [EndpointDescription(@"Corrects the Rate and AsOf of an existing manual exchange rate record. The currency pair is the record's identity and can't be changed. A fetched rate is refused with 422 keyed source.")]
    public async Task<IActionResult> Put(
        [FromRoute(Name = "id")][Description(@"The ID of the exchange rate record to update.")] Guid id,
        [FromBody][Description(@"The corrected Rate and AsOf.")] UpdateExchangeRate updateExchangeRate, CancellationToken cancellationToken = default)
    {
        var rate = await exchangeRateService.Update(id, updateExchangeRate, cancellationToken);
        if (rate is null)
        {
            return this.NotFoundProblem($"Exchange rate {id} not found.");
        }

        return Ok(rate);
    }

    [HttpDelete("{id}", Name = "DeleteExchangeRate")]
    [Authorize(Policy = PermissionClaims.ExchangeRatesDelete)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity, Type = typeof(ProblemDetails))]
    [EndpointSummary("Remove a mistaken manual exchange rate row. A fetched row is refused; the per-currency purge removes those.")]
    public async Task<IActionResult> Delete(
        [FromRoute(Name = "id")][Description(@"The ID of the exchange rate record to delete.")] Guid id, CancellationToken cancellationToken = default)
    {
        await exchangeRateService.Delete(id, cancellationToken);
        return NoContent();
    }
}
