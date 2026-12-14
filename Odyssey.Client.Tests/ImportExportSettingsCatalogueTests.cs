using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// The import/export rows of the settings catalogue and the import-limits fallback (issue #343 follow-ups),
/// read from the catalogue object itself rather than its source.
/// </summary>
public class ImportExportSettingsCatalogueTests
{
    [Theory]
    [InlineData("calendarIcsMaxExportEvents")]
    [InlineData("taskIcsMaxExportTasks")]
    public void Every_export_count_SettingItem_omits_a_max_below_the_shared_capacity_ceiling(string key)
    {
        var item = Assert.Single(Odyssey.Client.Pages.Admin.SettingsPage.AllItems, i => i.Key == key);

        Assert.Equal(1_000_000, item.Max);
    }

    [Theory]
    [InlineData("contactVCardMaxExportMegabytes")]
    [InlineData("calendarIcsMaxExportMegabytes")]
    [InlineData("taskIcsMaxExportTasks")]
    [InlineData("taskIcsMaxExportMegabytes")]
    [InlineData("journalIcsMaxExportMegabytes")]
    public void Settings_catalog_contains_the_new_export_limit_key(string key)
    {
        Assert.Single(Odyssey.Client.Pages.Admin.SettingsPage.AllItems, i => i.Key == key);
    }

    /// <summary>
    /// The calendar link cap is withheld from the fallback (issue #521 v3 §E): with no live value a dialog pre-checks
    /// nothing rather than an invented cap the administrator may have lowered.
    /// </summary>
    [Fact]
    public void The_import_limits_fallback_carries_no_calendar_link_cap()
    {
        Assert.Null(Odyssey.Client.Services.ImportLimitsCache.Fallback.CalendarEventMaxLinksPerKind);
    }
}
