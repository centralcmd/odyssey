using MudBlazor;
using Odyssey.Dtos.Application;
using Odyssey.Dtos;
using Odyssey.Dtos.Journal;
using Odyssey.Dtos.Weather;

namespace Odyssey.Client.Pages.Admin;

public partial class SettingsPage
{
    /// <summary>The catalogue's cards for weather, contracts, photos, storage and journal limits, in display order.</summary>
    private static SettingSection[] ModuleSections() =>
    [
        // ── Weather (issue #348). Nothing is fetched until the contact is set: MET Norway's terms ask
        // every client for one, and it travels in the User-Agent of every request. The Frost client id
        // joins this card from SecretCatalogue.
        new("Weather", Icons.Material.Filled.WbSunny,
        [
            new("weatherUserAgentContact", "contact_mail", "Contact for MET Norway",
                "How MET Norway can reach whoever runs this instance — an email address or an https:// URL. It "
                + "is sent in the User-Agent of every weather request, as MET's terms require. Empty means no "
                + "weather is fetched at all. Use a role address (weather@…, ops@…) rather than a person's: "
                + "it leaves the deployment with every request.",
                SettingClaim.Count, SettingControl.Text, Max: WeatherRules.ContactMaxLength,
                Field: nameof(SystemSettingsUpdate.WeatherUserAgentContact),
                Load: (p, dto) => p.SetTextLoaded("weatherUserAgentContact", dto.WeatherUserAgentContact),
                Write: (p, req) => req.WeatherUserAgentContact = p.TextRequest("weatherUserAgentContact"),
                InputMode: "email",
                Placeholder: "weather@example.net",
                AllowEmpty: true,
                Rule: WeatherRules.ValidateContact),
            new("weatherRefreshIntervalMinutes", "update", "Forecast refresh interval",
                "How often a weather point set to refresh on a schedule asks MET Norway for a newer forecast. MET's own "
                + "Expires header can stretch it; nothing shortens it.",
                SettingClaim.Count, SettingControl.Number,
                Min: SystemSettingsBounds.WeatherRefreshIntervalMinutesMin, Max: SystemSettingsBounds.WeatherRefreshIntervalMinutesMax,
                Field: nameof(SystemSettingsUpdate.WeatherRefreshIntervalMinutes),
                Load: (p, dto) => p.SetIntLoaded("weatherRefreshIntervalMinutes", dto.WeatherRefreshIntervalMinutes),
                Write: (p, req) => req.WeatherRefreshIntervalMinutes = p.IntRequest("weatherRefreshIntervalMinutes"),
                Unit: "min"),
            new("weatherMaxTrackedPoints", "format_list_numbered", "Points on a schedule",
                "How many weather points may refresh their forecast in the background. Others are fetched only "
                + "when someone looks. Lowering it pauses the most recently enabled ones first. The same number "
                + "limits how many points may keep hourly history.",
                SettingClaim.Count, SettingControl.Number,
                Min: SystemSettingsBounds.WeatherMaxTrackedPointsMin, Max: SystemSettingsBounds.WeatherMaxTrackedPointsMax,
                Field: nameof(SystemSettingsUpdate.WeatherMaxTrackedPoints),
                Load: (p, dto) => p.SetIntLoaded("weatherMaxTrackedPoints", dto.WeatherMaxTrackedPoints),
                Write: (p, req) => req.WeatherMaxTrackedPoints = p.IntRequest("weatherMaxTrackedPoints")),
            new("weatherDefaultPointId", "home", "Household default weather point",
                "The weather everyone sees until they pick their own on the dashboard. Only weather points with "
                + "their forecast on can be chosen.",
                SettingClaim.Count, SettingControl.Text,
                Field: nameof(SystemSettingsUpdate.WeatherDefaultPointId),
                Load: (p, dto) => p.SetTextLoaded("weatherDefaultPointId", dto.WeatherDefaultPointId),
                Write: (p, req) => req.WeatherDefaultPointId = p.TextRequest("weatherDefaultPointId"),
                AllowEmpty: true,
                Rule: WeatherRules.ValidateDefaultPointId,
                OptionsFrom: p => p.WeatherDefaultOptions()),
            // Issue #665: replaces the manual place → point link. The bounds are the server's declaration.
            new("weatherNearestMaxDistanceKm", "near_me", "Nearest point within",
                "A place uses the nearest weather point within this distance. A place with no point that close shows "
                + "no weather. Events and journal entries at a place without map coordinates use each person’s default point.",
                SettingClaim.Count, SettingControl.Number,
                Min: SystemSettingsBounds.WeatherNearestMaxDistanceKmMin, Max: SystemSettingsBounds.WeatherNearestMaxDistanceKmMax,
                Field: nameof(SystemSettingsUpdate.WeatherNearestMaxDistanceKm),
                Load: (p, dto) => p.SetIntLoaded("weatherNearestMaxDistanceKm", dto.WeatherNearestMaxDistanceKm),
                Write: (p, req) => req.WeatherNearestMaxDistanceKm = p.IntRequest("weatherNearestMaxDistanceKm"),
                Unit: "km"),
            // Weather point feeds (issue #696). The bounds are the server's declaration.
            new("weatherAlertsRefreshIntervalMinutes", "warning", "Warnings refresh interval",
                "How often a weather point with warnings on asks MET Norway for its current warnings. MET's own "
                + "Expires header can stretch it; nothing shortens it.",
                SettingClaim.Count, SettingControl.Number,
                Min: SystemSettingsBounds.WeatherAlertsRefreshIntervalMinutesMin, Max: SystemSettingsBounds.WeatherAlertsRefreshIntervalMinutesMax,
                Field: nameof(SystemSettingsUpdate.WeatherAlertsRefreshIntervalMinutes),
                Load: (p, dto) => p.SetIntLoaded("weatherAlertsRefreshIntervalMinutes", dto.WeatherAlertsRefreshIntervalMinutes),
                Write: (p, req) => req.WeatherAlertsRefreshIntervalMinutes = p.IntRequest("weatherAlertsRefreshIntervalMinutes"),
                Unit: "min"),
            new("weatherAirQualityRefreshIntervalMinutes", "air", "Air-quality refresh interval",
                "How often a weather point with air quality on asks MET Norway for a newer air-quality forecast.",
                SettingClaim.Count, SettingControl.Number,
                Min: SystemSettingsBounds.WeatherAirQualityRefreshIntervalMinutesMin, Max: SystemSettingsBounds.WeatherAirQualityRefreshIntervalMinutesMax,
                Field: nameof(SystemSettingsUpdate.WeatherAirQualityRefreshIntervalMinutes),
                Load: (p, dto) => p.SetIntLoaded("weatherAirQualityRefreshIntervalMinutes", dto.WeatherAirQualityRefreshIntervalMinutes),
                Write: (p, req) => req.WeatherAirQualityRefreshIntervalMinutes = p.IntRequest("weatherAirQualityRefreshIntervalMinutes"),
                Unit: "min"),
            new("weatherFeedBackfillDailyLimit", "history", "Daily history requests per feed",
                "How many past days or months of warnings, sun and moon one weather point may fetch from MET Norway "
                + "per feed each day. 0 pauses fetching history.",
                SettingClaim.Count, SettingControl.Number,
                Min: SystemSettingsBounds.WeatherFeedBackfillDailyLimitMin, Max: SystemSettingsBounds.WeatherFeedBackfillDailyLimitMax,
                Field: nameof(SystemSettingsUpdate.WeatherFeedBackfillDailyLimit),
                Load: (p, dto) => p.SetIntLoaded("weatherFeedBackfillDailyLimit", dto.WeatherFeedBackfillDailyLimit),
                Write: (p, req) => req.WeatherFeedBackfillDailyLimit = p.IntRequest("weatherFeedBackfillDailyLimit")),
            new("weatherHourlyDailyRequestLimit", "schedule", "Daily hourly-history requests",
                "How many hourly requests one weather point with Hourly history on may send to MET Norway's Frost "
                + "service each day: station lookups, the re-check of the last week and filling older hours.",
                SettingClaim.Count, SettingControl.Number,
                Min: SystemSettingsBounds.WeatherHourlyDailyRequestLimitMin, Max: SystemSettingsBounds.WeatherHourlyDailyRequestLimitMax,
                Field: nameof(SystemSettingsUpdate.WeatherHourlyDailyRequestLimit),
                Load: (p, dto) => p.SetIntLoaded("weatherHourlyDailyRequestLimit", dto.WeatherHourlyDailyRequestLimit),
                Write: (p, req) => req.WeatherHourlyDailyRequestLimit = p.IntRequest("weatherHourlyDailyRequestLimit")),
            new("weatherAlertsLanguage", "translate", "Warning language",
                "The language MET Norway's warning text is fetched in: en (English) or no (Norwegian). Warnings "
                + "already stored keep their language.",
                SettingClaim.Count, SettingControl.Text, Max: WeatherAlertRules.LanguageMaxLength,
                Field: nameof(SystemSettingsUpdate.WeatherAlertsLanguage),
                Load: (p, dto) => p.SetTextLoaded("weatherAlertsLanguage", dto.WeatherAlertsLanguage),
                Write: (p, req) => req.WeatherAlertsLanguage = p.TextRequest("weatherAlertsLanguage"),
                Rule: WeatherRules.ValidateAlertsLanguage),
        ]),
        // ── Per-request caps (issue #421 Wave 3) ──────────────────────────────────────────────────
        // These were invisible before: the Contracts and PhotoLibrary config sections had no
        // appsettings entry at all, and the two journal caps were `private const` in their services.
        new("Contracts", Icons.Material.Filled.Description,
        [
            new("contractMaxPartiesPerContract", "groups", "Max parties per contract",
                "Upper limit on the counterparties one contract may name.",
                SettingClaim.Count, SettingControl.Number, Min: SystemSettingsBounds.ContractMaxPartiesPerContractMin, Max: SystemSettingsBounds.ContractMaxPartiesPerContractMax,
                Field: nameof(SystemSettingsUpdate.ContractMaxPartiesPerContract),
                Load: (p, dto) => p.SetIntLoaded("contractMaxPartiesPerContract", dto.ContractMaxPartiesPerContract),
                Write: (p, req) => req.ContractMaxPartiesPerContract = p.IntRequest("contractMaxPartiesPerContract")),
            new("contractMaxFilesPerContract", "attach_file", "Max files per contract",
                "Upper limit on the documents attached to a single contract.",
                SettingClaim.Count, SettingControl.Number, Min: SystemSettingsBounds.ContractMaxFilesPerContractMin, Max: SystemSettingsBounds.ContractMaxFilesPerContractMax,
                Field: nameof(SystemSettingsUpdate.ContractMaxFilesPerContract),
                Load: (p, dto) => p.SetIntLoaded("contractMaxFilesPerContract", dto.ContractMaxFilesPerContract),
                Write: (p, req) => req.ContractMaxFilesPerContract = p.IntRequest("contractMaxFilesPerContract")),
            new("contractMaxTermsPerContract", "gavel", "Max terms per contract",
                "Upper limit on term (rate/fee) entries recorded against one contract. Higher than the "
                + "parties and files caps because a term series grows by supersession over the life of "
                + "the agreement — each price change is a new entry, not an edit.",
                SettingClaim.Count, SettingControl.Number, Min: SystemSettingsBounds.ContractMaxTermsPerContractMin, Max: SystemSettingsBounds.ContractMaxTermsPerContractMax,
                Field: nameof(SystemSettingsUpdate.ContractMaxTermsPerContract),
                Load: (p, dto) => p.SetIntLoaded("contractMaxTermsPerContract", dto.ContractMaxTermsPerContract),
                Write: (p, req) => req.ContractMaxTermsPerContract = p.IntRequest("contractMaxTermsPerContract")),
            new("contractMaxSmartTagsPerContract", "sell", "Max smart tags per contract",
                "Upper limit on the saved tag filters one contract may carry. Its ceiling is the number "
                + "of tag ids the transactions list accepts in one query, because that is what the "
                + "filter is resolved through.",
                SettingClaim.Count, SettingControl.Number,
                Min: SystemSettingsBounds.ContractMaxSmartTagsPerContractMin,
                Max: SystemSettingsBounds.ContractMaxSmartTagsPerContractMax,
                Field: nameof(SystemSettingsUpdate.ContractMaxSmartTagsPerContract),
                Load: (p, dto) => p.SetIntLoaded(
                    "contractMaxSmartTagsPerContract", dto.ContractMaxSmartTagsPerContract),
                Write: (p, req) => req.ContractMaxSmartTagsPerContract =
                    p.IntRequest("contractMaxSmartTagsPerContract")),
            new("contractMaxSummaryContracts", "format_list_numbered", "Max contracts in summary",
                "Upper limit on the contracts the summary roll-up aggregates over.",
                SettingClaim.Count, SettingControl.Number, Min: SystemSettingsBounds.ContractMaxSummaryContractsMin, Max: SystemSettingsBounds.ContractMaxSummaryContractsMax,
                Field: nameof(SystemSettingsUpdate.ContractMaxSummaryContracts),
                Load: (p, dto) => p.SetIntLoaded("contractMaxSummaryContracts", dto.ContractMaxSummaryContracts),
                Write: (p, req) => req.ContractMaxSummaryContracts = p.IntRequest("contractMaxSummaryContracts")),
            // The two windows sit in the Contracts group rather than in a group of their own: an
            // administrator looking for "how far ahead do contracts warn me" looks under Contracts.
            new("contractEndingWindowDays", "hourglass_bottom", "“Ending soon” window",
                "How many days ahead an active contract's end date is flagged as ending soon. The same "
                + "window defines the two groups either side of it — a term about to start, and one "
                + "that ran out and has not been archived — so widening it widens all three.",
                SettingClaim.Count, SettingControl.Number,
                Min: SystemSettingsBounds.ContractEndingWindowDaysMin,
                Max: SystemSettingsBounds.ContractEndingWindowDaysMax,
                Field: nameof(SystemSettingsUpdate.ContractEndingWindowDays),
                Load: (p, dto) => p.SetIntLoaded("contractEndingWindowDays", dto.ContractEndingWindowDays),
                Write: (p, req) => req.ContractEndingWindowDays = p.IntRequest("contractEndingWindowDays"),
                Unit: "days"),
            new("contractChargeWindowDays", "event_repeat", "“Upcoming transactions” window",
                "How many days ahead a contract's next recurring charge or receipt is surfaced. Each is "
                + "derived from the fee terms in force — nothing is scheduled or stored.",
                SettingClaim.Count, SettingControl.Number,
                Min: SystemSettingsBounds.ContractChargeWindowDaysMin,
                Max: SystemSettingsBounds.ContractChargeWindowDaysMax,
                Field: nameof(SystemSettingsUpdate.ContractChargeWindowDays),
                Load: (p, dto) => p.SetIntLoaded("contractChargeWindowDays", dto.ContractChargeWindowDays),
                Write: (p, req) => req.ContractChargeWindowDays = p.IntRequest("contractChargeWindowDays"),
                Unit: "days"),
            new("contractMaxSummaryCharges", "receipt_long", "Max upcoming transactions shown per direction",
                "Upper limit on the next-movement rows listed in the page-header panel. It applies to "
                + "outgoing charges and incoming receipts separately, so the panel can list up to twice "
                + "this number in total.",
                SettingClaim.Count, SettingControl.Number,
                Min: SystemSettingsBounds.ContractMaxSummaryChargesMin,
                Max: SystemSettingsBounds.ContractMaxSummaryChargesMax,
                Field: nameof(SystemSettingsUpdate.ContractMaxSummaryCharges),
                Load: (p, dto) => p.SetIntLoaded("contractMaxSummaryCharges", dto.ContractMaxSummaryCharges),
                Write: (p, req) => req.ContractMaxSummaryCharges = p.IntRequest("contractMaxSummaryCharges")),
        ]),
        // The two photo caps are TIGHTEN-ONLY, and this is the first use of MaxFrom: their ceiling is
        // a compile-time constant that also drives [MaxLength] on the photo request DTOs, so model
        // validation would reject an over-cap request before the setting was ever consulted. The
        // control bounds itself from the server-supplied ceiling rather than offering 100,000 and
        // letting the save fail.
        new("Photos", Icons.Material.Filled.PhotoLibrary,
        [
            new("photoMaxLinksPerKind", "sell", "Max links per photo",
                $"Upper limit on the tags, people or albums one photo may link to. Cannot be raised above "
                + $"{PhotoLimits.MaxLinksPerKind:N0} — the request format rejects a longer list before this "
                + "setting is consulted.",
                SettingClaim.Count, SettingControl.Number, Min: SystemSettingsBounds.PhotoMaxLinksPerKindMin, Max: 50,
                Field: nameof(SystemSettingsUpdate.PhotoMaxLinksPerKind),
                Load: (p, dto) => p.SetIntLoaded("photoMaxLinksPerKind", dto.PhotoMaxLinksPerKind),
                Write: (p, req) => req.PhotoMaxLinksPerKind = p.IntRequest("photoMaxLinksPerKind"),
                MaxFrom: dto => dto.PhotoMaxLinksPerKindCeiling, LowerOnly: true),
            // ── issue #434 keys 4-5. The read size takes the SECURITY claim: all nine existing
            // megabyte rows do, every one of them is also a resource bound, and on the ordinary claim
            // this would be the only unaudited megabyte cap in a ten-row set — governing a per-upload
            // byte-array multiplier reachable by every uploader.
            new("photoMetadataReadMegabytes", "sd_storage", "Metadata read size",
                "How much of an accepted image is read to pull EXIF. Beyond this, extraction is skipped and "
                + "the photo is still stored.",
                SettingClaim.Security, SettingControl.Size, Min: SystemSettingsBounds.PhotoMetadataReadMegabytesMin, Max: 16,
                Field: nameof(SystemSettingsUpdate.PhotoMetadataReadMegabytes),
                Load: (p, dto) => p.SetIntLoaded("photoMetadataReadMegabytes", dto.PhotoMetadataReadMegabytes),
                Write: (p, req) => req.PhotoMetadataReadMegabytes = p.IntRequest("photoMetadataReadMegabytes"),
                MaxFrom: dto => dto.PhotoMetadataReadMegabytesCeiling),
            new("photoMetadataExtractionTimeoutSeconds", "schedule", "Metadata extraction timeout",
                "How long EXIF extraction may run per photo. On timeout the photo is stored without metadata.",
                SettingClaim.Count, SettingControl.Number, Min: SystemSettingsBounds.PhotoMetadataExtractionTimeoutSecondsMin, Max: SystemSettingsBounds.PhotoMetadataExtractionTimeoutSecondsMax,
                Field: nameof(SystemSettingsUpdate.PhotoMetadataExtractionTimeoutSeconds),
                Load: (p, dto) => p.SetIntLoaded(
                    "photoMetadataExtractionTimeoutSeconds", dto.PhotoMetadataExtractionTimeoutSeconds),
                Write: (p, req) => req.PhotoMetadataExtractionTimeoutSeconds =
                    p.IntRequest("photoMetadataExtractionTimeoutSeconds"),
                Unit: "sec"),
            new("photoMaxAlbumMembers", "collections", "Max photos per album",
                $"Upper limit on the photos one album may hold. Cannot be raised above "
                + $"{PhotoLimits.MaxAlbumMembers:N0} — the request format rejects a longer list before this "
                + "setting is consulted.",
                SettingClaim.Count, SettingControl.Number, Min: SystemSettingsBounds.PhotoMaxAlbumMembersMin, Max: 1000,
                Field: nameof(SystemSettingsUpdate.PhotoMaxAlbumMembers),
                Load: (p, dto) => p.SetIntLoaded("photoMaxAlbumMembers", dto.PhotoMaxAlbumMembers),
                Write: (p, req) => req.PhotoMaxAlbumMembers = p.IntRequest("photoMaxAlbumMembers"),
                MaxFrom: dto => dto.PhotoMaxAlbumMembersCeiling, LowerOnly: true),
        ]),
        // The upload cap is ceiling-bounded like the two photo caps, but its ceiling is startup
        // configuration rather than a compile-time constant: raising it past the transport limit would
        // be refused by Kestrel before the setting was ever read.
        new("Storage", Icons.Material.Filled.Storage,
        [
            new("fileStorageMaxUploadMegabytes", "sd_storage", "Maximum upload file size",
                "Largest single file accepted by any upload surface, and by a task import storing an attached "
                + "file. Cannot be raised above the request-size "
                + "ceiling the server starts with.",
                SettingClaim.Security, SettingControl.Size,
                Min: SystemSettingsBounds.FileStorageMaxUploadMegabytesMin, Max: SystemSettingsBounds.FileStorageMaxUploadMegabytesMax,
                Field: nameof(SystemSettingsUpdate.FileStorageMaxUploadMegabytes),
                Load: (p, dto) => p.SetIntLoaded("fileStorageMaxUploadMegabytes", dto.FileStorageMaxUploadMegabytes),
                Write: (p, req) => req.FileStorageMaxUploadMegabytes = p.IntRequest("fileStorageMaxUploadMegabytes"),
                MaxFrom: dto => dto.UploadMegabytesCeiling, LowerOnly: true),
            // The deletion grace (issue #346 §4.3): the retention period for deleted personal data on the file
            // volumes, so it takes the security claim and every change is audited. The server's two advisories
            // (below 24 h, above 72 h) render in the row's Advisory slot.
            new("fileStorageDeletionGraceHours", "delete_sweep", "Deletion grace period",
                "How long a deleted file stays on disk before it is erased, so a backup taken just before the delete still matches the disk. Files holding personal data, such as photo thumbnails, are erased at once and ignore this.",
                SettingClaim.Security, SettingControl.Number,
                Min: SystemSettingsBounds.FileStorageDeletionGraceHoursMin, Max: SystemSettingsBounds.FileStorageDeletionGraceHoursMax,
                Field: nameof(SystemSettingsUpdate.FileStorageDeletionGraceHours),
                Load: (p, dto) => p.SetIntLoaded("fileStorageDeletionGraceHours", dto.FileStorageDeletionGraceHours),
                Write: (p, req) => req.FileStorageDeletionGraceHours = p.IntRequest("fileStorageDeletionGraceHours"),
                Unit: "hours"),
        ], Panel: StorageHealthPanelKey),
        new("Journal limits", Icons.Material.Filled.MenuBook,
        [
            new("journalEntryMaxLinksPerKind", "link", "Max links per journal entry",
                "Upper limit on the records one journal entry may link to, per kind.",
                SettingClaim.Count, SettingControl.Number, Min: SystemSettingsBounds.JournalEntryMaxLinksPerKindMin, Max: SystemSettingsBounds.JournalEntryMaxLinksPerKindMax,
                Field: nameof(SystemSettingsUpdate.JournalEntryMaxLinksPerKind),
                Load: (p, dto) => p.SetIntLoaded("journalEntryMaxLinksPerKind", dto.JournalEntryMaxLinksPerKind),
                Write: (p, req) => req.JournalEntryMaxLinksPerKind = p.IntRequest("journalEntryMaxLinksPerKind")),
            new("journalTaskMaxLinksPerKind", "link", "Max links per task",
                "Upper limit on the records one task may link to, per kind.",
                SettingClaim.Count, SettingControl.Number, Min: SystemSettingsBounds.JournalTaskMaxLinksPerKindMin, Max: SystemSettingsBounds.JournalTaskMaxLinksPerKindMax,
                Field: nameof(SystemSettingsUpdate.JournalTaskMaxLinksPerKind),
                Load: (p, dto) => p.SetIntLoaded("journalTaskMaxLinksPerKind", dto.JournalTaskMaxLinksPerKind),
                Write: (p, req) => req.JournalTaskMaxLinksPerKind = p.IntRequest("journalTaskMaxLinksPerKind")),
            new("calendarEventMaxLinksPerKind", "attach_file", "Max attachments per event",
                "Upper limit on the files, and separately the photos, one calendar event or recurring series may carry.",
                SettingClaim.Count, SettingControl.Number,
                Min: SystemSettingsBounds.CalendarEventMaxLinksPerKindMin,
                Max: SystemSettingsBounds.CalendarEventMaxLinksPerKindMax,
                Field: nameof(SystemSettingsUpdate.CalendarEventMaxLinksPerKind),
                Load: (p, dto) => p.SetIntLoaded("calendarEventMaxLinksPerKind", dto.CalendarEventMaxLinksPerKind),
                Write: (p, req) => req.CalendarEventMaxLinksPerKind = p.IntRequest("calendarEventMaxLinksPerKind")),
        ]),
    ];
}
