using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using MudBlazor;
using Odyssey.Client.Components;
using Odyssey.Client.Pages.Journal;
using Odyssey.Client.Services;

namespace Odyssey.Client.Pages.Calendar;

public partial class CalendarEventDialog
{
    // ── Time zones (issue #520 §3) ───────────────────────────────────────────

    private ViewerTimeZone _viewer = ViewerTimeZone.Browser;

    // The zone as loaded: null for a floating event, a new one, or an all-day one.
    private string? _storedZone;

    // The zone was changed in this session — the help line then says where the clock time now lands (FR13).
    private bool _zoneChanged;

    // The zone picker, asked on Save for text typed into it that names no zone: free text never becomes a value (§3, v3 §E).
    private OdsCombobox? _zoneCombo;

    private static readonly Func<string, string> ZoneEmptyText = query => $"No time zone matches “{query}”.";

    private static readonly Func<int, string> ZoneCountText = n => $"{n} {(n == 1 ? "time zone matches" : "time zones match")}";

    private bool OriginallyFloating =>
        Mode != CalendarEventDialogMode.Create && _storedZone is null
        && !(Mode == CalendarEventDialogMode.Series ? _sourcePattern?.IsAllDay ?? false : _sourceEvent?.IsAllDay ?? false);

    /// <summary>An occurrence of a floating series: the zone is read-only text, since a series never mixes (v4 §4).</summary>
    private bool ZoneReadOnly => OccurrenceOfSeries && _storedZone is null;

    /// <summary>"No time zone (floating)" is offered only for an event or series that is floating now (v4 §4).</summary>
    private bool AllowFloating => OriginallyFloating && !OccurrenceOfSeries;

    private TimeZoneInfo? EventZone => _draft.IsAllDay ? null : LocationVisuals.FindZone(_draft.TimeZoneId);

    private string? ZoneFieldValue => _draft.TimeZoneId ?? (AllowFloating ? CalendarZoneClock.FloatingValue : null);

    private IReadOnlyList<OdsOption>? _zoneOptions;
    private (DateTime? Date, string? Stored, bool Floating) _zoneOptionsKey;

    /// <summary>
    /// The zone picker's rows (issue #520 §3): "No time zone (floating)" for a floating event, a stored zone this browser
    /// does not know (kept, FR14), then every allow-listed zone with its UTC offset ON the event's start date (AX3) and a
    /// search key holding its city.
    /// </summary>
    internal IReadOnlyList<OdsOption> ZoneOptions
    {
        get
        {
            var key = (_draft.StartDate?.Date, _storedZone, AllowFloating);
            if (_zoneOptions is not null && key == _zoneOptionsKey)
            {
                return _zoneOptions;
            }

            var date = _draft.StartDate ?? DateTime.UtcNow.Date;
            var options = new List<OdsOption>();
            if (AllowFloating)
            {
                options.Add(new OdsOption(CalendarZoneClock.FloatingValue, CalendarZoneClock.FloatingLabel) { SearchKey = "floating none" });
            }

            if (_storedZone is { } stored && !LocationVisuals.TimeZoneIds.Contains(stored))
            {
                options.Add(new OdsOption(stored, $"{stored} (not recognised here)"));
            }

            options.AddRange(LocationVisuals.TimeZoneIds.Select(id =>
                new OdsOption(id, id) { Note = CalendarZoneClock.OffsetOn(id, date), SearchKey = CalendarZoneClock.SearchKey(id) }));
            _zoneOptionsKey = key;
            return _zoneOptions = options;
        }
    }

    private (DateTime Start, DateTime End)? ViewerTimes =>
        EventZone is { } zone && _draft.StartWall is { } start && _draft.EndWall is { } end
            ? (CalendarZoneClock.Convert(start, zone, _viewer.Zone), CalendarZoneClock.Convert(end, zone, _viewer.Zone))
            : null;

