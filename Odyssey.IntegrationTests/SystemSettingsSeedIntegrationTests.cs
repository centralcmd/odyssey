using Microsoft.EntityFrameworkCore;
using Odyssey.Context;
using Odyssey.Dtos;
using Xunit;

namespace Odyssey.IntegrationTests;

/// <summary>
/// Real-engine coverage for the <c>SystemSettings</c> seed on a fresh database.
///
/// <para>
/// The migration history was squashed to a single <c>InitialCreate</c> per context, so there is no
/// longer a step-wise upgrade to verify — every install is a fresh one. What still matters, and what
/// this asserts, is that the seed the migration emits agrees with the compiled catalogue: the row set
/// must be exactly <see cref="SystemSettingsKeys.AllKeys"/>, and each value must equal the
/// <see cref="SystemSettingsDefaults"/> constant rather than a literal restated here, so a seed that
/// drifts from the compiled default fails here instead of in production.
/// </para>
///
/// <para>
/// <c>UpdatedBy</c> is asserted null across the board. That null is load-bearing: it marks a row as
/// never having been owned by an administrator, which is how the "last changed by" line renders.
/// </para>
/// </summary>
[Collection(MariaDbSharedDatabaseCollection.Name)]
public class SystemSettingsSeedIntegrationTests(MariaDbFixture fixture)
{
    private const string Database = "odyssey_system_settings_seed";

    /// <summary>
    /// Spot-checks that carry a behavioural contract beyond "a row exists": the Contracts windows
    /// replace a client <c>const 45</c>, so a drifting seed silently changes what every deployment's
    /// Contracts page shows.
    ///
    /// <para>
    /// The four mail transport rows are here for a sharper reason (issue #8, AC 17). Two of them seed
    /// the EMPTY STRING, and that empty value is the whole contract: there is no configuration to adopt
    /// from and no environment fallback, so an empty host is not a placeholder awaiting a carry-over
    /// step — it IS the shipped state, and it means a fresh deployment sends no mail until an
    /// administrator configures a relay. A seed that quietly grew a default host would reverse that
    /// without anything else noticing.
    /// </para>
    /// </summary>
    private static readonly (string Key, string Value)[] ExpectedRows =
    [
        (SystemSettingsKeys.EmailSmtpHost, SystemSettingsDefaults.EmailSmtpHost),
        (SystemSettingsKeys.EmailSmtpPort, $"{SystemSettingsDefaults.EmailSmtpPort}"),
        (SystemSettingsKeys.EmailUseStartTls, SystemSettingsDefaults.EmailUseStartTls ? "true" : "false"),
        (SystemSettingsKeys.EmailClientBaseUrl, SystemSettingsDefaults.EmailClientBaseUrl),
        // The Contracts windows: the ending-soon window replaces a client `const 45` and is SERVED to
        // the page, which interpolates it into a row label, so a drifting seed would caption one
        // number while the server counted by another.
        (SystemSettingsKeys.ContractEndingWindowDays,
            $"{SystemSettingsDefaults.ContractEndingWindowDays}"),
        (SystemSettingsKeys.ContractChargeWindowDays,
            $"{SystemSettingsDefaults.ContractChargeWindowDays}"),
        (SystemSettingsKeys.ContractMaxSummaryCharges,
            $"{SystemSettingsDefaults.ContractMaxSummaryCharges}"),
        (SystemSettingsKeys.ContractMaxSmartTagsPerContract,
            $"{SystemSettingsDefaults.ContractMaxSmartTagsPerContract}"),
        (SystemSettingsKeys.PropertyMaxSmartTagsPerProperty,
            $"{SystemSettingsDefaults.PropertyMaxSmartTagsPerProperty}"),
        // Weather (issue #348): an empty contact means nothing is fetched until an administrator sets one.
        (SystemSettingsKeys.WeatherUserAgentContact, SystemSettingsDefaults.WeatherUserAgentContact),
        (SystemSettingsKeys.WeatherRefreshIntervalMinutes, $"{SystemSettingsDefaults.WeatherRefreshIntervalMinutes}"),
        (SystemSettingsKeys.WeatherMaxTrackedPoints, $"{SystemSettingsDefaults.WeatherMaxTrackedPoints}"),
        // Issue #665: the nearest weather point cutoff, seeded by the migration that dropped the manual link.
        (SystemSettingsKeys.WeatherNearestMaxDistanceKm, $"{SystemSettingsDefaults.WeatherNearestMaxDistanceKm}"),
        (SystemSettingsKeys.WeatherDefaultPointId, SystemSettingsDefaults.WeatherDefaultPointId),
        (SystemSettingsKeys.ExchangeRateHistoryStartDate, SystemSettingsDefaults.ExchangeRateHistoryStartDate),
        (SystemSettingsKeys.ExchangeRateSyncIntervalHours,
            $"{SystemSettingsDefaults.ExchangeRateSyncIntervalHours}"),
        (SystemSettingsKeys.FileStorageDeletionGraceHours,
            $"{SystemSettingsDefaults.FileStorageDeletionGraceHours}"),
        (SystemSettingsKeys.JobRunRetentionDays, $"{SystemSettingsDefaults.JobRunRetentionDays}"),
        (SystemSettingsKeys.InstrumentPriceStaleAfterDays, $"{SystemSettingsDefaults.InstrumentPriceStaleAfterDays}"),
        (SystemSettingsKeys.InstrumentPriceSyncIntervalHours, $"{SystemSettingsDefaults.InstrumentPriceSyncIntervalHours}"),
        (SystemSettingsKeys.InstrumentPriceSyncHistoryDays, $"{SystemSettingsDefaults.InstrumentPriceSyncHistoryDays}"),
        // Calendar .ics (issue #516 AC 6): a fresh database seeds unlimited counts and the 10 GB sizes. The fast
        // tiers read an absent row as the compiled default, so only this tier would see the seed drift.
        (SystemSettingsKeys.CalendarIcsMaxExportEvents, SystemSettingsDefaults.CalendarIcsMaxExportEvents),
        (SystemSettingsKeys.CalendarIcsMaxImportEvents, SystemSettingsDefaults.CalendarIcsMaxImportEvents),
        (SystemSettingsKeys.CalendarIcsMaxImportMegabytes, $"{SystemSettingsDefaults.CalendarIcsMaxImportMegabytes}"),
        (SystemSettingsKeys.CalendarIcsMaxExportMegabytes, $"{SystemSettingsDefaults.CalendarIcsMaxExportMegabytes}"),
        // Task and journal .ics: the same unlimited counts and 10 GB sizes, which RaiseTaskIcsLimits and
        // RaiseJournalIcsLimits moved the rows to.
        (SystemSettingsKeys.TaskIcsMaxExportTasks, SystemSettingsDefaults.TaskIcsMaxExportTasks),
        (SystemSettingsKeys.TaskIcsMaxImportTasks, SystemSettingsDefaults.TaskIcsMaxImportTasks),
        (SystemSettingsKeys.TaskIcsMaxImportMegabytes, $"{SystemSettingsDefaults.TaskIcsMaxImportMegabytes}"),
        (SystemSettingsKeys.TaskIcsMaxExportMegabytes, $"{SystemSettingsDefaults.TaskIcsMaxExportMegabytes}"),
        (SystemSettingsKeys.JournalIcsMaxExportRows, SystemSettingsDefaults.JournalIcsMaxExportRows),
        (SystemSettingsKeys.JournalIcsMaxImportEntries, SystemSettingsDefaults.JournalIcsMaxImportEntries),
        (SystemSettingsKeys.JournalIcsMaxImportMegabytes, $"{SystemSettingsDefaults.JournalIcsMaxImportMegabytes}"),
        (SystemSettingsKeys.JournalIcsMaxExportMegabytes, $"{SystemSettingsDefaults.JournalIcsMaxExportMegabytes}"),
        // Calendar event links (issue #521 §4): the seed restates the cap as a literal, so pin it to the constant.
        (SystemSettingsKeys.CalendarEventMaxLinksPerKind, $"{SystemSettingsDefaults.CalendarEventMaxLinksPerKind}"),
    ];

