using Odyssey.Client.Services;

namespace Odyssey.Client.Pages.Dashboards;

/// <summary>
/// The dashboard a widget sits on (design system, docs/components-dashboards.md). Every content module has one;
/// a widget placed on two dashboards keeps its settings for each apart.
/// </summary>
public enum DashboardKind
{
    Finance,
    Journal,
    Library,

    /// <summary>
    /// Not a dashboard: the Weather points page, whose records reuse the Journal dashboard's weather widgets fixed to the
    /// record's point. Their settings are kept for the page, apart from the Journal dashboard's.
    /// </summary>
    WeatherPoints,
}

/// <summary>Where a dashboard widget keeps its settings in the reader's page state.</summary>
public static class DashboardPageState
{
    /// <summary>The dashboard's route segment and key prefix: <c>finance</c>, <c>journal</c>, <c>library</c> or <c>weather-points</c>.</summary>
    public static string Slug(this DashboardKind dashboard) => dashboard switch
    {
        DashboardKind.Finance => "finance",
        DashboardKind.Journal => "journal",
        DashboardKind.Library => "library",
        DashboardKind.WeatherPoints => "weather-points",
        _ => throw new ArgumentOutOfRangeException(nameof(dashboard), dashboard, null),
    };

    /// <summary>A widget's key on one dashboard: <c>&lt;dashboard&gt;-dashboard-&lt;widget&gt;-page</c>.</summary>
    public static string Key(DashboardKind dashboard, string widget) => $"{dashboard.Slug()}-dashboard-{widget}-page";

    /// <summary>The same widget's key on the single dashboard these replaced: <c>home-&lt;widget&gt;-page</c>.</summary>
    public static string LegacyKey(string widget) => $"home-{widget}-page";

    /// <summary>
    /// A widget's kept settings on <paramref name="dashboard"/>. With none kept there yet, the old single dashboard's
    /// value for the same widget is read and copied forward once, so nobody loses a setting; every save goes under the
    /// new key only.
    /// </summary>
    public static Task<T?> LoadWidgetAsync<T>(this IPageStateService pageState, DashboardKind dashboard, string widget)
        where T : class =>
        dashboard == DashboardKind.WeatherPoints
            // The old single dashboard never held the Weather points page's widgets: nothing to copy forward.
            ? pageState.LoadAsync<T>(Key(dashboard, widget))
            : pageState.LoadWithFallbackAsync<T>(Key(dashboard, widget), LegacyKey(widget));

    /// <summary>
    /// Reads <paramref name="key"/>, falling back to <paramref name="legacyKey"/> when nothing is kept under it. A value
    /// found only under the old key is copied forward to the new one, so the next load reads one key; the old key is
    /// never written.
    /// </summary>
    public static async Task<T?> LoadWithFallbackAsync<T>(this IPageStateService pageState, string key, string legacyKey)
        where T : class
    {
        if (await pageState.LoadAsync<T>(key) is { } kept)
        {
            return kept;
        }

        var legacy = await pageState.LoadAsync<T>(legacyKey);
        if (legacy is not null)
        {
            pageState.QueueSave(key, legacy);
        }

        return legacy;
    }
}
