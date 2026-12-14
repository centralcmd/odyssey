namespace Odyssey.Dtos;

/// <summary>
/// The <em>bound pair</em> — minimum and maximum — of every <c>int</c>-valued admin-configurable
/// system setting (issue #437 §6). One pair per key, named by all four of its consumers: the
/// <c>[Range]</c> on <c>SystemSettingsUpdate</c>, the registry descriptor, the read-path clamp in the
/// domain lookups, and the client catalogue's <c>Min</c>/<c>Max</c>.
///
/// <para>
/// <strong>This is not <see cref="SystemSettingsDefaults"/>, and conflating the two is what produced
/// the first draft of issue #437's read-path contract.</strong> <c>SystemSettingsDefaults</c> holds
/// what a <em>missing</em> row falls back to; this class holds what a <em>present-but-out-of-range</em>
/// row is clamped to. A row that parses and sits outside its pair is clamped to the nearer bound and
/// reported — it is neither obeyed nor reverted to the default.
/// </para>
///
/// <para>
/// <strong>Why a pair rather than a ceiling with a hardcoded floor of 1.</strong> Three keys already
/// have a <c>[Range]</c> minimum above 1, and one of them — <see cref="EmailMaxTrackedRecipientsMin"/>
/// — is raise-only <em>because its floor is the load-bearing end</em>: the per-recipient mail throttle
/// fails open once its table is full, so a hand-edited <c>1</c> would weaken an anti-mailbomb control
/// rather than tighten it. A maximum-only guard would have accepted that.
/// </para>
///
/// <para>
/// <strong>Three pairs alias <see cref="SystemSettingsDefaults"/> rather than restating its
/// literal.</strong> Those ends are the pinned end of a single-direction key, and <c>docs/architecture/settings.md</c> is
/// explicit that such an end is expressed "by naming the <c>SystemSettingsDefaults</c> constant —
/// never a second literal that could drift from the seed". Both classes live in this project, so the
/// alias is free.
/// </para>
///
/// <para>
/// It lives here, beside the defaults, for the same reason they do: an attribute argument must be a
/// compile-time constant naming a real symbol, <c>SystemSettingsUpdate</c> lives in
/// <c>Odyssey.Dtos.Application</c>, and <c>Odyssey.Dtos</c> has zero project references. The
/// WebAssembly client can reach it too (client → <c>Odyssey.Dtos</c>), unlike
/// <c>SystemSettingsKeys</c>.
/// </para>
/// </summary>
public static class SystemSettingsBounds
{
    // ── The eight import/export size (MB) caps (issue #343 + follow-ups) ─────────────────────────

    public const int ContactVCardMaxImportMegabytesMin = 1;
    public const int ContactVCardMaxImportMegabytesMax = 1024;

    public const int ContactVCardMaxExportMegabytesMin = 1;
    public const int ContactVCardMaxExportMegabytesMax = 1024;

    // The calendar surface streams its export and import (issue #516), so it goes to 10 GB as well.
    public const int CalendarIcsMaxImportMegabytesMin = 1;
    public const int CalendarIcsMaxImportMegabytesMax = 10240;

    public const int CalendarIcsMaxExportMegabytesMin = 1;
    public const int CalendarIcsMaxExportMegabytesMax = 10240;

    // The task surface goes to 10 GB, ten times the others: its files carry attached files inline.
    public const int TaskIcsMaxImportMegabytesMin = 1;
    public const int TaskIcsMaxImportMegabytesMax = 10240;

    public const int TaskIcsMaxExportMegabytesMin = 1;
    public const int TaskIcsMaxExportMegabytesMax = 10240;

    public const int JournalIcsMaxImportMegabytesMin = 1;
    public const int JournalIcsMaxImportMegabytesMax = 10240;

    public const int JournalIcsMaxExportMegabytesMin = 1;
    public const int JournalIcsMaxExportMegabytesMax = 10240;

