using System.Net;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using MudBlazor;
using Odyssey.ApiClient;
using Odyssey.Client.Components;
using Odyssey.Client.Services;
using Odyssey.Dtos.Journal;

namespace Odyssey.Client.Pages.Calendar;

public partial class CalendarEventDialog
{
    private OdsConfirm _deleteConfirm = default!;

    private RenderFragment TitleContent => builder => builder.AddContent(0, DialogTitleText);

    // Photos and Attachments (issue #522 §3.1–§3.2), built here so the inline @code block stays under the
    // source-convention limit.
    private RenderFragment LinkFields => builder =>
    {
        builder.OpenComponent<CalendarEventLinks>(0);
        builder.AddComponentParameter(1, nameof(CalendarEventLinks.Draft), _draft);
        builder.AddComponentParameter(2, nameof(CalendarEventLinks.FromSeries), OccurrenceOfSeries);
        builder.AddComponentParameter(3, nameof(CalendarEventLinks.ReadOnly), !CanSubmit);
        builder.AddComponentParameter(4, nameof(CalendarEventLinks.Loading), _linksLoading);
        builder.AddComponentParameter(5, nameof(CalendarEventLinks.Noun), Mode == CalendarEventDialogMode.Series ? "series" : "event");
        builder.AddComponentParameter(6, nameof(CalendarEventLinks.Cap), _linkCap);
        builder.AddComponentParameter(7, nameof(CalendarEventLinks.CanReadFiles), CanReadFiles);
        builder.AddComponentParameter(8, nameof(CalendarEventLinks.CanReadPhotos), CanReadPhotos);
        builder.AddComponentParameter(9, nameof(CalendarEventLinks.AttachmentCount), LoadedAttachmentCount);
        builder.AddComponentParameter(10, nameof(CalendarEventLinks.PhotoCount), LoadedPhotoCount);
        builder.AddComponentParameter(11, nameof(CalendarEventLinks.OnAnnounce), EventCallback.Factory.Create<string>(this, Announce));
        builder.AddComponentParameter(12, nameof(CalendarEventLinks.OnEditSeries), EventCallback.Factory.Create(this, EditSeriesClicked));
        builder.CloseComponent();
    };
    [Parameter] public bool Open { get; set; }
    [Parameter] public EventCallback<bool> OpenChanged { get; set; }
    [Parameter] public CalendarEventDialogMode Mode { get; set; } = CalendarEventDialogMode.Create;
    [Parameter] public Guid? EventId { get; set; }
    [Parameter] public Guid? PatternId { get; set; }
    [Parameter] public DateOnly? DefaultDate { get; set; }
    [Parameter] public TimeSpan? DefaultTime { get; set; }
    [Parameter] public IReadOnlyList<ExistingCalendar> Calendars { get; set; } = [];

    /// <summary>Whether the current user may save edits (calendar.update). Create is gated upstream by the page.</summary>
    [Parameter] public bool CanUpdate { get; set; }

    /// <summary>Whether the current user may delete (calendar.delete).</summary>
    [Parameter] public bool CanDelete { get; set; }

    /// <summary><c>locations.read</c> — the Place picker. Without it the picker is hidden and the stored link is kept.</summary>
    [Parameter] public bool CanReadLocations { get; set; }

    /// <summary><c>locations.create</c> — the picker's staged <c>Create place "…"</c> row.</summary>
    [Parameter] public bool CanCreateLocations { get; set; }

    /// <summary><c>files.read</c> — the Attachments field; without it, its count line only and the stored files kept (#522).</summary>
    [Parameter] public bool CanReadFiles { get; set; }

    /// <summary><c>photos.read</c> — the Photos field; without it, its count line only and the stored photos kept (#522).</summary>
    [Parameter] public bool CanReadPhotos { get; set; }

    [Parameter] public EventCallback OnSaved { get; set; }
    [Parameter] public EventCallback<Guid> OnEditSeries { get; set; }

