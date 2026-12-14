using System.ComponentModel.DataAnnotations;
using Odyssey.Dtos;
using Odyssey.Dtos.Journal;
using Odyssey.Dtos.Weather;

namespace Odyssey.Dtos.Application;

/// <summary>
/// The write shape for <c>PUT /api/system-settings</c> (issue #349). Every field is nullable, and
/// <see langword="null"/> means "leave this field unchanged" — not zero/false: no claim check, no
/// validation, no comparison against the current stored value, and that key's row is left completely
/// untouched (its <c>UpdatedAt</c>/<c>UpdatedBy</c> included). A non-null value means "set this field",
/// which requires the matching write claim (<c>system-settings.update</c> for the cosmetic fields,
/// <c>system-settings.security.update</c> for the three perimeter fields) and passes normal validation.
///
/// This is what makes per-field authorization safe under a whole-resource-shaped <c>PUT</c> without a
/// concurrency token: a caller who structurally cannot edit a field sends <see langword="null"/> for
/// it, not the value it loaded, so there is nothing to compare against another admin's concurrent
/// change to that same field. There are deliberately no id/audit fields here — those are always
/// server-assigned, never accepted from the request body.
/// </summary>
public sealed record SystemSettingsUpdate
{
    public bool? RequireTwoFactor { get; set; }

    public bool? RegistrationRequireAdminApproval { get; set; }

    public bool? EmailRequireConfirmation { get; set; }

    // ---------------------------------------------------------------------------------------------
    // Import/export volume caps (issue #343 §6/§9, extended post-#343 with a "maximum export file
    // size" per surface plus a Tasks export row cap). Count fields use CapacityLimit's three-state
    // shape (null = leave unchanged; { unlimited: true } = no limit; { value: n } = n) rather than
    // int?, because on this DTO null already means "leave unchanged" for every field — reusing int?
    // for a count field would make "unlimited" inexpressible. Size fields stay int? (megabytes) and
    // have no unlimited option, on either side — three surfaces share the same [Range(1, 1024)]
    // (issue #343 §5's original per-surface split — contacts up to 512 MB, ICS up to 1024 MB — has
    // since been unified per a follow-up: contacts allows just as much as the other ICS ones now). The task
    // surface goes to 10240 MB, because its files carry attached files inline.
    //
    // The claim check for every CapacityLimit field below MUST use SystemSettingsService's
    // RequireClaim(ClaimsPrincipal, CapacityLimit?, ...) overload, never `.Value` — see sec F3.
    // ---------------------------------------------------------------------------------------------

    public CapacityLimit? ContactVCardMaxExportRows { get; set; }

    public CapacityLimit? ContactVCardMaxImportEntries { get; set; }

    [Range(1, 1024)]
    public int? ContactVCardMaxImportMegabytes { get; set; }

    [Range(1, 1024)]
    public int? ContactVCardMaxExportMegabytes { get; set; }

    public CapacityLimit? CalendarIcsMaxExportEvents { get; set; }

    public CapacityLimit? CalendarIcsMaxImportEvents { get; set; }

    // The calendar export and import stream (issue #516), so its pair goes to 10 GB like the task one.
    [Range(SystemSettingsBounds.CalendarIcsMaxImportMegabytesMin, SystemSettingsBounds.CalendarIcsMaxImportMegabytesMax)]
    public int? CalendarIcsMaxImportMegabytes { get; set; }

    [Range(SystemSettingsBounds.CalendarIcsMaxExportMegabytesMin, SystemSettingsBounds.CalendarIcsMaxExportMegabytesMax)]
    public int? CalendarIcsMaxExportMegabytes { get; set; }

    public CapacityLimit? TaskIcsMaxExportTasks { get; set; }

    public CapacityLimit? TaskIcsMaxImportTasks { get; set; }

    // Ten times the other surfaces: a task file carries its attached files inline.
    [Range(SystemSettingsBounds.TaskIcsMaxImportMegabytesMin, SystemSettingsBounds.TaskIcsMaxImportMegabytesMax)]
    public int? TaskIcsMaxImportMegabytes { get; set; }

    [Range(SystemSettingsBounds.TaskIcsMaxExportMegabytesMin, SystemSettingsBounds.TaskIcsMaxExportMegabytesMax)]
    public int? TaskIcsMaxExportMegabytes { get; set; }

    public CapacityLimit? JournalIcsMaxExportRows { get; set; }

    public CapacityLimit? JournalIcsMaxImportEntries { get; set; }

    // A journal file carries its attached files and photos inline, as a task file does.
    [Range(SystemSettingsBounds.JournalIcsMaxImportMegabytesMin, SystemSettingsBounds.JournalIcsMaxImportMegabytesMax)]
    public int? JournalIcsMaxImportMegabytes { get; set; }

