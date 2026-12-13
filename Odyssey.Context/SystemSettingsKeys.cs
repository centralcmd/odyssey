using System.Globalization;
using Odyssey.Dtos;

namespace Odyssey.Context;

/// <summary>
/// The known <see cref="SystemSetting.Key"/> values (issue #349) and the defaults they carry when a
/// row is ever missing/unreadable (should not happen post-migration — see the migration seed). Kept
/// here, alongside the entity, so both the migration's seed data and every reader (the live perimeter
/// reads in <see cref="OdysseyContext"/>, <c>Odyssey.Api.SystemSettings.SystemSettingsService</c>, and
/// the cached <c>ISystemSettingsLookup</c>/<c>IImportExportLimitsLookup</c>) share one set of literal
/// keys — no magic strings scattered across the codebase.
/// </summary>
public static class SystemSettingsKeys
{
    /// <summary>Persisted, but not enforced anywhere — see the feature's Non-Goals (issue #349).</summary>
    public const string RequireTwoFactor = "RequireTwoFactor";

    /// <summary>Perimeter field — always read live, never cached. See <see cref="OdysseyContext"/>.</summary>
    public const string RegistrationRequireAdminApproval = "RegistrationRequireAdminApproval";

    /// <summary>Perimeter field — always read live, never cached. See the <c>IUserConfirmation</c> seam.</summary>
    public const string EmailRequireConfirmation = "EmailRequireConfirmation";

    // ---------------------------------------------------------------------------------------------
    // Import/export volume caps (issue #343). Count fields serialize as either an invariant-culture
    // decimal integer or the literal "unlimited" sentinel (ParseCount/FormatCount below); size fields
    // are always a finite invariant-culture decimal integer, in megabytes.
    // ---------------------------------------------------------------------------------------------

    public const string ContactVCardMaxExportRows = "ContactVCardMaxExportRows";
    public const string ContactVCardMaxImportEntries = "ContactVCardMaxImportEntries";
    public const string ContactVCardMaxImportMegabytes = "ContactVCardMaxImportMegabytes";
    public const string ContactVCardMaxExportMegabytes = "ContactVCardMaxExportMegabytes";
    public const string CalendarIcsMaxExportEvents = "CalendarIcsMaxExportEvents";
    public const string CalendarIcsMaxImportEvents = "CalendarIcsMaxImportEvents";
    public const string CalendarIcsMaxImportMegabytes = "CalendarIcsMaxImportMegabytes";
    public const string CalendarIcsMaxExportMegabytes = "CalendarIcsMaxExportMegabytes";
    public const string TaskIcsMaxExportTasks = "TaskIcsMaxExportTasks";
    public const string TaskIcsMaxImportTasks = "TaskIcsMaxImportTasks";
    public const string TaskIcsMaxImportMegabytes = "TaskIcsMaxImportMegabytes";
    public const string TaskIcsMaxExportMegabytes = "TaskIcsMaxExportMegabytes";
    public const string JournalIcsMaxExportRows = "JournalIcsMaxExportRows";
    public const string JournalIcsMaxImportEntries = "JournalIcsMaxImportEntries";
    public const string JournalIcsMaxImportMegabytes = "JournalIcsMaxImportMegabytes";
    public const string JournalIcsMaxExportMegabytes = "JournalIcsMaxExportMegabytes";

    // ---------------------------------------------------------------------------------------------
    // AI file-analysis policy and processor disclosure (issue #421 Wave 1). The four disclosure
    // strings are what the consent gate shows the user at the point of consent (GDPR Art. 13); before
    // this they existed twice — here on the server, and again as client consts — and had already
    // drifted. Model, Provider, BaseUrl, ApiKey, TimeoutSeconds, PromptVersion and PromptTemplatePath
    // deliberately stay in deploy-time config (issue #421 Non-Goal 6).
    // ---------------------------------------------------------------------------------------------

