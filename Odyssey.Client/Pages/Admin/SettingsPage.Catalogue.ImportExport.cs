using MudBlazor;
using Odyssey.Dtos.Application;
using Odyssey.Dtos;
using Odyssey.Dtos.Weather;

namespace Odyssey.Client.Pages.Admin;

public partial class SettingsPage
{
    /// <summary>The catalogue's import and export cards and the calendar limits, in display order.</summary>
    private static SettingSection[] ImportExportSections() =>
    [
        new("Contacts import & export", Icons.Material.Filled.Contacts,
        [
            new("contactVCardMaxExportRows", "file_download", "Maximum contacts per export",
                "Upper limit on the rows a vCard (.vcf) export may produce. \"No limit\" keeps exports unbounded.",
                SettingClaim.Count, SettingControl.Capacity, Min: 1, Max: 1_000_000,
                Field: nameof(SystemSettingsUpdate.ContactVCardMaxExportRows),
                Load: (p, dto) => p.SetCapacityLoaded("contactVCardMaxExportRows", dto.ContactVCardMaxExportRows), Write: (p, req) => req.ContactVCardMaxExportRows = p.CapacityRequest("contactVCardMaxExportRows")),
            new("contactVCardMaxImportEntries", "file_upload", "Maximum contacts per import",
                "Upper limit on the entries accepted from an imported vCard file.",
                SettingClaim.Count, SettingControl.Capacity, Min: 1, Max: 1_000_000,
                Field: nameof(SystemSettingsUpdate.ContactVCardMaxImportEntries),
                Load: (p, dto) => p.SetCapacityLoaded("contactVCardMaxImportEntries", dto.ContactVCardMaxImportEntries), Write: (p, req) => req.ContactVCardMaxImportEntries = p.CapacityRequest("contactVCardMaxImportEntries")),
            // ── issue #434 key 12. TIGHTEN-ONLY: each repeatable property costs a sibling query AND its
            // own save, multiplied by an import entry cap that ships unlimited, so any number above the
            // shipped 200 would be a guess about a product of three unbounded terms. The static Max
            // names the same shared constant the server's [Range] maximum does.
            new("contactVCardMaxRepeatablePropertiesPerEntry", "list_alt", "Repeatable properties per contact",
                "How many emails, phones or addresses one imported contact may carry. Each one is saved "
                + "individually, and that cost multiplies by the import cap above — which ships unbounded.",
                SettingClaim.Count, SettingControl.Number,
                Min: SystemSettingsBounds.ContactVCardMaxRepeatablePropertiesPerEntryMin, Max: SystemSettingsDefaults.ContactVCardMaxRepeatablePropertiesPerEntry,
                Field: nameof(SystemSettingsUpdate.ContactVCardMaxRepeatablePropertiesPerEntry),
                Load: (p, dto) => p.SetIntLoaded(
                    "contactVCardMaxRepeatablePropertiesPerEntry",
                    dto.ContactVCardMaxRepeatablePropertiesPerEntry),
                Write: (p, req) => req.ContactVCardMaxRepeatablePropertiesPerEntry =
                    p.IntRequest("contactVCardMaxRepeatablePropertiesPerEntry"),
                MaxFrom: dto => dto.ContactVCardMaxRepeatablePropertiesPerEntryCeiling, LowerOnly: true),
            new("contactVCardMaxExportMegabytes", "sd_storage", "Maximum export file size",
                "Largest vCard (.vcf) file an export may produce. A too-large export is truncated rather "
                + "than exceeding this, so the download fails cleanly instead of silently.",
                SettingClaim.Security, SettingControl.Size, Min: SystemSettingsBounds.ContactVCardMaxExportMegabytesMin, Max: SystemSettingsBounds.ContactVCardMaxExportMegabytesMax,
                Field: nameof(SystemSettingsUpdate.ContactVCardMaxExportMegabytes),
                Load: (p, dto) => p.SetIntLoaded("contactVCardMaxExportMegabytes", dto.ContactVCardMaxExportMegabytes), Write: (p, req) => req.ContactVCardMaxExportMegabytes = p.IntRequest("contactVCardMaxExportMegabytes")),
            new("contactVCardMaxImportMegabytes", "sd_storage", "Maximum import file size",
                "Largest vCard (.vcf) upload accepted. Above ~64 MB, also raise the reverse proxy's body-size limit.",
                SettingClaim.Security, SettingControl.Size, Min: SystemSettingsBounds.ContactVCardMaxImportMegabytesMin, Max: SystemSettingsBounds.ContactVCardMaxImportMegabytesMax,
                Field: nameof(SystemSettingsUpdate.ContactVCardMaxImportMegabytes),
                Load: (p, dto) => p.SetIntLoaded("contactVCardMaxImportMegabytes", dto.ContactVCardMaxImportMegabytes), Write: (p, req) => req.ContactVCardMaxImportMegabytes = p.IntRequest("contactVCardMaxImportMegabytes")),
        ],
        RoundTrip: new RoundTripPair("contactVCardMaxExportRows", "contactVCardMaxImportEntries")),
        new("Calendars import & export", Icons.Material.Filled.CalendarMonth,
        [
            new("calendarIcsMaxExportEvents", "file_download", "Maximum events per export",
                "Upper limit on the VEVENTs an iCalendar (.ics) export may produce.",
                SettingClaim.Count, SettingControl.Capacity, Min: 1, Max: 1_000_000,
                Field: nameof(SystemSettingsUpdate.CalendarIcsMaxExportEvents),
                Load: (p, dto) => p.SetCapacityLoaded("calendarIcsMaxExportEvents", dto.CalendarIcsMaxExportEvents), Write: (p, req) => req.CalendarIcsMaxExportEvents = p.CapacityRequest("calendarIcsMaxExportEvents")),
            new("calendarIcsMaxImportEvents", "file_upload", "Maximum events per import",
                "Upper limit on the VEVENTs accepted from an imported .ics file.",
                SettingClaim.Count, SettingControl.Capacity, Min: 1, Max: 1_000_000,
                Field: nameof(SystemSettingsUpdate.CalendarIcsMaxImportEvents),
                Load: (p, dto) => p.SetCapacityLoaded("calendarIcsMaxImportEvents", dto.CalendarIcsMaxImportEvents), Write: (p, req) => req.CalendarIcsMaxImportEvents = p.CapacityRequest("calendarIcsMaxImportEvents")),
            new("calendarIcsMaxExportMegabytes", "sd_storage", "Maximum export file size",
                "Largest iCalendar (.ics) file an export may produce, attached files included — they travel "
                + "inside it. An export over this is refused before the "
                + "download starts, or stopped mid-download — never truncated.",
                SettingClaim.Security, SettingControl.Size,
                Min: SystemSettingsBounds.CalendarIcsMaxExportMegabytesMin, Max: SystemSettingsBounds.CalendarIcsMaxExportMegabytesMax,
                Field: nameof(SystemSettingsUpdate.CalendarIcsMaxExportMegabytes),
                Load: (p, dto) => p.SetIntLoaded("calendarIcsMaxExportMegabytes", dto.CalendarIcsMaxExportMegabytes), Write: (p, req) => req.CalendarIcsMaxExportMegabytes = p.IntRequest("calendarIcsMaxExportMegabytes")),
            new("calendarIcsMaxImportMegabytes", "sd_storage", "Maximum import file size",
                "Largest iCalendar (.ics) upload accepted, attached files included. It cannot usefully exceed the "
                + "reverse proxy's body-size "
                + "limit; see the deployment guide.",
                SettingClaim.Security, SettingControl.Size,
                Min: SystemSettingsBounds.CalendarIcsMaxImportMegabytesMin, Max: SystemSettingsBounds.CalendarIcsMaxImportMegabytesMax,
                Field: nameof(SystemSettingsUpdate.CalendarIcsMaxImportMegabytes),
                Load: (p, dto) => p.SetIntLoaded("calendarIcsMaxImportMegabytes", dto.CalendarIcsMaxImportMegabytes), Write: (p, req) => req.CalendarIcsMaxImportMegabytes = p.IntRequest("calendarIcsMaxImportMegabytes")),
            // ── issue #434 keys 8-10. These three bound the ALL-CALENDARS export/import path, not a
            // single calendar's, which is why they belong here rather than in "Calendar limits". Their
            // ceilings are twice the shipped default, derived from the concurrency actually permitted on
            // this surface (two import permits globally, two exports per user, four exports globally),
            // so worst-case concurrent materialisation stays within the same order as today's.
            new("calendarIcsMaxAggregateExportRows", "file_download", "Maximum rows per whole-calendar export",
                "Upper limit on the rows one export of every calendar at once may fetch before it refuses. "
                + "Bounds the intermediate work, not the output size — the export cap above is that.",
                SettingClaim.Count, SettingControl.Number, Min: SystemSettingsBounds.CalendarIcsMaxAggregateExportRowsMin, Max: 40000,
                Field: nameof(SystemSettingsUpdate.CalendarIcsMaxAggregateExportRows),
                Load: (p, dto) => p.SetIntLoaded(
                    "calendarIcsMaxAggregateExportRows", dto.CalendarIcsMaxAggregateExportRows),
                Write: (p, req) => req.CalendarIcsMaxAggregateExportRows =
                    p.IntRequest("calendarIcsMaxAggregateExportRows"),
                MaxFrom: dto => dto.CalendarIcsMaxAggregateExportRowsCeiling),
            new("calendarIcsMaxAggregateOccurrences", "autorenew", "Max generated occurrences per import",
                "How many events one calendar (.ics) import may create or regenerate in total, including every occurrence "
                + "of a recurring series. All of them are held in memory while the import runs.",
                SettingClaim.Count, SettingControl.Number, Min: SystemSettingsBounds.CalendarIcsMaxAggregateOccurrencesMin, Max: 20000,
                Field: nameof(SystemSettingsUpdate.CalendarIcsMaxAggregateOccurrences),
                Load: (p, dto) => p.SetIntLoaded(
                    "calendarIcsMaxAggregateOccurrences", dto.CalendarIcsMaxAggregateOccurrences),
                Write: (p, req) => req.CalendarIcsMaxAggregateOccurrences =
                    p.IntRequest("calendarIcsMaxAggregateOccurrences"),
                MaxFrom: dto => dto.CalendarIcsMaxAggregateOccurrencesCeiling),
            new("calendarIcsMaxAggregateExportWindowDays", "event_available", "Whole-calendar export window",
                "How wide a date range one export of every calendar at once may cover.",
                SettingClaim.Count, SettingControl.Number, Min: SystemSettingsBounds.CalendarIcsMaxAggregateExportWindowDaysMin, Max: SystemSettingsBounds.CalendarIcsMaxAggregateExportWindowDaysMax,
                Field: nameof(SystemSettingsUpdate.CalendarIcsMaxAggregateExportWindowDays),
                Load: (p, dto) => p.SetIntLoaded(
                    "calendarIcsMaxAggregateExportWindowDays", dto.CalendarIcsMaxAggregateExportWindowDays),
                Write: (p, req) => req.CalendarIcsMaxAggregateExportWindowDays =
                    p.IntRequest("calendarIcsMaxAggregateExportWindowDays"),
                Unit: "days"),
        ],
        RoundTrip: new RoundTripPair("calendarIcsMaxExportEvents", "calendarIcsMaxImportEvents")),
        new("Tasks import & export", Icons.Material.Filled.Checklist,
        [
            new("taskIcsMaxExportTasks", "file_download", "Maximum tasks per export",
                "Upper limit on the VTODOs an iCalendar (.ics) export may produce.",
                SettingClaim.Count, SettingControl.Capacity, Min: 1, Max: 1_000_000,
                Field: nameof(SystemSettingsUpdate.TaskIcsMaxExportTasks),
                Load: (p, dto) => p.SetCapacityLoaded("taskIcsMaxExportTasks", dto.TaskIcsMaxExportTasks), Write: (p, req) => req.TaskIcsMaxExportTasks = p.CapacityRequest("taskIcsMaxExportTasks")),
            new("taskIcsMaxImportTasks", "file_upload", "Maximum tasks per import",
                "Upper limit on the VTODOs accepted from an imported .ics file.",
                SettingClaim.Count, SettingControl.Capacity, Min: 1, Max: 1_000_000,
                Field: nameof(SystemSettingsUpdate.TaskIcsMaxImportTasks),
                Load: (p, dto) => p.SetCapacityLoaded("taskIcsMaxImportTasks", dto.TaskIcsMaxImportTasks), Write: (p, req) => req.TaskIcsMaxImportTasks = p.CapacityRequest("taskIcsMaxImportTasks")),
            new("taskIcsMaxExportMegabytes", "sd_storage", "Maximum export file size",
                "Largest iCalendar (.ics) file an export may produce, attached files included — they travel inside "
                + "it. An export over this is refused before the download starts.",
                SettingClaim.Security, SettingControl.Size,
                Min: SystemSettingsBounds.TaskIcsMaxExportMegabytesMin, Max: SystemSettingsBounds.TaskIcsMaxExportMegabytesMax,
                Field: nameof(SystemSettingsUpdate.TaskIcsMaxExportMegabytes),
                Load: (p, dto) => p.SetIntLoaded("taskIcsMaxExportMegabytes", dto.TaskIcsMaxExportMegabytes), Write: (p, req) => req.TaskIcsMaxExportMegabytes = p.IntRequest("taskIcsMaxExportMegabytes")),
            new("taskIcsMaxImportMegabytes", "sd_storage", "Maximum import file size",
                "Largest iCalendar (.ics) upload accepted, attached files included. It cannot usefully exceed the "
                + "reverse proxy's body-size limit, which ships at 10 GB.",
                SettingClaim.Security, SettingControl.Size,
                Min: SystemSettingsBounds.TaskIcsMaxImportMegabytesMin, Max: SystemSettingsBounds.TaskIcsMaxImportMegabytesMax,
                Field: nameof(SystemSettingsUpdate.TaskIcsMaxImportMegabytes),
                Load: (p, dto) => p.SetIntLoaded("taskIcsMaxImportMegabytes", dto.TaskIcsMaxImportMegabytes), Write: (p, req) => req.TaskIcsMaxImportMegabytes = p.IntRequest("taskIcsMaxImportMegabytes")),
        ],
        RoundTrip: new RoundTripPair("taskIcsMaxExportTasks", "taskIcsMaxImportTasks")),
        new("Journal import & export", Icons.Material.Filled.ImportContacts,
        [
            new("journalIcsMaxExportRows", "file_download", "Maximum entries per export",
                "Upper limit on the VJOURNALs an iCalendar (.ics) export may produce.",
                SettingClaim.Count, SettingControl.Capacity, Min: 1, Max: 1_000_000,
                Field: nameof(SystemSettingsUpdate.JournalIcsMaxExportRows),
                Load: (p, dto) => p.SetCapacityLoaded("journalIcsMaxExportRows", dto.JournalIcsMaxExportRows), Write: (p, req) => req.JournalIcsMaxExportRows = p.CapacityRequest("journalIcsMaxExportRows")),
            new("journalIcsMaxImportEntries", "file_upload", "Maximum entries per import",
                "Upper limit on the VJOURNALs accepted from an imported .ics file.",
                SettingClaim.Count, SettingControl.Capacity, Min: 1, Max: 1_000_000,
                Field: nameof(SystemSettingsUpdate.JournalIcsMaxImportEntries),
                Load: (p, dto) => p.SetCapacityLoaded("journalIcsMaxImportEntries", dto.JournalIcsMaxImportEntries), Write: (p, req) => req.JournalIcsMaxImportEntries = p.CapacityRequest("journalIcsMaxImportEntries")),
            new("journalIcsMaxExportMegabytes", "sd_storage", "Maximum export file size",
                "Largest iCalendar (.ics) file an export may produce, attached files and photos included — they "
                + "travel inside it. An export over this is refused before the download starts.",
                SettingClaim.Security, SettingControl.Size,
                Min: SystemSettingsBounds.JournalIcsMaxExportMegabytesMin, Max: SystemSettingsBounds.JournalIcsMaxExportMegabytesMax,
                Field: nameof(SystemSettingsUpdate.JournalIcsMaxExportMegabytes),
                Load: (p, dto) => p.SetIntLoaded("journalIcsMaxExportMegabytes", dto.JournalIcsMaxExportMegabytes), Write: (p, req) => req.JournalIcsMaxExportMegabytes = p.IntRequest("journalIcsMaxExportMegabytes")),
            new("journalIcsMaxImportMegabytes", "sd_storage", "Maximum import file size",
                "Largest iCalendar (.ics) upload accepted, attached files and photos included. It cannot usefully "
                + "exceed the reverse proxy's body-size limit, which ships at 10 GB.",
                SettingClaim.Security, SettingControl.Size,
                Min: SystemSettingsBounds.JournalIcsMaxImportMegabytesMin, Max: SystemSettingsBounds.JournalIcsMaxImportMegabytesMax,
                Field: nameof(SystemSettingsUpdate.JournalIcsMaxImportMegabytes),
                Load: (p, dto) => p.SetIntLoaded("journalIcsMaxImportMegabytes", dto.JournalIcsMaxImportMegabytes), Write: (p, req) => req.JournalIcsMaxImportMegabytes = p.IntRequest("journalIcsMaxImportMegabytes")),
        ],
        RoundTrip: new RoundTripPair("journalIcsMaxExportRows", "journalIcsMaxImportEntries")),
        // ── Calendar limits (issue #434 keys 6-10) ────────────────────────────────────────────────
        // A group of its own rather than rows on "Calendars import & export": three of the five govern
        // ordinary calendar reads and writes, not import or export, so filing them there would state
        // something untrue about their scope.
        new("Calendar limits", Icons.Material.Filled.EventNote,
        [
            new("calendarMaxWindowDays", "event_available", "Calendar view window",
                "How wide a date range one calendar request may ask for.",
                SettingClaim.Count, SettingControl.Number, Min: SystemSettingsBounds.CalendarMaxWindowDaysMin, Max: SystemSettingsBounds.CalendarMaxWindowDaysMax,
                Field: nameof(SystemSettingsUpdate.CalendarMaxWindowDays),
                Load: (p, dto) => p.SetIntLoaded("calendarMaxWindowDays", dto.CalendarMaxWindowDays),
                Write: (p, req) => req.CalendarMaxWindowDays = p.IntRequest("calendarMaxWindowDays"),
                Unit: "days"),
            new("calendarMaxEventDurationDays", "schedule", "Maximum event duration",
                "How long a single event may run before it is rejected as a mistake.",
                SettingClaim.Count, SettingControl.Number, Min: SystemSettingsBounds.CalendarMaxEventDurationDaysMin, Max: SystemSettingsBounds.CalendarMaxEventDurationDaysMax,
                Field: nameof(SystemSettingsUpdate.CalendarMaxEventDurationDays),
                Load: (p, dto) => p.SetIntLoaded("calendarMaxEventDurationDays", dto.CalendarMaxEventDurationDays),
                Write: (p, req) => req.CalendarMaxEventDurationDays = p.IntRequest("calendarMaxEventDurationDays"),
                Unit: "days"),
            // TIGHTEN-ONLY: one calendar row is written per generated occurrence, so raising this is a
            // write multiplier available to every user who can create a calendar entry, and the cost
            // survives lowering the setting back. The ceiling published by the server IS the shipped
            // default, and the static Max names the same shared constant so the two cannot drift.
            new("recurrenceMaxGeneratedOccurrences", "autorenew", "Maximum generated occurrences",
                "How many occurrences one recurrence rule may generate. Each one is saved as its own event, "
                + "so raising this multiplies what a single request writes — and lowering it back does not "
                + "undo rows already written.",
                SettingClaim.Count, SettingControl.Number,
                Min: SystemSettingsBounds.RecurrenceMaxGeneratedOccurrencesMin, Max: SystemSettingsDefaults.RecurrenceMaxGeneratedOccurrences,
                Field: nameof(SystemSettingsUpdate.RecurrenceMaxGeneratedOccurrences),
                Load: (p, dto) => p.SetIntLoaded(
                    "recurrenceMaxGeneratedOccurrences", dto.RecurrenceMaxGeneratedOccurrences),
                Write: (p, req) => req.RecurrenceMaxGeneratedOccurrences =
                    p.IntRequest("recurrenceMaxGeneratedOccurrences"),
                MaxFrom: dto => dto.RecurrenceMaxGeneratedOccurrencesCeiling, LowerOnly: true),
        ]),
        // ── Import & export defaults (issue #434 key 13) ──────────────────────────────────────────
        // A one-row group on purpose: this bound applies to ALL FOUR importers at once, so filing it
        // under any single per-surface group would state, wrongly, that it is surface-scoped. A one-row
        // group is not a new precedent — Data and Storage are both one-row groups already.
        new("Import & export defaults", Icons.Material.Filled.ImportExport,
        [
            new("importMaxSamplesPerSkipReason", "file_upload", "Skipped-row samples per reason",
                "How many example rows an import summary keeps for each reason something was skipped. "
                + "Applies to every importer — contacts, calendars, tasks and journal.",
                SettingClaim.Count, SettingControl.Number, Min: SystemSettingsBounds.ImportMaxSamplesPerSkipReasonMin, Max: SystemSettingsBounds.ImportMaxSamplesPerSkipReasonMax,
                Field: nameof(SystemSettingsUpdate.ImportMaxSamplesPerSkipReason),
                Load: (p, dto) => p.SetIntLoaded("importMaxSamplesPerSkipReason", dto.ImportMaxSamplesPerSkipReason),
                Write: (p, req) => req.ImportMaxSamplesPerSkipReason =
                    p.IntRequest("importMaxSamplesPerSkipReason")),
        ]),
    ];
}