    [Range(SystemSettingsBounds.JournalIcsMaxExportMegabytesMin, SystemSettingsBounds.JournalIcsMaxExportMegabytesMax)]
    public int? JournalIcsMaxExportMegabytes { get; set; }

    // ---------------------------------------------------------------------------------------------
    // AI file-analysis policy and processor disclosure (issue #421 Wave 1). No [Required] on the four
    // strings: null already means "leave unchanged" on this DTO, so [Required] would reject the
    // legitimate unchanged-null. Empty is rejected in the descriptor's Validate instead, as a 400.
    // ---------------------------------------------------------------------------------------------

    [StringLength(128)]
    public string? FileAnalysisProcessor { get; set; }

    [StringLength(128)]
    public string? FileAnalysisProcessorRegion { get; set; }

    [StringLength(128)]
    public string? FileAnalysisLawfulBasis { get; set; }

    [StringLength(256)]
    public string? FileAnalysisPrivacyNoticeUrl { get; set; }

    [Range(1, 3650)]
    public int? FileAnalysisMaxFutureTransactionDays { get; set; }

    [Range(0.0, 1.0)]
    public decimal? FileAnalysisMatchAutoLinkThreshold { get; set; }

    // ---------------------------------------------------------------------------------------------
    // Transactional email (issue #421 Wave 2, extended by issue #8). Ranges carried over from the
    // retired EmailOptions annotations so a direct (non-HTTP) caller is bounded the same way model
    // validation bounds a request. No [Required] on the strings — null means "leave unchanged" on
    // this DTO.
    //
    // The four transport keys are the last Email:* values that were still deploy-time only. Two of
    // them accept the EMPTY STRING as a meaningful value ("mail is not configured", "links cannot be
    // composed") rather than as a rejected clear — see StringSetting.AllowEmpty. That is why neither
    // carries [Required] and why neither has a MinimumLength: null and "" mean different things here,
    // and an attribute cannot express the difference.
    // ---------------------------------------------------------------------------------------------

    /// <summary>
    /// The relay. Changing this to a different non-empty value CLEARS the stored SMTP username and
    /// password in the same transaction (issue #8 G4) — the sender connects before it authenticates,
    /// so a credential entered for one relay must never be presented to another.
    /// </summary>
    [StringLength(EmailSmtpHostRule.MaxLength)]
    public string? EmailSmtpHost { get; set; }

    [Range(SystemSettingsBounds.EmailSmtpPortMin, SystemSettingsBounds.EmailSmtpPortMax)]
    public int? EmailSmtpPort { get; set; }

    /// <summary>
    /// Turning this OFF clears the same two secrets (issue #8 G7), for the same reason in a different
    /// shape: a credential entered for an encrypted transport must not be replayed over a cleartext
    /// one, where passive network position alone is enough to harvest it.
    /// </summary>
    public bool? EmailUseStartTls { get; set; }

    /// <summary>
    /// The public origin every confirmation and password-reset link is composed against. The
    /// highest-consequence field in this group and the one G4/G7 do NOT protect — no credential is
    /// involved, so there is nothing to clear. See issue #8 §10.2.
    /// </summary>
    [StringLength(EmailClientBaseUrlRule.MaxLength)]
    public string? EmailClientBaseUrl { get; set; }

    [StringLength(256)]
    public string? EmailFromAddress { get; set; }

    [StringLength(128)]
    public string? EmailFromName { get; set; }

    [Range(1, 1000)]
    public int? EmailPerRecipientLimit { get; set; }

    [Range(1, 1440)]
    public int? EmailPerRecipientWindowMinutes { get; set; }

    // ---------------------------------------------------------------------------------------------
    // Per-request defensive caps (issue #421 Wave 3). The two photo caps carry the same wide range as
    // the rest; their real bound is the tighten-only ceiling enforced server-side, because a
    // [MaxLength] constant cannot be expressed in an attribute here.
    // ---------------------------------------------------------------------------------------------

    [Range(SystemSettingsBounds.ContractMaxPartiesPerContractMin,
        SystemSettingsBounds.ContractMaxPartiesPerContractMax, ErrorMessage =
        "Parties per contract must be between 1 and 100000.")]
    public int? ContractMaxPartiesPerContract { get; set; }

    [Range(SystemSettingsBounds.ContractMaxFilesPerContractMin,
        SystemSettingsBounds.ContractMaxFilesPerContractMax, ErrorMessage =
        "Files per contract must be between 1 and 100000.")]
    public int? ContractMaxFilesPerContract { get; set; }

    [Range(SystemSettingsBounds.ContractMaxTermsPerContractMin,
        SystemSettingsBounds.ContractMaxTermsPerContractMax, ErrorMessage =
        "Terms per contract must be between 1 and 100000.")]
    public int? ContractMaxTermsPerContract { get; set; }