    /// <summary>Export clicked (Edit or Series mode; issue #340). The dialog stays open — the page owns
    /// deciding whether the current event is a standalone occurrence (download immediately), a
    /// recurring occurrence (prompt for occurrence-vs-series), or a series (export directly), since it
    /// already has the loaded event list to check <c>RecurrencePatternId</c> without a re-fetch. It carries the title
    /// the export toast names: the series' own in Series mode, the event's in Edit mode (issue #517 §3.1).</summary>
    [Parameter] public EventCallback<string?> OnExport { get; set; }

    /// <summary>An export is being prepared (issue #517 E5): Export is aria-disabled, shows a spinner, keeps focus
    /// and ignores clicks.</summary>
    [Parameter] public bool ExportBusy { get; set; }

    [Inject] private IServiceProvider Services { get; set; } = default!;
    [Inject] private IJSRuntime JS { get; set; } = default!;

    /// <summary>The live link cap (issue #522 §3.1): awaited beside the detail, never a client constant.</summary>
    [Inject] private IImportLimitsCache ImportLimits { get; set; } = default!;

    /// <summary>The clock the slow-load announcement measures against (v3 §C); a test holds it still or moves it.</summary>
    [Inject] private TimeProvider Time { get; set; } = default!;

    internal const string TimeZoneInputId = "cal-ev-tz";
    internal const string TimeZoneHelpId = "cal-ev-tz-help";
    internal const string TwoZoneLineId = "cal-ev-twozone";
    internal const string StartHintId = "cal-ev-start-dst";
    internal const string EndHintId = "cal-ev-end-dst";
    internal const string SaveButtonId = "cal-ev-save";
    internal const string AlertId = "cal-ev-alert";
    internal const string ConfirmHeadingId = "cal-ev-confirm-h";

    /// <summary>
    /// How long the links may take to load before their arrival is announced (v3 §C): a quick load is not worth a word,
    /// and the field shells say <c>aria-busy</c> meanwhile.
    /// </summary>
    internal static readonly TimeSpan SlowLinksThreshold = TimeSpan.FromSeconds(1);

    // ── Attachments (issue #522) ─────────────────────────────────────────────

    // The event detail (and the cap) are still loading: the fields show their skeleton and Add is aria-disabled.
    private bool _linksLoading;

    // The live per-kind cap, or null — a failed limits load leaves no pre-check and no number (§3.1, v3 §C).
    private int? _linkCap;

    private int LoadedAttachmentCount =>
        Mode == CalendarEventDialogMode.Series ? _sourcePattern?.AttachmentCount ?? 0 : _sourceEvent?.AttachmentCount ?? 0;

    private int LoadedPhotoCount =>
        Mode == CalendarEventDialogMode.Series ? _sourcePattern?.PhotoCount ?? 0 : _sourceEvent?.PhotoCount ?? 0;

    // A create is only ever opened for a user who holds calendar.create (the page gates it); edit/series
    // saves need calendar.update. When the user can't submit, the dialog is view-only (Close, no Save).
    private bool CanSubmit => Mode == CalendarEventDialogMode.Create || CanUpdate;

    private static readonly IReadOnlyList<OdsSegmentedOption> _repeatOptions =
    [
        new() { Value = "once", Label = "Does not repeat", Icon = "event_available" },
        new() { Value = "repeats", Label = "Repeats", Icon = "event_repeat" },
    ];

    private static readonly IReadOnlyList<OdsOption> _frequencyOptions =
    [
        new("Daily", "Daily"), new("Weekly", "Weekly"), new("Monthly", "Monthly"), new("Yearly", "Yearly"),
    ];

    private static readonly IReadOnlyList<OdsOption> _monthOptions =
    [
        new("1", "January"), new("2", "February"), new("3", "March"), new("4", "April"),
        new("5", "May"), new("6", "June"), new("7", "July"), new("8", "August"),
        new("9", "September"), new("10", "October"), new("11", "November"), new("12", "December"),
    ];