    public const string FileAnalysisProcessor = "FileAnalysisProcessor";
    public const string FileAnalysisProcessorRegion = "FileAnalysisProcessorRegion";
    public const string FileAnalysisLawfulBasis = "FileAnalysisLawfulBasis";
    public const string FileAnalysisPrivacyNoticeUrl = "FileAnalysisPrivacyNoticeUrl";
    public const string FileAnalysisMaxFutureTransactionDays = "FileAnalysisMaxFutureTransactionDays";
    public const string FileAnalysisMatchAutoLinkThreshold = "FileAnalysisMatchAutoLinkThreshold";

    // ---------------------------------------------------------------------------------------------
    // Transactional-email sender identity and the per-recipient throttle (issue #421 Wave 2), joined
    // by the SMTP TRANSPORT and the public link origin (issue #8).
    //
    // Issue #421 Non-Goal 2 kept SmtpHost, SmtpPort and UseStartTls out of this store, because the
    // sender connects to the host and THEN authenticates: a writable host would harvest the relay
    // credential and every reset token in the message bodies. Issue #8 reverses that deliberately,
    // and closes the threat STRUCTURALLY rather than by detection — changing EmailSmtpHost, or
    // turning EmailUseStartTls off, CLEARS the stored SMTP username and password in the same
    // transaction, so there is no credential left to present to the new host or to put on the wire
    // in clear. See SystemSettingsService.UpdateAsync and SecretSettingsService.StageClear.
    //
    // EmailClientBaseUrl carries no such structural control — no credential is involved — so it
    // keeps the security claim, an https-only rule with a loopback exemption, a host-only audit
    // projection and a client-side origin-mismatch hint. That residual is stated and accepted in
    // issue #8 §10.2.
    //
    // All four are read LIVE and UNCACHED on every send, through a dedicated fail-closed reader
    // (Odyssey.Api.Email.EmailTransportSettingsReader) rather than SystemSettingsReader's defaulting
    // overloads: a "default" SMTP host is meaningless, and substituting one for a value an
    // administrator set is exactly the substitution issue #445 forbids.
    // ---------------------------------------------------------------------------------------------

    /// <summary>The relay. Empty means mail is NOT CONFIGURED — healthy, not degraded.</summary>
    public const string EmailSmtpHost = "EmailSmtpHost";

    public const string EmailSmtpPort = "EmailSmtpPort";

    /// <summary>STARTTLS on connect (587). False means implicit TLS (465).</summary>
    public const string EmailUseStartTls = "EmailUseStartTls";

    /// <summary>The public origin every confirmation and password-reset link is composed against.</summary>
    public const string EmailClientBaseUrl = "EmailClientBaseUrl";

    public const string EmailFromAddress = "EmailFromAddress";
    public const string EmailFromName = "EmailFromName";
    public const string EmailPerRecipientLimit = "EmailPerRecipientLimit";
    public const string EmailPerRecipientWindowMinutes = "EmailPerRecipientWindowMinutes";

    // ---------------------------------------------------------------------------------------------
    // Per-request defensive caps (issue #421 Wave 3). Before this they were invisible: the Contracts
    // and PhotoLibrary configuration sections have no appsettings.json entry and no
    // environment plumbing at all, so these were POCO defaults nobody could change without a code
    // edit. Two of the journal caps were not even that — they were `private const` in their services.
    //
    // The two photo caps are TIGHTEN-ONLY: PhotoLimits feeds [MaxLength] on ten request DTOs, and
    // model validation rejects an over-cap request before the service check runs, so raising them
    // would do nothing. See PhotoLimits and the ...Ceiling fields on SystemSettingsDto.
    // ---------------------------------------------------------------------------------------------

    public const string ContractMaxPartiesPerContract = "ContractMaxPartiesPerContract";
    public const string ContractMaxFilesPerContract = "ContractMaxFilesPerContract";
    public const string ContractMaxTermsPerContract = "ContractMaxTermsPerContract";
    public const string ContractMaxSummaryContracts = "ContractMaxSummaryContracts";

