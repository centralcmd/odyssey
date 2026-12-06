using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Odyssey.Context.Migrations
{
    /// <inheritdoc />
    public partial class AddWeatherObservationStations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ObservedPrecipitationStationId",
                table: "WeatherDays",
                type: "varchar(32)",
                maxLength: 32,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "ObservedTemperatureStationId",
                table: "WeatherDays",
                type: "varchar(32)",
                maxLength: 32,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "ObservedWindStationId",
                table: "WeatherDays",
                type: "varchar(32)",
                maxLength: 32,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "WeatherObservationStations",
                columns: table => new
                {
                    StationId = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Name = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Municipality = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Latitude = table.Column<decimal>(type: "decimal(6,3)", precision: 6, scale: 3, nullable: true),
                    Longitude = table.Column<decimal>(type: "decimal(7,3)", precision: 7, scale: 3, nullable: true),
                    AltitudeMeters = table.Column<int>(type: "int", nullable: true),
                    FetchedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    LastFailedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WeatherObservationStations", x => x.StationId);
                    table.CheckConstraint("CK_WeatherObservationStations_Placeholder", "`FetchedAtUtc` IS NOT NULL OR (`Name` IS NULL AND `Municipality` IS NULL AND `Latitude` IS NULL AND `Longitude` IS NULL AND `AltitudeMeters` IS NULL)");
                    table.CheckConstraint("CK_WeatherObservationStations_Position", "(`Latitude` IS NULL AND `Longitude` IS NULL) OR (`Latitude` IS NOT NULL AND `Longitude` IS NOT NULL AND `Latitude` BETWEEN -90 AND 90 AND `Longitude` BETWEEN -180 AND 180)");
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_WeatherObservationStations_FetchedAtUtc_LastFailedAtUtc_Stat~",
                table: "WeatherObservationStations",
                columns: new[] { "FetchedAtUtc", "LastFailedAtUtc", "StationId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "WeatherObservationStations");

            migrationBuilder.DropColumn(
                name: "ObservedPrecipitationStationId",
                table: "WeatherDays");

            migrationBuilder.DropColumn(
                name: "ObservedTemperatureStationId",
                table: "WeatherDays");

            migrationBuilder.DropColumn(
                name: "ObservedWindStationId",
                table: "WeatherDays");
        }
    }
}