    private static readonly (DaysOfWeekFlags Flag, string Short)[] _dayToggles =
    [
        (DaysOfWeekFlags.Monday, "M"), (DaysOfWeekFlags.Tuesday, "T"), (DaysOfWeekFlags.Wednesday, "W"),
        (DaysOfWeekFlags.Thursday, "T"), (DaysOfWeekFlags.Friday, "F"), (DaysOfWeekFlags.Saturday, "S"), (DaysOfWeekFlags.Sunday, "S"),
    ];

    private CalendarEventDraft _draft = new();
    private OdsLiveAnnouncer? _announcer;

    /// <summary>
    /// Announces through the announcer's own method, never by setting its Message: an identical string (the
    /// same place failing to create twice — the usual retry) renders nothing new and would be silent the
    /// second time (WCAG 4.1.3; accessibility review 2).
    /// </summary>
    private void Announce(string message) => _ = _announcer?.Announce(message);
    private ExistingCalendarEvent? _sourceEvent;
    private ExistingRecurrencePattern? _sourcePattern;

    /// <summary>The fields the weather depends on, as loaded — the Weather section's dirty rule compares against it. A
    /// zone change moves the instant, so it counts (issue #520 v3 §K).</summary>
    private sealed record WeatherInputs(DateTime? StartDate, TimeSpan? StartTime, DateTime? EndDate, TimeSpan? EndTime, bool IsAllDay, LocationPick? Place, string? TimeZoneId);

    private WeatherInputs? _loadedWeatherInputs;

    private WeatherInputs CurrentWeatherInputs =>
        new(_draft.StartDate, _draft.StartTime, _draft.EndDate, _draft.EndTime, _draft.IsAllDay, _draft.Place.Pick, _draft.WriteZone);

    /// <summary>
    /// The date, time, all-day, zone or place differ from the loaded event, so the weather shown no longer describes the
    /// form (issue #363 §3.4). The place counts only where its field exists (<c>locations.read</c>).
    /// </summary>
    private bool WeatherDirty =>
        _loadedWeatherInputs is { } loaded
        && (CanReadLocations ? loaded != CurrentWeatherInputs : loaded with { Place = null } != CurrentWeatherInputs with { Place = null });
    private bool _isSaving;
    private bool _previousOpen;
    private (CalendarEventDialogMode Mode, Guid? EventId, Guid? PatternId) _previousTarget;

    private IReadOnlyList<OdsOption> _calendarOptions => [.. Calendars.Select(CalendarVisuals.Option)];

    private bool RepeatEditable => Mode == CalendarEventDialogMode.Create;

    private bool OccurrenceOfSeries => Mode == CalendarEventDialogMode.Edit && _sourceEvent?.RecurrencePatternId is not null;

    private string DialogIcon => Mode == CalendarEventDialogMode.Series ? "event_repeat" : "event";

    private string DialogTitleText => Mode switch
    {
        CalendarEventDialogMode.Series => "Edit recurring event",
        CalendarEventDialogMode.Edit => "Edit event",
        _ => "New event",
    };

    private string SubmitLabel => Mode switch
    {
        CalendarEventDialogMode.Series => "Save series",
        CalendarEventDialogMode.Edit => "Save changes",
        _ => _draft.Repeats ? "Create series" : "Create event",
    };

    // ── Exceptions (issue #520 §3 "Cues") ────────────────────────────────────

    /// <summary>"Edited separately" — an override, in every mode; never before its series is keyed (v5 nit).</summary>
    internal bool ShowEditedChip => Mode == CalendarEventDialogMode.Edit && _sourceEvent is { IsOverride: true, IsKeyed: true };

    internal string? ExclusionLine =>
        Mode == CalendarEventDialogMode.Series && _sourcePattern is { ExclusionCount: > 0 } pattern
            ? CalendarEventCopy.Exclusions(pattern.ExclusionCount)
            : null;

    // ── Series save: preview and confirm (§3, v3 §A–§D, v5 B1) ────────────────

    /// <summary>The confirm step: the counts the user is asked to accept, and the body they were computed for.</summary>
    internal sealed record ConfirmStep(int Overrides, int Exclusions, int Detached, bool Again, NewRecurrencePattern Body);

