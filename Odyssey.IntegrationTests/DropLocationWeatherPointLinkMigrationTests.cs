// EF1002 flags interpolation into raw SQL. Every value interpolated below is a Guid this test generated itself; the
// link is written outside the services on purpose, in a column the model no longer has.
#pragma warning disable EF1002

using Microsoft.EntityFrameworkCore;
using Odyssey.Context;
using Odyssey.Context.Migrations;
using Odyssey.MigrationService;
using Odyssey.Testing.Logging;
using Xunit;

namespace Odyssey.IntegrationTests;

/// <summary>
/// <c>DropLocationWeatherPointLinkAddNearestDistance</c> (issue #665 §11) on real MariaDB: the pre-flight counts the
/// links the nearest-point rule would not reproduce while the column still exists, the migration seeds the cutoff and
/// drops the column, and the pre-flight then reads nothing.
/// </summary>
/// <remarks>A data migration's seam test: remove it in the first PR after the release containing the migration reaches
/// production, keeping only the schema assertion (see the README).</remarks>
[Collection(MariaDbCollection.Name)]
public class DropLocationWeatherPointLinkMigrationTests(MariaDbFixture fixture)
{
    private const string Database = "odyssey_drop_weather_link";
    private const string Before = "AddMeasuredCloudCover";

    [SkippableFact]
    public async Task The_pre_flight_counts_the_links_the_nearest_rule_would_not_reproduce_then_the_column_goes()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        await fixture.CreateDatabaseAtMigrationAsync(Database, Before);