    // The Contracts summary windows (design-system "Upcoming" panel). Two windows rather than one:
    // the ending-soon window is about a TERM running out and the charge window is about a PRICE
    // falling due, and an administrator who widens one has no reason to be forced to widen the other.
    public const string ContractEndingWindowDays = "ContractEndingWindowDays";
    public const string ContractChargeWindowDays = "ContractChargeWindowDays";
    public const string ContractMaxSummaryCharges = "ContractMaxSummaryCharges";
    public const string PhotoMaxLinksPerKind = "PhotoMaxLinksPerKind";
    public const string PhotoMaxAlbumMembers = "PhotoMaxAlbumMembers";
    public const string JournalEntryMaxLinksPerKind = "JournalEntryMaxLinksPerKind";
    public const string JournalTaskMaxLinksPerKind = "JournalTaskMaxLinksPerKind";

    // Files and photos one calendar event or series may link, per kind (issue #521 §4).
    public const string CalendarEventMaxLinksPerKind = "CalendarEventMaxLinksPerKind";

    // ---------------------------------------------------------------------------------------------
    // The upload cap (issue #421 Wave 4). Megabytes, matching the sixteen existing size caps rather
    // than the bytes of the retired `FileStorage:MaxFileSizeBytes` — which is NOT retired, only
    // repurposed: it stays in configuration as the startup TRANSPORT ceiling (Kestrel's request-body
    // limit), and this setting can only be tightened below it. See RequestCapCeilings.
    // ---------------------------------------------------------------------------------------------

    public const string FileStorageMaxUploadMegabytes = "FileStorageMaxUploadMegabytes";

    // ---------------------------------------------------------------------------------------------
    // The last compiled-in tuning constants (issue #434). Three came from appsettings.json, two were
    // POCO defaults on a bound section with no config entry, and ten were `private`/`public const`
    // inside the services that enforce them — unreachable without a code edit, at any cost.
    //
    // Three are SINGLE-DIRECTION, expressed by pinning one end of the [Range] on
    // SystemSettingsUpdate at the shared SystemSettingsDefaults constant (never a second literal):
    // RecurrenceMaxGeneratedOccurrences and ContactVCardMaxRepeatablePropertiesPerEntry are
    // tighten-only (write amplifiers), EmailMaxTrackedRecipients is raise-only (it fails open).
    // ---------------------------------------------------------------------------------------------

    public const string FileAnalysisMaxTokens = "FileAnalysisMaxTokens";
    public const string FileAnalysisMatchTimeoutSeconds = "FileAnalysisMatchTimeoutSeconds";
    public const string PhotoMetadataReadMegabytes = "PhotoMetadataReadMegabytes";
    public const string PhotoMetadataExtractionTimeoutSeconds = "PhotoMetadataExtractionTimeoutSeconds";
    public const string CalendarMaxWindowDays = "CalendarMaxWindowDays";
    public const string CalendarMaxEventDurationDays = "CalendarMaxEventDurationDays";
    public const string CalendarIcsMaxAggregateExportRows = "CalendarIcsMaxAggregateExportRows";
    public const string CalendarIcsMaxAggregateOccurrences = "CalendarIcsMaxAggregateOccurrences";
    public const string CalendarIcsMaxAggregateExportWindowDays = "CalendarIcsMaxAggregateExportWindowDays";
    public const string RecurrenceMaxGeneratedOccurrences = "RecurrenceMaxGeneratedOccurrences";
    public const string ContactVCardMaxRepeatablePropertiesPerEntry = "ContactVCardMaxRepeatablePropertiesPerEntry";
    public const string ImportMaxSamplesPerSkipReason = "ImportMaxSamplesPerSkipReason";
    public const string EmailMaxTrackedRecipients = "EmailMaxTrackedRecipients";
    public const string AccountMaxSmartTagsPerAccount = "AccountMaxSmartTagsPerAccount";