    [SkippableFact]
    public async Task A_fresh_database_carries_every_known_key()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        await fixture.CreateMigratedDatabaseAsync(Database);

        await using (var context = new OdysseyContext(ApplicationOptions()))
        {
            var rows = await context.SystemSettings.AsNoTracking().ToDictionaryAsync(row => row.Key, row => row);

            // 62 before issue #8, +4 for the mail transport and the public link origin, +1 for the
            // insurance link cap (issue #27), +1 for the per-contract term cap (issue #135), +3 for the
            // Contracts summary windows and its next-charge row cap, +1 for the per-contract smart-tag
            // cap (issue #166), then -3 when the standalone subscriptions feature was removed and its
            // migration deleted the three summary-limit rows, and -5 when the standalone
            // insurance-policy feature went the same way, then +1 for the per-property smart-tag cap
            // (issue #167), then +4 for weather (issue #348), then +2 for the exchange-rate sync start
            // date and interval (issue #349), then +1 for the file-storage deletion grace (issue #346), then +1
            // for the background-job run retention (issue #409), then +2 -1 for the two prompt-guidance
            // rows and the retired match-vocabulary cap (issue #433), then +3 for instrument prices (issue #446),
            // then +9 for the news reader (issue #470), then +2 for the OPML import caps (issue #508), then +1 for
            // the per-kind calendar event link cap (issue #521), then +4 for podcasts (issue #556), then +2 for AI recipe
            // import's switch and retention period (issue #602), then +1 for the full-article extraction page-size cap
            // and +2 for AI extraction's switch and day cap (issue #605), then +1 for the per-fetch item cap, then +1 for
            // the nearest-weather-point cutoff (issue #665), then +4 for the weather feeds (issue #696).
            Assert.Equal(104, rows.Count);
            Assert.Equal(SystemSettingsKeys.AllKeys.OrderBy(key => key), rows.Keys.OrderBy(key => key));

            foreach (var (key, value) in ExpectedRows)
            {
                Assert.Equal(value, rows[key].Value);
            }

            Assert.All(rows.Values, row => Assert.Null(row.UpdatedBy));
        }

        await DropDatabaseAsync();
    }

    private async Task DropDatabaseAsync()
    {
        await using var admin = AdminContext();

        await admin.Database.ExecuteSqlRawAsync($"DROP DATABASE IF EXISTS `{Database}`");
    }

    private OdysseyContext AdminContext() =>
        new(new DbContextOptionsBuilder<OdysseyContext>()
            .UseMySql(
                fixture.OdysseyConnectionString,
                ServerVersion.AutoDetect(fixture.OdysseyConnectionString))
            .Options);

    private DbContextOptions<OdysseyContext> ApplicationOptions()
    {
        var connection = fixture.ConnectionStringFor(Database);
        return new DbContextOptionsBuilder<OdysseyContext>()
            .UseMySql(connection, ServerVersion.AutoDetect(connection)).Options;
    }
}
