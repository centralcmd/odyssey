using System.Reflection;
using Odyssey.ApiClient.Resources;
using Odyssey.Dtos.Journal;
using Xunit;

namespace Odyssey.ApiClient.Tests;

/// <summary>
/// Pins the shape of <see cref="ICalendarApiClient"/> (issue #532): a method that sends a calendar window must let the
/// caller name the view zone, and an import must let it name the default zone, or a consumer gets UTC day boundaries
/// without noticing. The status-losing series read must not come back either.
/// </summary>
public class CalendarApiClientShapeTests
{
    private static readonly MethodInfo[] Methods = typeof(ICalendarApiClient).GetMethods();

    private static bool TakesWindow(MethodInfo method) =>
        method.GetParameters().Any(p => p.ParameterType == typeof(DateTime) || p.ParameterType == typeof(DateTime?));

    private static bool TakesZone(MethodInfo method, string name) =>
        method.GetParameters().Any(p => p.Name == name && p.ParameterType == typeof(string));

    [Fact]
    public void Every_method_that_sends_a_calendar_window_takes_the_view_zone()
    {
        var windowed = Methods.Where(TakesWindow).ToList();

        Assert.NotEmpty(windowed);
        Assert.All(windowed, m => Assert.True(TakesZone(m, "viewTimeZoneId"), $"{m} sends a window without viewTimeZoneId."));
    }

    [Fact]
    public void Every_import_takes_the_default_zone()
    {
        var imports = Methods.Where(m => m.GetParameters().Any(p => p.ParameterType == typeof(ApiUpload))).ToList();

        Assert.NotEmpty(imports);
        Assert.All(imports, m => Assert.True(TakesZone(m, "defaultTimeZoneId"), $"{m} imports without defaultTimeZoneId."));
    }

    [Fact]
    public void A_series_read_always_keeps_its_status()
    {
        // A bare Task<ExistingRecurrencePattern?> turns a 5xx, a 403 or a lost connection into "gone".
        Assert.DoesNotContain(Methods, m => m.ReturnType == typeof(Task<ExistingRecurrencePattern>));
        Assert.DoesNotContain(Methods, m => m.Name == "GetPatternAsync");
    }
}