    /// <summary>
    /// Smart tags one contract may carry (issue #166). Same shipped default as its account sibling;
    /// its <em>range</em> deliberately differs — the ceiling is
    /// <c>ListDefaults.MaxFilterArrayLength</c>, because these tags resolve through
    /// <c>GET /api/transactions?tagIds=…</c>, whose filter is bounded by that constant.
    /// </summary>
    public const string ContractMaxSmartTagsPerContract = "ContractMaxSmartTagsPerContract";

    /// <summary>
    /// Smart tags one property may carry (issue #167). Same default and same range as its contract
    /// sibling, bounded by <c>ListDefaults.MaxFilterArrayLength</c> for the same reason.
    /// </summary>
    public const string PropertyMaxSmartTagsPerProperty = "PropertyMaxSmartTagsPerProperty";

    // ---------------------------------------------------------------------------------------------
    // The file-analysis kill switch, model and destination (issue #439) — the last three FileAnalysis
    // values that were still deploy-time only. FileAnalysis:ApiKey deliberately does NOT join them —
    // a bearer credential does not belong in this plaintext store at any point — and issue #445 moved
    // it into the ENCRYPTED secret store instead (SecretSettingKeys.FileAnalysisApiKey). Its
    // destination stays here, which is why the base URL carries the security claim, an https-only
    // shape validator, an audit projection that reduces it to its host, and a non-blocking advisory
    // saying the key travels to whatever host is set.
    //
    // FileAnalysisEnabled is read LIVE and uncached (FileAnalysisSettingsLookup.IsEnabledAsync) and is
    // deliberately absent from the FileAnalysisSettings snapshot, so no caller can consume a cached
    // copy of the kill switch by accident. Model and BaseUrl DO join the snapshot, as NULLABLE members
    // — null means "the stored value could not be used", and the analysis refuses rather than
    // substituting the compiled default (issue #439 §11).
    // ---------------------------------------------------------------------------------------------

    public const string FileAnalysisEnabled = "FileAnalysisEnabled";
    public const string FileAnalysisModel = "FileAnalysisModel";
    public const string FileAnalysisBaseUrl = "FileAnalysisBaseUrl";

    // Administrator guidance appended to the extraction and match prompts (issue #433). Multi-line,
    // normalised by PromptAdditionRule; "" means no addition.
    public const string FileAnalysisExtractionPromptAddition = "FileAnalysisExtractionPromptAddition";
    public const string FileAnalysisMatchPromptAddition = "FileAnalysisMatchPromptAddition";

    // ---------------------------------------------------------------------------------------------
    // Weather (issue #348). The contact travels to MET Norway in the User-Agent of every weather
    // request, as MET's terms require; empty means nothing is fetched. The household default is a
    // location id with no FK — WeatherPointRules checks it is selectable on every write, and an
    // archived default is treated as unset on read.
    // ---------------------------------------------------------------------------------------------

    public const string WeatherUserAgentContact = "WeatherUserAgentContact";
    public const string WeatherRefreshIntervalMinutes = "WeatherRefreshIntervalMinutes";
    public const string WeatherMaxTrackedPoints = "WeatherMaxTrackedPoints";
    public const string WeatherNearestMaxDistanceKm = "WeatherNearestMaxDistanceKm";
    public const string WeatherDefaultPointId = "WeatherDefaultPointId";

    // Weather point feeds (issue #696): the alert and air-quality refresh intervals, the per-(point, feed) daily
    // backfill limit, and the language alert text is fetched in.
    public const string WeatherAlertsRefreshIntervalMinutes = "WeatherAlertsRefreshIntervalMinutes";
    public const string WeatherAirQualityRefreshIntervalMinutes = "WeatherAirQualityRefreshIntervalMinutes";
    public const string WeatherFeedBackfillDailyLimit = "WeatherFeedBackfillDailyLimit";

    // Hourly measured history (issue #724): hourly Frost requests per point per UTC day.
    public const string WeatherHourlyDailyRequestLimit = "WeatherHourlyDailyRequestLimit";
    public const string WeatherAlertsLanguage = "WeatherAlertsLanguage";