    [Range(SystemSettingsBounds.ContractMaxSummaryContractsMin,
        SystemSettingsBounds.ContractMaxSummaryContractsMax, ErrorMessage =
        "Contracts read for the summary must be between 1 and 100000. Above the cap the roll-up "
        + "covers the most recent contracts only.")]
    public int? ContractMaxSummaryContracts { get; set; }

    /// <summary>
    /// The "ending soon" window: how many days ahead an Active contract's end date reads as a cliff.
    /// It also defines the two mirror groups the same window produces — a term starting inside it and
    /// one that expired inside it — so widening it widens all three at once.
    /// </summary>
    [Range(SystemSettingsBounds.ContractEndingWindowDaysMin,
        SystemSettingsBounds.ContractEndingWindowDaysMax, ErrorMessage =
        "The ending-soon window must be between 1 and 365 days. A window of 0 would still include "
        + "terms ending today, so it is rejected as out of range rather than as empty.")]
    public int? ContractEndingWindowDays { get; set; }

    /// <summary>
    /// The "next charges" window: how many days ahead a contract's next recurring charge is surfaced.
    /// Separate from the ending-soon window because it answers a different question — what falls due,
    /// not what runs out.
    /// </summary>
    [Range(SystemSettingsBounds.ContractChargeWindowDaysMin,
        SystemSettingsBounds.ContractChargeWindowDaysMax, ErrorMessage =
        "The next-charges window must be between 1 and 365 days. A window of 0 would still include "
        + "charges falling today, so it is rejected as out of range rather than as empty.")]
    public int? ContractChargeWindowDays { get; set; }

    /// <summary>
    /// Next-movement rows the page-header panel lists. Bounded at 50 rather than the 100000 the
    /// materialised-fetch caps carry: each row is its own rendered block in an always-open region.
    ///
    /// <para>
    /// Since issue #159 the cap applies to the outgoing charges and the incoming receipts SEPARATELY,
    /// so a file with many charges cannot starve the receipts. The bound itself is unchanged; the
    /// worst-case row count for that part of the payload doubles.
    /// </para>
    /// </summary>
    [Range(SystemSettingsBounds.ContractMaxSummaryChargesMin,
        SystemSettingsBounds.ContractMaxSummaryChargesMax, ErrorMessage =
        "Upcoming transactions shown per direction must be between 1 and 50. Each one is a separate rendered "
        + "block in the page header, so this is deliberately bounded well below the other summary caps.")]
    public int? ContractMaxSummaryCharges { get; set; }

    [Range(1, 100000)]
    public int? PhotoMaxLinksPerKind { get; set; }

    [Range(1, 100000)]
    public int? PhotoMaxAlbumMembers { get; set; }

    [Range(1, 100000)]
    public int? JournalEntryMaxLinksPerKind { get; set; }

    [Range(1, 100000)]
    public int? JournalTaskMaxLinksPerKind { get; set; }

    /// <summary>
    /// Files, and separately photos, one calendar event or series may link (issue #521 §4). Two-direction: neither end is
    /// the shipped default, so the range names the bounds pair. Its max bounds the series-delete link copy.
    /// </summary>
    [Range(SystemSettingsBounds.CalendarEventMaxLinksPerKindMin, SystemSettingsBounds.CalendarEventMaxLinksPerKindMax)]
    public int? CalendarEventMaxLinksPerKind { get; set; }

    /// <summary>
    /// The upload cap, in megabytes (issue #421 Wave 4). The advertised range is not the effective
    /// range — the value must also be at or below the startup transport ceiling, which the server
    /// validates and publishes as <c>UploadMegabytesCeiling</c> on the read DTO.
    /// </summary>
    [Range(SystemSettingsBounds.FileStorageMaxUploadMegabytesMin, SystemSettingsBounds.FileStorageMaxUploadMegabytesMax)]
    public int? FileStorageMaxUploadMegabytes { get; set; }

    // ---------------------------------------------------------------------------------------------
    // The last compiled-in tuning constants (issue #434).
    //
    // [Range] IS the bound for all six bounded keys here — there is no second RequestCapCeilings
    // validator, deliberately. Model validation runs FIRST, so a validator whose limit equalled the
    // range limit could never fire; that layer was deleted rather than left decorative (§9). The
    // photo/upload ceilings keep theirs because those are runtime- or cross-assembly-derived and
    // genuinely cannot live in an attribute.
    //
    // Three keys are SINGLE-DIRECTION, and their pinned end names the shared constant rather than
    // restating a literal that could drift from the seed:
    //
    //   * RecurrenceMaxGeneratedOccurrences            max = default → tighten-only
    //   * ContactVCardMaxRepeatablePropertiesPerEntry   max = default → tighten-only
    //   * EmailMaxTrackedRecipients                     min = default → raise-only
    //
    // Widening one of those ranges "so a ceiling has something to reject" is the tempting fix that
    // would re-open the write amplification the tighten-only conversion closed. A guard test asserts
    // the pinned end equals the shared default, which makes that change fail the build.
    // ---------------------------------------------------------------------------------------------

