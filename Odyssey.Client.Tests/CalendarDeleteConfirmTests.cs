using Bunit;
using Moq;
using Odyssey.Client.Components;
using Odyssey.Client.Pages.Calendar;
using Xunit;
using static Odyssey.Client.Tests.CalendarTimeZoneDialogTests;

namespace Odyssey.Client.Tests;

/// <summary>
/// Issue #545 §3 for the calendar event dialog, whose two <see cref="OdsConfirm"/> prompts need the calendar harness
/// rather than <see cref="OdsConfirmCallSiteTests"/>' page context: Cancel on the event or series delete prompt deletes
/// nothing, and the danger button deletes once. Both are opened from the dialog's own Delete button and answered with
/// the prompt's own buttons.
/// </summary>
public class CalendarDeleteConfirmTests
{
    static CalendarDeleteConfirmTests() => BunitContext.DefaultWaitTimeout = TimeSpan.FromSeconds(10);

    public enum Answer
    {
        Cancel,
        Confirm,
    }

    [Theory]
    [InlineData(Answer.Cancel)]
    [InlineData(Answer.Confirm)]
    public async Task An_event_is_deleted_only_when_the_prompt_is_confirmed(Answer answer)
    {
        await using var h = new Harness();
        h.Calendar.Setup(c => c.GetEventAsync(EventId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Zoned(new DateTime(2026, 6, 8, 9, 0, 0), "UTC"));
        h.Open(CalendarEventDialogMode.Edit);

        Ask(h, "Delete", "Delete event");
        Respond(h, answer);

        // The delete runs after the prompt closes (its answer resumes the handler asynchronously), so wait for it.
        h.Cut.WaitForAssertion(() => h.Calendar.Verify(c => c.DeleteEventWithResultAsync(EventId, It.IsAny<CancellationToken>()),
            answer == Answer.Confirm ? Times.Once() : Times.Never()));
    }

    [Theory]
    [InlineData(Answer.Cancel)]
    [InlineData(Answer.Confirm)]
    public async Task A_series_is_deleted_only_when_the_prompt_is_confirmed(Answer answer)
    {
        await using var h = new Harness();
        h.Calendar.Setup(c => c.GetPatternResultAsync(PatternId, It.IsAny<CancellationToken>()))
            .ReturnsPattern(Series(new DateTime(2026, 6, 1, 18, 0, 0), "UTC"));
        h.Open(CalendarEventDialogMode.Series);

        Ask(h, "Delete series", "Delete series");
        Respond(h, answer);

        // The delete runs after the prompt closes (its answer resumes the handler asynchronously), so wait for it.
        h.Cut.WaitForAssertion(() => h.Calendar.Verify(c => c.DeletePatternAsync(PatternId, It.IsAny<CancellationToken>()),
            answer == Answer.Confirm ? Times.Once() : Times.Never()));
    }

    // Click, not ClickAsync: the dialog's handler awaits the prompt's answer.
    private static void Ask(Harness h, string button, string title)
    {
        h.Cut.WaitForAssertion(() => Assert.NotNull(h.Button(button)));
        h.Button(button).Click();
        h.Cut.WaitForAssertion(() => Assert.True(h.Cut.FindComponent<OdsConfirmDialog>().Instance.Open));
        Assert.Equal(title, h.Cut.FindComponent<OdsConfirmDialog>().Instance.Title);
    }

    private static void Respond(Harness h, Answer answer)
    {
        var label = answer == Answer.Cancel ? "Cancel" : h.Cut.FindComponent<OdsConfirmDialog>().Instance.ConfirmLabel;
        h.Cut.FindAll(".ods-modal").Single(m => m.QuerySelector(".odc-confirm-body") is not null)
            .QuerySelectorAll("button").Single(b => b.TextContent.Trim().EndsWith(label, StringComparison.Ordinal)).Click();
        h.Cut.WaitForAssertion(() => Assert.False(h.Cut.FindComponent<OdsConfirmDialog>().Instance.Open));
    }
}
