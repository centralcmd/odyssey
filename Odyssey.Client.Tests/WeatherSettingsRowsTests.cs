using Bunit;
using Odyssey.Client.Pages;
using Odyssey.Dtos.Application;
using Xunit;
using static Odyssey.Client.Tests.SettingsPageHarness;
using Odyssey.Client.Pages.Admin;

namespace Odyssey.Client.Tests;

/// <summary>
/// Issue #388 AC 17: System settings → Weather names points, not locations, and the scheduled-points cap is the
/// value the server serves.
/// </summary>
public class WeatherSettingsRowsTests
{
    [Fact]
    public async Task The_weather_card_shows_the_renamed_rows_with_the_cap_read_from_settings()
    {
        await using var ctx = NewPageContext(SettingsClient(new SystemSettingsDto { WeatherMaxTrackedPoints = 7 }).Object);

        var page = ctx.Render<SettingsPage>();

        Assert.Equal("Points on a schedule", page.Find("#ss-ttl-weatherMaxTrackedPoints").TextContent.Trim());
        Assert.Equal("Household default weather point", page.Find("#ss-ttl-weatherDefaultPointId").TextContent.Trim());
        Assert.Equal("7", page.Find("#ss-in-weatherMaxTrackedPoints").GetAttribute("value"));
        Assert.Equal(
            ["weatherMaxTrackedPoints", "weatherDefaultPointId"],
            SettingsPage.Sections.Single(s => s.Group == "Weather").Items
                .Where(i => i.Title is "Points on a schedule" or "Household default weather point").Select(i => i.Key));
        Assert.DoesNotContain("weather location", page.Markup, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Issue #668 §3.8: the nearest-point cutoff is a km number row whose bounds are the server's declaration.</summary>
    [Fact]
    public async Task The_nearest_point_row_shows_the_served_cutoff_in_km_with_the_shared_bounds()
    {
        await using var ctx = NewPageContext(SettingsClient(new SystemSettingsDto { WeatherNearestMaxDistanceKm = 35 }).Object);

        var page = ctx.Render<SettingsPage>();

        Assert.Equal("Nearest point within", page.Find("#ss-ttl-weatherNearestMaxDistanceKm").TextContent.Trim());
        Assert.Equal("35", page.Find("#ss-in-weatherNearestMaxDistanceKm").GetAttribute("value"));
        var item = SettingsPage.Sections.Single(s => s.Group == "Weather").Items.Single(i => i.Key == "weatherNearestMaxDistanceKm");
        Assert.Equal("km", item.Unit);
        Assert.Equal(Odyssey.Dtos.SystemSettingsBounds.WeatherNearestMaxDistanceKmMin, item.Min);
        Assert.Equal(Odyssey.Dtos.SystemSettingsBounds.WeatherNearestMaxDistanceKmMax, item.Max);
        Assert.Equal(SettingsPage.SettingControl.Number, item.Control);
    }
}