    // ── AI file-analysis policy (issue #421 Wave 1) ──────────────────────────────────────────────

    public const int FileAnalysisMaxFutureTransactionDaysMin = 1;
    public const int FileAnalysisMaxFutureTransactionDaysMax = 3650;

    // ── Transactional email (issue #421 Wave 2) ──────────────────────────────────────────────────

    /// <summary>
    /// The SMTP port's pair (issue #8) — the whole TCP port space, because a relay may legitimately
    /// sit anywhere. Narrowing it to the three conventional ports (25/465/587) was considered and
    /// rejected: an internal relay on a non-standard port is a normal deployment, and a bound that
    /// refuses one would be worked around by putting the value back into configuration, which is what
    /// this change exists to remove.
    ///
    /// <para>
    /// The read-path clamp against this pair is what a hand-edited or restored <c>0</c> resolves to.
    /// It is a clamp, not a fail-closed condition, because a port that parses is a usable number —
    /// unlike an unparseable one, which the send path refuses outright.
    /// </para>
    /// </summary>
    public const int EmailSmtpPortMin = 1;

    public const int EmailSmtpPortMax = 65535;

    public const int EmailPerRecipientLimitMin = 1;
    public const int EmailPerRecipientLimitMax = 1000;

    public const int EmailPerRecipientWindowMinutesMin = 1;
    public const int EmailPerRecipientWindowMinutesMax = 1440;

    // ── Per-request defensive caps (issue #421 Wave 3) ───────────────────────────────────────────

    public const int ContractMaxPartiesPerContractMin = 1;
    public const int ContractMaxPartiesPerContractMax = 100000;

    public const int ContractMaxFilesPerContractMin = 1;
    public const int ContractMaxFilesPerContractMax = 100000;

    public const int ContractMaxTermsPerContractMin = 1;
    public const int ContractMaxTermsPerContractMax = 100000;

    public const int ContractMaxSummaryContractsMin = 1;
    public const int ContractMaxSummaryContractsMax = 100000;

    // ── The Contracts summary windows ───────────────────────────────────────────────────────────
    //
    // Two look-ahead windows and a header-rendered row cap. The row cap is bounded far below its
    // materialised-fetch siblings, for the reason stated on it.

    public const int ContractEndingWindowDaysMin = 1;

    /// <summary>One year — the widest a look-ahead window is allowed to be.</summary>
    public const int ContractEndingWindowDaysMax = 365;

    public const int ContractChargeWindowDaysMin = 1;

    /// <summary>Matches <see cref="ContractEndingWindowDaysMax"/> — the same shape of window.</summary>
    public const int ContractChargeWindowDaysMax = 365;

    public const int ContractMaxSummaryChargesMin = 1;

    /// <summary>
    /// <strong>50, not 100000.</strong> Unlike the materialised-fetch caps above, each charge is its
    /// own rendered block in the page-header panel, which is open by default and has no
    /// <c>max-height</c> or scroll container of its own (that component fix is issue #443). 50 is ~8x
    /// the shipped default — ample for a header roll-up — and tightening the global bound is what
    /// removes the need for a separate surface constant.
    /// </summary>
    public const int ContractMaxSummaryChargesMax = 50;

    public const int PhotoMaxLinksPerKindMin = 1;
    public const int PhotoMaxLinksPerKindMax = 100000;

    public const int PhotoMaxAlbumMembersMin = 1;
    public const int PhotoMaxAlbumMembersMax = 100000;

    public const int JournalEntryMaxLinksPerKindMin = 1;
    public const int JournalEntryMaxLinksPerKindMax = 100000;

    public const int JournalTaskMaxLinksPerKindMin = 1;
    public const int JournalTaskMaxLinksPerKindMax = 100000;

    public const int CalendarEventMaxLinksPerKindMin = 1;

