using System.Net;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using MudBlazor;
using Odyssey.Client.Components;
using Odyssey.Client.Pages.Journal;
using Odyssey.Client.Services;

namespace Odyssey.Client.Pages.Calendar;

public partial class CalendarEventDialog
{
    /// <summary>The delete confirmation's body (issue #383 §3.9): the record goes, its place stays.</summary>
    internal static string DeleteMessage(string noun, string title) =>
        $"Permanently delete the {noun} “{title}”? This cannot be undone. {Odyssey.Client.Pages.Journal.LocationVisuals.RecordDeleteSentence}";

    /// <summary>
    /// An occurrence's delete confirmation (issue #520 FR6): the event sentence, then what an exclusion keeps. Every write
    /// keys a legacy series first, so the sentence holds for a series the backfill has not reached too (v4 §3).
    /// </summary>
    internal static string DeleteOccurrenceMessage(string title) =>
        $"{DeleteMessage("event", title)} {CalendarEventCopy.DeleteOccurrenceSentence}";

    private async Task<bool> ConfirmDeleteAsync(string noun)
    {
        var confirmed = await _deleteConfirm.AskAsync($"Delete {noun}", noun == "event" && OccurrenceOfSeries ? DeleteOccurrenceMessage(_draft.Title) : DeleteMessage(noun, _draft.Title), "Delete");
        return confirmed;
    }

    private async Task DeleteEventAsync()
    {
        if (EventId is not { } id || !await ConfirmDeleteAsync("event"))
        {
            return;
        }

        var result = await CalendarApi.DeleteEventWithResultAsync(id);
        if (!result.IsSuccess)
        {
            if (result.Status == HttpStatusCode.NotFound)
            {
                await CloseGoneAsync();
                return;
            }

            if (string.Equals(result.Problem?.Code, CalendarSeriesCodes.Busy, StringComparison.Ordinal))
            {
                ShowAlert(Severity.Warning, CalendarEventCopy.Busy);
                return;
            }

            _ = result.OrToast(Snackbar, "Unable to delete event", requireInteraction: true);
            return;
        }

        var parts = new List<string>();
        if (result.Value is { Detached: true })
        {
            parts.Add(CalendarEventCopy.DetachedDelete);
        }

        if (result.Value is { DetachedCount: > 0 } report)
        {
            parts.Add(CalendarEventCopy.DetachedNow(report.DetachedCount));
        }

        if (parts.Count == 0)
        {
            Snackbar.Add("Event deleted.", Severity.Success);
        }
        else
        {
            Snackbar.Add(string.Join(' ', parts), Severity.Info, _ => { }, Guid.NewGuid().ToString("N"));
        }

        await OnSaved.InvokeAsync();
        await OpenChanged.InvokeAsync(false);
    }

    private async Task DeleteSeriesAsync()
    {
        if (PatternId is not { } id || !await ConfirmDeleteAsync("series"))
        {
            return;
        }

        if ((await CalendarApi.DeletePatternAsync(id)).Toast(Snackbar, "Unable to delete series", "Series deleted."))
        {
            await OnSaved.InvokeAsync();
            await OpenChanged.InvokeAsync(false);
        }
    }
}
