using System.Net;
using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Moq;
using Odyssey.ApiClient;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Pages.Calendar;
using Odyssey.Client.Services;
using Odyssey.Dtos.Application;
using Odyssey.Dtos.Journal;
using Xunit;
using static Odyssey.Client.Tests.CalendarIcsTestContext;

namespace Odyssey.Client.Tests;

/// <summary>
/// The filtered-export dialog checks its From/To window against the administrator's
/// <c>CalendarIcsMaxAggregateExportWindowDays</c>, read through <see cref="IImportLimitsCache"/>, never a copy of the
/// shipped default (issue #518).
/// </summary>
public class ExportCalendarEventsWindowTests
{
    static ExportCalendarEventsWindowTests() => BunitContext.DefaultWaitTimeout = TimeSpan.FromSeconds(10);

    private static readonly DateTime From = new(2026, 1, 1);

    private static IRenderedComponent<Bunit.Rendering.ContainerFragment> Dialog(CalendarIcsTestContext context, int spanDays) =>
        context.Render<ExportCalendarEventsDialog>(new Dictionary<string, object?>
        {
            [nameof(ExportCalendarEventsDialog.Open)] = true,
            [nameof(ExportCalendarEventsDialog.OpenChanged)] = EventCallback.Factory.Create<bool>(new object(), _ => { }),
            [nameof(ExportCalendarEventsDialog.Calendars)] = (IReadOnlyList<ExistingCalendar>)[Personal],
            [nameof(ExportCalendarEventsDialog.InitialFrom)] = From,
            [nameof(ExportCalendarEventsDialog.InitialTo)] = From.AddDays(spanDays),
        });

    private static IElement Export(IRenderedComponent<Bunit.Rendering.ContainerFragment> cut) =>
        cut.FindAll(".cal-exp-dialog button").Single(b => b.TextContent.Replace("download", string.Empty).Trim() == "Export");

    private static void VerifySummarized(CalendarIcsTestContext context, Times times) =>
        context.Calendar.Verify(c => c.SummarizeAggregateExportAsync(It.IsAny<DateTime?>(), It.IsAny<DateTime?>(),
            It.IsAny<IReadOnlyCollection<Guid>?>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), times);

    [Fact] // AC: with the setting at 30, a 31-day range is refused client-side, naming 30
    public async Task A_range_over_a_lowered_window_is_refused_with_the_live_number()
    {
        await using var context = new CalendarIcsTestContext { CurrentLimits = ImportLimitsCache.Fallback with { CalendarIcsMaxAggregateExportWindowDays = 30 } };
        var cut = Dialog(context, 31);

        Export(cut).Click();

        cut.WaitForAssertion(() => Assert.Contains("That date range spans more than 30 days.", cut.Find(".cal-exp-form .mud-alert").TextContent, StringComparison.Ordinal));
        VerifySummarized(context, Times.Never());
        Assert.Empty(context.Transfer.Downloads);
    }

    [Fact] // AC: with the setting at 365, a 200-day range is accepted
    public async Task A_range_within_a_raised_window_is_exported()
    {
        await using var context = new CalendarIcsTestContext { CurrentLimits = ImportLimitsCache.Fallback with { CalendarIcsMaxAggregateExportWindowDays = 365 } };
        context.Calendar.Setup(c => c.SummarizeAggregateExportAsync(It.IsAny<DateTime?>(), It.IsAny<DateTime?>(),
                It.IsAny<IReadOnlyCollection<Guid>?>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(Counts(3)));
        var cut = Dialog(context, 200);

        Export(cut).Click();

        cut.WaitForAssertion(() => Assert.Single(context.Transfer.Downloads));
        Assert.Empty(cut.FindAll(".cal-exp-form .mud-alert"));
    }

    [Fact] // AC: when the limits load fails, the shipped default (92) applies
    public async Task The_shipped_default_applies_when_the_limits_load_fails()
    {
        var api = new Mock<IImportLimitsApiClient>();
        api.Setup(a => a.GetAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<ImportLimitsDto>.Failure(HttpStatusCode.ServiceUnavailable, new ApiProblem { Detail = "Degraded." }));
        await using var context = new CalendarIcsTestContext { CurrentLimits = await new ImportLimitsCache(api.Object).GetAsync() };
        Assert.Equal(92, context.CurrentLimits.CalendarIcsMaxAggregateExportWindowDays);
        var cut = Dialog(context, 93);

        Export(cut).Click();

        cut.WaitForAssertion(() => Assert.Contains("That date range spans more than 92 days.", cut.Find(".cal-exp-form .mud-alert").TextContent, StringComparison.Ordinal));
        VerifySummarized(context, Times.Never());
    }

    [Theory] // The boundary matches the server's (to - from).TotalDays > window: exactly the window passes, one more is refused
    [InlineData(30, true)]
    [InlineData(31, false)]
    public async Task A_range_of_exactly_the_window_is_accepted_and_one_day_more_is_refused(int spanDays, bool accepted)
    {
        await using var context = new CalendarIcsTestContext { CurrentLimits = ImportLimitsCache.Fallback with { CalendarIcsMaxAggregateExportWindowDays = 30 } };
        context.Calendar.Setup(c => c.SummarizeAggregateExportAsync(It.IsAny<DateTime?>(), It.IsAny<DateTime?>(),
                It.IsAny<IReadOnlyCollection<Guid>?>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ok(Counts(1)));
        var cut = Dialog(context, spanDays);

        Export(cut).Click();

        if (accepted)
        {
            cut.WaitForAssertion(() => Assert.Single(context.Transfer.Downloads));
        }
        else
        {
            cut.WaitForAssertion(() => Assert.Contains("more than 30 days", cut.Find(".cal-exp-form .mud-alert").TextContent, StringComparison.Ordinal));
            VerifySummarized(context, Times.Never());
        }
    }

    [Fact] // A one-day window reads in the singular
    public async Task A_one_day_window_reads_in_the_singular()
    {
        await using var context = new CalendarIcsTestContext { CurrentLimits = ImportLimitsCache.Fallback with { CalendarIcsMaxAggregateExportWindowDays = 1 } };
        var cut = Dialog(context, 2);

        cut.WaitForAssertion(() => Assert.EndsWith("up to 1 day", cut.Find("#cal-exp-daterange-help").TextContent.Trim(), StringComparison.Ordinal));
        Export(cut).Click();
        cut.WaitForAssertion(() => Assert.Contains("more than 1 day.", cut.Find(".cal-exp-form .mud-alert").TextContent, StringComparison.Ordinal));
    }

    [Fact] // The field's help names the live window, not the shipped default
    public async Task The_date_range_help_names_the_live_window()
    {
        await using var context = new CalendarIcsTestContext { CurrentLimits = ImportLimitsCache.Fallback with { CalendarIcsMaxAggregateExportWindowDays = 30 } };
        var cut = Dialog(context, 10);

        cut.WaitForAssertion(() => Assert.Contains("up to 30 days", cut.Find("#cal-exp-daterange-help").TextContent, StringComparison.Ordinal));
    }
}