    /// <summary>
    /// Model output cap on the file-analysis calls. A direct third-party spend lever, which is why it
    /// carries the security claim and is therefore audited.
    /// </summary>
    [Range(1024, 64000, ErrorMessage =
        "Max tokens must be between 1024 and 64000. It caps the model's output on every analysis, so "
        + "it bounds both extraction completeness and per-request API spend.")]
    public int? FileAnalysisMaxTokens { get; set; }

    [Range(5, 600, ErrorMessage =
        "Match timeout must be between 5 and 600 seconds. On timeout the job records a failed match "
        + "and falls back to manual review.")]
    public int? FileAnalysisMatchTimeoutSeconds { get; set; }

    /// <summary>
    /// Prefix of the upload stream read for photo metadata extraction, in megabytes. The 16 MB maximum
    /// bounds the per-upload memory extraction materialises — see <c>docs/deployment.md</c>.
    /// </summary>
    [Range(1, 16, ErrorMessage =
        "Metadata read size must be between 1 and 16 MB. Extraction holds a full byte array of this "
        + "size in memory for every photo uploaded, so the maximum bounds per-upload memory.")]
    public int? PhotoMetadataReadMegabytes { get; set; }

    [Range(1, 120, ErrorMessage =
        "Metadata extraction timeout must be between 1 and 120 seconds. On timeout the photo is still "
        + "stored, just without extracted metadata.")]
    public int? PhotoMetadataExtractionTimeoutSeconds { get; set; }

    [Range(1, 3650, ErrorMessage =
        "The calendar window must be between 1 and 3650 days. It bounds how much of the calendar one "
        + "list request may span.")]
    public int? CalendarMaxWindowDays { get; set; }

    [Range(1, 3650, ErrorMessage = "A single event may span between 1 and 3650 days.")]
    public int? CalendarMaxEventDurationDays { get; set; }

    /// <summary>
    /// Bounded fetch guard on the aggregate ICS export path. The 40,000 maximum is 2x the shipped
    /// default — derived from the concurrency actually permitted on that surface (2 import permits
    /// globally, 2 exports per user, 4 exports globally), so worst-case concurrent materialisation
    /// stays within the same order as today's.
    /// </summary>
    [Range(1, 40000, ErrorMessage =
        "The aggregate export row guard must be between 1 and 40000. Its maximum is twice the shipped "
        + "default, so worst-case concurrent materialisation stays within the same order as today's.")]
    public int? CalendarIcsMaxAggregateExportRows { get; set; }

    /// <summary>Aggregate occurrence budget for one ICS import. Maximum is 2x the shipped default, same derivation.</summary>
    [Range(1, 20000, ErrorMessage =
        "The aggregate occurrence budget must be between 1 and 20000. Every occurrence is materialised "
        + "in memory during an import, and its maximum is twice the shipped default.")]
    public int? CalendarIcsMaxAggregateOccurrences { get; set; }

    [Range(1, 3650, ErrorMessage =
        "The aggregate export window must be between 1 and 3650 days.")]
    public int? CalendarIcsMaxAggregateExportWindowDays { get; set; }

    /// <summary>
    /// <strong>Tighten-only.</strong> The maximum IS the shipped default, expressed by reference so it
    /// cannot drift from the seed.
    /// </summary>
    [Range(1, SystemSettingsDefaults.RecurrenceMaxGeneratedOccurrences, ErrorMessage =
        "Generated occurrences can only be lowered, not raised. Each occurrence is persisted as its own "
        + "calendar row, so raising this hands every user a write multiplier whose cost survives "
        + "lowering the setting back.")]
    public int? RecurrenceMaxGeneratedOccurrences { get; set; }

    /// <summary>
    /// <strong>Tighten-only.</strong> The maximum IS the shipped default, expressed by reference.
    /// </summary>
    [Range(1, SystemSettingsDefaults.ContactVCardMaxRepeatablePropertiesPerEntry, ErrorMessage =
        "Repeatable vCard properties per entry can only be lowered, not raised. Each one costs a "
        + "sibling query and its own save, multiplied by an import entry cap that ships unlimited.")]
    public int? ContactVCardMaxRepeatablePropertiesPerEntry { get; set; }

    [Range(1, 10000, ErrorMessage =
        "Samples per skip reason must be between 1 and 10000. Every skip is counted regardless; this "
        + "only bounds how many example titles the import summary carries back.")]
    public int? ImportMaxSamplesPerSkipReason { get; set; }

