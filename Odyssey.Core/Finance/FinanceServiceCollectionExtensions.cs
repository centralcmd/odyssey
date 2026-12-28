using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Odyssey.Core.Finance.ContractSchedules;
using Odyssey.Core.Finance.ExchangeRateSync;

namespace Odyssey.Core.Finance;

/// <summary>
/// The Finance module's request-scoped services, registered by the API. The worker shares only the narrower graphs
/// (<c>AddExchangeRateSync</c>, <c>AddFileAnalysis</c>, the instrument price sources), which stay separate.
/// </summary>
public static class FinanceServiceCollectionExtensions
{
    /// <summary>
    /// Accounts, terms, estimates, properties, budgets, transactions, currencies and rates, totals and net worth,
    /// files and tax statements, plus the Finance-owned lookups (<see cref="IContactReferenceGuard"/>,
    /// <see cref="IFileLookup"/>). The settings lookups Finance consumes are the host's to bind.
    /// </summary>
    public static IServiceCollection AddFinance(this IServiceCollection services)
    {
        services.AddScoped<AccountService>();
        services.AddScoped<TermService>();
        services.AddScoped<AccountEstimateService>();
        services.AddScoped<AccountSmartTagService>();
        services.AddScoped<PropertyService>();
        services.AddScoped<PropertySummaryService>();
        services.AddScoped<PropertyEstimateService>();
        services.AddScoped<PropertyEventService>();
        services.AddScoped<PropertySmartTagService>();
        services.AddScoped<PropertyFileService>();
        services.AddScoped<BudgetItemService>();
        services.AddScoped<BudgetService>();
        services.AddScoped<BudgetTotalsService>();
        services.AddScoped<TransactionService>();
        services.AddScoped<TransactionTagService>();
        services.AddScoped<CurrencyService>();
        services.AddScoped<ExchangeRateService>();
        services.AddScoped<CurrencyConversionService>();
        services.AddScoped<ExchangeRateSyncCurrencyService>();
        services.AddScoped<AccountTotalsService>();
        services.AddScoped<NetWorthHistoryService>();
        services.AddScoped<ExchangeRateHistoryService>();
        services.AddScoped<FileService>();
        // The content cap is the admin-editable setting, read live through the lookup, so lowering it needs no
        // redeploy (issue #421 Wave 4). The configured transport ceiling only sizes the host's request limits.
        services.AddScoped(sp => new FileValidationService(sp.GetRequiredService<IUploadLimitsLookup>()));
        services.AddScoped<FileAnalysisService>();
        services.AddScoped<TaxStatementService>();
        services.AddScoped<IContactReferenceGuard, ContactReferenceGuard>();
        services.AddScoped<IFileLookup, FileLookup>();
        return services;
    }

    /// <summary>Contracts, their parties, files, events, summary and smart tags.</summary>
    public static IServiceCollection AddContracts(this IServiceCollection services)
    {
        services.AddScoped<ContractService>();
        services.AddScoped<ContractPartyService>();
        services.AddScoped<ContractFileService>();
        services.AddScoped<ContractSummaryService>();
        services.AddScoped<ContractEventService>();
        services.AddScoped<ContractSmartTagService>();
        services.AddScoped<ContractSmartTagTransactionService>();
        services.AddScoped<ContractTransactionScheduleService>();
        services.TryAddScoped<ContractSchedulePlanner>();
        return services;
    }

    /// <summary>What the worker needs to create contracts' scheduled transactions (issue #776); the API never creates them.</summary>
    public static IServiceCollection AddScheduledTransactions(this IServiceCollection services)
    {
        services.TryAddScoped<CurrencyConversionService>();
        services.TryAddScoped<ContractSchedulePlanner>();
        services.AddScoped<ScheduledTransactionGenerator>();
        return services;
    }
}
