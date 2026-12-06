using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Odyssey.Context.Migrations
{
    /// <summary>
    /// The data half of the station catalogue (issue #657 §11): a placeholder row per valid station id a point or an
    /// observation already names, then the three station ids on every measured <c>WeatherDays</c> row, copied from the
    /// observation the day was composed from. Both statements are idempotent, so a re-run after an interruption completes
    /// the work without repeating it. A DATA migration: <see cref="Down"/> leaves the rows as they are, and undoing it
    /// means restoring a backup — although the values are derived, and a re-composition rebuilds them.
    /// </summary>
    public partial class BackfillWeatherObservationStations : Migration
    {
        /// <summary>
        /// One placeholder per distinct Frost-shaped id. <c>BINARY</c> makes the match case-sensitive like
        /// <c>WeatherRules.IsStationId</c>, which the default collation is not (A#N3). Static text, no values.
        /// </summary>
        public const string PlaceholdersSql = """
            INSERT IGNORE INTO `WeatherObservationStations` (`StationId`)
            SELECT DISTINCT ids.`StationId` FROM (
                SELECT `StationId` FROM `WeatherStations`
                UNION SELECT `TemperatureStationId` FROM `WeatherObservations`
                UNION SELECT `PrecipitationStationId` FROM `WeatherObservations`
                UNION SELECT `WindStationId` FROM `WeatherObservations`
            ) AS ids
            WHERE ids.`StationId` IS NOT NULL AND ids.`StationId` REGEXP BINARY '^SN[0-9]{1,12}$'
            """;

        /// <summary>
        /// Each measured day takes the ids of the observation it was composed from: same point and date, the day's
        /// observed site version and fetch time. Several such rows were written by one fetch and carry the same ids; the
        /// smallest id is taken for determinism. The <c>IS NULL</c> guard makes it re-runnable.
        /// </summary>
        public const string DayStationsSql = """
            UPDATE `WeatherDays` d
            JOIN `WeatherObservations` o ON o.`WeatherObservationId` = (
                SELECT o2.`WeatherObservationId` FROM `WeatherObservations` o2
                WHERE o2.`WeatherPointId` = d.`WeatherPointId`
                  AND o2.`LocalDate` = d.`LocalDate`
                  AND o2.`SiteVersion` = d.`ObservedSiteVersion`
                  AND o2.`FetchedAtUtc` = d.`ObservedFetchedAtUtc`
                ORDER BY o2.`WeatherObservationId`
                LIMIT 1)
            SET d.`ObservedTemperatureStationId` = o.`TemperatureStationId`,
                d.`ObservedPrecipitationStationId` = o.`PrecipitationStationId`,
                d.`ObservedWindStationId` = o.`WindStationId`
            WHERE d.`ObservedFetchedAtUtc` IS NOT NULL
              AND d.`ObservedTemperatureStationId` IS NULL
              AND d.`ObservedPrecipitationStationId` IS NULL
              AND d.`ObservedWindStationId` IS NULL
            """;

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(PlaceholdersSql);
            migrationBuilder.Sql(DayStationsSql);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Data only: the rows stay. The schema migration's Down drops the table and the columns.
        }
    }
}