    /// <summary>
    /// Deliberately far below the journal's 100,000 (issue #521 §4 invariant 2): deleting a series copies its links onto
    /// every detached past row, so <c>RecurrenceMaxGeneratedOccurrencesMax × 2 × this ≤ 200,000</c> rows bounds that
    /// copy. Raising it re-opens that bound; a guard test pins the product.
    /// </summary>
    public const int CalendarEventMaxLinksPerKindMax = 100;

    // ── The upload cap (issue #421 Wave 4) ───────────────────────────────────────────────────────

    public const int FileStorageMaxUploadMegabytesMin = 1;
    public const int FileStorageMaxUploadMegabytesMax = 10240;

    // ── The last compiled-in tuning constants (issue #434) ───────────────────────────────────────

    public const int FileAnalysisMaxTokensMin = 1024;
    public const int FileAnalysisMaxTokensMax = 64000;

    public const int FileAnalysisMatchTimeoutSecondsMin = 5;
    public const int FileAnalysisMatchTimeoutSecondsMax = 600;

    public const int PhotoMetadataReadMegabytesMin = 1;
    public const int PhotoMetadataReadMegabytesMax = 16;

    public const int PhotoMetadataExtractionTimeoutSecondsMin = 1;
    public const int PhotoMetadataExtractionTimeoutSecondsMax = 120;

    public const int CalendarMaxWindowDaysMin = 1;
    public const int CalendarMaxWindowDaysMax = 3650;

    public const int CalendarMaxEventDurationDaysMin = 1;
    public const int CalendarMaxEventDurationDaysMax = 3650;

    public const int CalendarIcsMaxAggregateExportRowsMin = 1;
    public const int CalendarIcsMaxAggregateExportRowsMax = 40000;

    public const int CalendarIcsMaxAggregateOccurrencesMin = 1;
    public const int CalendarIcsMaxAggregateOccurrencesMax = 20000;

    public const int CalendarIcsMaxAggregateExportWindowDaysMin = 1;
    public const int CalendarIcsMaxAggregateExportWindowDaysMax = 3650;

    public const int RecurrenceMaxGeneratedOccurrencesMin = 1;

    /// <summary>
    /// Tighten-only: the maximum <strong>is</strong> the shipped default, named rather than restated.
    /// </summary>
    public const int RecurrenceMaxGeneratedOccurrencesMax =
        SystemSettingsDefaults.RecurrenceMaxGeneratedOccurrences;

    public const int ContactVCardMaxRepeatablePropertiesPerEntryMin = 1;

    /// <summary>
    /// Tighten-only: the maximum <strong>is</strong> the shipped default, named rather than restated.
    /// </summary>
    public const int ContactVCardMaxRepeatablePropertiesPerEntryMax =
        SystemSettingsDefaults.ContactVCardMaxRepeatablePropertiesPerEntry;

    public const int ImportMaxSamplesPerSkipReasonMin = 1;
    public const int ImportMaxSamplesPerSkipReasonMax = 10000;

    /// <summary>
    /// Raise-only, and <strong>this is the load-bearing end</strong>: the per-recipient mail throttle
    /// fails open once its table is full, so a smaller table weakens the control. The minimum
    /// <strong>is</strong> the shipped default, named rather than restated.
    /// </summary>
    public const int EmailMaxTrackedRecipientsMin = SystemSettingsDefaults.EmailMaxTrackedRecipients;

    public const int EmailMaxTrackedRecipientsMax = 200000;

    public const int AccountMaxSmartTagsPerAccountMin = 1;