    /// <summary>Shown when the event's zone is not the viewer's (§3 "Times in two zones").</summary>
    private bool ShowTwoZone => EventZone is not null && !string.Equals(_draft.TimeZoneId, _viewer.ViewZoneId, StringComparison.Ordinal);

    /// <summary>"Europe/Oslo · 09:00–10:00 · your time 03:00–04:00", with the viewer's date when it differs (AX3).</summary>
    internal string? TwoZoneText
    {
        get
        {
            if (!ShowTwoZone || ViewerTimes is not { } viewer || _draft.StartWall is not { } start || _draft.EndWall is not { } end)
            {
                return null;
            }

            var text = $"{_draft.TimeZoneId} · {CalendarZoneClock.Hm(start)}–{CalendarZoneClock.Hm(end)} · your time "
                + $"{CalendarZoneClock.Hm(viewer.Start)}–{CalendarZoneClock.Hm(viewer.End)}";
            return viewer.Start.Date != start.Date ? $"{text} ({CalendarZoneClock.DayLabel(viewer.Start)})" : text;
        }
    }

    private string? DstHint(DateTime? wall)
    {
        if (EventZone is not { } zone || wall is not { } value)
        {
            return null;
        }

        CalendarZoneClock.ToUtc(value, zone, out var adjustment);
        return adjustment switch
        {
            ZoneAdjustment.Gap => CalendarEventCopy.GapHint(_draft.TimeZoneId!, CalendarZoneClock.Hm(CalendarZoneClock.Saved(value, zone))),
            ZoneAdjustment.Ambiguous => CalendarEventCopy.AmbiguousHint(_draft.TimeZoneId!),
            _ => null,
        };
    }

    internal string? StartHint => DstHint(_draft.StartWall);

    internal string? EndHint => DstHint(_draft.EndWall);

    private string? TimeDescribedBy(string? hint, string hintId) =>
        string.Join(' ', new[] { TwoZoneText is null ? null : TwoZoneLineId, hint is null ? null : hintId }.Where(id => id is not null))
            is { Length: > 0 } ids ? ids : null;

    /// <summary>The zone field's help line (§3, v4 §4).</summary>
    internal string? ZoneHelp
    {
        get
        {
            if (_draft.TimeZoneId is not { } zone)
            {
                return CalendarEventCopy.FloatingHelp;
            }

            var lines = new List<string>();
            if (_zoneChanged && _draft.StartWall is { } start && ViewerTimes is { } viewer)
            {
                lines.Add(CalendarEventCopy.ZoneChanged(CalendarZoneClock.Hm(start), zone, CalendarZoneClock.Hm(viewer.Start), CalendarZoneClock.DayLabel(viewer.Start)));
            }
            else if (Mode == CalendarEventDialogMode.Create && zone == DefaultZone)
            {
                lines.Add(CalendarEventCopy.DefaultZoneHelp(DefaultZone));
            }

            if (Mode == CalendarEventDialogMode.Series && OriginallyFloating)
            {
                lines.Add(CalendarEventCopy.SeriesReadAs(zone));
            }

            if (OccurrenceOfSeries)
            {
                if (!string.Equals(zone, _storedZone, StringComparison.Ordinal))
                {
                    lines.Add(CalendarEventCopy.OccurrenceBecomesOverride);
                }

                lines.Add(CalendarEventCopy.OccurrenceOtherViewers);
            }

            return lines.Count == 0 ? null : string.Join(' ', lines);
        }
    }

    private string ZoneDescribedBy =>
        string.Join(' ', new[] { ZoneHelp is null ? null : TimeZoneHelpId, _draft.TimeZoneError is null ? null : (ZoneHelp is null ? TimeZoneHelpId : $"{TimeZoneHelpId}-error") }
            .Where(id => id is not null).Distinct());

