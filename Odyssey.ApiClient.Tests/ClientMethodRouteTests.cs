using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Odyssey.ApiClient.Auth;
using Odyssey.ApiClient.Contracts;
using Odyssey.ApiClient.Resources;
using Odyssey.Dtos.Application;
using Odyssey.Dtos.Finance;
using Odyssey.Dtos.Internet;
using Odyssey.Dtos.Journal;
using Odyssey.Testing.Http;
using Xunit;

namespace Odyssey.ApiClient.Tests;

/// <summary>
/// The method and route of every typed client method no other test in this project exercised (issue #728 §6), in the
/// <see cref="ScopedWriteRouteTests"/> style: one table row per method, each asserting the one request it sends. A
/// renamed or re-scoped controller route the client was not updated for fails here instead of as a 404 in the browser.
/// </summary>
/// <remarks>
/// The request bodies are not under test — each method's DTO is passed as <see cref="Body{T}"/> (null) wherever the
/// method forwards it unread, so a row needs no fixture data and stays about the route. The expected routes were
/// checked against the controllers' route attributes when the table was written.
/// </remarks>
public class ClientMethodRouteTests
{
    private static readonly Guid A = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid B = Guid.Parse("22222222-2222-2222-2222-222222222222");

    /// <summary>A body the route test does not read.</summary>
    private static T Body<T>() where T : class => default!;

    private static ApiUpload Upload(string name, string type) => new(name, type, 3, () => new MemoryStream([1, 2, 3]));

