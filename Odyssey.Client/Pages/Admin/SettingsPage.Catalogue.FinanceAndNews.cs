using MudBlazor;
using Odyssey.Dtos.Application;
using Odyssey.Dtos;
using Odyssey.Dtos.Weather;

namespace Odyssey.Client.Pages.Admin;

public partial class SettingsPage
{
    /// <summary>The catalogue's cards for accounts, exchange rates, instrument prices, news, podcasts and properties, in display order.</summary>
    private static SettingSection[] FinanceAndNewsSections() =>
    [
        // ── Accounts (issue #434 key 15) ──────────────────────────────────────────────────────────
        new("Accounts", Icons.Material.Filled.AccountBalance,
        [
            // Min/Max name the SystemSettingsBounds pair rather than restating literals (issue #168):
            // the ceiling IS ListDefaults.MaxFilterArrayLength, the cap on the tagIds filter the
            // section resolves its tags through, so a literal here could drift from the constraint.
            new("accountMaxSmartTagsPerAccount", "sell", "Smart tags per account",
                "How many smart tags one account may carry. The Accounts page reads this value, so the limit "
                + "it shows a user always matches what the server enforces.",
                SettingClaim.Count, SettingControl.Number,
                Min: SystemSettingsBounds.AccountMaxSmartTagsPerAccountMin,
                Max: SystemSettingsBounds.AccountMaxSmartTagsPerAccountMax,
                Field: nameof(SystemSettingsUpdate.AccountMaxSmartTagsPerAccount),
                Load: (p, dto) => p.SetIntLoaded(
                    "accountMaxSmartTagsPerAccount", dto.AccountMaxSmartTagsPerAccount),
                Write: (p, req) => req.AccountMaxSmartTagsPerAccount =
                    p.IntRequest("accountMaxSmartTagsPerAccount")),
        ]),
        // Exchange rates: the two global sync settings save with the page, and
        // Manage currencies links to /currencies, where the sync status, Run now, which currencies are
        // synced and each one's own start date live. The run history is on /background-job-runs (issue #410).
        new("Exchange rates", Icons.Material.Filled.CurrencyExchange,
        [
            new("exchangeRateHistoryStartDate", "history", "History start date",
                "Leave empty to start from 1 January of the current year. Rates already fetched are kept when "
                + "this moves later.",
                SettingClaim.Count, SettingControl.Date, Max: ExchangeRateHistoryStartDateRule.MaxLength,
                Field: nameof(SystemSettingsUpdate.ExchangeRateHistoryStartDate),
                Load: (p, dto) => p.SetTextLoaded("exchangeRateHistoryStartDate", dto.ExchangeRateHistoryStartDate),
                Write: (p, req) => req.ExchangeRateHistoryStartDate = p.TextRequest("exchangeRateHistoryStartDate"),
                Placeholder: "1 January this year",
                AllowEmpty: true,
                Rule: ExchangeRateHistoryStartDateRule.Validate),
            new("exchangeRateSyncIntervalHours", "schedule", "Sync interval",
                "How long the sync waits after a finished run before the next one, once every currency has "
                + "caught up. Norges Bank publishes once per business day.",
                SettingClaim.Count, SettingControl.Number,
                Min: SystemSettingsBounds.ExchangeRateSyncIntervalHoursMin,
                Max: SystemSettingsBounds.ExchangeRateSyncIntervalHoursMax,
                Field: nameof(SystemSettingsUpdate.ExchangeRateSyncIntervalHours),
                Load: (p, dto) => p.SetIntLoaded("exchangeRateSyncIntervalHours", dto.ExchangeRateSyncIntervalHours),
                Write: (p, req) => req.ExchangeRateSyncIntervalHours = p.IntRequest("exchangeRateSyncIntervalHours"),
                Unit: "hours"),
            new(ExchangeRateCurrenciesKey, "payments", "Currencies",
                "Choose which currencies are synced and from which date.",
                SettingClaim.None, SettingControl.Action),
        ]),
        // Instrument prices (issue #446). The per-instrument price sources live on /instruments.
        new("Instrument prices", Icons.Material.Filled.CandlestickChart,
        [
            new("instrumentPriceStaleAfterDays", "update", "Stale after",
                "A dashboard price older than this many days is marked stale.",
                SettingClaim.Count, SettingControl.Number,
                Min: SystemSettingsBounds.InstrumentPriceStaleAfterDaysMin,
                Max: SystemSettingsBounds.InstrumentPriceStaleAfterDaysMax,
                Field: nameof(SystemSettingsUpdate.InstrumentPriceStaleAfterDays),
                Load: (p, dto) => p.SetIntLoaded("instrumentPriceStaleAfterDays", dto.InstrumentPriceStaleAfterDays),
                Write: (p, req) => req.InstrumentPriceStaleAfterDays = p.IntRequest("instrumentPriceStaleAfterDays"),
                Unit: "days"),
            new("instrumentPriceSyncIntervalHours", "schedule", "Sync interval",
                "How long the price sync waits after a finished run before the next one, once every source has "
                + "caught up.",
                SettingClaim.Count, SettingControl.Number,
                Min: SystemSettingsBounds.InstrumentPriceSyncIntervalHoursMin,
                Max: SystemSettingsBounds.InstrumentPriceSyncIntervalHoursMax,
                Field: nameof(SystemSettingsUpdate.InstrumentPriceSyncIntervalHours),
                Load: (p, dto) => p.SetIntLoaded("instrumentPriceSyncIntervalHours", dto.InstrumentPriceSyncIntervalHours),
                Write: (p, req) => req.InstrumentPriceSyncIntervalHours = p.IntRequest("instrumentPriceSyncIntervalHours"),
                Unit: "hours"),
            new("instrumentPriceSyncHistoryDays", "history", "History depth",
                "How many days of history a new price source fetches, unless the source names its own start date.",
                SettingClaim.Count, SettingControl.Number,
                Min: SystemSettingsBounds.InstrumentPriceSyncHistoryDaysMin,
                Max: SystemSettingsBounds.InstrumentPriceSyncHistoryDaysMax,
                Field: nameof(SystemSettingsUpdate.InstrumentPriceSyncHistoryDays),
                Load: (p, dto) => p.SetIntLoaded("instrumentPriceSyncHistoryDays", dto.InstrumentPriceSyncHistoryDays),
                Write: (p, req) => req.InstrumentPriceSyncHistoryDays = p.IntRequest("instrumentPriceSyncHistoryDays"),
                Unit: "days"),
        ]),
        // ── News (issue #473 §3.6, §5.4; backend #470 §11.1), after Instrument prices, where the design system
        // orders it. Seven caps on the ordinary claim; the image size limit and the private-host allow-list on the security one — the list decides which addresses on the
        // household's own network the worker may fetch from, so it is not rendered at all for a caller
        // who cannot change it. Every bound is the shared SystemSettingsBounds pair; the image size is
        // also bounded by the server-published ceiling (the object store's file-size limit).
        new("News", Icons.Material.Filled.RssFeed,
        [
            new("newsDefaultFetchIntervalMinutes", "schedule", "Default check interval",
                "How often a feed with no interval of its own is checked for new articles.",
                SettingClaim.Count, SettingControl.Number,
                Min: SystemSettingsBounds.NewsDefaultFetchIntervalMinutesMin, Max: SystemSettingsBounds.NewsDefaultFetchIntervalMinutesMax,
                Field: nameof(SystemSettingsUpdate.NewsDefaultFetchIntervalMinutes),
                Load: (p, dto) => p.SetIntLoaded("newsDefaultFetchIntervalMinutes", dto.NewsDefaultFetchIntervalMinutes),
                Write: (p, req) => req.NewsDefaultFetchIntervalMinutes = p.IntRequest("newsDefaultFetchIntervalMinutes"),
                Unit: "min"),
            new("newsMaxFeeds", "rss_feed", "Maximum feeds",
                "How many feeds the household may follow, archived ones included.",
                SettingClaim.Count, SettingControl.Number,
                Min: SystemSettingsBounds.NewsMaxFeedsMin, Max: SystemSettingsBounds.NewsMaxFeedsMax,
                Field: nameof(SystemSettingsUpdate.NewsMaxFeeds),
                Load: (p, dto) => p.SetIntLoaded("newsMaxFeeds", dto.NewsMaxFeeds),
                Write: (p, req) => req.NewsMaxFeeds = p.IntRequest("newsMaxFeeds")),
            new("newsImageMaxPerArticle", "collections", "Images per article",
                "How many of an article’s images are downloaded and kept. The rest are skipped.",
                SettingClaim.Count, SettingControl.Number,
                Min: SystemSettingsBounds.NewsImageMaxPerArticleMin, Max: SystemSettingsBounds.NewsImageMaxPerArticleMax,
                Field: nameof(SystemSettingsUpdate.NewsImageMaxPerArticle),
                Load: (p, dto) => p.SetIntLoaded("newsImageMaxPerArticle", dto.NewsImageMaxPerArticle),
                Write: (p, req) => req.NewsImageMaxPerArticle = p.IntRequest("newsImageMaxPerArticle")),
            // The security claim (design system): the largest image the worker downloads from an untrusted
            // host is a decoding-surface bound, not a plain count.
            new("newsImageMaxSizeKb", "image", "Image size limit",
                "Largest single image kept. A larger one is skipped and the article keeps its text. Up to "
                + MaxToken + " KB, the most the server accepts.",
                SettingClaim.Security, SettingControl.Number,
                Min: SystemSettingsBounds.NewsImageMaxSizeKbMin, Max: SystemSettingsBounds.NewsImageMaxSizeKbMax,
                Field: nameof(SystemSettingsUpdate.NewsImageMaxSizeKb),
                Load: (p, dto) => p.SetIntLoaded("newsImageMaxSizeKb", dto.NewsImageMaxSizeKb),
                Write: (p, req) => req.NewsImageMaxSizeKb = p.IntRequest("newsImageMaxSizeKb"),
                MaxFrom: dto => Math.Min(SystemSettingsBounds.NewsImageMaxSizeKbMax, dto.NewsImageMaxSizeKbCeiling),
                Unit: "KB"),
            new("newsImageStoreMaxGiB", "photo_library", "Image storage quota",
                "Total space News images may take on the file volume. Once it is full, new articles arrive "
                + "without images.",
                SettingClaim.Count, SettingControl.Number,
                Min: SystemSettingsBounds.NewsImageStoreMaxGiBMin, Max: SystemSettingsBounds.NewsImageStoreMaxGiBMax,
                Field: nameof(SystemSettingsUpdate.NewsImageStoreMaxGiB),
                Load: (p, dto) => p.SetIntLoaded("newsImageStoreMaxGiB", dto.NewsImageStoreMaxGiB),
                Write: (p, req) => req.NewsImageStoreMaxGiB = p.IntRequest("newsImageStoreMaxGiB"),
                Unit: "GiB"),
            new("newsTextStoreMaxGiB", "description", "Text storage quota",
                "Total space the article text and each article’s fetched source may take on the file volume. "
                + "Once it is full, feeds stop storing new articles until it is raised or space is freed.",
                SettingClaim.Count, SettingControl.Number,
                Min: SystemSettingsBounds.NewsTextStoreMaxGiBMin, Max: SystemSettingsBounds.NewsTextStoreMaxGiBMax,
                Field: nameof(SystemSettingsUpdate.NewsTextStoreMaxGiB),
                Load: (p, dto) => p.SetIntLoaded("newsTextStoreMaxGiB", dto.NewsTextStoreMaxGiB),
                Write: (p, req) => req.NewsTextStoreMaxGiB = p.IntRequest("newsTextStoreMaxGiB"),
                Unit: "GiB"),
            new("newsFeedMaxArticlesPerDay", "article", "Articles per feed per day",
                "Upper limit on the new articles one feed may bring in a day (UTC). The feed resumes the next day.",
                SettingClaim.Count, SettingControl.Number,
                Min: SystemSettingsBounds.NewsFeedMaxArticlesPerDayMin, Max: SystemSettingsBounds.NewsFeedMaxArticlesPerDayMax,
                Field: nameof(SystemSettingsUpdate.NewsFeedMaxArticlesPerDay),
                Load: (p, dto) => p.SetIntLoaded("newsFeedMaxArticlesPerDay", dto.NewsFeedMaxArticlesPerDay),
                Write: (p, req) => req.NewsFeedMaxArticlesPerDay = p.IntRequest("newsFeedMaxArticlesPerDay")),
            new("newsFeedMaxImageMbPerDay", "data_usage", "Image MB per feed per day",
                "Upper limit on the image data one feed may download in a day (UTC).",
                SettingClaim.Count, SettingControl.Number,
                Min: SystemSettingsBounds.NewsFeedMaxImageMbPerDayMin, Max: SystemSettingsBounds.NewsFeedMaxImageMbPerDayMax,
                Field: nameof(SystemSettingsUpdate.NewsFeedMaxImageMbPerDay),
                Load: (p, dto) => p.SetIntLoaded("newsFeedMaxImageMbPerDay", dto.NewsFeedMaxImageMbPerDay),
                Write: (p, req) => req.NewsFeedMaxImageMbPerDay = p.IntRequest("newsFeedMaxImageMbPerDay"),
                Unit: "MB"),
            new("newsFeedMaxItemsPerFetch", "rss_feed", "Items kept per fetch",
                "Upper limit on the items, articles or episodes, one fetch takes from a feed: the newest by date. "
                + "Older items in the feed are not imported.",
                SettingClaim.Count, SettingControl.Number,
                Min: SystemSettingsBounds.NewsFeedMaxItemsPerFetchMin, Max: SystemSettingsBounds.NewsFeedMaxItemsPerFetchMax,
                Field: nameof(SystemSettingsUpdate.NewsFeedMaxItemsPerFetch),
                Load: (p, dto) => p.SetIntLoaded("newsFeedMaxItemsPerFetch", dto.NewsFeedMaxItemsPerFetch),
                Write: (p, req) => req.NewsFeedMaxItemsPerFetch = p.IntRequest("newsFeedMaxItemsPerFetch")),
            // Full-article extraction (issue #605 §8, #606 §3.1): the page download cap, a count cap like the per-feed ones.
            new("newsExtractionMaxPageMegabytes", "article", "Full-article page size limit",
                "Largest article page the worker downloads to extract the full text. A larger page is not extracted "
                + "and the article keeps its feed text.",
                SettingClaim.Count, SettingControl.Number,
                Min: SystemSettingsBounds.NewsExtractionMaxPageMegabytesMin, Max: SystemSettingsBounds.NewsExtractionMaxPageMegabytesMax,
                Field: nameof(SystemSettingsUpdate.NewsExtractionMaxPageMegabytes),
                Load: (p, dto) => p.SetIntLoaded("newsExtractionMaxPageMegabytes", dto.NewsExtractionMaxPageMegabytes),
                Write: (p, req) => req.NewsExtractionMaxPageMegabytes = p.IntRequest("newsExtractionMaxPageMegabytes"),
                Unit: "MB"),
            // AI full-article extraction (issue #605 Phase 2): the integration switch, with the security claim because it
            // authorises sending article pages to the processor configured under File analysis, and its daily cap.
            new("newsAiExtractionEnabled", "auto_awesome", "AI full-article extraction",
                "When off, no article page is sent to the AI processor: Extract with AI is unavailable and AI "
                + "extractions still waiting fail without sending. Copies already made stay readable. It uses the "
                + "processor, model, address and API key set under File analysis. Read live on every request. "
                + "Every change is written to the audit log.",
                SettingClaim.Security,
                Field: nameof(SystemSettingsUpdate.NewsAiExtractionEnabled),
                Load: (p, dto) => p.SetBoolLoaded("newsAiExtractionEnabled", dto.NewsAiExtractionEnabled),
                Write: (p, req) => req.NewsAiExtractionEnabled = p.BoolRequest("newsAiExtractionEnabled")),
            new("newsAiExtractionMaxPerDay", "today", "AI extractions per day",
                "How many article pages may be sent to the AI processor per day, for the whole household. "
                + "The count restarts at midnight UTC.",
                SettingClaim.Count, SettingControl.Number,
                Min: SystemSettingsBounds.NewsAiExtractionMaxPerDayMin, Max: SystemSettingsBounds.NewsAiExtractionMaxPerDayMax,
                Field: nameof(SystemSettingsUpdate.NewsAiExtractionMaxPerDay),
                Load: (p, dto) => p.SetIntLoaded("newsAiExtractionMaxPerDay", dto.NewsAiExtractionMaxPerDay),
                Write: (p, req) => req.NewsAiExtractionMaxPerDay = p.IntRequest("newsAiExtractionMaxPerDay"),
                Unit: "per day"),
            new(NewsAllowListKey, "lan", "Private hosts allowed",
                "Hosts on your own network the worker may fetch feeds from, separated by commas — for example "
                + "nas.lan or 192.168.1.20:8080. Empty allows public hosts only.",
                SettingClaim.Security, SettingControl.Text, Max: NewsPrivateHostAllowListRule.MaxLength,
                Field: nameof(SystemSettingsUpdate.NewsPrivateHostAllowList),
                Load: (p, dto) => p.SetTextLoaded(NewsAllowListKey, dto.NewsPrivateHostAllowList),
                Write: (p, req) => req.NewsPrivateHostAllowList = p.TextRequest(NewsAllowListKey),
                Placeholder: "nas.lan, 192.168.1.20:8080",
                Rule: NewsPrivateHostAllowListRule.Validate,
                AllowEmpty: true,
                StandingAdvisory: NewsAllowListAdvisory,
                HideWithoutClaim: true),
            // The OPML import caps close the group (issue #509 §4.2, AC 20): the size cap under the security claim like
            // the other import size caps, the entry cap a count cap whose ceiling is its shipped default.
            new("newsOpmlMaxImportMegabytes", "sd_storage", "Maximum OPML import file size",
                "Largest OPML file the Feeds page accepts for import. Above ~64 MB, also raise the reverse proxy's body-size limit.",
                SettingClaim.Security, SettingControl.Size,
                Min: SystemSettingsBounds.NewsOpmlMaxImportMegabytesMin, Max: SystemSettingsBounds.NewsOpmlMaxImportMegabytesMax,
                Field: nameof(SystemSettingsUpdate.NewsOpmlMaxImportMegabytes),
                Load: (p, dto) => p.SetIntLoaded("newsOpmlMaxImportMegabytes", dto.NewsOpmlMaxImportMegabytes),
                Write: (p, req) => req.NewsOpmlMaxImportMegabytes = p.IntRequest("newsOpmlMaxImportMegabytes")),
            new("newsOpmlMaxImportEntries", "file_upload", "Maximum feeds per OPML import",
                "Most distinct feeds one OPML file may list. Feeds beyond the feed limit are reported, not added.",
                SettingClaim.Count, SettingControl.Number,
                Min: SystemSettingsBounds.NewsOpmlMaxImportEntriesMin, Max: SystemSettingsBounds.NewsOpmlMaxImportEntriesMax,
                Field: nameof(SystemSettingsUpdate.NewsOpmlMaxImportEntries),
                Load: (p, dto) => p.SetIntLoaded("newsOpmlMaxImportEntries", dto.NewsOpmlMaxImportEntries),
                Write: (p, req) => req.NewsOpmlMaxImportEntries = p.IntRequest("newsOpmlMaxImportEntries")),
        ]),
        // Podcasts (issue #556 §8.2, #559 §3.6): their own group after News. All four are count caps.
        new("Podcasts", Icons.Material.Filled.Podcasts,
        [
            new("podcastAudioStoreMaxGiB", "sd_storage", "Audio storage limit",
                "Total space podcast audio may take on the file volume, including audio removed but not yet deleted. "
                + "Once it is full, downloads wait; nothing is deleted.",
                SettingClaim.Count, SettingControl.Number,
                Min: SystemSettingsBounds.PodcastAudioStoreMaxGiBMin, Max: SystemSettingsBounds.PodcastAudioStoreMaxGiBMax,
                Field: nameof(SystemSettingsUpdate.PodcastAudioStoreMaxGiB),
                Load: (p, dto) => p.SetIntLoaded("podcastAudioStoreMaxGiB", dto.PodcastAudioStoreMaxGiB),
                Write: (p, req) => req.PodcastAudioStoreMaxGiB = p.IntRequest("podcastAudioStoreMaxGiB"),
                Unit: "GiB"),
            new("podcastAudioMaxEpisodeMb", "audio_file", "Largest episode",
                "Largest single episode downloaded to the server. A larger one fails and is not stored. Up to "
                + MaxToken + " MB, the most the server accepts.",
                SettingClaim.Count, SettingControl.Number,
                Min: SystemSettingsBounds.PodcastAudioMaxEpisodeMbMin, Max: SystemSettingsBounds.PodcastAudioMaxEpisodeMbMax,
                Field: nameof(SystemSettingsUpdate.PodcastAudioMaxEpisodeMb),
                Load: (p, dto) => p.SetIntLoaded("podcastAudioMaxEpisodeMb", dto.PodcastAudioMaxEpisodeMb),
                Write: (p, req) => req.PodcastAudioMaxEpisodeMb = p.IntRequest("podcastAudioMaxEpisodeMb"),
                MaxFrom: dto => Math.Min(SystemSettingsBounds.PodcastAudioMaxEpisodeMbMax, dto.PodcastAudioMaxEpisodeMbCeiling),
                Unit: "MB"),
            new("podcastAutoDownloadsPerFeedPerDay", "event_repeat", "Automatic downloads per podcast per day",
                "Upper limit on the new episodes one podcast may download automatically in a day (UTC).",
                SettingClaim.Count, SettingControl.Number,
                Min: SystemSettingsBounds.PodcastAutoDownloadsPerFeedPerDayMin, Max: SystemSettingsBounds.PodcastAutoDownloadsPerFeedPerDayMax,
                Field: nameof(SystemSettingsUpdate.PodcastAutoDownloadsPerFeedPerDay),
                Load: (p, dto) => p.SetIntLoaded("podcastAutoDownloadsPerFeedPerDay", dto.PodcastAutoDownloadsPerFeedPerDay),
                Write: (p, req) => req.PodcastAutoDownloadsPerFeedPerDay = p.IntRequest("podcastAutoDownloadsPerFeedPerDay")),
            new("podcastAutoDownloadMaxUnfetchedPerFeed", "library_music", "Unsaved automatic downloads per podcast",
                "Automatic downloads pause for a podcast while it holds this many automatically downloaded episodes "
                + "that no device has saved yet.",
                SettingClaim.Count, SettingControl.Number,
                Min: SystemSettingsBounds.PodcastAutoDownloadMaxUnfetchedPerFeedMin, Max: SystemSettingsBounds.PodcastAutoDownloadMaxUnfetchedPerFeedMax,
                Field: nameof(SystemSettingsUpdate.PodcastAutoDownloadMaxUnfetchedPerFeed),
                Load: (p, dto) => p.SetIntLoaded("podcastAutoDownloadMaxUnfetchedPerFeed", dto.PodcastAutoDownloadMaxUnfetchedPerFeed),
                Write: (p, req) => req.PodcastAutoDownloadMaxUnfetchedPerFeed = p.IntRequest("podcastAutoDownloadMaxUnfetchedPerFeed")),
        ]),
        // Its own group, as the design system lays it out (system-settings-data.js): a property is not a
        // kind of contract, and an administrator looking for the property cap looks under Properties.
        new("Properties", Icons.Material.Filled.HomeWork,
        [
            new("propertyMaxSmartTagsPerProperty", "sell", "Smart tags per property",
                $"How many smart tags one property may carry. Capped at {SystemSettingsBounds.PropertyMaxSmartTagsPerPropertyMax}, the most tags one transactions "
                + "query can filter on. The Properties page reads this value, so the limit it shows always "
                + "matches what the server enforces.",
                SettingClaim.Count, SettingControl.Number,
                Min: SystemSettingsBounds.PropertyMaxSmartTagsPerPropertyMin,
                Max: SystemSettingsBounds.PropertyMaxSmartTagsPerPropertyMax,
                Field: nameof(SystemSettingsUpdate.PropertyMaxSmartTagsPerProperty),
                Load: (p, dto) => p.SetIntLoaded(
                    "propertyMaxSmartTagsPerProperty", dto.PropertyMaxSmartTagsPerProperty),
                Write: (p, req) => req.PropertyMaxSmartTagsPerProperty =
                    p.IntRequest("propertyMaxSmartTagsPerProperty")),
        ]),
    ];
}
