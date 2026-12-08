using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Odyssey.Context.Migrations
{
    /// <inheritdoc />
    public partial class AddWeatherDayForecastMeasures : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "ForecastMaxUvIndexClearSky",
                table: "WeatherDays",
                type: "decimal(3,1)",
                precision: 3,
                scale: 1,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "ForecastMeanAirPressureHpa",
                table: "WeatherDays",
                type: "decimal(5,1)",
                precision: 5,
                scale: 1,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "ForecastMeanRelativeHumidityPct",
                table: "WeatherDays",
                type: "decimal(4,1)",
                precision: 4,
                scale: 1,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "ForecastWindFromDirectionDeg",
                table: "WeatherDays",
                type: "decimal(4,1)",
                precision: 4,
                scale: 1,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ForecastMaxUvIndexClearSky",
                table: "WeatherDays");

            migrationBuilder.DropColumn(
                name: "ForecastMeanAirPressureHpa",
                table: "WeatherDays");

            migrationBuilder.DropColumn(
                name: "ForecastMeanRelativeHumidityPct",
                table: "WeatherDays");

            migrationBuilder.DropColumn(
                name: "ForecastWindFromDirectionDeg",
                table: "WeatherDays");
        }
    }
}
