using System.ComponentModel.DataAnnotations;
using Odyssey.Dtos;

namespace Odyssey.Dtos.Journal;

public sealed class CalendarsQueryParams : QueryParams<CalendarSortBy>
{
}

public sealed class CalendarEventsQueryParams : QueryParams<CalendarEventSortBy>
{
    // Nullable at the binding layer (a missing non-nullable value type silently defaults rather than
    // failing to bind); CalendarEventService enforces that both are present and span <= 92 days,
    // returning a 400 DomainValidationException otherwise.
    public DateTime? From { get; set; } // UTC instant

    public DateTime? To { get; set; } // UTC instant

    public Guid[]? CalendarIds { get; set; }

    /// <summary>Only records linked to this place (issue #380 §5.2).</summary>
    public Guid? LocationId { get; set; }

    /// <summary>
    /// The viewer's zone (issue #519 v3 §A): a floating row is matched and ordered by its wall-clock in this zone.
    /// Defaults to <c>UTC</c>, so a caller that sends no zone reads floating rows as UTC wall-clocks.
    /// </summary>
    [StringLength(IanaTimeZones.MaxLength)]
    [IanaTimeZone]
    public string? ViewTimeZoneId { get; set; }
}

public sealed class RecurrencePatternsQueryParams : QueryParams<RecurrencePatternSortBy>
{
    public Guid? CalendarId { get; set; }

    /// <summary>Only records linked to this place (issue #380 §5.2).</summary>
    public Guid? LocationId { get; set; }
}

// Query contract for the aggregate/filtered .ics export (issue #340). Deliberately does NOT derive
// from QueryParams<TSortBy> — export returns the full matched set as one file, so paging/sorting have
// no meaning here and are omitted rather than accepted-and-ignored.
public sealed class CalendarEventsIcsExportQueryParams
{
    // Nullable at the binding layer; both-or-neither, span <= the CalendarIcsMaxAggregateExportWindowDays
    // setting, and To >= From are enforced by
    // CalendarIcsService (400 DomainValidationException otherwise). Omitting both is valid and means
    // "no date bound" — a deliberate deviation from CalendarEventsQueryParams' both-required rule.
    public DateTime? From { get; set; } // UTC

    public DateTime? To { get; set; } // UTC

    public Guid[]? CalendarIds { get; set; }

    // Matches Title only (EF.Functions.Like), same as CalendarEventsQueryParams.Search — not Location.
    [StringLength(ListDefaults.MaxSearchLength)]
    public string? Search { get; set; }

    /// <summary>The viewer's zone for the window (issue #519 v3 §A); defaults to <c>UTC</c>.</summary>
    [StringLength(IanaTimeZones.MaxLength)]
    [IanaTimeZone]
    public string? ViewTimeZoneId { get; set; }
}