    /// <summary>
    /// <strong>Raise-only.</strong> The minimum IS the shipped default, expressed by reference: the
    /// throttle fails <em>open</em> once its table is full, so a smaller table weakens the
    /// anti-mailbomb control rather than tightening it.
    /// </summary>
    [Range(SystemSettingsDefaults.EmailMaxTrackedRecipients, 200000, ErrorMessage =
        "Tracked recipients can only be raised, not lowered. The per-recipient throttle fails open once "
        + "its table is full, so a smaller table weakens the control it exists to provide.")]
    public int? EmailMaxTrackedRecipients { get; set; }

    /// <summary>
    /// The ceiling names <see cref="SystemSettingsBounds.AccountMaxSmartTagsPerAccountMax"/>, which is
    /// itself <see cref="ListDefaults.MaxFilterArrayLength"/> — the cap on the <c>tagIds</c> filter the
    /// smart tags are resolved through (issue #168). A literal here could drift from the constraint it
    /// mirrors, which is how this key came to accept 1000 against a filter that carries 50.
    /// </summary>
    [Range(SystemSettingsBounds.AccountMaxSmartTagsPerAccountMin,
        SystemSettingsBounds.AccountMaxSmartTagsPerAccountMax, ErrorMessage =
        "Smart tags per account must be between {1} and {2}. The section resolves every watched tag in "
        + "one transactions query whose tag filter carries at most {2} ids, so a higher cap configures "
        + "a state the feature cannot read.")]
    public int? AccountMaxSmartTagsPerAccount { get; set; }

    /// <summary>
    /// Both ends are compile-time constants, so this is an attribute bound rather than a
    /// <c>RequestCapCeilings</c> validator — a validator whose limit equalled the <c>[Range]</c> limit
    /// could never fire. The ceiling names
    /// <see cref="SystemSettingsBounds.ContractMaxSmartTagsPerContractMax"/>, which is itself
    /// <see cref="ListDefaults.MaxFilterArrayLength"/> — the cap on the <c>tagIds</c> filter the smart
    /// tags are resolved through (issue #166 §8.2-8.3). The message interpolates the rendered bounds
    /// for the same reason its account sibling does: a literal could drift from the constraint it
    /// mirrors.
    /// </summary>
    [Range(SystemSettingsBounds.ContractMaxSmartTagsPerContractMin,
        SystemSettingsBounds.ContractMaxSmartTagsPerContractMax, ErrorMessage =
        "Smart tags per contract must be between {1} and {2}. The section resolves every watched tag in "
        + "one transactions query whose tag filter carries at most {2} ids, so a higher cap configures "
        + "a state the feature cannot read.")]
    public int? ContractMaxSmartTagsPerContract { get; set; }

    /// <summary>
    /// Both ends are compile-time constants, so this is an attribute bound rather than a
    /// <c>RequestCapCeilings</c> validator. The ceiling names
    /// <see cref="SystemSettingsBounds.PropertyMaxSmartTagsPerPropertyMax"/>, which is itself
    /// <see cref="ListDefaults.MaxFilterArrayLength"/> — the cap on the <c>tagIds</c> filter the smart
    /// tags are resolved through (issue #167 §11).
    /// </summary>
    [Range(SystemSettingsBounds.PropertyMaxSmartTagsPerPropertyMin,
        SystemSettingsBounds.PropertyMaxSmartTagsPerPropertyMax, ErrorMessage =
        "Smart tags per property must be between {1} and {2}. The section resolves every watched tag in "
        + "one transactions query whose tag filter carries at most {2} ids, so a higher cap configures "
        + "a state the feature cannot read.")]
    public int? PropertyMaxSmartTagsPerProperty { get; set; }

    // ---------------------------------------------------------------------------------------------
    // The file-analysis kill switch, model and destination (issue #439). All three require
    // system-settings.security.update and are therefore audited by the derived AuditChanges rule.
    //
    // No [Required] on the two strings, for the reason stated at the top of this file: null already
    // means "leave unchanged" here, so [Required] would reject the legitimate unchanged-null. Empty is
    // rejected in StringSetting.Validate as a 400.
    // ---------------------------------------------------------------------------------------------

    /// <summary>
    /// The runtime kill switch for third-party document transfer. Null leaves it unchanged; a
    /// non-null value requires <c>system-settings.security.update</c>.
    /// </summary>
    public bool? FileAnalysisEnabled { get; set; }

    /// <summary>
    /// The model each analysis runs on and is stamped with.
    ///
    /// <para>
    /// The 128 is a <strong>static</strong> bound and therefore belongs in this attribute rather than
    /// in a <c>RequestCapCeilings</c> validator. <c>FileAnalysisJob.AnalyzerModel</c> is
    /// <c>[StringLength(256)]</c>, so 128 is strictly tighter and the entity bound can never fire — a
    /// ceiling validator against 256 would be exactly the decorative ceiling <c>CLAUDE.md</c> warns
    /// about. A guard test asserts <c>128 &lt;= 256</c> against the entity's own attribute so the
    /// relationship cannot silently invert.
    /// </para>
    /// </summary>
    [StringLength(128, ErrorMessage =
        "The model name cannot exceed 128 characters. It is stamped verbatim on every analysis job.")]
    public string? FileAnalysisModel { get; set; }