    private static readonly Dictionary<string, (string Method, string Path, Func<Clients, Task> Call)> Routes = new(StringComparer.Ordinal)
    {
        // ── Limits and disclosure lookups ───────────────────────────────────────────────────────────────
        // The per-area limits clients are bound to their route at registration, so they are resolved from AddOdysseyApiClient.
        ["AreaLimitsApiClient<AccountLimitsDto>.GetAsync"] = ("GET", "/api/account-limits", c => c.Registered<IAreaLimitsApiClient<AccountLimitsDto>>().GetAsync()),
        ["AreaLimitsApiClient<ContractLimitsDto>.GetAsync"] = ("GET", "/api/contract-limits", c => c.Registered<IAreaLimitsApiClient<ContractLimitsDto>>().GetAsync()),
        ["AreaLimitsApiClient<PropertyLimitsDto>.GetAsync"] = ("GET", "/api/property-limits", c => c.Registered<IAreaLimitsApiClient<PropertyLimitsDto>>().GetAsync()),
        ["ImportLimitsApiClient.GetAsync"] = ("GET", "/api/import-limits", c => new ImportLimitsApiClient(c.Api).GetAsync()),
        ["UploadLimitsApiClient.GetAsync"] = ("GET", "/api/upload-limits", c => new UploadLimitsApiClient(c.Api).GetAsync()),
        ["FileAnalysisDisclosureApiClient.GetAsync"] = ("GET", "/api/file-analysis/disclosure", c => new FileAnalysisDisclosureApiClient(c.Api).GetAsync()),

        // ── Accounts ────────────────────────────────────────────────────────────────────────────────────
        ["AccountsApiClient.CreateAsync"] = ("POST", "/api/accounts", c => new AccountsApiClient(c.Api).CreateAsync(Body<NewAccount>())),
        ["AccountsApiClient.ListAsync"] = ("GET", "/api/accounts", c => new AccountsApiClient(c.Api).ListAsync(1, 25)),
        ["AccountsApiClient.ListContractsAsync"] = ("GET", $"/api/accounts/{A}/contracts", c => new AccountsApiClient(c.Api).ListContractsAsync(A)),
        ["AccountsApiClient.ListEstimatesAsync"] = ("GET", $"/api/accounts/{A}/estimates", c => new AccountsApiClient(c.Api).ListEstimatesAsync(A)),
        ["AccountsApiClient.ListFilesAsync"] = ("GET", $"/api/accounts/{A}/files", c => new AccountsApiClient(c.Api).ListFilesAsync(A)),
        ["AccountsApiClient.ListSmartTagsAsync"] = ("GET", $"/api/accounts/{A}/smart-tags", c => new AccountsApiClient(c.Api).ListSmartTagsAsync(A)),
        ["AccountsApiClient.UpdateAsync"] = ("PUT", $"/api/accounts/{A}", c => new AccountsApiClient(c.Api).UpdateAsync(A, Body<NewAccount>())),

        // ── Photos, albums and photo tags ───────────────────────────────────────────────────────────────
        ["AlbumsApiClient.CreateAsync"] = ("POST", "/api/albums", c => new AlbumsApiClient(c.Api).CreateAsync(Body<NewPhotoAlbum>())),
        ["AlbumsApiClient.ListAllAsync"] = ("GET", "/api/albums", c => new AlbumsApiClient(c.Api).ListAllAsync()),
        ["AlbumsApiClient.UpdateAsync"] = ("PUT", $"/api/albums/{A}", c => new AlbumsApiClient(c.Api).UpdateAsync(A, Body<UpdatePhotoAlbum>())),
        ["PhotoTagsApiClient.ListAllAsync"] = ("GET", "/api/photo-tags", c => new PhotoTagsApiClient(c.Api).ListAllAsync()),
        ["PhotoTagsApiClient.ListAsync"] = ("GET", "/api/photo-tags", c => new PhotoTagsApiClient(c.Api).ListAsync(1, 25)),
        ["PhotosApiClient.GetStatsAsync"] = ("GET", "/api/photos/stats", c => new PhotosApiClient(c.Api).GetStatsAsync()),

        // ── Identity (the built-in MapIdentityApi routes) ───────────────────────────────────────────────
        ["AntiforgeryTokenStore.GetTokenAsync"] = ("GET", "/api/antiforgery/token", c => c.Antiforgery.GetTokenAsync()),
        ["AuthApiClient.ConfirmEmailAsync"] = ("GET", "/confirmEmail", c => c.Auth.ConfirmEmailAsync("user-1", "code")),
        ["AuthApiClient.GetInfoAsync"] = ("GET", "/manage/info", c => c.Auth.GetInfoAsync()),
        ["AuthApiClient.RegisterAsync"] = ("POST", "/register", c => c.Auth.RegisterAsync(Body<RegisterRequest>())),
        ["AuthApiClient.GetTwoFactorStatusAsync"] = ("POST", "/manage/2fa", c => c.Auth.GetTwoFactorStatusAsync()),
        ["AuthApiClient.EnableTwoFactorAsync"] = ("POST", "/manage/2fa", c => c.Auth.EnableTwoFactorAsync("123456")),
        ["AuthApiClient.DisableTwoFactorAsync"] = ("POST", "/manage/2fa", c => c.Auth.DisableTwoFactorAsync()),
        ["AuthApiClient.ResetTwoFactorKeyAsync"] = ("POST", "/manage/2fa", c => c.Auth.ResetTwoFactorKeyAsync()),
        ["AuthApiClient.RegenerateRecoveryCodesAsync"] = ("POST", "/manage/2fa", c => c.Auth.RegenerateRecoveryCodesAsync()),
        ["AuthApiClient.ForgetTwoFactorMachineAsync"] = ("POST", "/manage/2fa", c => c.Auth.ForgetTwoFactorMachineAsync()),

        // ── Books, budgets ──────────────────────────────────────────────────────────────────────────────
        ["BooksApiClient.GetAsync"] = ("GET", $"/api/books/{A}", c => new BooksApiClient(c.Api).GetAsync(A)),
        ["BudgetItemsApiClient.CreateAsync"] = ("POST", "/api/budget-items", c => new BudgetItemsApiClient(c.Api).CreateAsync(Body<NewBudgetItem>())),
        ["BudgetItemsApiClient.UpdateAsync"] = ("PUT", $"/api/budget-items/{A}", c => new BudgetItemsApiClient(c.Api).UpdateAsync(A, Body<NewBudgetItem>())),
        ["BudgetItemsApiClient.DeleteAsync"] = ("DELETE", $"/api/budget-items/{A}", c => new BudgetItemsApiClient(c.Api).DeleteAsync(A)),
        ["BudgetsApiClient.CreateAsync"] = ("POST", "/api/budgets", c => new BudgetsApiClient(c.Api).CreateAsync(Body<NewBudget>())),
        ["BudgetsApiClient.GetReportAsync"] = ("GET", $"/api/budgets/{A}/transactions", c => new BudgetsApiClient(c.Api).GetReportAsync(A)),
        ["BudgetsApiClient.ListAllAsync"] = ("GET", "/api/budgets", c => new BudgetsApiClient(c.Api).ListAllAsync()),
        ["BudgetsApiClient.ListAsync"] = ("GET", "/api/budgets", c => new BudgetsApiClient(c.Api).ListAsync(1, 25)),
        ["BudgetsApiClient.UpdateAsync"] = ("PUT", $"/api/budgets/{A}", c => new BudgetsApiClient(c.Api).UpdateAsync(A, Body<NewBudget>())),

        // ── Calendar ────────────────────────────────────────────────────────────────────────────────────
        ["CalendarApiClient.CreateCalendarAsync"] = ("POST", "/api/calendars", c => new CalendarApiClient(c.Api).CreateCalendarAsync(Body<NewCalendar>())),
        ["CalendarApiClient.ListCalendarsAsync"] = ("GET", "/api/calendars", c => new CalendarApiClient(c.Api).ListCalendarsAsync()),
        ["CalendarApiClient.UpdateCalendarAsync"] = ("PUT", $"/api/calendars/{A}", c => new CalendarApiClient(c.Api).UpdateCalendarAsync(A, Body<NewCalendar>())),
        ["CalendarApiClient.DeleteCalendarAsync"] = ("DELETE", $"/api/calendars/{A}", c => new CalendarApiClient(c.Api).DeleteCalendarAsync(A)),
        ["CalendarApiClient.CreateEventAsync"] = ("POST", "/api/calendar-events", c => new CalendarApiClient(c.Api).CreateEventAsync(Body<NewCalendarEvent>())),
        ["CalendarApiClient.GetEventAsync"] = ("GET", $"/api/calendar-events/{A}", c => new CalendarApiClient(c.Api).GetEventAsync(A)),
        ["CalendarApiClient.UpdateEventAsync"] = ("PUT", $"/api/calendar-events/{A}", c => new CalendarApiClient(c.Api).UpdateEventAsync(A, Body<NewCalendarEvent>())),
        ["CalendarApiClient.DeleteEventAsync"] = ("DELETE", $"/api/calendar-events/{A}", c => new CalendarApiClient(c.Api).DeleteEventAsync(A)),
        ["CalendarApiClient.CreatePatternAsync"] = ("POST", "/api/recurrence-patterns", c => new CalendarApiClient(c.Api).CreatePatternAsync(Body<NewRecurrencePattern>())),
        ["CalendarApiClient.GetPatternResultAsync"] = ("GET", $"/api/recurrence-patterns/{A}", c => new CalendarApiClient(c.Api).GetPatternResultAsync(A)),
        ["CalendarApiClient.UpdatePatternAsync"] = ("PUT", $"/api/recurrence-patterns/{A}", c => new CalendarApiClient(c.Api).UpdatePatternAsync(A, Body<NewRecurrencePattern>())),
        ["CalendarApiClient.DeletePatternAsync"] = ("DELETE", $"/api/recurrence-patterns/{A}", c => new CalendarApiClient(c.Api).DeletePatternAsync(A)),

        // ── Contacts ────────────────────────────────────────────────────────────────────────────────────
        ["ContactVCardApiClient.ExportManyAsync"] = ("GET", "/api/contacts/vcard", c => new ContactVCardApiClient(c.Api).ExportManyAsync()),
        ["ContactVCardApiClient.ExportOneAsync"] = ("GET", $"/api/contacts/{A}/vcard", c => new ContactVCardApiClient(c.Api).ExportOneAsync(A)),
        ["ContactVCardApiClient.ImportAsync"] = ("POST", "/api/contacts/vcard", c => new ContactVCardApiClient(c.Api).ImportAsync(Upload("contacts.vcf", "text/vcard"))),
        ["ContactsApiClient.UpdateAsync"] = ("PUT", $"/api/contacts/{A}", c => new ContactsApiClient(c.Api).UpdateAsync(A, Body<NewContact>())),
        ["ContactsApiClient.DeleteWithDetachAsync"] = ("DELETE", $"/api/contacts/{A}?detachBlockingLinks=true", c => new ContactsApiClient(c.Api).DeleteWithDetachAsync(A)),
        ["ContactsApiClient.UploadAvatarAsync"] = ("POST", $"/api/contacts/{A}/avatar", c => new ContactsApiClient(c.Api).UploadAvatarAsync(A, Upload("a.png", "image/png"))),
        ["ContactsApiClient.DeleteAvatarAsync"] = ("DELETE", $"/api/contacts/{A}/avatar", c => new ContactsApiClient(c.Api).DeleteAvatarAsync(A)),
        ["ContactsApiClient.ListAddressesAsync"] = ("GET", $"/api/contacts/{A}/addresses", c => new ContactsApiClient(c.Api).ListAddressesAsync(A)),
        ["ContactsApiClient.AddAddressAsync"] = ("POST", $"/api/contacts/{A}/addresses", c => new ContactsApiClient(c.Api).AddAddressAsync(A, Body<NewAddress>())),
        ["ContactsApiClient.UpdateAddressAsync"] = ("PUT", $"/api/contacts/{A}/addresses/{B}", c => new ContactsApiClient(c.Api).UpdateAddressAsync(A, B, Body<NewAddress>())),
        ["ContactsApiClient.ListEmailsAsync"] = ("GET", $"/api/contacts/{A}/emails", c => new ContactsApiClient(c.Api).ListEmailsAsync(A)),
        ["ContactsApiClient.AddEmailAsync"] = ("POST", $"/api/contacts/{A}/emails", c => new ContactsApiClient(c.Api).AddEmailAsync(A, Body<NewEmailAddress>())),
        ["ContactsApiClient.UpdateEmailAsync"] = ("PUT", $"/api/contacts/{A}/emails/{B}", c => new ContactsApiClient(c.Api).UpdateEmailAsync(A, B, Body<NewEmailAddress>())),
        ["ContactsApiClient.ListPhonesAsync"] = ("GET", $"/api/contacts/{A}/phones", c => new ContactsApiClient(c.Api).ListPhonesAsync(A)),
        ["ContactsApiClient.AddPhoneAsync"] = ("POST", $"/api/contacts/{A}/phones", c => new ContactsApiClient(c.Api).AddPhoneAsync(A, Body<NewPhoneNumber>())),
        ["ContactsApiClient.UpdatePhoneAsync"] = ("PUT", $"/api/contacts/{A}/phones/{B}", c => new ContactsApiClient(c.Api).UpdatePhoneAsync(A, B, Body<NewPhoneNumber>())),

        // ── Contracts ───────────────────────────────────────────────────────────────────────────────────
        ["ContractsApiClient.AddPartyAsync"] = ("POST", $"/api/contracts/{A}/parties", c => new ContractsApiClient(c.Api).AddPartyAsync(A, Body<ContractPartyRequest>())),
        ["ContractsApiClient.UpdatePartyAsync"] = ("PUT", $"/api/contracts/{A}/parties/{B}", c => new ContractsApiClient(c.Api).UpdatePartyAsync(A, B, Body<ContractPartyRequest>())),
        ["ContractsApiClient.ListTermsAsync"] = ("GET", $"/api/contracts/{A}/terms", c => new ContractsApiClient(c.Api).ListTermsAsync(A)),
        ["ContractsApiClient.AddTermAsync"] = ("POST", $"/api/contracts/{A}/terms", c => new ContractsApiClient(c.Api).AddTermAsync(A, Body<NewTerm>())),
        ["ContractsApiClient.UpdateTermAsync"] = ("PUT", $"/api/contracts/{A}/terms/{B}", c => new ContractsApiClient(c.Api).UpdateTermAsync(A, B, Body<NewTerm>())),
        ["ContractsApiClient.DeleteTermAsync"] = ("DELETE", $"/api/contracts/{A}/terms/{B}", c => new ContractsApiClient(c.Api).DeleteTermAsync(A, B)),

        // ── Exchange rates ──────────────────────────────────────────────────────────────────────────────
        ["ExchangeRateSyncApiClient.RefreshStatusAsync"] = ("POST", "/api/system-settings/exchange-rate-sync/status/refresh", c => new ExchangeRateSyncApiClient(c.Api).RefreshStatusAsync()),
        ["ExchangeRatesApiClient.CreateAsync"] = ("POST", "/api/exchange-rates", c => new ExchangeRatesApiClient(c.Api).CreateAsync(Body<NewExchangeRate>())),
        ["ExchangeRatesApiClient.UpdateAsync"] = ("PUT", $"/api/exchange-rates/{A}", c => new ExchangeRatesApiClient(c.Api).UpdateAsync(A, Body<UpdateExchangeRate>())),

        // ── File analysis, files and the admin export ───────────────────────────────────────────────────
        ["FileAnalysisApiClient.GetJobAsync"] = ("GET", $"/api/file-analysis/{A}", c => new FileAnalysisApiClient(c.Api).GetJobAsync(A)),
        ["FileAnalysisApiClient.MatchAsync"] = ("POST", $"/api/file-analysis/{A}/match", c => new FileAnalysisApiClient(c.Api).MatchAsync(A)),
        ["FileAnalysisApiClient.ImportAsync"] = ("POST", $"/api/file-analysis/{A}/import", c => new FileAnalysisApiClient(c.Api).ImportAsync(A, Body<ImportRequest>())),
        ["FileAnalysisApiClient.ListAuditAsync"] = ("GET", "/api/file-analysis/audit", c => new FileAnalysisApiClient(c.Api).ListAuditAsync()),
        ["FileExportApiClient.GetSummaryAsync"] = ("GET", "/api/admin/files/export/summary", c => new FileExportApiClient(c.Api).GetSummaryAsync()),
        ["FileExportApiClient.DownloadAsync"] = ("GET", "/api/admin/files/export", c => new FileExportApiClient(c.Api).DownloadAsync()),
        ["FileExportApiClient.DownloadFilteredAsync"] = ("GET", "/api/admin/files/export/filtered", c => new FileExportApiClient(c.Api).DownloadFilteredAsync()),
        ["FilesApiClient.ListAllAsync"] = ("GET", "/api/files", c => new FilesApiClient(c.Api).ListAllAsync()),
        ["FilesApiClient.GetMetadataAsync"] = ("GET", $"/api/files/{A}", c => new FilesApiClient(c.Api).GetMetadataAsync(A)),
        ["FilesApiClient.GetContentAsync"] = ("GET", $"/api/files/{A}/content", c => new FilesApiClient(c.Api).GetContentAsync(A)),
        ["FilesApiClient.AttachToAccountAsync"] = ("POST", $"/api/accounts/{A}/files", c => new FilesApiClient(c.Api).AttachToAccountAsync(A, B, AccountFileType.Statement)),
        ["FilesApiClient.AttachToTransactionAsync"] = ("POST", $"/api/transactions/{A}/files", c => new FilesApiClient(c.Api).AttachToTransactionAsync(A, B, TransactionFileType.Receipt)),

        // ── Journal and tasks (ICS) ─────────────────────────────────────────────────────────────────────
        ["JournalIcsApiClient.ImportAsync"] = ("POST", "/api/journal-entries/vjournal", c => new JournalIcsApiClient(c.Api).ImportAsync(Upload("entries.ics", "text/calendar"))),
        ["TaskApiClient.GetResultAsync"] = ("GET", $"/api/tasks/{A}", c => new TaskApiClient(c.Api).GetResultAsync(A)),
        ["TaskApiClient.ImportIcsAsync"] = ("POST", "/api/tasks/ics", c => new TaskApiClient(c.Api).ImportIcsAsync(Upload("tasks.ics", "text/calendar"))),

        // ── Legal, profile, settings, users ─────────────────────────────────────────────────────────────
        ["LegalApiClient.GetStatusAsync"] = ("GET", "/api/legal/status", c => new LegalApiClient(c.Api).GetStatusAsync()),
        ["ProfileApiClient.SaveAsync"] = ("PUT", "/api/profile", c => new ProfileApiClient(c.Api).SaveAsync(Body<Odyssey.Dtos.Application.ProfileDto>())),
        ["SecretSettingsApiClient.GetAsync"] = ("GET", "/api/system-settings/secrets", c => new SecretSettingsApiClient(c.Api).GetAsync()),
        ["SecretSettingsApiClient.SetAsync"] = ("PUT", "/api/system-settings/secrets/FileAnalysisApiKey", c => new SecretSettingsApiClient(c.Api).SetAsync("FileAnalysisApiKey", "value")),
        ["SecretSettingsApiClient.ClearAsync"] = ("DELETE", "/api/system-settings/secrets/FileAnalysisApiKey", c => new SecretSettingsApiClient(c.Api).ClearAsync("FileAnalysisApiKey")),
        ["SystemSettingsApiClient.UpdateAsync"] = ("PUT", "/api/system-settings", c => new SystemSettingsApiClient(c.Api).UpdateAsync(Body<Odyssey.Dtos.Application.SystemSettingsUpdate>())),
        ["UsersApiClient.ListAllAsync"] = ("GET", "/api/users", c => new UsersApiClient(c.Api).ListAllAsync()),
        ["UsersApiClient.ListAsync"] = ("GET", "/api/users", c => new UsersApiClient(c.Api).ListAsync(1, 25)),
        ["UsersApiClient.ListRolesAsync"] = ("GET", "/api/users/roles", c => new UsersApiClient(c.Api).ListRolesAsync()),
        ["UsersApiClient.UpdateAsync"] = ("PATCH", "/api/users/user-1", c => new UsersApiClient(c.Api).UpdateAsync("user-1", Body<Odyssey.Dtos.Application.UpdatedUser>())),
        ["UsersApiClient.UpdateRoleAsync"] = ("PUT", "/api/users/user-1/role", c => new UsersApiClient(c.Api).UpdateRoleAsync("user-1", Body<Odyssey.Dtos.Application.UpdatedUserRole>())),

        // ── News and podcasts ───────────────────────────────────────────────────────────────────────────
        ["NewsApiClient.GetStatusAsync"] = ("GET", "/api/news-status", c => new NewsApiClient(c.Api).GetStatusAsync()),
        ["NewsApiClient.GetCatalogueAsync"] = ("GET", "/api/news-feeds/catalogue", c => new NewsApiClient(c.Api).GetCatalogueAsync()),
        ["NewsApiClient.UpdateFeedAsync"] = ("PUT", $"/api/news-feeds/{A}", c => new NewsApiClient(c.Api).UpdateFeedAsync(A, Body<UpdateNewsFeed>())),
        ["NewsApiClient.SetFeedTagsAsync"] = ("PUT", $"/api/news-feeds/{A}/tags", c => new NewsApiClient(c.Api).SetFeedTagsAsync(A, [B])),
        ["NewsApiClient.ArchiveFeedAsync"] = ("POST", $"/api/news-feeds/{A}/archive", c => new NewsApiClient(c.Api).ArchiveFeedAsync(A)),
        ["NewsApiClient.UnarchiveFeedAsync"] = ("POST", $"/api/news-feeds/{A}/unarchive", c => new NewsApiClient(c.Api).UnarchiveFeedAsync(A)),
        ["NewsApiClient.ReleaseQuarantineAsync"] = ("POST", $"/api/news-feeds/{A}/release-quarantine", c => new NewsApiClient(c.Api).ReleaseQuarantineAsync(A)),
        ["NewsApiClient.GetArticleAsync"] = ("GET", $"/api/news-articles/{A}", c => new NewsApiClient(c.Api).GetArticleAsync(A)),
        ["NewsApiClient.SetArticleTagsAsync"] = ("PUT", $"/api/news-articles/{A}/tags", c => new NewsApiClient(c.Api).SetArticleTagsAsync(A, [B])),
        ["NewsApiClient.RemoveArticleTagAsync"] = ("DELETE", $"/api/news-articles/{A}/tags/{B}", c => new NewsApiClient(c.Api).RemoveArticleTagAsync(A, B)),
        ["NewsApiClient.ListRevisionsAsync"] = ("GET", $"/api/news-articles/{A}/revisions", c => new NewsApiClient(c.Api).ListRevisionsAsync(A)),
        ["NewsApiClient.GetRevisionAsync"] = ("GET", $"/api/news-articles/{A}/revisions/3", c => new NewsApiClient(c.Api).GetRevisionAsync(A, 3)),
        ["NewsApiClient.GetExtractionAsync"] = ("GET", $"/api/news-articles/{A}/extractions/ai", c => new NewsApiClient(c.Api).GetExtractionAsync(A, NewsExtractionMethod.Ai)),
        ["NewsApiClient.RequestStandardExtractionAsync"] = ("POST", $"/api/news-articles/{A}/extractions/standard", c => new NewsApiClient(c.Api).RequestStandardExtractionAsync(A, NewsExtractionTrigger.User)),
        ["NewsApiClient.RequestAiExtractionAsync"] = ("POST", $"/api/news-articles/{A}/extractions/ai", c => new NewsApiClient(c.Api).RequestAiExtractionAsync(A, "v1")),
        ["NewsApiClient.GetAiExtractionOptionsAsync"] = ("GET", "/api/news-ai-extraction/options", c => new NewsApiClient(c.Api).GetAiExtractionOptionsAsync()),
        ["PodcastsApiClient.GetCatalogueAsync"] = ("GET", "/api/news-feeds/catalogue?kind=Podcast", c => new PodcastsApiClient(c.Api).GetCatalogueAsync()),
        ["PodcastsApiClient.GetEpisodeAsync"] = ("GET", $"/api/podcast-episodes/{A}", c => new PodcastsApiClient(c.Api).GetEpisodeAsync(A)),
        ["PodcastsApiClient.RequestAudioAsync"] = ("POST", $"/api/podcast-episodes/{A}/audio", c => new PodcastsApiClient(c.Api).RequestAudioAsync(A)),
        ["PodcastsApiClient.RemoveAudioAsync"] = ("DELETE", $"/api/podcast-episodes/{A}/audio", c => new PodcastsApiClient(c.Api).RemoveAudioAsync(A)),
        ["PodcastsApiClient.GetDownloadAllPreviewAsync"] = ("GET", $"/api/news-feeds/{A}/podcast-audio/download-all", c => new PodcastsApiClient(c.Api).GetDownloadAllPreviewAsync(A)),
        ["PodcastsApiClient.DownloadAllAsync"] = ("POST", $"/api/news-feeds/{A}/podcast-audio/download-all", c => new PodcastsApiClient(c.Api).DownloadAllAsync(A)),

        // ── Properties ──────────────────────────────────────────────────────────────────────────────────
        ["PropertiesApiClient.ListAllAsync"] = ("GET", "/api/properties", c => new PropertiesApiClient(c.Api).ListAllAsync()),

        // ── Recipe imports ──────────────────────────────────────────────────────────────────────────────
        ["RecipeImportsApiClient.GetOptionsAsync"] = ("GET", "/api/recipe-imports/options", c => new RecipeImportsApiClient(c.Api).GetOptionsAsync()),
        ["RecipeImportsApiClient.CreateAsync"] = ("POST", "/api/recipe-imports", c => new RecipeImportsApiClient(c.Api).CreateAsync(
            new RecipeImportSubmission(B, "Buns", [], [], "v1", ConsentAcknowledged: true))),
        ["RecipeImportsApiClient.ListAsync"] = ("GET", "/api/recipe-imports", c => new RecipeImportsApiClient(c.Api).ListAsync()),
        ["RecipeImportsApiClient.GetAsync"] = ("GET", $"/api/recipe-imports/{A}", c => new RecipeImportsApiClient(c.Api).GetAsync(A)),
        ["RecipeImportsApiClient.UpdateDraftAsync"] = ("PUT", $"/api/recipe-imports/{A}/drafts/{B}", c => new RecipeImportsApiClient(c.Api).UpdateDraftAsync(A, B, Body<Odyssey.Dtos.Recipes.UpdateRecipeImportDraft>())),
        ["RecipeImportsApiClient.AcceptAsync"] = ("POST", $"/api/recipe-imports/{A}/drafts/{B}/accept", c => new RecipeImportsApiClient(c.Api).AcceptAsync(A, B, Body<Odyssey.Dtos.Recipes.AcceptRecipeImportDraft>())),
        ["RecipeImportsApiClient.DiscardAsync"] = ("POST", $"/api/recipe-imports/{A}/drafts/{B}/discard", c => new RecipeImportsApiClient(c.Api).DiscardAsync(A, B)),
        ["RecipeImportsApiClient.CancelAsync"] = ("POST", $"/api/recipe-imports/{A}/cancel", c => new RecipeImportsApiClient(c.Api).CancelAsync(A)),
        ["RecipeImportsApiClient.DeleteAsync"] = ("DELETE", $"/api/recipe-imports/{A}", c => new RecipeImportsApiClient(c.Api).DeleteAsync(A)),
        ["RecipeImportsApiClient.ListLibraryFilesAsync"] = ("GET", "/api/recipe-imports/library-files", c => new RecipeImportsApiClient(c.Api).ListLibraryFilesAsync()),

        // ── Tax statements, transactions ────────────────────────────────────────────────────────────────
        ["TaxStatementsApiClient.CreateAsync"] = ("POST", "/api/tax-statements", c => new TaxStatementsApiClient(c.Api).CreateAsync(Body<NewTaxStatement>())),
        ["TaxStatementsApiClient.ListAsync"] = ("GET", "/api/tax-statements", c => new TaxStatementsApiClient(c.Api).ListAsync(1, 25)),
        ["TaxStatementsApiClient.ListAllAsync"] = ("GET", "/api/tax-statements", c => new TaxStatementsApiClient(c.Api).ListAllAsync()),
        ["TaxStatementsApiClient.GetAsync"] = ("GET", $"/api/tax-statements/{A}", c => new TaxStatementsApiClient(c.Api).GetAsync(A)),
        ["TaxStatementsApiClient.GetReportAsync"] = ("GET", $"/api/tax-statements/{A}/report", c => new TaxStatementsApiClient(c.Api).GetReportAsync(A)),
        ["TaxStatementsApiClient.UpdateAsync"] = ("PUT", $"/api/tax-statements/{A}", c => new TaxStatementsApiClient(c.Api).UpdateAsync(A, Body<UpdateTaxStatement>())),
        ["TaxStatementsApiClient.UpdateStatusAsync"] = ("PATCH", $"/api/tax-statements/{A}/status", c => new TaxStatementsApiClient(c.Api).UpdateStatusAsync(A, Body<UpdateTaxStatementStatus>())),
        ["TaxStatementsApiClient.UpdateTagsAsync"] = ("PUT", $"/api/tax-statements/{A}/tags", c => new TaxStatementsApiClient(c.Api).UpdateTagsAsync(A, Body<UpdateTaxStatementTags>())),
        ["TaxStatementsApiClient.DeleteAsync"] = ("DELETE", $"/api/tax-statements/{A}", c => new TaxStatementsApiClient(c.Api).DeleteAsync(A)),
        ["TransactionsApiClient.UpdateAsync"] = ("PUT", $"/api/transactions/{A}", c => new TransactionsApiClient(c.Api).UpdateAsync(A, Body<NewTransaction>())),

        // ── Weather ─────────────────────────────────────────────────────────────────────────────────────
        ["WeatherApiClient.PreferencesAsync"] = ("GET", "/api/weather/preferences", c => new WeatherApiClient(c.Api).PreferencesAsync()),
        ["WeatherApiClient.HourlyAsync"] = ("GET", "/api/weather/hourly", c => new WeatherApiClient(c.Api).HourlyAsync(
            new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc), new DateTime(2026, 11, 2, 0, 0, 0, DateTimeKind.Utc))),
        ["WeatherApiClient.AlertsAsync"] = ("GET", "/api/weather/alerts", c => new WeatherApiClient(c.Api).AlertsAsync()),
        ["WeatherApiClient.AstronomyAsync"] = ("GET", "/api/weather/astronomy", c => new WeatherApiClient(c.Api).AstronomyAsync()),
        ["WeatherApiClient.AirQualityAsync"] = ("GET", "/api/weather/air-quality", c => new WeatherApiClient(c.Api).AirQualityAsync()),

