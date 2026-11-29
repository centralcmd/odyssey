using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Odyssey.Context.Migrations
{
    /// <inheritdoc />
    public partial class AddNewsArticleExtraction : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<byte>(
                name: "ExtractionMode",
                table: "NewsFeeds",
                type: "tinyint unsigned",
                nullable: false,
                defaultValue: (byte)2);

            migrationBuilder.AddColumn<int>(
                name: "ExtractionThresholdChars",
                table: "NewsFeeds",
                type: "int",
                nullable: false,
                defaultValue: 500);

            migrationBuilder.AlterColumn<int>(
                name: "Position",
                table: "NewsArticleImages",
                type: "int",
                nullable: true,
                oldClrType: typeof(int),
                oldType: "int");

            migrationBuilder.AddColumn<Guid>(
                name: "NewsArticleExtractionId",
                table: "NewsArticleImages",
                type: "char(36)",
                nullable: true,
                collation: "ascii_general_ci");

            migrationBuilder.AddColumn<Guid>(
                name: "NewsArticleExtractionId",
                table: "NewsArticleFiles",
                type: "char(36)",
                nullable: true,
                collation: "ascii_general_ci");

            migrationBuilder.AddColumn<int>(
                name: "ExtractionsFailed",
                table: "JobRuns",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ExtractionsSucceeded",
                table: "JobRuns",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ExtractionsWithoutCopy",
                table: "JobRuns",
                type: "int",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "NewsArticleExtractions",
                columns: table => new
                {
                    NewsArticleExtractionId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    NewsArticleId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    Method = table.Column<byte>(type: "tinyint unsigned", nullable: false),
                    Status = table.Column<byte>(type: "tinyint unsigned", nullable: false),
                    Trigger = table.Column<byte>(type: "tinyint unsigned", nullable: false),
                    FailureCode = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    RequestedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    RequestedByUserId = table.Column<string>(type: "varchar(255)", nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ClaimedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    CompletedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    Attempts = table.Column<byte>(type: "tinyint unsigned", nullable: false),
                    LeaseOwner = table.Column<Guid>(type: "char(36)", nullable: true, collation: "ascii_general_ci"),
                    LeaseExpiresAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    Generation = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    LinkHostKeyHash = table.Column<byte[]>(type: "binary(32)", fixedLength: true, maxLength: 32, nullable: false),
                    CopyExtractedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    CopyTextLength = table.Column<int>(type: "int", nullable: true),
                    CopyFetchedHost = table.Column<string>(type: "varchar(253)", unicode: false, maxLength: 253, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CopyLanguage = table.Column<string>(type: "varchar(35)", unicode: false, maxLength: 35, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CopySourceContentHash = table.Column<byte[]>(type: "binary(32)", fixedLength: true, maxLength: 32, nullable: true),
                    CopySourceLinkKeyHash = table.Column<byte[]>(type: "binary(32)", fixedLength: true, maxLength: 32, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NewsArticleExtractions", x => x.NewsArticleExtractionId);
                    table.CheckConstraint("CK_NewsArticleExtractions_Copy", "(`CopyExtractedAtUtc` IS NULL) = (`CopyTextLength` IS NULL)");
                    table.CheckConstraint("CK_NewsArticleExtractions_Method", "`Method` IN (1, 2)");
                    table.CheckConstraint("CK_NewsArticleExtractions_Status", "`Status` BETWEEN 0 AND 5");
                    table.CheckConstraint("CK_NewsArticleExtractions_Trigger", "`Trigger` IN (1, 2)");
                    table.ForeignKey(
                        name: "FK_NewsArticleExtractions_AspNetUsers_RequestedByUserId",
                        column: x => x.RequestedByUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_NewsArticleExtractions_NewsArticles_NewsArticleId",
                        column: x => x.NewsArticleId,
                        principalTable: "NewsArticles",
                        principalColumn: "NewsArticleId",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.InsertData(
                table: "SystemSettings",
                columns: new[] { "Key", "UpdatedAt", "UpdatedBy", "Value" },
                values: new object[] { "NewsExtractionMaxPageMegabytes", new DateTime(2000, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null, "5" });

            migrationBuilder.AddCheckConstraint(
                name: "CK_NewsFeeds_ExtractionMode",
                table: "NewsFeeds",
                sql: "`ExtractionMode` IN (1, 2, 3)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_NewsFeeds_ExtractionThreshold",
                table: "NewsFeeds",
                sql: "`ExtractionThresholdChars` BETWEEN 50 AND 10000");

            migrationBuilder.CreateIndex(
                name: "IX_NewsArticleImages_NewsArticleExtractionId",
                table: "NewsArticleImages",
                column: "NewsArticleExtractionId");

            migrationBuilder.AddCheckConstraint(
                name: "CK_NewsArticleImages_ExtractionOrigin",
                table: "NewsArticleImages",
                sql: "(`Origin` = 7) = (`NewsArticleExtractionId` IS NOT NULL) AND (`Origin` = 7) = (`Position` IS NULL)");

            migrationBuilder.CreateIndex(
                name: "IX_NewsArticleFiles_NewsArticleExtractionId",
                table: "NewsArticleFiles",
                column: "NewsArticleExtractionId");

            migrationBuilder.AddCheckConstraint(
                name: "CK_NewsArticleFiles_ExtractionKind",
                table: "NewsArticleFiles",
                sql: "(`Kind` = 4) = (`NewsArticleExtractionId` IS NOT NULL) AND (`Kind` <> 4 OR `NewsArticleRevisionId` IS NULL)");

            migrationBuilder.CreateIndex(
                name: "IX_NewsArticleExtractions_NewsArticleId_Method",
                table: "NewsArticleExtractions",
                columns: new[] { "NewsArticleId", "Method" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_NewsArticleExtractions_RequestedByUserId_Status",
                table: "NewsArticleExtractions",
                columns: new[] { "RequestedByUserId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_NewsArticleExtractions_Status_RequestedAtUtc",
                table: "NewsArticleExtractions",
                columns: new[] { "Status", "RequestedAtUtc" });

            migrationBuilder.AddForeignKey(
                name: "FK_NewsArticleFiles_NewsArticleExtractions_NewsArticleExtractio~",
                table: "NewsArticleFiles",
                column: "NewsArticleExtractionId",
                principalTable: "NewsArticleExtractions",
                principalColumn: "NewsArticleExtractionId",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_NewsArticleImages_NewsArticleExtractions_NewsArticleExtracti~",
                table: "NewsArticleImages",
                column: "NewsArticleExtractionId",
                principalTable: "NewsArticleExtractions",
                principalColumn: "NewsArticleExtractionId",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // An extracted page's images have no position, and an extracted text has no place without its extraction:
            // remove both before NOT NULL comes back (issue #605 §11). Their stored objects become unreferenced and the
            // store's hourly sweep releases them. Extracted copies are lost on a rollback, as the release notes say.
            migrationBuilder.Sql("DELETE FROM `NewsArticleImages` WHERE `Origin` = 7;");
            migrationBuilder.Sql("DELETE FROM `NewsArticleFiles` WHERE `Kind` = 4;");

            migrationBuilder.DropForeignKey(
                name: "FK_NewsArticleFiles_NewsArticleExtractions_NewsArticleExtractio~",
                table: "NewsArticleFiles");

            migrationBuilder.DropForeignKey(
                name: "FK_NewsArticleImages_NewsArticleExtractions_NewsArticleExtracti~",
                table: "NewsArticleImages");

            migrationBuilder.DropTable(
                name: "NewsArticleExtractions");

            migrationBuilder.DropCheckConstraint(
                name: "CK_NewsFeeds_ExtractionMode",
                table: "NewsFeeds");

            migrationBuilder.DropCheckConstraint(
                name: "CK_NewsFeeds_ExtractionThreshold",
                table: "NewsFeeds");

            migrationBuilder.DropIndex(
                name: "IX_NewsArticleImages_NewsArticleExtractionId",
                table: "NewsArticleImages");

            migrationBuilder.DropCheckConstraint(
                name: "CK_NewsArticleImages_ExtractionOrigin",
                table: "NewsArticleImages");

            migrationBuilder.DropIndex(
                name: "IX_NewsArticleFiles_NewsArticleExtractionId",
                table: "NewsArticleFiles");

            migrationBuilder.DropCheckConstraint(
                name: "CK_NewsArticleFiles_ExtractionKind",
                table: "NewsArticleFiles");

            migrationBuilder.DeleteData(
                table: "SystemSettings",
                keyColumn: "Key",
                keyValue: "NewsExtractionMaxPageMegabytes");

            migrationBuilder.DropColumn(
                name: "ExtractionMode",
                table: "NewsFeeds");

            migrationBuilder.DropColumn(
                name: "ExtractionThresholdChars",
                table: "NewsFeeds");

            migrationBuilder.DropColumn(
                name: "NewsArticleExtractionId",
                table: "NewsArticleImages");

            migrationBuilder.DropColumn(
                name: "NewsArticleExtractionId",
                table: "NewsArticleFiles");

            migrationBuilder.DropColumn(
                name: "ExtractionsFailed",
                table: "JobRuns");

            migrationBuilder.DropColumn(
                name: "ExtractionsSucceeded",
                table: "JobRuns");

            migrationBuilder.DropColumn(
                name: "ExtractionsWithoutCopy",
                table: "JobRuns");

            migrationBuilder.AlterColumn<int>(
                name: "Position",
                table: "NewsArticleImages",
                type: "int",
                nullable: false,
                defaultValue: 0,
                oldClrType: typeof(int),
                oldType: "int",
                oldNullable: true);
        }
    }
}