    /// <summary>
    /// Where analysis requests are sent. Shape-validated by <c>FileAnalysisBaseUrlRule.Validate</c>:
    /// absolute <c>https</c>, no <c>userinfo</c>, no query, no fragment, and <strong>no path</strong>
    /// — the provider resolves a root-absolute <c>/v1/messages</c> against this, which would silently
    /// discard any path an administrator configured.
    /// </summary>
    [StringLength(256, ErrorMessage =
        "The provider base URL cannot exceed 256 characters.")]
    public string? FileAnalysisBaseUrl { get; set; }

    /// <summary>
    /// Administrator guidance appended to the extraction prompt (issue #433). <c>""</c> clears it.
    /// The <c>[StringLength]</c> here is a <strong>transport</strong> bound only: a 4000-character value
    /// sent with CRLF line breaks is up to 8000 long before normalisation. The 4000 limit is enforced
    /// on the normalised value by <c>PromptAdditionRule</c>, through the descriptor.
    /// </summary>
    [StringLength(PromptAdditionRule.MaxRawLength, ErrorMessage =
        "Guidance is far over the 4000-character limit.")]
    public string? FileAnalysisExtractionPromptAddition { get; set; }

    /// <summary>Administrator guidance appended to the match prompt (issue #433). As above.</summary>
    [StringLength(PromptAdditionRule.MaxRawLength, ErrorMessage =
        "Guidance is far over the 4000-character limit.")]
    public string? FileAnalysisMatchPromptAddition { get; set; }

    // ---------------------------------------------------------------------------------------------
    // Weather (issue #348). All four take system-settings.update. The two strings are AllowEmpty:
    // empty is meaningful ("not configured" / "no default"), and null already means "leave unchanged".
    // ---------------------------------------------------------------------------------------------

    /// <summary>
    /// An email address or an <c>https://</c> URL, sent in the <c>User-Agent</c> of every MET request.
    /// Shape-checked by <c>WeatherRules.ValidateContact</c>; empty turns weather fetching off.
    /// </summary>
    [StringLength(WeatherRules.ContactMaxLength, ErrorMessage =
        "The weather contact cannot exceed {1} characters.")]
    public string? WeatherUserAgentContact { get; set; }

    [Range(SystemSettingsBounds.WeatherRefreshIntervalMinutesMin,
        SystemSettingsBounds.WeatherRefreshIntervalMinutesMax, ErrorMessage =
        "The forecast refresh interval must be between {1} and {2} minutes.")]
    public int? WeatherRefreshIntervalMinutes { get; set; }

    [Range(SystemSettingsBounds.WeatherMaxTrackedPointsMin,
        SystemSettingsBounds.WeatherMaxTrackedPointsMax, ErrorMessage =
        "Places on a schedule must be between {1} and {2}.")]
    public int? WeatherMaxTrackedPoints { get; set; }

    [Range(SystemSettingsBounds.WeatherNearestMaxDistanceKmMin,
        SystemSettingsBounds.WeatherNearestMaxDistanceKmMax, ErrorMessage =
        "The nearest-point distance must be a whole number from {1} to {2} km.")]
    public int? WeatherNearestMaxDistanceKm { get; set; }

    [Range(SystemSettingsBounds.WeatherAlertsRefreshIntervalMinutesMin,
        SystemSettingsBounds.WeatherAlertsRefreshIntervalMinutesMax, ErrorMessage =
        "The warnings refresh interval must be between {1} and {2} minutes.")]
    public int? WeatherAlertsRefreshIntervalMinutes { get; set; }

    [Range(SystemSettingsBounds.WeatherAirQualityRefreshIntervalMinutesMin,
        SystemSettingsBounds.WeatherAirQualityRefreshIntervalMinutesMax, ErrorMessage =
        "The air-quality refresh interval must be between {1} and {2} minutes.")]
    public int? WeatherAirQualityRefreshIntervalMinutes { get; set; }

    [Range(SystemSettingsBounds.WeatherFeedBackfillDailyLimitMin,
        SystemSettingsBounds.WeatherFeedBackfillDailyLimitMax, ErrorMessage =
        "The daily backfill limit must be between {1} and {2} requests.")]
    public int? WeatherFeedBackfillDailyLimit { get; set; }

    [Range(SystemSettingsBounds.WeatherHourlyDailyRequestLimitMin,
        SystemSettingsBounds.WeatherHourlyDailyRequestLimitMax, ErrorMessage =
        "The daily hourly-history limit must be between {1} and {2} requests.")]
    public int? WeatherHourlyDailyRequestLimit { get; set; }