    /// <summary>
    /// <strong>Named, never restated</strong> (issue #168): the smart tags configured by this key are
    /// resolved through one transactions query whose <c>tagIds</c> filter is capped at
    /// <see cref="ListDefaults.MaxFilterArrayLength"/>, so a larger value is one the feature cannot
    /// use — past it the section's own resolution query is rejected 400 by model validation and the
    /// panel stops showing transactions. The ceiling <strong>is</strong> that constant, so the two
    /// cannot drift.
    ///
    /// <para>
    /// The alternative close was chunking the resolution query, which is strictly more work for a
    /// capability nobody has asked for. Prefer this bound unless 50+ smart tags on one record turns
    /// out to be a real use case; the shipped default is
    /// <see cref="SystemSettingsDefaults.AccountMaxSmartTagsPerAccount"/>, comfortably under it.
    /// </para>
    /// </summary>
    public const int AccountMaxSmartTagsPerAccountMax = ListDefaults.MaxFilterArrayLength;

    public const int ContractMaxSmartTagsPerContractMin = 1;

    /// <summary>
    /// The ceiling <strong>names the constant</strong> rather than restating 50 (issue #166 §8.3). A
    /// contract's smart tags are resolved through <c>GET /api/transactions?tagIds=…</c>, whose
    /// <c>TagIds</c> filter carries <c>[MaxLength(ListDefaults.MaxFilterArrayLength)]</c> — so that is
    /// the real ceiling of usefulness, and any value above it would configure smart tags the feature's
    /// own resolution query rejects with a <c>400</c>.
    ///
    /// <para>
    /// The same bound as <see cref="AccountMaxSmartTagsPerAccountMax"/>, and for the same reason.
    /// The two were written independently — this key shipped with the bound and issue #168 brought
    /// the account key to it — so the agreement is convergence on one constraint rather than one
    /// copying the other. Neither restates the number.
    /// </para>
    /// </summary>
    public const int ContractMaxSmartTagsPerContractMax = ListDefaults.MaxFilterArrayLength;

    public const int PropertyMaxSmartTagsPerPropertyMin = 1;

    /// <summary>
    /// The ceiling <strong>names the constant</strong> rather than restating 50 (issue #167 §11). A
    /// property's smart tags are resolved through <c>GET /api/transactions?tagIds=…</c>, whose
    /// <c>TagIds</c> filter carries <c>[MaxLength(ListDefaults.MaxFilterArrayLength)]</c> — any value
    /// above it would configure smart tags the feature's own resolution query rejects with a <c>400</c>.
    /// The identical constraint as <see cref="ContractMaxSmartTagsPerContractMax"/>.
    /// </summary>
    public const int PropertyMaxSmartTagsPerPropertyMax = ListDefaults.MaxFilterArrayLength;

    /// <summary>
    /// MET Norway asks clients not to poll more often than the forecast changes; 30 min is the floor that
    /// keeps a tracked location well inside that, and 24 h — also the shipped default — the ceiling, past
    /// which a "scheduled" forecast would be older than a day. A degraded read resolves to the <b>max</b> of
    /// last-known-good and the default — the conservative direction for a polling interval is longer, not
    /// shorter.
    /// </summary>
    public const int WeatherRefreshIntervalMinutesMin = 30;

    public const int WeatherRefreshIntervalMinutesMax = 1440;

    public const int WeatherMaxTrackedPointsMin = 1;

    /// <summary>Each tracked location is ≈ 0.8 M forecast-step rows a year; 20 bounds the storage growth.</summary>
    public const int WeatherMaxTrackedPointsMax = 20;

    /// <summary>
    /// How far a place may be from a weather point and still use it (issue #665 §4.2), in whole kilometres. A degraded
    /// read resolves to the <b>min</b> of last-known-good and the default: a fault never widens the range.
    /// </summary>
    public const int WeatherNearestMaxDistanceKmMin = 1;

    public const int WeatherNearestMaxDistanceKmMax = 500;

    /// <summary>
    /// The alert refresh interval (issue #696 §8). A degraded read resolves to the <b>max</b> of last-known-good and
    /// the default: longer is the conservative direction for polling.
    /// </summary>
    public const int WeatherAlertsRefreshIntervalMinutesMin = 15;

    public const int WeatherAlertsRefreshIntervalMinutesMax = 1440;

