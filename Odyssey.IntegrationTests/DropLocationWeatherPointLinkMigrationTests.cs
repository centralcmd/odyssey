// EF1002 flags interpolation into raw SQL. Every value interpolated below is a Guid this test generated itself; the
// link is written outside the services on purpose, in a column the model no longer has.
#pragma warning disable EF1002

using Microsoft.EntityFrameworkCore;
using Odyssey.Context;
using Odyssey.Context.Migrations;
using Odyssey.MigrationService;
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

    private static async Task<Guid> PointAsync(OdysseyContext context, string name, decimal latitude, bool forecast)
    {
        var id = Guid.NewGuid();
        var now = DateTime.UtcNow;
        context.WeatherPoints.Add(new WeatherPoint
        {
            WeatherPointId = id,
            Name = name,
            ForecastEnabled = forecast,
            HistoryEnabled = false,
            CurrentSiteVersion = 1,
            SettingsVersion = Guid.NewGuid(),
            EnabledAt = now,
            CreatedAt = now,
            UpdatedAt = now,
        });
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
            Source = Odyssey.Dtos.Journal.LocationSource.Manual,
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