    /// <summary><c>en</c> or <c>no</c>; checked by <c>WeatherRules.ValidateAlertsLanguage</c>.</summary>
    [StringLength(WeatherAlertRules.LanguageMaxLength, ErrorMessage =
        "The alert language must be en or no.")]
    public string? WeatherAlertsLanguage { get; set; }

    /// <summary>
    /// A weather location id, or empty for none. Must be selectable — weather on, not archived, not being
    /// purged — which <c>SystemSettingsService</c> checks inside the write's transaction (400 otherwise).
    /// </summary>
    [StringLength(36, ErrorMessage = "Choose a location from the list.")]
    public string? WeatherDefaultPointId { get; set; }

    // ---------------------------------------------------------------------------------------------
    // Exchange-rate sync (issue #349 §8). Both take the ordinary write claim: nothing here is a
    // credential or a destination.
    // ---------------------------------------------------------------------------------------------

    /// <summary>
    /// <c>yyyy-MM-dd</c>, on or after 1980-01-01 and on or before today (UTC); empty returns to the
    /// dynamic default. The "today" bound needs a clock, so it is checked in the service.
    /// </summary>
    [StringLength(ExchangeRateHistoryStartDateRule.MaxLength)]
    public string? ExchangeRateHistoryStartDate { get; set; }

    [Range(SystemSettingsBounds.ExchangeRateSyncIntervalHoursMin, SystemSettingsBounds.ExchangeRateSyncIntervalHoursMax)]
    public int? ExchangeRateSyncIntervalHours { get; set; }

    // ---------------------------------------------------------------------------------------------
    // Instrument prices (issue #446 §8.4).
    // ---------------------------------------------------------------------------------------------

    [Range(SystemSettingsBounds.InstrumentPriceStaleAfterDaysMin, SystemSettingsBounds.InstrumentPriceStaleAfterDaysMax)]
    public int? InstrumentPriceStaleAfterDays { get; set; }

    [Range(SystemSettingsBounds.InstrumentPriceSyncIntervalHoursMin, SystemSettingsBounds.InstrumentPriceSyncIntervalHoursMax)]
    public int? InstrumentPriceSyncIntervalHours { get; set; }

    [Range(SystemSettingsBounds.InstrumentPriceSyncHistoryDaysMin, SystemSettingsBounds.InstrumentPriceSyncHistoryDaysMax)]
    public int? InstrumentPriceSyncHistoryDays { get; set; }

    // ---------------------------------------------------------------------------------------------
    // News reader (issue #470 §11.1). The allow-list takes the security claim; the other eight the
    // ordinary one. NewsImageMaxSizeKb is also bounded by a derived ceiling (RequestCapCeilings), which
    // cannot live in an attribute because it comes from startup configuration.
    // ---------------------------------------------------------------------------------------------

    [Range(SystemSettingsBounds.NewsDefaultFetchIntervalMinutesMin, SystemSettingsBounds.NewsDefaultFetchIntervalMinutesMax)]
    public int? NewsDefaultFetchIntervalMinutes { get; set; }

    [Range(SystemSettingsBounds.NewsMaxFeedsMin, SystemSettingsBounds.NewsMaxFeedsMax)]
    public int? NewsMaxFeeds { get; set; }

    [Range(SystemSettingsBounds.NewsImageMaxPerArticleMin, SystemSettingsBounds.NewsImageMaxPerArticleMax)]
    public int? NewsImageMaxPerArticle { get; set; }

    [Range(SystemSettingsBounds.NewsImageMaxSizeKbMin, SystemSettingsBounds.NewsImageMaxSizeKbMax)]
    public int? NewsImageMaxSizeKb { get; set; }

    [Range(SystemSettingsBounds.NewsImageStoreMaxGiBMin, SystemSettingsBounds.NewsImageStoreMaxGiBMax)]
    public int? NewsImageStoreMaxGiB { get; set; }

    [Range(SystemSettingsBounds.NewsTextStoreMaxGiBMin, SystemSettingsBounds.NewsTextStoreMaxGiBMax)]
    public int? NewsTextStoreMaxGiB { get; set; }

    [Range(SystemSettingsBounds.NewsFeedMaxArticlesPerDayMin, SystemSettingsBounds.NewsFeedMaxArticlesPerDayMax)]
    public int? NewsFeedMaxArticlesPerDay { get; set; }

    [Range(SystemSettingsBounds.NewsFeedMaxImageMbPerDayMin, SystemSettingsBounds.NewsFeedMaxImageMbPerDayMax)]
    public int? NewsFeedMaxImageMbPerDay { get; set; }