    /// <summary>The air-quality refresh interval; degraded reads resolve longer, as above.</summary>
    public const int WeatherAirQualityRefreshIntervalMinutesMin = 30;

    public const int WeatherAirQualityRefreshIntervalMinutesMax = 1440;

    /// <summary>
    /// Backfill requests per (point, feed) per UTC day; <c>0</c> pauses backfill. A degraded read resolves to the
    /// <b>min</b> of last-known-good and the default: a fault never raises the request volume.
    /// </summary>
    public const int WeatherFeedBackfillDailyLimitMin = 0;

    public const int WeatherFeedBackfillDailyLimitMax = 1000;

    /// <summary>
    /// Hourly Frost requests per point per UTC day (issue #724). The floor is 1, not 0: the re-check counts too, so 0
    /// would stop hourly history altogether, which is the per-point switch's job. A degraded read resolves to the min.
    /// </summary>
    public const int WeatherHourlyDailyRequestLimitMin = 1;

    public const int WeatherHourlyDailyRequestLimitMax = 1000;

    /// <summary>One hour to one week (issue #349 §8). Below six hours the advisory says why it buys nothing.</summary>
    public const int ExchangeRateSyncIntervalHoursMin = 1;

    public const int ExchangeRateSyncIntervalHoursMax = 168;

    /// <summary>One day to two months (issue #446 §8.4).</summary>
    public const int InstrumentPriceStaleAfterDaysMin = 1;

    public const int InstrumentPriceStaleAfterDaysMax = 60;

    /// <summary>One hour to one week, the exchange-rate sync's range.</summary>
    public const int InstrumentPriceSyncIntervalHoursMin = 1;

    public const int InstrumentPriceSyncIntervalHoursMax = 168;

    /// <summary>No backfill to ten years. A deep backfill costs provider quota over several runs.</summary>
    public const int InstrumentPriceSyncHistoryDaysMin = 0;

    public const int InstrumentPriceSyncHistoryDaysMax = 3660;

    /// <summary>
    /// One hour to one week (issue #346 §4.3). Below 24 h the advisory warns that a backup may outrun it;
    /// above 72 h, that deleted personal data stays on disk that long.
    /// </summary>
    public const int FileStorageDeletionGraceHoursMin = 1;

    public const int FileStorageDeletionGraceHoursMax = 168;

    /// <summary>
    /// Two weeks to two years (issue #409 §8). A degraded read resolves to the larger value — never prune more on a
    /// fault — so the floor bounds how much a hand-edited row can make the worker delete. The floor is also twice the
    /// longest exchange-rate sync gap (a 168 h interval, or the 168 h backoff cap): the sync derives its next run and
    /// its failure streak from its newest finished rows in this log, and a floor of one week pruned that anchor row
    /// exactly when it was needed (architect review on PR #418).
    /// </summary>
    public const int JobRunRetentionDaysMin = 14;

    public const int JobRunRetentionDaysMax = 730;

    // ── AI recipe import (issue #602) ────────────────────────────────────────────────────────────

    /// <summary>At least a day, so a draft recipe never vanishes before anyone could review it.</summary>
    public const int RecipeImportRetentionDaysMin = 1;

    public const int RecipeImportRetentionDaysMax = 365;

    // ── News reader (issue #470 §11.1) ───────────────────────────────────────────────────────────

    /// <summary>The per-feed interval's own range (<see cref="NewsLimits"/>), so the default can name any value a feed can.</summary>
    public const int NewsDefaultFetchIntervalMinutesMin = NewsLimits.MinFetchIntervalMinutes;

    public const int NewsDefaultFetchIntervalMinutesMax = NewsLimits.MaxFetchIntervalMinutes;

    public const int NewsMaxFeedsMin = 1;

    /// <summary>The feed-list client fetches the whole set at this ceiling in at most five pages (§5.1).</summary>
    public const int NewsMaxFeedsMax = 1000;