    private ConfirmStep? _confirm;

    /// <summary>The series' version when the dialog opened (v5 B1): what every series PUT sends as expectedVersion.</summary>
    private Guid _loadedVersion;

    /// <summary>Set while the version-conflict alert shows: the series' current version, for Keep editing (v3 §C).</summary>
    private Guid? _conflictVersion;

    private (Severity Severity, string Text)? _formAlert;

    // A preview 403: the claim was revoked mid-session; Save stays unavailable (v4 §7).
    private bool _forbidden;
    private bool _previewing;

    // The series could not be read at open (not a 404): the form holds no series, so nothing may be saved over it.
    private bool _seriesReadFailed;

    private bool SaveUnavailable => _isSaving || _previewing || _forbidden || _seriesReadFailed || _conflictVersion is not null;

    private bool _focusConfirm;
    private bool _focusSave;
    private bool _focusAlert;
    private bool _focusZone;

    protected override async Task OnParametersSetAsync()
    {
        // "Edit series…" closes and reopens the dialog in one page render, so Open never reads false here: a changed
        // mode or record reloads too, or the series form would show the occurrence's draft and save it with no loaded
        // version (found while building issue #520).
        var target = (Mode, EventId, PatternId);
        if (Open && (!_previousOpen || target != _previousTarget))
        {
            await LoadAsync();
        }

        _previousOpen = Open;
        _previousTarget = target;
    }

    private async Task LoadAsync()
    {
        _viewer = ViewerTimeZone.From(Services);
        _sourceEvent = null;
        _sourcePattern = null;
        _seriesTitle = null;
        _loadedWeatherInputs = null;
        _storedZone = null;
        _zoneChanged = false;
        _zoneOptions = null;
        _confirm = null;
        _conflictVersion = null;
        _conflictReadError = null;
        _formAlert = null;
        _forbidden = false;
        _seriesReadFailed = false;
        _lastHintKey = string.Empty;
        _announcerWaits = 0;
        _linksLoading = Mode != CalendarEventDialogMode.Create;
        // The cap loads beside the detail (v3 §C); the cache never throws and resolves to null on a failed load.
        var limits = ImportLimits.GetAsync();
        var started = Time.GetTimestamp();
        switch (Mode)
        {
            case CalendarEventDialogMode.Edit when EventId is { } id:
                _sourceEvent = await CalendarApi.GetEventAsync(id);
                _draft = _sourceEvent is not null ? CalendarEventDraft.FromEvent(_sourceEvent, DefaultZone) : new CalendarEventDraft();
                _storedZone = _sourceEvent is { IsAllDay: false } loaded ? loaded.TimeZoneId : null;
                _loadedWeatherInputs = CurrentWeatherInputs;
                break;
            case CalendarEventDialogMode.Series when PatternId is { } patternId:
                await LoadSeriesForOpenAsync(patternId);
                break;
            default:
                _draft = CalendarEventDraft.ForCreate(DefaultDate, DefaultTime, Calendars.FirstOrDefault()?.CalendarId, DefaultZone);
                break;
        }

        _linkCap = (await limits).CalendarEventMaxLinksPerKind;
        if (_linksLoading && Time.GetElapsedTime(started) > SlowLinksThreshold)
        {
            Announce(CalendarEventCopy.LinksLoaded);
        }

        _linksLoading = false;
        StateHasChanged();
    }

    /// <summary>
    /// Opens Series mode on the series as stored. Only a <c>404</c> closes the dialog as gone; any other failed read (a
    /// <c>5xx</c>, a <c>403</c>, a lost connection) keeps it open with the read error and Save unavailable, since an
    /// empty form is not the series (issue #532).
    /// </summary>
    private async Task LoadSeriesForOpenAsync(Guid patternId)
    {
        var result = await CalendarApi.GetPatternResultAsync(patternId);
        if (result.IsSuccess && result.Value is { } pattern)
        {
            ApplyPattern(pattern);
            return;
        }

        _sourcePattern = null;
        _seriesTitle = null;
        _draft = new CalendarEventDraft();
        _loadedVersion = Guid.Empty;
        if (result.Status == HttpStatusCode.NotFound)
        {
            await CloseGoneAsync();
            return;
        }

        _seriesReadFailed = true;
        ShowAlert(Severity.Error, CalendarEventCopy.SeriesReadFailed(result.Error));
    }

