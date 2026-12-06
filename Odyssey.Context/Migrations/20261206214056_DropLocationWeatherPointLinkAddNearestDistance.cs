using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Odyssey.Context.Migrations
{
    /// <inheritdoc />
    public partial class DropLocationWeatherPointLinkAddNearestDistance : Migration
    {
        /// <inheritdoc />
        /// <remarks>
        /// Issue #665 §11. The setting row goes in first, so a run interrupted after it (MariaDB commits DDL implicitly)
        /// leaves the readers on a seeded cutoff. The link is discarded: places pick their nearest point at read time.
        /// <see cref="Down"/> restores the column EMPTY, with its <c>SET NULL</c> key — the links come back only from a
        /// backup.
        /// </remarks>
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Every statement is idempotent on purpose. MariaDB commits DDL implicitly, so a run interrupted part-way
            // leaves the earlier statements applied, and MigrationRunner's drift guard only detects objects a migration
            // CREATES. A retry must therefore skip whatever already happened rather than fail on it (issue #665).
            migrationBuilder.Sql(
                "INSERT IGNORE INTO `SystemSettings` (`Key`, `UpdatedAt`, `UpdatedBy`, `Value`) "
                + "VALUES ('WeatherNearestMaxDistanceKm', '2000-01-01 00:00:00', NULL, '50');");

            migrationBuilder.Sql(
                "ALTER TABLE `Locations` DROP FOREIGN KEY IF EXISTS `FK_Locations_WeatherPoints_WeatherPointId`;");

            migrationBuilder.Sql("DROP INDEX IF EXISTS `IX_Locations_WeatherPointId` ON `Locations`;");

            migrationBuilder.Sql("ALTER TABLE `Locations` DROP COLUMN IF EXISTS `WeatherPointId`;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteData(
                table: "SystemSettings",
                keyColumn: "Key",
                keyValue: "WeatherNearestMaxDistanceKm");

            migrationBuilder.AddColumn<Guid>(
                name: "WeatherPointId",
                table: "Locations",
                type: "char(36)",
                nullable: true,
                collation: "ascii_general_ci");

            migrationBuilder.CreateIndex(
                name: "IX_Locations_WeatherPointId",
                table: "Locations",
                column: "WeatherPointId");

            migrationBuilder.AddForeignKey(
                name: "FK_Locations_WeatherPoints_WeatherPointId",
                table: "Locations",
                column: "WeatherPointId",
                principalTable: "WeatherPoints",
                principalColumn: "WeatherPointId",
                onDelete: ReferentialAction.SetNull);
        }
    }
}