    /// <summary><c>0</c> downloads no image at all.</summary>
    public const int NewsImageMaxPerArticleMin = 0;

    public const int NewsImageMaxPerArticleMax = 20;

    /// <summary>
    /// The static pair. The effective maximum is also bounded by the derived ceiling
    /// (<c>NewsImageSizeCeiling.Kb</c>, from <c>FileStorage:MaxFileSizeBytes</c>), validated on write and published as
    /// <c>SystemSettingsDto.NewsImageMaxSizeKbCeiling</c>; this floor is that ceiling's floor too.
    /// </summary>
    public const int NewsImageMaxSizeKbMin = 64;

    public const int NewsImageMaxSizeKbMax = 10240;

    public const int NewsImageStoreMaxGiBMin = 1;

    public const int NewsImageStoreMaxGiBMax = 10000;

    public const int NewsTextStoreMaxGiBMin = 1;

    public const int NewsTextStoreMaxGiBMax = 1000;

    public const int NewsFeedMaxArticlesPerDayMin = 10;

    public const int NewsFeedMaxArticlesPerDayMax = 5000;

    public const int NewsFeedMaxImageMbPerDayMin = 1;

    public const int NewsFeedMaxImageMbPerDayMax = 10240;

    public const int NewsFeedMaxItemsPerFetchMin = 1;

    /// <summary>Also the parser's read cap (<c>NewsFeedParser.MaxItemsRead</c>): it cannot keep more items than it reads.</summary>
    public const int NewsFeedMaxItemsPerFetchMax = 10000;

    // ── News OPML import (issue #508 §8.5) ────────────────────────────────────────────────────────

    /// <summary>The shared import-size pair, as for the vCard and <c>.ics</c> caps.</summary>
    public const int NewsOpmlMaxImportMegabytesMin = 1;

    public const int NewsOpmlMaxImportMegabytesMax = 1024;

    public const int NewsOpmlMaxImportEntriesMin = 100;

    /// <summary>Pinned at the shipped default, so the entry cap can only be lowered.</summary>
    public const int NewsOpmlMaxImportEntriesMax = SystemSettingsDefaults.NewsOpmlMaxImportEntries;

    // ── Podcasts (issue #556 §8.2) ────────────────────────────────────────────────────────────────

    public const int PodcastAudioStoreMaxGiBMin = 1;

    public const int PodcastAudioStoreMaxGiBMax = 10000;

    /// <summary>
    /// The static pair. The effective maximum is also bounded by the derived ceiling (<c>PodcastAudioSizeCeiling.Mb</c>,
    /// from <c>FileStorage:MaxFileSizeBytes</c>), validated on write and published as
    /// <c>SystemSettingsDto.PodcastAudioMaxEpisodeMbCeiling</c>; this floor is that ceiling's floor too.
    /// </summary>
    public const int PodcastAudioMaxEpisodeMbMin = 16;

    public const int PodcastAudioMaxEpisodeMbMax = 4096;

    public const int PodcastAutoDownloadsPerFeedPerDayMin = 1;

    public const int PodcastAutoDownloadsPerFeedPerDayMax = 100;

    public const int PodcastAutoDownloadMaxUnfetchedPerFeedMin = 1;

    public const int PodcastAutoDownloadMaxUnfetchedPerFeedMax = 100;

    // ── Full-article extraction (issue #605 §8) ──────────────────────────────────────────────────

    /// <summary>The page download cap's pair. The parse ceiling (2 MiB of HTML after the pre-pass) is separate and fixed.</summary>
    public const int NewsExtractionMaxPageMegabytesMin = 1;

    public const int NewsExtractionMaxPageMegabytesMax = 10;

    /// <summary>The AI extraction day cap's pair (issue #605 §8).</summary>
    public const int NewsAiExtractionMaxPerDayMin = 1;

    public const int NewsAiExtractionMaxPerDayMax = 1000;
}