    private void ApplyPattern(ExistingRecurrencePattern pattern)
    {
        _sourcePattern = pattern;
        _seriesTitle = pattern.Title;
        _draft = CalendarEventDraft.FromPattern(pattern, DefaultZone);
        _storedZone = pattern is { IsAllDay: false } ? pattern.TimeZoneId : null;
        _loadedVersion = pattern.Version;
        _zoneOptions = null;
        _zoneChanged = false;
        _seriesReadFailed = false;
    }

    private static string UnitFor(RecurrenceFrequency frequency) => frequency switch
    {
        RecurrenceFrequency.Daily => "day",
        RecurrenceFrequency.Weekly => "week",
        RecurrenceFrequency.Monthly => "month",
        _ => "year",
    };

    private void ToggleDay(DaysOfWeekFlags flag)
    {
        _draft.DaysOfWeek ^= flag;
        _draft.DaysError = null;
    }

    private Task CancelAsync() => OpenChanged.InvokeAsync(false);

    // The series' title as loaded, not as edited: the export writes what is stored.
    private string? _seriesTitle;

    /// <summary>
    /// Export (issue #517 E5). A standalone event or a series starts its summary at once, so this dialog says it is
    /// preparing; a recurring occurrence first asks occurrence-or-series, and that prompt says it instead.
    /// </summary>
    private async Task ExportAsync()
    {
        if (ExportBusy)
        {
            return;
        }

        var direct = Mode == CalendarEventDialogMode.Series || _sourceEvent?.RecurrencePatternId is null;
        if (direct)
        {
            Announce(CalendarIcsExport.Preparing);
        }

        await OnExport.InvokeAsync(Mode == CalendarEventDialogMode.Series ? _seriesTitle : _sourceEvent?.Title);
    }

    private void OnPlaceChanged(LocationPick? pick)
    {
        _draft.Place.Pick = pick;
        _draft.Place.Error = null;
        // A Kartverket address is staged like a new name (issue #383 v6 §3.2a); the create row announces through OnStage.
        if (pick is { IsStagedAddress: true })
        {
            Announce($"{_draft.Place.StagedName} will be added when you save");
        }
    }

    private void OnPlaceStaged(string name) => Announce($"{name} will be added when you save");

    private async Task EditSeriesClicked()
    {
        if (_sourceEvent?.RecurrencePatternId is { } patternId)
        {
            await OpenChanged.InvokeAsync(false);
            await OnEditSeries.InvokeAsync(patternId);
        }
    }

    private async Task SubmitAsync()
    {
        if (SaveUnavailable)
        {
            return;
        }

        _isSaving = true;
        try
        {
            if (await SaveAsync())
            {
                await OnSaved.InvokeAsync();
                await OpenChanged.InvokeAsync(false);
            }
        }
        finally
        {
            _isSaving = false;
        }
    }

