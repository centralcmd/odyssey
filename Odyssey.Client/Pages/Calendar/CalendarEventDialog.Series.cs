using System.Net;
using Microsoft.AspNetCore.Components.Web;
using MudBlazor;
using Odyssey.ApiClient;
using Odyssey.Client.Components;
using Odyssey.Client.Services;
using Odyssey.Dtos.Journal;

namespace Odyssey.Client.Pages.Calendar;

public partial class CalendarEventDialog
{
    /// <summary>
    /// The preview before a series save (§3 step 1): a failure never falls through to the PUT (v3 §B); a version other
    /// than the one loaded is a conflict with no confirm step (v5 B1); drops above 0 open the confirm step; none save.
    /// </summary>
    private async Task<bool> PreviewSeriesAsync(Guid patternId, NewRecurrencePattern body, LocationLink link, bool again)
    {
        _previewing = true;
        StateHasChanged();
        ApiResult<RecurrencePatternPreview> preview;
        try
        {
            preview = await CalendarApi.PreviewPatternAsync(patternId, body);
        }
        finally
        {
            _previewing = false;
        }

        if (!preview.IsSuccess || preview.Value is not { } counts)
        {
            if (preview.Status == HttpStatusCode.NotFound)
            {
                await CloseGoneAsync();
                return false;
            }

            if (preview.Status == HttpStatusCode.Forbidden)
            {
                _forbidden = true;
                ShowAlert(Severity.Error, CalendarEventCopy.Forbidden);
                return false;
            }

            ShowAlert(Severity.Error, preview.Status == HttpStatusCode.TooManyRequests ? CalendarEventCopy.RateLimited : CalendarEventCopy.PreviewFailed);
            return false;
        }

        if (counts.Version != _loadedVersion)
        {
            ShowConflict(counts.Version);
            return false;
        }

        if (counts.DroppedOverrideCount + counts.DroppedExclusionCount > 0)
        {
            _confirm = new ConfirmStep(counts.DroppedOverrideCount, counts.DroppedExclusionCount, counts.DetachedCount, again, body);
            _focusConfirm = true;
            return false;
        }

        return await PutSeriesAsync(patternId, body, link, 0, 0);
    }

    /// <summary>The series PUT, bound to the loaded version and the confirmed counts (v3 §A, v5 B1).</summary>
    private async Task<bool> PutSeriesAsync(Guid patternId, NewRecurrencePattern body, LocationLink link, int overrides, int exclusions)
    {
        _isSaving = true;
        StateHasChanged();
        ApiResult<RecurrencePatternUpdateResult> result;
        try
        {
            result = await CalendarApi.UpdatePatternWithResultAsync(patternId, CalendarWrites.Bound(body, _loadedVersion, overrides, exclusions));
        }
        finally
        {
            _isSaving = false;
        }

        if (result.IsSuccess && result.Value is { } done)
        {
            _confirm = null;
            ReportSeriesSaved(done);
            return true;
        }

        switch (result.Problem?.Code)
        {
            case CalendarSeriesCodes.DropsChanged:
                // Nothing was written: preview again and re-confirm with the new counts (v3 §A, v4 §6).
                return await PreviewSeriesAsync(patternId, body, link, again: true);
            case CalendarSeriesCodes.VersionConflict:
                // Only a 404 means the series has gone (PR #528 frontend review). Any other failed read — a 5xx, a 403, a lost
                // connection — keeps the draft: the conflict alert stays, on the loaded version, and says the read failed.
                var latest = await CalendarApi.GetPatternResultAsync(patternId);
                if (latest.Status == HttpStatusCode.NotFound)
                {
                    await CloseGoneAsync();
                    return false;
                }

                if (latest.IsSuccess && latest.Value is { } current)
                {
                    ShowConflict(current.Version);
                }
                else
                {
                    ShowConflict(_loadedVersion, CalendarEventCopy.ConflictReadFailed(latest.Error));
                }

                return false;
        }

        _confirm = null;
        return await WriteFailedAsync(result.Status, result.Problem, result.Error, "Unable to update series", _draft.Place, link);
    }