    // ---------------------------------------------------------------------------------------------
    // Exchange-rate sync (issue #349). The global history start date is a string so that EMPTY can
    // mean "1 January of the current UTC year", resolved at run time; the interval is how long the
    // worker's sync job waits after a finished run when nothing is left to catch up on.
    // ---------------------------------------------------------------------------------------------

    public const string ExchangeRateHistoryStartDate = "ExchangeRateHistoryStartDate";
    public const string ExchangeRateSyncIntervalHours = "ExchangeRateSyncIntervalHours";

    // ---------------------------------------------------------------------------------------------
    // Instrument prices (issue #446 §8.4): when a watchlist price reads as stale, how long the price sync
    // waits between scheduled runs, and how deep a new source binding backfills.
    // ---------------------------------------------------------------------------------------------

    public const string InstrumentPriceStaleAfterDays = "InstrumentPriceStaleAfterDays";
    public const string InstrumentPriceSyncIntervalHours = "InstrumentPriceSyncIntervalHours";
    public const string InstrumentPriceSyncHistoryDays = "InstrumentPriceSyncHistoryDays";

    // ---------------------------------------------------------------------------------------------
    // Filesystem object storage (issue #346). How long a released file stays on disk before the
    // worker's maintenance job removes it — the window a backup has to copy the file volumes after the
    // database dump. It is the retention period for deleted personal data, so it takes the security claim.
    // ---------------------------------------------------------------------------------------------

    public const string FileStorageDeletionGraceHours = "FileStorageDeletionGraceHours";

    // ---------------------------------------------------------------------------------------------
    // Background jobs (issue #409). How long a finished run stays in the shared run log before the
    // worker's maintenance job prunes it.
    // ---------------------------------------------------------------------------------------------

    public const string JobRunRetentionDays = "JobRunRetentionDays";

    // ---------------------------------------------------------------------------------------------
    // AI recipe import (issue #602). RecipeImportEnabled is an integration switch (settings.md): it stops
    // recipe sources leaving the deployment for the AI processor, independently of FileAnalysisEnabled,
    // and is read LIVE and uncached, on create and again by the worker right before it sends.
    // RecipeImportRetentionDays is how long a finished import keeps what was sent and its draft recipe.
    // ---------------------------------------------------------------------------------------------

    public const string RecipeImportEnabled = "RecipeImportEnabled";
    public const string RecipeImportRetentionDays = "RecipeImportRetentionDays";

    // ---------------------------------------------------------------------------------------------
    // News reader (issue #470 §11.1): the feed defaults and caps, the image and text quotas, the per-feed
    // daily caps, and the private-host allow-list the worker's egress policy reads (security claim).
    // ---------------------------------------------------------------------------------------------

    public const string NewsDefaultFetchIntervalMinutes = "NewsDefaultFetchIntervalMinutes";
    public const string NewsMaxFeeds = "NewsMaxFeeds";
    public const string NewsImageMaxPerArticle = "NewsImageMaxPerArticle";
    public const string NewsImageMaxSizeKb = "NewsImageMaxSizeKb";
    public const string NewsImageStoreMaxGiB = "NewsImageStoreMaxGiB";
    public const string NewsTextStoreMaxGiB = "NewsTextStoreMaxGiB";
    public const string NewsFeedMaxArticlesPerDay = "NewsFeedMaxArticlesPerDay";
    public const string NewsFeedMaxImageMbPerDay = "NewsFeedMaxImageMbPerDay";
    public const string NewsFeedMaxItemsPerFetch = "NewsFeedMaxItemsPerFetch";
    public const string NewsPrivateHostAllowList = "NewsPrivateHostAllowList";

    // News OPML import (issue #508 §8.5): the size cap (security claim, like every import size cap) and the entry cap.
    public const string NewsOpmlMaxImportMegabytes = "NewsOpmlMaxImportMegabytes";
    public const string NewsOpmlMaxImportEntries = "NewsOpmlMaxImportEntries";