    /// <summary>Validates, creates a staged place, then writes. True when the dialog should close.</summary>
    private async Task<bool> SaveAsync()
    {
        if (!_draft.IsAllDay && !ZoneReadOnly)
        {
            CheckZoneText();
        }

        if (!_draft.Validate(checkRule: Mode != CalendarEventDialogMode.Edit))
        {
            _focusZone = _draft.TimeZoneError is not null && !_draft.IsAllDay;
            return false;
        }

        // A staged place is created immediately before the record write; if that fails the save stops and
        // nothing else is written. A retry after a failed record write reuses the created id (issue #383 §3.2, §3.2a).
        if (!await _draft.Place.EnsureCreatedAsync(Locations, CanReadLocations))
        {
            Announce($"Couldn’t add {_draft.Place.StagedName}");
            return false;
        }

        _formAlert = null;
        var link = _draft.Place.Link(CanReadLocations);
        var place = _draft.Place;

        if (Mode == CalendarEventDialogMode.Series && PatternId is { } patternId)
        {
            _isSaving = false;
            return await PreviewSeriesAsync(patternId, _draft.ToNewRecurrencePattern(link), link, again: false);
        }

        if (Mode == CalendarEventDialogMode.Edit && EventId is { } eventId)
        {
            var updated = await CalendarApi.UpdateEventWithResultAsync(eventId, _draft.ToNewCalendarEvent(link));
            return await EventWrittenAsync(updated, "Unable to update event", "Event updated.", place, link);
        }

        if (_draft.Repeats)
        {
            var series = await CalendarApi.CreatePatternWithResultAsync(_draft.ToNewRecurrencePattern(link));
            if (!series.IsSuccess)
            {
                return await WriteFailedAsync(series.Status, series.Problem, series.Error, "Unable to create series", place, link);
            }

            ToastSaved("Series created.", [], series.Value?.StartDateTime, repeats: true);
            return true;
        }

        var created = await CalendarApi.CreateEventWithResultAsync(_draft.ToNewCalendarEvent(link));
        return await EventWrittenAsync(created, "Unable to create event", "Event created.", place, link);
    }

    /// <summary>An event write's outcome: its toast — the detached report and the DST adjustment (v6 F2, v3 §F) — or its failure.</summary>
    private async Task<bool> EventWrittenAsync(
        ApiResult<ExistingCalendarEvent> result, string failureLead, string successMessage, PlaceDraft place, LocationLink link)
    {
        if (!result.IsSuccess)
        {
            return await WriteFailedAsync(result.Status, result.Problem, result.Error, failureLead, place, link);
        }

        place.Error = null;
        var parts = new List<string>();
        if (result.Value is { Detached: true })
        {
            parts.Add(CalendarEventCopy.DetachedEdit);
        }

        if (result.Value is { DetachedCount: > 0 } detached)
        {
            parts.Add(CalendarEventCopy.DetachedNow(detached.DetachedCount));
        }

        ToastSaved(successMessage, parts, result.Value?.StartDateTime, repeats: false);
        return true;
    }

    /// <summary>
    /// One toast per save: the plain success message, or — when there is something to report — an Info toast carrying
    /// it in place of that message. A DST adjustment keeps it on screen until dismissed (v4 §6). The snackbar is the one
    /// channel that speaks it (v6 F1, <see cref="SnackbarAnnouncement"/>).
    /// </summary>
    private void ToastSaved(string successMessage, List<string> parts, DateTime? stored, bool repeats, Severity reportSeverity = Severity.Info, bool persistent = false)
    {
        if (AdjustedText(stored, repeats) is { } adjusted)
        {
            parts.Add(adjusted);
            persistent = true;
        }

        if (parts.Count == 0)
        {
            Snackbar.Add(successMessage, Severity.Success);
            return;
        }

        var text = string.Join(' ', parts);
        Snackbar.Add(text, reportSeverity, config => config.RequireInteraction = persistent, Guid.NewGuid().ToString("N"));
        if (SnackbarAnnouncement.Spoken(text) is { } spoken)
        {
            Announce(spoken);
        }
    }

    /// <summary>"Saved as 03:30. 02:30 doesn't exist on 29 Mar in Europe/Oslo." — from the server's stored value (v3 §F).</summary>
    private string? AdjustedText(DateTime? stored, bool repeats)
    {
        if (stored is not { } saved || _draft.WriteZone is not { } zone || _draft.StartWall is not { } entered || saved == entered)
        {
            return null;
        }

        return CalendarEventCopy.Adjusted(CalendarZoneClock.Hm(saved), CalendarZoneClock.Hm(entered), CalendarZoneClock.ShortDate(entered), zone, repeats);
    }