        // ── The transport's own file helpers, which every download goes through ────────────────────────
        ["OdysseyApi.GetFileAsync"] = ("GET", $"/api/files/{A}/content", c => c.Api.GetFileAsync($"api/files/{A}/content", "file.pdf")),
        ["OdysseyApi.DownloadExportAsync"] = ("GET", "/api/admin/files/export", c => c.Api.DownloadExportAsync(HttpMethod.Get, "api/admin/files/export", null, "export.zip")),
    };

    public static TheoryData<string> RouteKeys() => [.. Routes.Keys.Order(StringComparer.Ordinal)];

    [Theory]
    [MemberData(nameof(RouteKeys))]
    public async Task The_method_sends_its_documented_verb_to_its_route(string key)
    {
        var (method, path, call) = Routes[key];
        using var clients = new Clients();

        await call(clients);

        // The first request is the operation itself; a paged "all" read may follow it with more pages.
        Assert.NotEmpty(clients.Handler.Requests);
        var request = clients.Handler.Requests[0];
        Assert.Equal(method, request.Method.Method);
        Assert.Equal(path, path.Contains('?') ? request.Uri!.PathAndQuery : request.Path);
    }

    /// <summary>The clients under test, over one recording transport answering <c>204</c> to everything.</summary>
    public sealed class Clients : IDisposable
    {
        private readonly HttpClient http;
        private readonly ServiceProvider services;

        public Clients()
        {
            Handler = new RecordingHttpHandler(HttpStatusCode.NoContent);
            http = new HttpClient(Handler) { BaseAddress = new Uri("http://localhost/") };
            Api = new OdysseyApi(http);
            services = new ServiceCollection()
                .AddSingleton(http)
                .AddOdysseyApiClient()
                .AddSingleton<IOdysseyApi>(Api)
                .BuildServiceProvider();
            Antiforgery = new AntiforgeryTokenStore(services);
            Auth = new AuthApiClient(http, Antiforgery);
        }

        public RecordingHttpHandler Handler { get; }

        /// <summary>A client as <c>AddOdysseyApiClient</c> registers it, sending through <see cref="Api"/>.</summary>
        public T Registered<T>() where T : notnull => services.GetRequiredService<T>();

        public OdysseyApi Api { get; }

        public AntiforgeryTokenStore Antiforgery { get; }

        public AuthApiClient Auth { get; }

        public void Dispose()
        {
            services.Dispose();
            http.Dispose();
        }
    }
}