    // Podcasts (issue #556 §8.2): the audio quota, the per-episode size cap, and the two auto-download caps.
    public const string PodcastAudioStoreMaxGiB = "PodcastAudioStoreMaxGiB";
    public const string PodcastAudioMaxEpisodeMb = "PodcastAudioMaxEpisodeMb";
    public const string PodcastAutoDownloadsPerFeedPerDay = "PodcastAutoDownloadsPerFeedPerDay";
    public const string PodcastAutoDownloadMaxUnfetchedPerFeed = "PodcastAutoDownloadMaxUnfetchedPerFeed";

    // Full-article extraction (issue #605 §8): the largest article page the worker downloads.
    public const string NewsExtractionMaxPageMegabytes = "NewsExtractionMaxPageMegabytes";

    // AI full-article extraction (issue #605 Phase 2). NewsAiExtractionEnabled is an integration switch (settings.md):
    // it stops article pages leaving the deployment for the AI processor. NewsAiExtractionMaxPerDay is the household's
    // daily budget of AI sends.
    public const string NewsAiExtractionEnabled = "NewsAiExtractionEnabled";
    public const string NewsAiExtractionMaxPerDay = "NewsAiExtractionMaxPerDay";

    public static readonly string[] AllKeys =
    [
        RequireTwoFactor,
        RegistrationRequireAdminApproval,
        EmailRequireConfirmation,
        ContactVCardMaxExportRows,
        ContactVCardMaxImportEntries,
        ContactVCardMaxImportMegabytes,
        ContactVCardMaxExportMegabytes,
        CalendarIcsMaxExportEvents,
        CalendarIcsMaxImportEvents,
        CalendarIcsMaxImportMegabytes,
        CalendarIcsMaxExportMegabytes,
        TaskIcsMaxExportTasks,
        TaskIcsMaxImportTasks,
        TaskIcsMaxImportMegabytes,
        TaskIcsMaxExportMegabytes,
        JournalIcsMaxExportRows,
        JournalIcsMaxImportEntries,
        JournalIcsMaxImportMegabytes,
        JournalIcsMaxExportMegabytes,
        FileAnalysisProcessor,
        FileAnalysisProcessorRegion,
        FileAnalysisLawfulBasis,
        FileAnalysisPrivacyNoticeUrl,
        FileAnalysisMaxFutureTransactionDays,
        FileAnalysisMatchAutoLinkThreshold,
        EmailSmtpHost,
        EmailSmtpPort,
        EmailUseStartTls,
        EmailClientBaseUrl,
        EmailFromAddress,
        EmailFromName,
        EmailPerRecipientLimit,
        EmailPerRecipientWindowMinutes,
        ContractMaxPartiesPerContract,
        ContractMaxFilesPerContract,
        ContractMaxTermsPerContract,
        ContractMaxSummaryContracts,
        ContractEndingWindowDays,
        ContractChargeWindowDays,
        ContractMaxSummaryCharges,
        PhotoMaxLinksPerKind,
        PhotoMaxAlbumMembers,
        JournalEntryMaxLinksPerKind,
        JournalTaskMaxLinksPerKind,
        CalendarEventMaxLinksPerKind,
        FileStorageMaxUploadMegabytes,
        FileAnalysisMaxTokens,
        FileAnalysisMatchTimeoutSeconds,
        PhotoMetadataReadMegabytes,
        PhotoMetadataExtractionTimeoutSeconds,
        CalendarMaxWindowDays,
        CalendarMaxEventDurationDays,
        CalendarIcsMaxAggregateExportRows,
        CalendarIcsMaxAggregateOccurrences,
        CalendarIcsMaxAggregateExportWindowDays,
        RecurrenceMaxGeneratedOccurrences,
        ContactVCardMaxRepeatablePropertiesPerEntry,
        ImportMaxSamplesPerSkipReason,
        EmailMaxTrackedRecipients,
        AccountMaxSmartTagsPerAccount,
        ContractMaxSmartTagsPerContract,
        PropertyMaxSmartTagsPerProperty,
        FileAnalysisEnabled,
        FileAnalysisModel,
        FileAnalysisBaseUrl,
        FileAnalysisExtractionPromptAddition,
        FileAnalysisMatchPromptAddition,
        WeatherUserAgentContact,
        WeatherRefreshIntervalMinutes,
        WeatherMaxTrackedPoints,
        WeatherNearestMaxDistanceKm,
        WeatherAlertsRefreshIntervalMinutes,
        WeatherAirQualityRefreshIntervalMinutes,
        WeatherFeedBackfillDailyLimit,
        WeatherHourlyDailyRequestLimit,
        WeatherAlertsLanguage,
        WeatherDefaultPointId,
        ExchangeRateHistoryStartDate,
        ExchangeRateSyncIntervalHours,
        InstrumentPriceStaleAfterDays,
        InstrumentPriceSyncIntervalHours,
        InstrumentPriceSyncHistoryDays,
        FileStorageDeletionGraceHours,
        JobRunRetentionDays,
        NewsDefaultFetchIntervalMinutes,
        NewsMaxFeeds,
        NewsImageMaxPerArticle,
        NewsImageMaxSizeKb,
        NewsImageStoreMaxGiB,
        NewsTextStoreMaxGiB,
        NewsFeedMaxArticlesPerDay,
        NewsFeedMaxImageMbPerDay,
        NewsFeedMaxItemsPerFetch,
        NewsPrivateHostAllowList,
        NewsOpmlMaxImportMegabytes,
        NewsOpmlMaxImportEntries,
        PodcastAudioStoreMaxGiB,
        PodcastAudioMaxEpisodeMb,
        PodcastAutoDownloadsPerFeedPerDay,
        PodcastAutoDownloadMaxUnfetchedPerFeed,
        NewsExtractionMaxPageMegabytes,
        NewsAiExtractionEnabled,
        NewsAiExtractionMaxPerDay,
        RecipeImportEnabled,
        RecipeImportRetentionDays,
    ];