    /// <summary>
    /// The series save's one toast (§3 step 4, v6 F5): a persistent Warning with the actual drops in place of "Series
    /// updated.", plus any detached rows, the DST adjustment and the rows moved out of a gap.
    /// </summary>
    private void ReportSeriesSaved(RecurrencePatternUpdateResult result)
    {
        var parts = new List<string>();
        var drops = result.DroppedOverrideCount + result.DroppedExclusionCount > 0;
        if (drops)
        {
            parts.Add(CalendarEventCopy.DropToast(result.DroppedOverrideCount, result.DroppedExclusionCount));
        }

        if (result.DetachedCount > 0)
        {
            parts.Add(CalendarEventCopy.DetachedNow(result.DetachedCount));
        }

        var adjusted = AdjustedText(result.Pattern.StartDateTime, repeats: true);
        if (adjusted is not null)
        {
            parts.Add(adjusted);
        }

        if (result.AdjustedCount > 0 && adjusted is null)
        {
            parts.Add(CalendarEventCopy.AdjustedCount(result.AdjustedCount));
        }

        ToastSaved("Series updated.", parts, stored: null, repeats: true,
            drops ? Severity.Warning : Severity.Info, persistent: drops || adjusted is not null);
    }

    private void ShowConflict(Guid currentVersion, string? readError = null)
    {
        _confirm = null;
        _formAlert = null;
        _conflictVersion = currentVersion;
        _conflictReadError = readError;
        _focusAlert = true;
    }

    /// <summary>The conflict's re-read failed: said under the conflict text, so the user knows the version shown is old.</summary>
    private string? _conflictReadError;

    private async Task SaveAndDiscardAsync()
    {
        if (_confirm is not { } step || _isSaving || PatternId is not { } patternId)
        {
            return;
        }

        if (await PutSeriesAsync(patternId, step.Body, _draft.Place.Link(CanReadLocations), step.Overrides, step.Exclusions))
        {
            await OnSaved.InvokeAsync();
            await OpenChanged.InvokeAsync(false);
        }
    }

    /// <summary>Back to editing — the button, or Escape inside the step: the step closes, focus returns to Save (v3 §D).</summary>
    private void BackToEditing()
    {
        if (_isSaving)
        {
            return;
        }

        _confirm = null;
        _focusSave = true;
    }

    private void OnConfirmKeyDown(KeyboardEventArgs e)
    {
        if (e.Key == "Escape")
        {
            BackToEditing();
        }
    }

    /// <summary>Reload series: discards the draft and loads the series as it is now (v3 §C).</summary>
    private async Task ReloadSeriesAsync()
    {
        if (PatternId is not { } patternId)
        {
            return;
        }

        // The draft is discarded only for a series that was read: a 404 closes as gone, and any other failure keeps the
        // draft and the conflict alert, which says the read failed (issue #532).
        var result = await CalendarApi.GetPatternResultAsync(patternId);
        if (result.Status == HttpStatusCode.NotFound)
        {
            await CloseGoneAsync();
            return;
        }

        if (!result.IsSuccess || result.Value is not { } pattern)
        {
            _conflictReadError = CalendarEventCopy.ConflictReadFailed(result.Error);
            _focusAlert = true;
            return;
        }

        ApplyPattern(pattern);
        _conflictVersion = null;
        _conflictReadError = null;
        _focusSave = true;
    }

    /// <summary>Keep editing: the draft stays, and the next Save previews against the current version (v3 §C).</summary>
    private void KeepEditing()
    {
        if (_conflictVersion is { } current)
        {
            _loadedVersion = current;
        }

        _conflictVersion = null;
        _conflictReadError = null;
        _focusSave = true;
    }
}
