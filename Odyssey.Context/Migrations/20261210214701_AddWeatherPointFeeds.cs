using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Odyssey.Context.Migrations
{
    /// <inheritdoc />
    public partial class AddWeatherPointFeeds : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_JobRuns_CountersNonNegative",
                table: "JobRuns");

            migrationBuilder.AddColumn<bool>(
                name: "AirQualityEnabled",
                table: "WeatherPoints",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "AlertsEnabled",
                table: "WeatherPoints",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "MoonEnabled",
                table: "WeatherPoints",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "SunEnabled",
                table: "WeatherPoints",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "AirQualityStepsStored",
                table: "JobRuns",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "AlertsStored",
                table: "JobRuns",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "AstronomyDaysStored",
                table: "JobRuns",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "FeedBackfillRequests",
                table: "JobRuns",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "FeedRequestsAttempted",
                table: "JobRuns",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "FeedRequestsFailed",
                table: "JobRuns",
                type: "int",
                nullable: true);

            // The new counters are int columns of a TPH subtype, so they are nullable in the table; older weather runs
            // read 0 rather than failing to materialize (issue #696 §4). JobType 2 is Weather.
            migrationBuilder.Sql(
                "UPDATE JobRuns SET FeedRequestsAttempted = 0, FeedRequestsFailed = 0, FeedBackfillRequests = 0, " +
                "AlertsStored = 0, AstronomyDaysStored = 0, AirQualityStepsStored = 0 WHERE JobType = 2;");

            migrationBuilder.CreateTable(
                name: "WeatherAirQualitySteps",
                columns: table => new
                {
                    WeatherPointId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    SiteVersion = table.Column<int>(type: "int", nullable: false),
                    TimeUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    ReferenceTimeUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    Aqi = table.Column<decimal>(type: "decimal(4,2)", precision: 4, scale: 2, nullable: true),
                    AqiNo2 = table.Column<decimal>(type: "decimal(4,2)", precision: 4, scale: 2, nullable: true),
                    AqiPm10 = table.Column<decimal>(type: "decimal(4,2)", precision: 4, scale: 2, nullable: true),
                    AqiPm25 = table.Column<decimal>(type: "decimal(4,2)", precision: 4, scale: 2, nullable: true),
                    AqiO3 = table.Column<decimal>(type: "decimal(4,2)", precision: 4, scale: 2, nullable: true),
                    No2 = table.Column<decimal>(type: "decimal(6,1)", precision: 6, scale: 1, nullable: true),
                    Pm10 = table.Column<decimal>(type: "decimal(6,1)", precision: 6, scale: 1, nullable: true),
                    Pm25 = table.Column<decimal>(type: "decimal(6,1)", precision: 6, scale: 1, nullable: true),
                    O3 = table.Column<decimal>(type: "decimal(6,1)", precision: 6, scale: 1, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WeatherAirQualitySteps", x => new { x.WeatherPointId, x.SiteVersion, x.TimeUtc });
                    table.ForeignKey(
                        name: "FK_WeatherAirQualitySteps_WeatherPoints_WeatherPointId",
                        column: x => x.WeatherPointId,
                        principalTable: "WeatherPoints",
                        principalColumn: "WeatherPointId",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "WeatherAlertArchiveMonths",
                columns: table => new
                {
                    WeatherPointId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    SiteVersion = table.Column<int>(type: "int", nullable: false),
                    Period = table.Column<DateOnly>(type: "date", nullable: false),
                    FetchedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    ConsecutiveFailures = table.Column<int>(type: "int", nullable: false),
                    SkipUntilUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WeatherAlertArchiveMonths", x => new { x.WeatherPointId, x.SiteVersion, x.Period });
                    table.CheckConstraint("CK_WeatherAlertArchiveMonths_FirstOfMonth", "DAYOFMONTH(`Period`) = 1");
                    table.ForeignKey(
                        name: "FK_WeatherAlertArchiveMonths_WeatherPoints_WeatherPointId",
                        column: x => x.WeatherPointId,
                        principalTable: "WeatherPoints",
                        principalColumn: "WeatherPointId",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "WeatherAlerts",
                columns: table => new
                {
                    WeatherAlertId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    WeatherPointId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    SiteVersion = table.Column<int>(type: "int", nullable: false),
                    ProviderAlertId = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    MessageType = table.Column<int>(type: "int", nullable: false),
                    Event = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    EventName = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    AwarenessLevel = table.Column<byte>(type: "tinyint unsigned", nullable: false),
                    AwarenessType = table.Column<byte>(type: "tinyint unsigned", nullable: false),
                    AwarenessTypeName = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Severity = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Certainty = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    GeographicDomain = table.Column<int>(type: "int", nullable: true),
                    Title = table.Column<string>(type: "varchar(300)", maxLength: 300, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Area = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Description = table.Column<string>(type: "varchar(4000)", maxLength: 4000, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Instruction = table.Column<string>(type: "varchar(4000)", maxLength: 4000, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Consequences = table.Column<string>(type: "varchar(4000)", maxLength: 4000, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    MoreInfoUrl = table.Column<string>(type: "varchar(500)", maxLength: 500, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CapUrl = table.Column<string>(type: "varchar(300)", maxLength: 300, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ReferencesResolved = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    CapAttempts = table.Column<byte>(type: "tinyint unsigned", nullable: false),
                    NextCapAttemptUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    StartsAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    EndsAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    Language = table.Column<string>(type: "varchar(2)", maxLength: 2, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Source = table.Column<int>(type: "int", nullable: false),
                    FirstSeenUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    LastSeenUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WeatherAlerts", x => x.WeatherAlertId);
                    table.CheckConstraint("CK_WeatherAlerts_AwarenessLevel", "`AwarenessLevel` BETWEEN 1 AND 4");
                    table.CheckConstraint("CK_WeatherAlerts_DomainKnown", "`GeographicDomain` IS NULL OR `GeographicDomain` IN (1, 2)");
                    table.CheckConstraint("CK_WeatherAlerts_Language", "`Language` IN ('en', 'no')");
                    table.CheckConstraint("CK_WeatherAlerts_MessageTypeKnown", "`MessageType` IN (1, 2, 3)");
                    table.CheckConstraint("CK_WeatherAlerts_SourceKnown", "`Source` IN (1, 2)");
                    table.ForeignKey(
                        name: "FK_WeatherAlerts_WeatherPoints_WeatherPointId",
                        column: x => x.WeatherPointId,
                        principalTable: "WeatherPoints",
                        principalColumn: "WeatherPointId",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "WeatherAstronomyDays",
                columns: table => new
                {
                    WeatherPointId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    LocalDate = table.Column<DateOnly>(type: "date", nullable: false),
                    SunSiteVersion = table.Column<int>(type: "int", nullable: true),
                    SunriseUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    SunsetUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    SolarNoonUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    SolarNoonElevationDeg = table.Column<decimal>(type: "decimal(5,2)", precision: 5, scale: 2, nullable: true),
                    SolarMidnightElevationDeg = table.Column<decimal>(type: "decimal(5,2)", precision: 5, scale: 2, nullable: true),
                    SunFetchedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    MoonSiteVersion = table.Column<int>(type: "int", nullable: true),
                    MoonriseUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    MoonsetUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    HighMoonUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    MoonPhaseDeg = table.Column<decimal>(type: "decimal(5,2)", precision: 5, scale: 2, nullable: true),
                    MoonFetchedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WeatherAstronomyDays", x => new { x.WeatherPointId, x.LocalDate });
                    table.CheckConstraint("CK_WeatherAstronomyDays_HasHalf", "`SunFetchedAtUtc` IS NOT NULL OR `MoonFetchedAtUtc` IS NOT NULL");
                    table.CheckConstraint("CK_WeatherAstronomyDays_MoonPhase", "`MoonPhaseDeg` IS NULL OR (`MoonPhaseDeg` >= 0 AND `MoonPhaseDeg` < 360)");
                    table.ForeignKey(
                        name: "FK_WeatherAstronomyDays_WeatherPoints_WeatherPointId",
                        column: x => x.WeatherPointId,
                        principalTable: "WeatherPoints",
                        principalColumn: "WeatherPointId",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "WeatherFeedSchedules",
                columns: table => new
                {
                    WeatherPointId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    Kind = table.Column<int>(type: "int", nullable: false),
                    Version = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    LeaseUntilUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    NextFetchAfterUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    ExpiresAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    LastSuccessUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    FailureKind = table.Column<int>(type: "int", nullable: true),
                    ConsecutiveFailures = table.Column<int>(type: "int", nullable: false),
                    NextBackfillAfterUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    BackfillFailureKind = table.Column<int>(type: "int", nullable: true),
                    BackfillConsecutiveFailures = table.Column<int>(type: "int", nullable: false),
                    BackfillBudgetDateUtc = table.Column<DateOnly>(type: "date", nullable: true),
                    BackfillRequestsUsed = table.Column<int>(type: "int", nullable: false),
                    BackfillDoneSiteVersion = table.Column<int>(type: "int", nullable: true),
                    BackfillCursorUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    AreaName = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WeatherFeedSchedules", x => new { x.WeatherPointId, x.Kind });
                    table.CheckConstraint("CK_WeatherFeedSchedules_CountersNonNegative", "`ConsecutiveFailures` >= 0 AND `BackfillConsecutiveFailures` >= 0 AND `BackfillRequestsUsed` >= 0");
                    table.CheckConstraint("CK_WeatherFeedSchedules_KindKnown", "`Kind` IN (1, 2, 3, 4)");
                    table.ForeignKey(
                        name: "FK_WeatherFeedSchedules_WeatherPoints_WeatherPointId",
                        column: x => x.WeatherPointId,
                        principalTable: "WeatherPoints",
                        principalColumn: "WeatherPointId",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "WeatherAlertReferences",
                columns: table => new
                {
                    WeatherAlertId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    ReferencedProviderAlertId = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WeatherAlertReferences", x => new { x.WeatherAlertId, x.ReferencedProviderAlertId });
                    table.ForeignKey(
                        name: "FK_WeatherAlertReferences_WeatherAlerts_WeatherAlertId",
                        column: x => x.WeatherAlertId,
                        principalTable: "WeatherAlerts",
                        principalColumn: "WeatherAlertId",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.InsertData(
                table: "SystemSettings",
                columns: new[] { "Key", "UpdatedAt", "UpdatedBy", "Value" },
                values: new object[,]
                {
                    { "WeatherAirQualityRefreshIntervalMinutes", new DateTime(2000, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null, "60" },
                    { "WeatherAlertsLanguage", new DateTime(2000, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null, "en" },
                    { "WeatherAlertsRefreshIntervalMinutes", new DateTime(2000, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null, "720" },
                    { "WeatherFeedBackfillDailyLimit", new DateTime(2000, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null, "250" }
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_JobRuns_CountersNonNegative",
                table: "JobRuns",
                sql: "COALESCE(`ItemsProcessed`, 0) >= 0 AND COALESCE(`ItemsFailed`, 0) >= 0 AND COALESCE(`DurationMs`, 0) >= 0 AND COALESCE(`RowsInserted`, 0) >= 0 AND COALESCE(`RowsSkipped`, 0) >= 0 AND COALESCE(`RowsRejected`, 0) >= 0 AND COALESCE(`RowsDeleted`, 0) >= 0 AND COALESCE(`PointsAttempted`, 0) >= 0 AND COALESCE(`PointsSkippedNotExpired`, 0) >= 0 AND COALESCE(`PointsFailed`, 0) >= 0 AND COALESCE(`ForecastsStored`, 0) >= 0 AND COALESCE(`ObservationDaysStored`, 0) >= 0 AND COALESCE(`FilesErased`, 0) >= 0 AND COALESCE(`AbandonedWritesSwept`, 0) >= 0 AND COALESCE(`ObjectsScrubbed`, 0) >= 0 AND COALESCE(`IntegrityFailures`, 0) >= 0 AND COALESCE(`OrphansFound`, 0) >= 0 AND COALESCE(`PhotosRendered`, 0) >= 0 AND COALESCE(`PhotosFailed`, 0) >= 0 AND COALESCE(`PhotosRequeued`, 0) >= 0 AND COALESCE(`Crashes`, 0) >= 0 AND COALESCE(`Hangs`, 0) >= 0 AND COALESCE(`AnalysesCompleted`, 0) >= 0 AND COALESCE(`AnalysesFailed`, 0) >= 0 AND COALESCE(`AnalysesRefused`, 0) >= 0 AND COALESCE(`InstrumentsAttempted`, 0) >= 0 AND COALESCE(`InstrumentsSucceeded`, 0) >= 0 AND COALESCE(`InstrumentsFailed`, 0) >= 0 AND COALESCE(`PricesInserted`, 0) >= 0 AND COALESCE(`FallbacksUsed`, 0) >= 0 AND COALESCE(`RequestsMade`, 0) >= 0 AND COALESCE(`PricesDeleted`, 0) >= 0 AND COALESCE(`InstrumentsDeferred`, 0) >= 0 AND COALESCE(`FeedsFetched`, 0) >= 0 AND COALESCE(`ItemsStored`, 0) >= 0 AND COALESCE(`ItemsRevised`, 0) >= 0 AND COALESCE(`ImagesStored`, 0) >= 0 AND COALESCE(`FeedsQuarantined`, 0) >= 0 AND COALESCE(`FeedsMarked`, 0) >= 0 AND COALESCE(`SeriesKeyed`, 0) >= 0 AND COALESCE(`SeriesKeyFailures`, 0) >= 0 AND COALESCE(`KeyRowsDetached`, 0) >= 0 AND COALESCE(`ArtworkStored`, 0) >= 0 AND COALESCE(`ArtworkFailed`, 0) >= 0 AND COALESCE(`ChaptersFetched`, 0) >= 0 AND COALESCE(`DownloadsStored`, 0) >= 0 AND COALESCE(`DownloadsFailed`, 0) >= 0 AND COALESCE(`DownloadsDeferred`, 0) >= 0 AND COALESCE(`DownloadsRecovered`, 0) >= 0 AND COALESCE(`ReservationsRefused`, 0) >= 0 AND COALESCE(`AudioBytesStored`, 0) >= 0 AND COALESCE(`AudioReleased`, 0) >= 0 AND COALESCE(`AudioBytesReleased`, 0) >= 0 AND COALESCE(`ImportsCompleted`, 0) >= 0 AND COALESCE(`ImportsFailed`, 0) >= 0 AND COALESCE(`ImportsRefused`, 0) >= 0 AND COALESCE(`ImportsPurged`, 0) >= 0 AND COALESCE(`ImportFilesReleased`, 0) >= 0 AND COALESCE(`FeedRequestsAttempted`, 0) >= 0 AND COALESCE(`FeedRequestsFailed`, 0) >= 0 AND COALESCE(`FeedBackfillRequests`, 0) >= 0 AND COALESCE(`AlertsStored`, 0) >= 0 AND COALESCE(`AstronomyDaysStored`, 0) >= 0 AND COALESCE(`AirQualityStepsStored`, 0) >= 0");

            migrationBuilder.CreateIndex(
                name: "IX_WeatherAlerts_WeatherPointId_SiteVersion_EndsAtUtc",
                table: "WeatherAlerts",
                columns: new[] { "WeatherPointId", "SiteVersion", "EndsAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_WeatherAlerts_WeatherPointId_SiteVersion_ProviderAlertId",
                table: "WeatherAlerts",
                columns: new[] { "WeatherPointId", "SiteVersion", "ProviderAlertId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "WeatherAirQualitySteps");

            migrationBuilder.DropTable(
                name: "WeatherAlertArchiveMonths");

            migrationBuilder.DropTable(
                name: "WeatherAlertReferences");

            migrationBuilder.DropTable(
                name: "WeatherAstronomyDays");

            migrationBuilder.DropTable(
                name: "WeatherFeedSchedules");

            migrationBuilder.DropTable(
                name: "WeatherAlerts");

            migrationBuilder.DropCheckConstraint(
                name: "CK_JobRuns_CountersNonNegative",
                table: "JobRuns");

            migrationBuilder.DeleteData(
                table: "SystemSettings",
                keyColumn: "Key",
                keyValue: "WeatherAirQualityRefreshIntervalMinutes");

            migrationBuilder.DeleteData(
                table: "SystemSettings",
                keyColumn: "Key",
                keyValue: "WeatherAlertsLanguage");

            migrationBuilder.DeleteData(
                table: "SystemSettings",
                keyColumn: "Key",
                keyValue: "WeatherAlertsRefreshIntervalMinutes");

            migrationBuilder.DeleteData(
                table: "SystemSettings",
                keyColumn: "Key",
                keyValue: "WeatherFeedBackfillDailyLimit");

            migrationBuilder.DropColumn(
                name: "AirQualityEnabled",
                table: "WeatherPoints");

            migrationBuilder.DropColumn(
                name: "AlertsEnabled",
                table: "WeatherPoints");

            migrationBuilder.DropColumn(
                name: "MoonEnabled",
                table: "WeatherPoints");

            migrationBuilder.DropColumn(
                name: "SunEnabled",
                table: "WeatherPoints");

            migrationBuilder.DropColumn(
                name: "AirQualityStepsStored",
                table: "JobRuns");

            migrationBuilder.DropColumn(
                name: "AlertsStored",
                table: "JobRuns");

            migrationBuilder.DropColumn(
                name: "AstronomyDaysStored",
                table: "JobRuns");

            migrationBuilder.DropColumn(
                name: "FeedBackfillRequests",
                table: "JobRuns");

            migrationBuilder.DropColumn(
                name: "FeedRequestsAttempted",
                table: "JobRuns");

            migrationBuilder.DropColumn(
                name: "FeedRequestsFailed",
                table: "JobRuns");

            migrationBuilder.AddCheckConstraint(
                name: "CK_JobRuns_CountersNonNegative",
                table: "JobRuns",
                sql: "COALESCE(`ItemsProcessed`, 0) >= 0 AND COALESCE(`ItemsFailed`, 0) >= 0 AND COALESCE(`DurationMs`, 0) >= 0 AND COALESCE(`RowsInserted`, 0) >= 0 AND COALESCE(`RowsSkipped`, 0) >= 0 AND COALESCE(`RowsRejected`, 0) >= 0 AND COALESCE(`RowsDeleted`, 0) >= 0 AND COALESCE(`PointsAttempted`, 0) >= 0 AND COALESCE(`PointsSkippedNotExpired`, 0) >= 0 AND COALESCE(`PointsFailed`, 0) >= 0 AND COALESCE(`ForecastsStored`, 0) >= 0 AND COALESCE(`ObservationDaysStored`, 0) >= 0 AND COALESCE(`FilesErased`, 0) >= 0 AND COALESCE(`AbandonedWritesSwept`, 0) >= 0 AND COALESCE(`ObjectsScrubbed`, 0) >= 0 AND COALESCE(`IntegrityFailures`, 0) >= 0 AND COALESCE(`OrphansFound`, 0) >= 0 AND COALESCE(`PhotosRendered`, 0) >= 0 AND COALESCE(`PhotosFailed`, 0) >= 0 AND COALESCE(`PhotosRequeued`, 0) >= 0 AND COALESCE(`Crashes`, 0) >= 0 AND COALESCE(`Hangs`, 0) >= 0 AND COALESCE(`AnalysesCompleted`, 0) >= 0 AND COALESCE(`AnalysesFailed`, 0) >= 0 AND COALESCE(`AnalysesRefused`, 0) >= 0 AND COALESCE(`InstrumentsAttempted`, 0) >= 0 AND COALESCE(`InstrumentsSucceeded`, 0) >= 0 AND COALESCE(`InstrumentsFailed`, 0) >= 0 AND COALESCE(`PricesInserted`, 0) >= 0 AND COALESCE(`FallbacksUsed`, 0) >= 0 AND COALESCE(`RequestsMade`, 0) >= 0 AND COALESCE(`PricesDeleted`, 0) >= 0 AND COALESCE(`InstrumentsDeferred`, 0) >= 0 AND COALESCE(`FeedsFetched`, 0) >= 0 AND COALESCE(`ItemsStored`, 0) >= 0 AND COALESCE(`ItemsRevised`, 0) >= 0 AND COALESCE(`ImagesStored`, 0) >= 0 AND COALESCE(`FeedsQuarantined`, 0) >= 0 AND COALESCE(`FeedsMarked`, 0) >= 0 AND COALESCE(`SeriesKeyed`, 0) >= 0 AND COALESCE(`SeriesKeyFailures`, 0) >= 0 AND COALESCE(`KeyRowsDetached`, 0) >= 0 AND COALESCE(`ArtworkStored`, 0) >= 0 AND COALESCE(`ArtworkFailed`, 0) >= 0 AND COALESCE(`ChaptersFetched`, 0) >= 0 AND COALESCE(`DownloadsStored`, 0) >= 0 AND COALESCE(`DownloadsFailed`, 0) >= 0 AND COALESCE(`DownloadsDeferred`, 0) >= 0 AND COALESCE(`DownloadsRecovered`, 0) >= 0 AND COALESCE(`ReservationsRefused`, 0) >= 0 AND COALESCE(`AudioBytesStored`, 0) >= 0 AND COALESCE(`AudioReleased`, 0) >= 0 AND COALESCE(`AudioBytesReleased`, 0) >= 0 AND COALESCE(`ImportsCompleted`, 0) >= 0 AND COALESCE(`ImportsFailed`, 0) >= 0 AND COALESCE(`ImportsRefused`, 0) >= 0 AND COALESCE(`ImportsPurged`, 0) >= 0 AND COALESCE(`ImportFilesReleased`, 0) >= 0");
        }
    }
}