    /// <summary>
    /// A refused write: a gone record closes the dialog, a refused zone marks its field, a busy series says so, and
    /// anything else takes the place-aware toast path (issue #520 §7).
    /// </summary>
    private async Task<bool> WriteFailedAsync(
        HttpStatusCode status, ApiProblem? problem, string? error, string failureLead, PlaceDraft place, LocationLink link)
    {
        if (status == HttpStatusCode.NotFound && Mode != CalendarEventDialogMode.Create)
        {
            await CloseGoneAsync();
            return false;
        }

        if (problem?.ErrorFor("timeZoneId") is { } zoneError)
        {
            _draft.TimeZoneError = zoneError;
            _focusZone = true;
            return false;
        }

        if (string.Equals(problem?.Code, CalendarSeriesCodes.Busy, StringComparison.Ordinal))
        {
            ShowAlert(Severity.Warning, CalendarEventCopy.Busy);
            return false;
        }

        // A refused link (issue #522 §7): the 422 keyed on a link field, or a 403 the UI cannot normally reach, shows in
        // the dialog's error alert with the server's text, and the fields stay as edited.
        if ((problem?.ErrorFor(CalendarLinkFields.Files) ?? problem?.ErrorFor(CalendarLinkFields.Photos)) is { } linkError)
        {
            ShowAlert(Severity.Error, linkError);
            return false;
        }

        if (status == HttpStatusCode.Forbidden)
        {
            ShowAlert(Severity.Error, problem?.Detail ?? error ?? CalendarEventCopy.Forbidden);
            return false;
        }

        ApiResult.Failure(status, problem ?? new ApiProblem { Detail = error }).PlacedOrToast(Snackbar, failureLead, string.Empty, place, link);
        return false;
    }

    /// <summary>A record that has gone: a persistent toast as the dialog closes, focus to the page heading (v4 §6).</summary>
    private async Task CloseGoneAsync()
    {
        Snackbar.Add(CalendarEventCopy.NotFound, Severity.Error, config => config.RequireInteraction = true, Guid.NewGuid().ToString("N"));
        await OpenChanged.InvokeAsync(false);
        await OnSaved.InvokeAsync();
        try
        {
            await JS.InvokeVoidAsync("odsFocusChainOrHeading", Array.Empty<string>());
        }
        catch (Exception)
        {
            // Best-effort focus.
        }
    }

    private void ShowAlert(Severity severity, string text)
    {
        _confirm = null;
        _formAlert = (severity, text);
        _focusAlert = true;
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!Open)
        {
            return;
        }

        AnnounceNewHints();
        if (_announcer is null && _announcerWaits++ < 3)
        {
            // The portaled body has not mounted yet: render once more so a hint present on open is still announced.
            _ = InvokeAsync(StateHasChanged);
        }

        var target = _focusConfirm ? ConfirmHeadingId : _focusAlert ? AlertId : _focusZone ? TimeZoneInputId : _focusSave ? SaveButtonId : null;
        _focusConfirm = _focusAlert = _focusZone = _focusSave = false;
        if (target is not null)
        {
            _focusTarget = target;
            _focusTries = 0;
        }

        if (_focusTarget is not { } pending)
        {
            return;
        }

        try
        {
            await JS.InvokeVoidAsync("odsFocusById", pending);
        }
        catch (Exception)
        {
            // Best-effort focus.
        }

        // The alert and the confirm step render in the dialog's portaled body, which can land a render after this
        // component's: focus again on the next render, once, so the move is not lost to that ordering.
        if (_focusTries++ < 1)
        {
            _ = InvokeAsync(StateHasChanged);
        }
        else
        {
            _focusTarget = null;
        }
    }

    private string? _focusTarget;
    private int _focusTries;
}

/// <summary>The request fields a refused link is keyed on (issue #521 §5.1).</summary>
internal static class CalendarLinkFields
{
    public const string Files = "attachmentFileIds";
    public const string Photos = "photoIds";
}

/// <summary>The <c>code</c> of a series write's <c>409</c> (issue #519 §9; #520 v3 §A table).</summary>
internal static class CalendarSeriesCodes
{
    public const string VersionConflict = "calendar-series-version-conflict";
    public const string DropsChanged = "calendar-series-drops-changed";
    public const string Busy = "calendar-series-busy";
}
