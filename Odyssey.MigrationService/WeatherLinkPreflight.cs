using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Odyssey.Context.Migrations;
using Odyssey.Core.Weather;

namespace Odyssey.MigrationService;

/// <summary>
/// Before <see cref="CoupledMigrationNames.DropLocationWeatherPointLinkAddNearestDistance"/> discards the place → weather
/// point links (issue #665 §11), logs how many of them the nearest-point rule would not reproduce: links on places
/// without coordinates, and links whose point is not the place's nearest forecast point within the shipped cutoff.
/// Counts only — never an id, name or coordinate.
/// </summary>
/// <remarks>
/// Runs only while that migration is pending AND <c>Locations.WeatherPointId</c> still exists, so a re-run after an
/// interrupted migration skips it. The column is no longer mapped, so every read is raw SQL. Read-only and best-effort:
/// a failure is logged and never blocks the migration.
/// </remarks>
public static class WeatherLinkPreflight
{
    /// <summary>The cutoff the counts use: the setting's shipped default, since its row may not exist yet.</summary>
    internal const int CutoffKm = 50;

    public static async Task LogAsync(DbContext dbContext, ILogger logger, CancellationToken cancellationToken)
    {
        if (!dbContext.Database.IsRelational())
        {
            return;
        }

        try
        {
            var pending = await dbContext.Database.GetPendingMigrationsAsync(cancellationToken);
            if (!pending.Any(id => CoupledMigrationNames.Matches(id, CoupledMigrationNames.DropLocationWeatherPointLinkAddNearestDistance)))
            {
                return;
            }

            var counts = await CountAsync(dbContext, cancellationToken);
            if (counts is null)
            {
                return;
            }

            logger.LogInformation(
                "Weather link pre-flight: {Links} place link(s) to weather points will be dropped; {NoCoordinates} on places without coordinates, {NotNearest} not the nearest forecast point within {CutoffKm} km.",
                counts.Value.Links, counts.Value.NoCoordinates, counts.Value.NotNearest, CutoffKm);
        }
        catch (Exception ex) when (ex is DbException or InvalidOperationException)
        {
            logger.LogWarning(ex, "Weather link pre-flight could not count the place links; the migration continues.");
        }
    }

    /// <summary>The three counts, or null when the column is already gone.</summary>
    internal static async Task<(int Links, int NoCoordinates, int NotNearest)?> CountAsync(
        DbContext dbContext, CancellationToken cancellationToken)
    {
        await dbContext.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            var connection = dbContext.Database.GetDbConnection();
            if (!await ColumnExistsAsync(connection, cancellationToken))
            {
                return null;
            }

            var links = new List<(decimal? Latitude, decimal? Longitude, string? TimeZoneId, Guid PointId)>();
            await using (var command = connection.CreateCommand())
            {
                command.CommandText = """
                    SELECT Latitude, Longitude, TimeZoneId, WeatherPointId
                    FROM Locations
                    WHERE WeatherPointId IS NOT NULL
                    """;
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    links.Add((
                        reader.IsDBNull(0) ? null : reader.GetDecimal(0),
                        reader.IsDBNull(1) ? null : reader.GetDecimal(1),
                        reader.IsDBNull(2) ? null : reader.GetString(2),
                        AsGuid(reader.GetValue(3))));
                }
            }

            if (links.Count == 0)
            {
                return (0, 0, 0);
            }

            var candidates = new List<WeatherCandidate>();
            await using (var command = connection.CreateCommand())
            {
                command.CommandText = """
                    SELECT p.WeatherPointId, s.Latitude, s.Longitude, p.ForecastEnabled
                    FROM WeatherPoints p
                    JOIN WeatherPointSites s ON s.WeatherPointId = p.WeatherPointId AND s.SiteVersion = p.CurrentSiteVersion
                    WHERE p.PurgeStartedAt IS NULL
                    """;
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    candidates.Add(new WeatherCandidate(
                        AsGuid(reader.GetValue(0)), string.Empty, reader.GetDecimal(1), reader.GetDecimal(2), string.Empty,
                        reader.GetBoolean(3), HistoryEnabled: false, IsTracked: false, HasMeasuredHistory: false));
                }
            }

            var noCoordinates = 0;
            var notNearest = 0;
            foreach (var link in links)
            {
                if (link.Latitude is not { } lat || link.Longitude is not { } lon || link.TimeZoneId is null)
                {
                    noCoordinates++;
                    continue;
                }

                var nearest = NearestWeatherPoint.Nearest(lat, lon, candidates, CutoffKm, WeatherDataKind.Forecast);
                if (nearest?.Point.WeatherPointId != link.PointId)
                {
                    notNearest++;
                }
            }

            return (links.Count, noCoordinates, notNearest);
        }
        finally
        {
            await dbContext.Database.CloseConnectionAsync();
        }
    }

    private static async Task<bool> ColumnExistsAsync(DbConnection connection, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT COUNT(*) FROM information_schema.COLUMNS
            WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'Locations' AND COLUMN_NAME = 'WeatherPointId'
            """;
        return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken), System.Globalization.CultureInfo.InvariantCulture) > 0;
    }

    private static Guid AsGuid(object value) => value is Guid guid ? guid : Guid.Parse(Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)!);
}