        try
        {
            await using var context = NewContext();
            Assert.False(await MigrationSeam.HasRunAsync(context, CoupledMigrationNames.DropLocationWeatherPointLinkAddNearestDistance));

            var oslo = await PointAsync(context, "Oslo", 59.91273m, forecast: true);
            var nearby = await PointAsync(context, "Nearby", 59.95m, forecast: true);
            var forecastOff = await PointAsync(context, "Boat", 59.912m, forecast: false);

            // Nearest forecast point: reproduced.
            await LinkAsync(context, await PlaceAsync(context, "Kept", 59.9128m), oslo);
            // A further point than the nearest: not reproduced.
            await LinkAsync(context, await PlaceAsync(context, "Further", 59.9128m), nearby);
            // A point with its forecast off is never a forecast match: not reproduced.
            await LinkAsync(context, await PlaceAsync(context, "Off", 59.912m), forecastOff);
            // Beyond the 50 km cutoff from every point: not reproduced.
            await LinkAsync(context, await PlaceAsync(context, "Far", 64.4m), oslo);
            // No coordinates.
            await LinkAsync(context, await PlaceAsync(context, "Bare", null), oslo);
            // Unlinked: not counted at all.
            await PlaceAsync(context, "Unlinked", 59.9128m);

            Assert.Equal((5, 1, 3), await WeatherLinkPreflight.CountAsync(context, CancellationToken.None));

            await MigrationRunner.MigrateAsync(context, CancellationToken.None);

            Assert.True(await MigrationSeam.HasRunAsync(context, CoupledMigrationNames.DropLocationWeatherPointLinkAddNearestDistance));
            Assert.Equal(0L, await MigrationSeam.CountAsync(context,
                "SELECT COUNT(*) FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE() "
                + "AND TABLE_NAME = 'Locations' AND COLUMN_NAME = 'WeatherPointId'"));
            Assert.Equal("50", (await context.SystemSettings.AsNoTracking()
                .SingleAsync(s => s.Key == SystemSettingsKeys.WeatherNearestMaxDistanceKm)).Value);
            Assert.Null(await WeatherLinkPreflight.CountAsync(context, CancellationToken.None));
            Assert.Equal(6, await context.Locations.CountAsync());
        }
        finally
        {
            await DropAsync();
        }
    }

    [SkippableFact]
    public async Task A_replay_after_an_interrupted_run_succeeds_and_the_pre_flight_skips_the_gone_column()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        await fixture.CreateDatabaseAtMigrationAsync(Database, Before);

        try
        {
            await using var context = NewContext();
            await MigrationRunner.MigrateAsync(context, CancellationToken.None);
            // Every statement applied, the history row lost: what MariaDB's implicit DDL commit leaves behind.
            await MigrationSeam.ForgetAsync(context, CoupledMigrationNames.DropLocationWeatherPointLinkAddNearestDistance);

            var logger = new RecordingLogger();
            await WeatherLinkPreflight.LogAsync(context, logger, CancellationToken.None);
            Assert.Empty(logger.Entries);

            await MigrationRunner.MigrateAsync(context, CancellationToken.None);

            Assert.True(await MigrationSeam.HasRunAsync(context, CoupledMigrationNames.DropLocationWeatherPointLinkAddNearestDistance));
            Assert.Equal(1, await context.SystemSettings.CountAsync(s => s.Key == SystemSettingsKeys.WeatherNearestMaxDistanceKm));

            // Not pending any more: the pre-flight reads nothing and says nothing.
            await WeatherLinkPreflight.LogAsync(context, logger, CancellationToken.None);
            Assert.Empty(logger.Entries);
        }
        finally
        {
            await DropAsync();
        }
    }

    [SkippableFact]
    public async Task A_retry_after_a_run_interrupted_before_the_column_drop_completes_it()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        await fixture.CreateDatabaseAtMigrationAsync(Database, Before);

        try
        {
            await using var context = NewContext();
            // The first two statements ran, with an admin-edited cutoff; the index and the column are still there.
            await context.Database.ExecuteSqlRawAsync(
                "INSERT INTO `SystemSettings` (`Key`, `UpdatedAt`, `UpdatedBy`, `Value`) "
                + "VALUES ('WeatherNearestMaxDistanceKm', '2026-12-01 00:00:00', NULL, '30')");
            await context.Database.ExecuteSqlRawAsync(
                "ALTER TABLE `Locations` DROP FOREIGN KEY `FK_Locations_WeatherPoints_WeatherPointId`");

            await MigrationRunner.MigrateAsync(context, CancellationToken.None);

            Assert.True(await MigrationSeam.HasRunAsync(context, CoupledMigrationNames.DropLocationWeatherPointLinkAddNearestDistance));
            Assert.Equal(0L, await MigrationSeam.CountAsync(context, ColumnCount));
            Assert.Equal(0L, await MigrationSeam.CountAsync(context,
                "SELECT COUNT(*) FROM information_schema.STATISTICS WHERE TABLE_SCHEMA = DATABASE() "
                + "AND TABLE_NAME = 'Locations' AND INDEX_NAME = 'IX_Locations_WeatherPointId'"));
            // INSERT IGNORE keeps the value already there.
            Assert.Equal("30", (await context.SystemSettings.AsNoTracking()
                .SingleAsync(s => s.Key == SystemSettingsKeys.WeatherNearestMaxDistanceKm)).Value);
        }
        finally
        {
            await DropAsync();
        }
    }

    [SkippableFact]
    public async Task Down_restores_the_column_empty_with_its_set_null_key_and_removes_the_setting()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        await fixture.CreateDatabaseAtMigrationAsync(Database, Before);

        try
        {
            await using var context = NewContext();
            var oslo = await PointAsync(context, "Oslo", 59.91273m, forecast: true);
            await LinkAsync(context, await PlaceAsync(context, "Linked", 59.9128m), oslo);

            await MigrationRunner.MigrateAsync(context, CancellationToken.None);
            await MigrationSeam.MigrateToAsync(context, Before);

            Assert.False(await MigrationSeam.HasRunAsync(context, CoupledMigrationNames.DropLocationWeatherPointLinkAddNearestDistance));
            Assert.Equal(1L, await MigrationSeam.CountAsync(context, ColumnCount));
            Assert.Equal(0L, await MigrationSeam.CountAsync(context, "SELECT COUNT(*) FROM `Locations` WHERE `WeatherPointId` IS NOT NULL"));
            Assert.Equal("SET NULL", await MigrationSeam.ScalarAsync(context,
                "SELECT DELETE_RULE FROM information_schema.REFERENTIAL_CONSTRAINTS WHERE CONSTRAINT_SCHEMA = DATABASE() "
                + "AND CONSTRAINT_NAME = 'FK_Locations_WeatherPoints_WeatherPointId'"));
            Assert.False(await context.SystemSettings.AnyAsync(s => s.Key == SystemSettingsKeys.WeatherNearestMaxDistanceKm));

            // And up again from the restored shape.
            await MigrationRunner.MigrateAsync(context, CancellationToken.None);
            Assert.Equal(0L, await MigrationSeam.CountAsync(context, ColumnCount));
        }
        finally
        {
            await DropAsync();
        }
    }

    private const string ColumnCount =
        "SELECT COUNT(*) FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE() "
        + "AND TABLE_NAME = 'Locations' AND COLUMN_NAME = 'WeatherPointId'";

    private static async Task<Guid> PointAsync(OdysseyContext context, string name, decimal latitude, bool forecast)
    {
        var id = Guid.NewGuid();
        var now = DateTime.UtcNow;
        // Raw SQL: this runs against the schema before the drop, which lacks columns the current model
        // has gained since (the feed switches of issue #696).
        await context.Database.ExecuteSqlRawAsync(
            "INSERT INTO WeatherPoints (WeatherPointId, Name, ForecastEnabled, HistoryEnabled, IsTracked, CurrentSiteVersion, "
            + "SettingsVersion, EnabledAt, CreatedAt, UpdatedAt) VALUES ({0}, {1}, {2}, 0, 0, 1, {3}, {4}, {4}, {4})",
            id, name, forecast, Guid.NewGuid(), now);
        context.WeatherPointSites.Add(new WeatherPointSite
        {
            WeatherPointId = id,
            SiteVersion = 1,
            Latitude = latitude,
            Longitude = 10.75027m,
            TimeZoneId = "Europe/Oslo",
            AppliedAt = now,
        });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();
        return id;
    }

    private static async Task<Guid> PlaceAsync(OdysseyContext context, string name, decimal? latitude)
    {
        var id = Guid.NewGuid();
        var now = DateTime.UtcNow;
        context.Locations.Add(new Location
        {
            LocationId = id,
            Name = name,
            Latitude = latitude,
            Longitude = latitude is null ? null : 10.75027m,
            TimeZoneId = latitude is null ? null : "Europe/Oslo",
            Source = Odyssey.Dtos.Locations.LocationSource.Manual,
            CreatedAt = now,
            UpdatedAt = now,
        });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();
        return id;
    }

    private static Task LinkAsync(OdysseyContext context, Guid locationId, Guid pointId) =>
        context.Database.ExecuteSqlRawAsync($"UPDATE `Locations` SET `WeatherPointId` = '{pointId}' WHERE `LocationId` = '{locationId}'");

    private async Task DropAsync()
    {
        await using var server = fixture.CreateOdysseyContext();
        await server.Database.ExecuteSqlRawAsync($"DROP DATABASE IF EXISTS `{Database}`");
    }

    private OdysseyContext NewContext() => new(new DbContextOptionsBuilder<OdysseyContext>()
        .UseMySql(fixture.ConnectionStringFor(Database), ServerVersion.AutoDetect(fixture.OdysseyConnectionString))
        .Options);
}
