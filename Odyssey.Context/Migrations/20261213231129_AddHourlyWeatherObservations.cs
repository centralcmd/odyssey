using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Odyssey.Context.Migrations
{
    /// <inheritdoc />
    public partial class AddHourlyWeatherObservations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateOnly>(
                name: "HourlyBudgetDateUtc",
                table: "WeatherPointSchedules",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "HourlyCheckedAtUtc",
                table: "WeatherPointSchedules",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "HourlyChunkCeilingDays",
                table: "WeatherPointSchedules",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "HourlyChunkDays",
                table: "WeatherPointSchedules",
                type: "int",
                nullable: false,
                defaultValue: 7);

            migrationBuilder.AddColumn<int>(
                name: "HourlyConsecutiveFailures",
                table: "WeatherPointSchedules",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "HourlyFailureKind",
                table: "WeatherPointSchedules",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "HourlyRequestsUsed",
                table: "WeatherPointSchedules",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTime>(
                name: "NextHourlyFetchAfterUtc",
                table: "WeatherPointSchedules",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "HourlyHistoryEnabled",
                table: "WeatherPoints",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTime>(
                name: "HourlyHistoryEnabledAt",
                table: "WeatherPoints",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "WeatherCapGates",
                columns: table => new
                {
                    Name = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WeatherCapGates", x => x.Name);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "WeatherHourlyStationCandidates",
                columns: table => new
                {
                    WeatherPointId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    Group = table.Column<int>(type: "int", nullable: false),
                    StationId = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Name = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    DistanceKm = table.Column<decimal>(type: "decimal(5,1)", precision: 5, scale: 1, nullable: false),
                    AltitudeMeters = table.Column<int>(type: "int", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WeatherHourlyStationCandidates", x => new { x.WeatherPointId, x.Group, x.StationId });
                    table.CheckConstraint("CK_WeatherHourlyStationCandidates_GroupKnown", "`Group` IN (0, 1, 2)");
                    table.ForeignKey(
                        name: "FK_WeatherHourlyStationCandidates_WeatherPoints_WeatherPointId",
                        column: x => x.WeatherPointId,
                        principalTable: "WeatherPoints",
                        principalColumn: "WeatherPointId",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "WeatherHourlyStations",
                columns: table => new
                {
                    WeatherPointId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    Group = table.Column<int>(type: "int", nullable: false),
                    StationId = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Name = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    DistanceKm = table.Column<decimal>(type: "decimal(5,1)", precision: 5, scale: 1, nullable: true),
                    AltitudeMeters = table.Column<int>(type: "int", nullable: true),
                    SameAsDaily = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    ResolvedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WeatherHourlyStations", x => new { x.WeatherPointId, x.Group });
                    table.CheckConstraint("CK_WeatherHourlyStations_GroupKnown", "`Group` IN (0, 1, 2)");
                    table.ForeignKey(
                        name: "FK_WeatherHourlyStations_WeatherPoints_WeatherPointId",
                        column: x => x.WeatherPointId,
                        principalTable: "WeatherPoints",
                        principalColumn: "WeatherPointId",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "WeatherObservationHourCoverages",
                columns: table => new
                {
                    WeatherPointId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    SiteVersion = table.Column<int>(type: "int", nullable: false),
                    FromDate = table.Column<DateOnly>(type: "date", nullable: false),
                    ToDate = table.Column<DateOnly>(type: "date", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WeatherObservationHourCoverages", x => new { x.WeatherPointId, x.SiteVersion, x.FromDate });
                    table.CheckConstraint("CK_WeatherObservationHourCoverages_Order", "`ToDate` >= `FromDate`");
                    table.ForeignKey(
                        name: "FK_WeatherObservationHourCoverages_WeatherPoints_WeatherPointId",
                        column: x => x.WeatherPointId,
                        principalTable: "WeatherPoints",
                        principalColumn: "WeatherPointId",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "WeatherObservationHours",
                columns: table => new
                {
                    WeatherPointId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    HourUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    SiteVersion = table.Column<int>(type: "int", nullable: false),
                    TemperatureStationId = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    PrecipitationStationId = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    WindStationId = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    AirTemperatureC = table.Column<decimal>(type: "decimal(4,1)", precision: 4, scale: 1, nullable: true),
                    PrecipitationMm = table.Column<decimal>(type: "decimal(5,1)", precision: 5, scale: 1, nullable: true),
                    WindSpeedMps = table.Column<decimal>(type: "decimal(4,1)", precision: 4, scale: 1, nullable: true),
                    MaxWindGustMps = table.Column<decimal>(type: "decimal(4,1)", precision: 4, scale: 1, nullable: true),
                    FetchedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WeatherObservationHours", x => new { x.WeatherPointId, x.HourUtc, x.SiteVersion });
                    table.CheckConstraint("CK_WeatherObservationHours_Gust", "`MaxWindGustMps` IS NULL OR `MaxWindGustMps` BETWEEN 0 AND 120");
                    table.CheckConstraint("CK_WeatherObservationHours_OnTheHour", "MINUTE(`HourUtc`) = 0 AND SECOND(`HourUtc`) = 0");
                    table.CheckConstraint("CK_WeatherObservationHours_Precipitation", "`PrecipitationMm` IS NULL OR `PrecipitationMm` BETWEEN 0 AND 500");
                    table.CheckConstraint("CK_WeatherObservationHours_Temperature", "`AirTemperatureC` IS NULL OR `AirTemperatureC` BETWEEN -90 AND 60");
                    table.CheckConstraint("CK_WeatherObservationHours_WindSpeed", "`WindSpeedMps` IS NULL OR `WindSpeedMps` BETWEEN 0 AND 120");
                    table.ForeignKey(
                        name: "FK_WeatherObservationHours_WeatherPoints_WeatherPointId",
                        column: x => x.WeatherPointId,
                        principalTable: "WeatherPoints",
                        principalColumn: "WeatherPointId",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "WeatherProviderPauses",
                columns: table => new
                {
                    Provider = table.Column<string>(type: "varchar(16)", maxLength: 16, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    PausedUntilUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    Reason = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WeatherProviderPauses", x => x.Provider);
                    table.CheckConstraint("CK_WeatherProviderPauses_Reason", "`Reason` = 3");
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.InsertData(
                table: "SystemSettings",
                columns: new[] { "Key", "UpdatedAt", "UpdatedBy", "Value" },
                values: new object[] { "WeatherHourlyDailyRequestLimit", new DateTime(2000, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null, "48" });

            migrationBuilder.AddCheckConstraint(
                name: "CK_WeatherPointSchedules_HourlyChunk",
                table: "WeatherPointSchedules",
                sql: "`HourlyChunkDays` BETWEEN 1 AND 31 AND `HourlyRequestsUsed` >= 0 AND `HourlyConsecutiveFailures` >= 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "WeatherCapGates");

            migrationBuilder.DropTable(
                name: "WeatherHourlyStationCandidates");

            migrationBuilder.DropTable(
                name: "WeatherHourlyStations");

            migrationBuilder.DropTable(
                name: "WeatherObservationHourCoverages");

            migrationBuilder.DropTable(
                name: "WeatherObservationHours");

            migrationBuilder.DropTable(
                name: "WeatherProviderPauses");

            migrationBuilder.DropCheckConstraint(
                name: "CK_WeatherPointSchedules_HourlyChunk",
                table: "WeatherPointSchedules");

            migrationBuilder.DeleteData(
                table: "SystemSettings",
                keyColumn: "Key",
                keyValue: "WeatherHourlyDailyRequestLimit");

            migrationBuilder.DropColumn(
                name: "HourlyBudgetDateUtc",
                table: "WeatherPointSchedules");

            migrationBuilder.DropColumn(
                name: "HourlyCheckedAtUtc",
                table: "WeatherPointSchedules");

            migrationBuilder.DropColumn(
                name: "HourlyChunkCeilingDays",
                table: "WeatherPointSchedules");

            migrationBuilder.DropColumn(
                name: "HourlyChunkDays",
                table: "WeatherPointSchedules");

            migrationBuilder.DropColumn(
                name: "HourlyConsecutiveFailures",
                table: "WeatherPointSchedules");

            migrationBuilder.DropColumn(
                name: "HourlyFailureKind",
                table: "WeatherPointSchedules");

            migrationBuilder.DropColumn(
                name: "HourlyRequestsUsed",
                table: "WeatherPointSchedules");

            migrationBuilder.DropColumn(
                name: "NextHourlyFetchAfterUtc",
                table: "WeatherPointSchedules");

            migrationBuilder.DropColumn(
                name: "HourlyHistoryEnabled",
                table: "WeatherPoints");

            migrationBuilder.DropColumn(
                name: "HourlyHistoryEnabledAt",
                table: "WeatherPoints");
        }
    }
}
