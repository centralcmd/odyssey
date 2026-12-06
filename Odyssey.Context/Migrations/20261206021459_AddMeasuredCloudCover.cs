using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Odyssey.Context.Migrations
{
    /// <inheritdoc />
    public partial class AddMeasuredCloudCover : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_WeatherStations_GroupKnown",
                table: "WeatherStations");

            migrationBuilder.AddColumn<string>(
                name: "CloudStationId",
                table: "WeatherObservations",
                type: "varchar(32)",
                maxLength: 32,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<decimal>(
                name: "MeanCloudCoverPct",
                table: "WeatherObservations",
                type: "decimal(4,1)",
                precision: 4,
                scale: 1,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ObservedCloudStationId",
                table: "WeatherDays",
                type: "varchar(32)",
                maxLength: 32,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<decimal>(
                name: "ObservedMeanCloudCoverPct",
                table: "WeatherDays",
                type: "decimal(4,1)",
                precision: 4,
                scale: 1,
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_WeatherStations_GroupKnown",
                table: "WeatherStations",
                sql: "`Group` IN (0, 1, 2, 3)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_WeatherStations_GroupKnown",
                table: "WeatherStations");

            migrationBuilder.DropColumn(
                name: "CloudStationId",
                table: "WeatherObservations");

            migrationBuilder.DropColumn(
                name: "MeanCloudCoverPct",
                table: "WeatherObservations");

            migrationBuilder.DropColumn(
                name: "ObservedCloudStationId",
                table: "WeatherDays");

            migrationBuilder.DropColumn(
                name: "ObservedMeanCloudCoverPct",
                table: "WeatherDays");

            // The cloud-cover stations (group 3) cannot stay under the narrower check.
            migrationBuilder.Sql("DELETE FROM `WeatherStations` WHERE `Group` = 3;");

            migrationBuilder.AddCheckConstraint(
                name: "CK_WeatherStations_GroupKnown",
                table: "WeatherStations",
                sql: "`Group` IN (0, 1, 2)");
        }
    }
}