    /// <summary>
    /// The default a missing/unreadable row falls back to lives in
    /// <see cref="Odyssey.Dtos.SystemSettingsDefaults"/>, not here. Only the VALUES moved
    /// (issue #434 §5 item 0): a single-direction setting pins one end of its <c>[Range]</c> at its
    /// shipped default, and that attribute sits on <c>SystemSettingsUpdate</c> in
    /// <c>Odyssey.Dtos.Application</c> — which this project references, so the reverse edge would be
    /// a cycle. This class keeps the key strings, <see cref="AllKeys"/>, and the parse/format helpers.
    /// </summary>
    /// <summary>Parses a count-field's stored string into <c>null</c> (no limit) or a finite value.</summary>
    public static int? ParseCount(string value) =>
        string.Equals(value, SystemSettingsDefaults.Unlimited, StringComparison.OrdinalIgnoreCase)
            ? null
            : int.Parse(value, CultureInfo.InvariantCulture);

    /// <summary>
    /// Non-throwing counterpart of <see cref="ParseCount"/> — <paramref name="result"/> is set (to
    /// <c>null</c> for "unlimited", or the parsed value) and <see langword="true"/> is returned only
    /// when <paramref name="value"/> is well-formed. Used by degraded/fail-safe reads (issue #343
    /// §11, AC 28) where a corrupt stored value must be treated as a fallback case, never an
    /// unhandled exception.
    /// </summary>
    public static bool TryParseCount(string value, out int? result)
    {
        if (string.Equals(value, SystemSettingsDefaults.Unlimited, StringComparison.OrdinalIgnoreCase))
        {
            result = null;
            return true;
        }

        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            result = parsed;
            return true;
        }

        result = null;
        return false;
    }

    /// <summary>Formats a count field's logical value (<c>null</c> = no limit) back to its stored string.</summary>
    public static string FormatCount(int? value) =>
        value is { } finite ? finite.ToString(CultureInfo.InvariantCulture) : SystemSettingsDefaults.Unlimited;
}
