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
            migrationBuilder.InsertData(
                table: "SystemSettings",
                columns: new[] { "Key", "UpdatedAt", "UpdatedBy", "Value" },
                values: new object[] { "WeatherNearestMaxDistanceKm", new DateTime(2000, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null, "50" });

            migrationBuilder.DropForeignKey(
                name: "FK_Locations_WeatherPoints_WeatherPointId",
                table: "Locations");

            migrationBuilder.DropIndex(
                name: "IX_Locations_WeatherPointId",
                table: "Locations");

            migrationBuilder.DropColumn(
                name: "WeatherPointId",
                table: "Locations");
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