    private string ReadOnlyWhen
    {
        get
        {
            if (_draft.StartDate is not { } startDate)
            {
                return string.Empty;
            }

            if (_draft.IsAllDay)
            {
                return _draft.EndDate is { } endDate && endDate.Date != startDate.Date
                    ? $"{CalendarZoneClock.DayLabel(startDate)} – {CalendarZoneClock.DayLabel(endDate)} · All day"
                    : $"{CalendarZoneClock.DayLabel(startDate)} · All day";
            }

            if (ViewerTimes is { } viewer)
            {
                return $"{CalendarZoneClock.DayLabel(viewer.Start)}, {CalendarZoneClock.Hm(viewer.Start)}–{CalendarZoneClock.Hm(viewer.End)} your time";
            }

            return _draft.StartWall is { } start && _draft.EndWall is { } end
                ? $"{CalendarZoneClock.DayLabel(start)}, {CalendarZoneClock.Hm(start)}–{CalendarZoneClock.Hm(end)}"
                : string.Empty;
        }
    }

    /// <summary>The read-only header's zone line — the same text as the two-zone line, so the two cannot drift (FR17).</summary>
    internal string? ReadOnlyZone =>
        _draft.IsAllDay ? null : TwoZoneText ?? _draft.TimeZoneId ?? CalendarZoneClock.FloatingLabel;

    /// <summary>A new event's zone: the browser's, else <c>UTC</c> (AC 1).</summary>
    private string DefaultZone => _viewer.ViewZoneId;

    /// <summary>Free text that matches no zone leaves the field invalid, on blur (the picker reports it) and on Save (v3 §E).</summary>
    private void CheckZoneText()
    {
        if (_zoneCombo?.UnmatchedText is not null)
        {
            _draft.TimeZoneError = CalendarEventCopy.ZoneError;
        }
    }

    /// <summary>
    /// Blur with unmatched text (v3 §E): the field error, announced once as it appears — a visible error alone is not a
    /// status message (WCAG 4.1.3, PR #528 accessibility review). A repeat while it is still shown says nothing new.
    /// </summary>
    private void OnZoneUnmatched(string _)
    {
        if (_draft.TimeZoneError is not null)
        {
            return;
        }

        _draft.TimeZoneError = CalendarEventCopy.ZoneError;
        Announce(CalendarEventCopy.ZoneError);
    }

    private void OnZoneChanged(string? value)
    {
        if (value is null)
        {
            return; // the field is not clearable; a clear would otherwise read as "floating" (v2 N5)
        }

        var next = value == CalendarZoneClock.FloatingValue ? null : value;
        _draft.TimeZoneError = null;
        if (string.Equals(next, _draft.TimeZoneId, StringComparison.Ordinal))
        {
            return;
        }

        _draft.TimeZoneId = next;
        _zoneChanged = next is not null;
        // Changing the zone keeps the entered clock time; the instant moves, so say where it lands, once (FR13).
        if (next is not null && _draft.StartWall is { } start && ViewerTimes is { } viewer)
        {
            Announce(CalendarEventCopy.ZoneChanged(CalendarZoneClock.Hm(start), next, CalendarZoneClock.Hm(viewer.Start), CalendarZoneClock.DayLabel(viewer.Start)));
        }
    }

    // The DST hints are announced once, when each first appears (AX2).
    private string _lastHintKey = string.Empty;
    private int _announcerWaits;

    private void AnnounceNewHints()
    {
        var hints = new[] { StartHint, EndHint };
        var key = string.Join('|', hints);
        // The announcer lives in the dialog's portaled content, which can mount a render after this component's: wait
        // for it rather than spend the hint on nothing.
        if (key == _lastHintKey || _announcer is null)
        {
            return;
        }

        var fresh = hints.FirstOrDefault(h => h is not null && !_lastHintKey.Contains(h, StringComparison.Ordinal));
        _lastHintKey = key;
        if (fresh is not null)
        {
            Announce(fresh);
        }
    }
}
