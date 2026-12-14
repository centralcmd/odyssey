using System.Net;
using Microsoft.AspNetCore.Components;
using Odyssey.ApiClient;

namespace Odyssey.Client.Pages.Weather;

/// <summary>
/// The Hourly history switch (issue #724): inset under Historical data, counted against the same
/// <c>WeatherMaxTrackedPoints</c> as the schedule but separately, and sent only while history is on.
/// </summary>
public partial class WeatherPointDialog
{
    internal const string HourlyField = "hourlyHistoryEnabled";

    /// <summary>Points whose hourly history is in effect now (history on, no purge), this one included when it is.</summary>
    [Parameter] public int HourlyCount { get; set; }

    /// <summary><c>WeatherHourlyDailyRequestLimit</c> as served by settings — never a client constant. Null when unreadable.</summary>
    [Parameter] public int? HourlyRequestLimit { get; set; }

    private bool _hourly;
    private string? _hourlyError;

    private bool HourlyInEffect(bool history, bool hourly) => history && hourly;

    /// <summary>Whether saving would bring hourly into effect, the only change the server counts against the cap.</summary>
    private bool HourlyCounted => _history && _hourly
        && (Point is null || !HourlyInEffect(Point.HistoryEnabled, Point.HourlyHistoryEnabled) || Point.PurgeInProgress);

    private int HourlyElsewhere =>
        HourlyCount - (Point is { HistoryEnabled: true, HourlyHistoryEnabled: true, PurgeInProgress: false } ? 1 : 0);

    private bool HourlyAtCap => Cap is { } cap && HourlyElsewhere >= cap;

    private string HourlyRowId => $"{_uid}-hh-row";

    private string HourlyHelp => _hourly
        ? "Temperature, precipitation and wind are also fetched hour by hour, from the nearest station that measures each "
          + "of them every hour — it can be farther away than the daily one. The last 7 days are checked again every 6 hours; "
          + (HourlyRequestLimit is { } limit
              ? $"older hours fill in, newest first, up to {limit} requests a day."
              : "older hours fill in, newest first.")
        : Point is { HasObservedHours: true }
            ? "No more hours are fetched. Stored hours stay and are still shown."
            : "Weather history shows this point’s measured weather a value per day.";

    private void OnHourlyChanged(bool value)
    {
        _hourly = value;
        _hourlyError = null;
    }

    /// <summary>
    /// The hourly refusals: the cap's <c>422</c> keeps the switch as set, puts the limit under it and focuses it; a held
    /// cap gate (<c>503 cap-gate-busy</c>) is the dialog's problem alert, every input kept. False for anything else.
    /// </summary>
    private async Task<bool> ShowHourlyProblemAsync(HttpStatusCode status, ApiProblem? problem)
    {
        if (status == HttpStatusCode.UnprocessableEntity && problem?.ErrorFor(HourlyField) is { } message)
        {
            _hourlyError = Cap is { } cap
                ? $"{cap} of {cap} points with hourly history are in use. Turn hourly history off for another point, or raise the limit in System settings → Weather."
                : message;
            await FocusFirstInAsync(HourlyRowId);
            return true;
        }

        if (status == HttpStatusCode.ServiceUnavailable && problem?.Code == "cap-gate-busy")
        {
            _feedProblem = "Another weather point is being switched on right now. Nothing was saved — try again in a moment.";
            await FocusAsync(FeedProblemId);
            return true;
        }

        return false;
    }
}