    [Range(SystemSettingsBounds.NewsFeedMaxItemsPerFetchMin, SystemSettingsBounds.NewsFeedMaxItemsPerFetchMax)]
    public int? NewsFeedMaxItemsPerFetch { get; set; }

    /// <summary><c>""</c> is a legal value — it empties the list — so <c>[Required]</c> is never used here.</summary>
    [StringLength(NewsPrivateHostAllowListRule.MaxLength)]
    public string? NewsPrivateHostAllowList { get; set; }

    // ---------------------------------------------------------------------------------------------
    // News OPML import (issue #508 §8.5). The size cap is an import size cap like the four above it
    // (security claim, the shared megabyte pair); the entry cap can only be lowered.
    // ---------------------------------------------------------------------------------------------

    [Range(SystemSettingsBounds.NewsOpmlMaxImportMegabytesMin, SystemSettingsBounds.NewsOpmlMaxImportMegabytesMax)]
    public int? NewsOpmlMaxImportMegabytes { get; set; }

    [Range(SystemSettingsBounds.NewsOpmlMaxImportEntriesMin, SystemSettingsBounds.NewsOpmlMaxImportEntriesMax)]
    public int? NewsOpmlMaxImportEntries { get; set; }

    // ---------------------------------------------------------------------------------------------
    // Podcasts (issue #556 §8.2). The ordinary claim for all four. PodcastAudioMaxEpisodeMb is also
    // bounded by a derived ceiling (RequestCapCeilings), from startup configuration.
    // ---------------------------------------------------------------------------------------------

    [Range(SystemSettingsBounds.PodcastAudioStoreMaxGiBMin, SystemSettingsBounds.PodcastAudioStoreMaxGiBMax)]
    public int? PodcastAudioStoreMaxGiB { get; set; }

    [Range(SystemSettingsBounds.PodcastAudioMaxEpisodeMbMin, SystemSettingsBounds.PodcastAudioMaxEpisodeMbMax)]
    public int? PodcastAudioMaxEpisodeMb { get; set; }

    [Range(SystemSettingsBounds.PodcastAutoDownloadsPerFeedPerDayMin, SystemSettingsBounds.PodcastAutoDownloadsPerFeedPerDayMax)]
    public int? PodcastAutoDownloadsPerFeedPerDay { get; set; }

    [Range(SystemSettingsBounds.PodcastAutoDownloadMaxUnfetchedPerFeedMin, SystemSettingsBounds.PodcastAutoDownloadMaxUnfetchedPerFeedMax)]
    public int? PodcastAutoDownloadMaxUnfetchedPerFeed { get; set; }

    // Full-article extraction (issue #605 §8): a cap, so a degraded read moves it smaller.

    [Range(SystemSettingsBounds.NewsExtractionMaxPageMegabytesMin, SystemSettingsBounds.NewsExtractionMaxPageMegabytesMax)]
    public int? NewsExtractionMaxPageMegabytes { get; set; }

    /// <summary>
    /// The AI full-article extraction integration switch (issue #605 Phase 2). Null leaves it unchanged; a non-null
    /// value requires <c>system-settings.security.update</c>, like the other AI switches.
    /// </summary>
    public bool? NewsAiExtractionEnabled { get; set; }

    [Range(SystemSettingsBounds.NewsAiExtractionMaxPerDayMin, SystemSettingsBounds.NewsAiExtractionMaxPerDayMax)]
    public int? NewsAiExtractionMaxPerDay { get; set; }

    // ---------------------------------------------------------------------------------------------
    // Filesystem object storage (issue #346 §4.3). The security claim: this is the retention period
    // for deleted personal data, so every change is audited.
    // ---------------------------------------------------------------------------------------------

    [Range(SystemSettingsBounds.FileStorageDeletionGraceHoursMin, SystemSettingsBounds.FileStorageDeletionGraceHoursMax)]
    public int? FileStorageDeletionGraceHours { get; set; }

    // ---------------------------------------------------------------------------------------------
    // Background jobs (issue #409 §8): how long a finished run stays in the shared run log.
    // ---------------------------------------------------------------------------------------------

    [Range(SystemSettingsBounds.JobRunRetentionDaysMin, SystemSettingsBounds.JobRunRetentionDaysMax)]
    public int? JobRunRetentionDays { get; set; }

    // ---------------------------------------------------------------------------------------------
    // AI recipe import (issue #602): the integration switch and the retention period.
    // ---------------------------------------------------------------------------------------------

    /// <summary>
    /// The AI recipe import integration switch. Null leaves it unchanged; a non-null value requires
    /// <c>system-settings.security.update</c>, like the file-analysis switch.
    /// </summary>
    public bool? RecipeImportEnabled { get; set; }

    [Range(SystemSettingsBounds.RecipeImportRetentionDaysMin, SystemSettingsBounds.RecipeImportRetentionDaysMax)]
    public int? RecipeImportRetentionDays { get; set; }
}
