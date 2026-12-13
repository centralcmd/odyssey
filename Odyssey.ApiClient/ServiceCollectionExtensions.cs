using Microsoft.Extensions.DependencyInjection;
using Odyssey.ApiClient.Auth;
using Odyssey.ApiClient.Resources;
using Odyssey.Dtos.Application;
using Odyssey.Dtos.Books;
using Odyssey.Dtos.Finance;
using Odyssey.Dtos.Internet;
using Odyssey.Dtos.Journal;
using Odyssey.Dtos.Recipes;

namespace Odyssey.ApiClient;

/// <summary>Registers the Odyssey API client and its typed resource clients.</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="IOdysseyApi"/>, the antiforgery pipeline and every typed resource client
    /// as scoped services. The caller owns the <see cref="HttpClient"/> registration — its base
    /// address, and how it obtains the auth cookie, differ per host (the Blazor client adds a
    /// browser-credentials handler; a console or test consumer supplies a
    /// <see cref="HttpClientHandler"/> with a cookie container).
    /// </summary>
    public static IServiceCollection AddOdysseyApiClient(this IServiceCollection services)
    {
        services.AddScoped<AntiforgeryTokenStore>();
        services.AddTransient<AntiforgeryHandler>();
        services.AddScoped<AuthApiClient>();
        services.AddScoped<IOdysseyApi, OdysseyApi>();

        services.AddScoped<IAccountsApiClient, AccountsApiClient>();
        services.AddScoped<IPropertiesApiClient, PropertiesApiClient>();
        services.AddScoped<ITaxStatementsApiClient, TaxStatementsApiClient>();
        services.AddScoped<IBudgetsApiClient, BudgetsApiClient>();
        services.AddScoped<IBudgetItemsApiClient, BudgetItemsApiClient>();
        services.AddScoped<IUsersApiClient, UsersApiClient>();
        services.AddScoped<IUserPreferencesApiClient, UserPreferencesApiClient>();

        // The six tag resources share one contract; each closed client is bound to its own route.
        services.AddScoped<ITagsApiClient<ExistingTransactionTag>>(sp =>
            new TagsApiClient<ExistingTransactionTag>(sp.GetRequiredService<IOdysseyApi>(), "api/transaction-tags"));
        services.AddScoped<ITagsApiClient<ExistingJournalTag>>(sp =>
            new TagsApiClient<ExistingJournalTag>(sp.GetRequiredService<IOdysseyApi>(), "api/journal-tags"));
        services.AddScoped<ITagsApiClient<ExistingJournalTaskTag>>(sp =>
            new TagsApiClient<ExistingJournalTaskTag>(sp.GetRequiredService<IOdysseyApi>(), "api/task-tags"));
        services.AddScoped<ITagsApiClient<ExistingPhotoTag>>(sp =>
            new TagsApiClient<ExistingPhotoTag>(sp.GetRequiredService<IOdysseyApi>(), "api/photo-tags"));
        services.AddScoped<ITagsApiClient<ExistingNewsTag>>(sp =>
            new TagsApiClient<ExistingNewsTag>(sp.GetRequiredService<IOdysseyApi>(), "api/news-tags"));
        services.AddScoped<ITagsApiClient<ExistingBookTag>>(sp =>
            new TagsApiClient<ExistingBookTag>(sp.GetRequiredService<IOdysseyApi>(), "api/book-tags"));
        services.AddScoped<IBooksApiClient, BooksApiClient>();
        services.AddScoped<ITagsApiClient<ExistingRecipeTag>>(sp =>
            new TagsApiClient<ExistingRecipeTag>(sp.GetRequiredService<IOdysseyApi>(), "api/recipe-tags"));
        services.AddScoped<IFileAnalysisApiClient, FileAnalysisApiClient>();
        services.AddScoped<ICurrenciesApiClient, CurrenciesApiClient>();
        services.AddScoped<IExchangeRatesApiClient, ExchangeRatesApiClient>();
        services.AddScoped<IExchangeRateSyncApiClient, ExchangeRateSyncApiClient>();
        services.AddScoped<IInstrumentsApiClient, InstrumentsApiClient>();
        services.AddScoped<IInstrumentPricesApiClient, InstrumentPricesApiClient>();
        services.AddScoped<IInstrumentPriceSourcesApiClient, InstrumentPriceSourcesApiClient>();
        services.AddScoped<IBackgroundJobsApiClient, BackgroundJobsApiClient>();
        services.AddScoped<IFileStorageApiClient, FileStorageApiClient>();
        services.AddScoped<ITransactionsApiClient, TransactionsApiClient>();
        services.AddScoped<ITransactionTagsApiClient, TransactionTagsApiClient>();
        services.AddScoped<IContactsApiClient, ContactsApiClient>();
        services.AddScoped<IFilesApiClient, FilesApiClient>();
        services.AddScoped<IContractsApiClient, ContractsApiClient>();
        services.AddScoped<IJournalApiClient, JournalApiClient>();
        services.AddScoped<IJournalIcsApiClient, JournalIcsApiClient>();
        services.AddScoped<ITaskApiClient, TaskApiClient>();
        services.AddScoped<ICalendarApiClient, CalendarApiClient>();
        services.AddScoped<ILocationsApiClient, LocationsApiClient>();
        services.AddScoped<IWeatherApiClient, WeatherApiClient>();
        services.AddScoped<IMapStylesApiClient, MapStylesApiClient>();
        services.AddScoped<IContactVCardApiClient, ContactVCardApiClient>();
        services.AddScoped<IPhotosApiClient, PhotosApiClient>();
        services.AddScoped<IPhotoTagsApiClient, PhotoTagsApiClient>();
        services.AddScoped<IAlbumsApiClient, AlbumsApiClient>();
        services.AddScoped<IRecipesApiClient, RecipesApiClient>();
        services.AddScoped<IRecipeImportsApiClient, RecipeImportsApiClient>();
        services.AddScoped<IFileExportApiClient, FileExportApiClient>();
        services.AddScoped<IProfileApiClient, ProfileApiClient>();
        services.AddScoped<ISystemSettingsApiClient, SystemSettingsApiClient>();
        services.AddScoped<ISecretSettingsApiClient, SecretSettingsApiClient>();
        services.AddScoped<ILegalApiClient, LegalApiClient>();
        services.AddScoped<IImportLimitsApiClient, ImportLimitsApiClient>();
        services.AddScoped<IUploadLimitsApiClient, UploadLimitsApiClient>();
        // The per-area limits share one contract; each closed client is bound to its own route.
        services.AddScoped<IAreaLimitsApiClient<AccountLimitsDto>>(sp =>
            new AreaLimitsApiClient<AccountLimitsDto>(sp.GetRequiredService<IOdysseyApi>(), "api/account-limits"));
        services.AddScoped<IAreaLimitsApiClient<ContractLimitsDto>>(sp =>
            new AreaLimitsApiClient<ContractLimitsDto>(sp.GetRequiredService<IOdysseyApi>(), "api/contract-limits"));
        services.AddScoped<IAreaLimitsApiClient<PropertyLimitsDto>>(sp =>
            new AreaLimitsApiClient<PropertyLimitsDto>(sp.GetRequiredService<IOdysseyApi>(), "api/property-limits"));
        services.AddScoped<IFileAnalysisDisclosureApiClient, FileAnalysisDisclosureApiClient>();
        services.AddScoped<INewsApiClient, NewsApiClient>();
        services.AddScoped<IPodcastsApiClient, PodcastsApiClient>();

        return services;
    }
}
