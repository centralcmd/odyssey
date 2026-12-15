using System.Net;
using Moq;
using Moq.Language.Flow;
using Odyssey.ApiClient;
using Odyssey.ApiClient.Resources;
using Odyssey.Dtos.Journal;

namespace Odyssey.Client.Tests;

/// <summary>A series read that succeeds, for the dialog tests that open Series mode on a stored series.</summary>
internal static class CalendarPatternMockExtensions
{
    public static IReturnsResult<ICalendarApiClient> ReturnsPattern(
        this ISetup<ICalendarApiClient, Task<ApiResult<ExistingRecurrencePattern>>> setup, ExistingRecurrencePattern pattern) =>
        setup.ReturnsAsync(ApiResult<ExistingRecurrencePattern>.Success(pattern, HttpStatusCode.OK));
}
