using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Odyssey.Context.Migrations
{
    /// <inheritdoc />
    public partial class AddNewsAiExtraction : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "CopyTransferId",
                table: "NewsArticleExtractions",
                type: "char(36)",
                nullable: true,
                collation: "ascii_general_ci");

            migrationBuilder.AddColumn<string>(
                name: "RequestBaseUrlOrigin",
                table: "NewsArticleExtractions",
                type: "varchar(256)",
                unicode: false,
                maxLength: 256,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "RequestDisclosureVersion",
                table: "NewsArticleExtractions",
                type: "varchar(16)",
                unicode: false,
                maxLength: 16,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<DateTime>(
                name: "TransferStartedAtUtc",
                table: "NewsArticleExtractions",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "NewsAiExtractionTransfers",
                columns: table => new
                {
                    NewsAiExtractionTransferId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    NewsArticleId = table.Column<Guid>(type: "char(36)", nullable: true, collation: "ascii_general_ci"),
                    RequestedByUserId = table.Column<string>(type: "varchar(255)", nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    TransferStartedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    CompletedAtUtc = table.Column<DateTime>(type: "datetime(6)", nullable: true),
                    Outcome = table.Column<byte>(type: "tinyint unsigned", nullable: true),
                    InputChars = table.Column<int>(type: "int", nullable: false),
                    InputCapped = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    Retried = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    AnalyzerModel = table.Column<string>(type: "varchar(256)", maxLength: 256, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    PromptVersion = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    MaxTokensInForce = table.Column<int>(type: "int", nullable: false),
                    AnalyzerBaseUrlOrigin = table.Column<string>(type: "varchar(256)", unicode: false, maxLength: 256, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ProcessorInForce = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ProcessorRegionInForce = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    LawfulBasis = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ConsentRecorded = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    ConsentMethod = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ConsentText = table.Column<string>(type: "varchar(1024)", maxLength: 1024, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    DisclosureVersionInForce = table.Column<string>(type: "varchar(16)", unicode: false, maxLength: 16, nullable: true)
                        .Annotation("MySql:CharSet", "utf8mb4")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NewsAiExtractionTransfers", x => x.NewsAiExtractionTransferId);
                    table.CheckConstraint("CK_NewsAiExtractionTransfers_Outcome", "`Outcome` IS NULL OR `Outcome` BETWEEN 1 AND 4");
                    table.ForeignKey(
                        name: "FK_NewsAiExtractionTransfers_AspNetUsers_RequestedByUserId",
                        column: x => x.RequestedByUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_NewsAiExtractionTransfers_NewsArticles_NewsArticleId",
                        column: x => x.NewsArticleId,
                        principalTable: "NewsArticles",
                        principalColumn: "NewsArticleId",
                        onDelete: ReferentialAction.SetNull);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "NewsAiExtractionUsage",
                columns: table => new
                {
                    UsageDateUtc = table.Column<DateTime>(type: "date", nullable: false),
                    SentCount = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NewsAiExtractionUsage", x => x.UsageDateUtc);
                    table.CheckConstraint("CK_NewsAiExtractionUsage_SentCount", "`SentCount` >= 0");
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.InsertData(
                table: "SystemSettings",
                columns: new[] { "Key", "UpdatedAt", "UpdatedBy", "Value" },
                values: new object[,]
                {
                    { "NewsAiExtractionEnabled", new DateTime(2000, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null, "false" },
                    { "NewsAiExtractionMaxPerDay", new DateTime(2000, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), null, "50" }
                });

            migrationBuilder.CreateIndex(
                name: "IX_NewsArticleExtractions_CopyTransferId",
                table: "NewsArticleExtractions",
                column: "CopyTransferId");

            migrationBuilder.CreateIndex(
                name: "IX_NewsAiExtractionTransfers_NewsArticleId",
                table: "NewsAiExtractionTransfers",
                column: "NewsArticleId");

            migrationBuilder.CreateIndex(
                name: "IX_NewsAiExtractionTransfers_RequestedByUserId",
                table: "NewsAiExtractionTransfers",
                column: "RequestedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_NewsAiExtractionTransfers_TransferStartedAtUtc",
                table: "NewsAiExtractionTransfers",
                column: "TransferStartedAtUtc");

            migrationBuilder.AddForeignKey(
                name: "FK_NewsArticleExtractions_NewsAiExtractionTransfers_CopyTransfe~",
                table: "NewsArticleExtractions",
                column: "CopyTransferId",
                principalTable: "NewsAiExtractionTransfers",
                principalColumn: "NewsAiExtractionTransferId",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_NewsArticleExtractions_NewsAiExtractionTransfers_CopyTransfe~",
                table: "NewsArticleExtractions");

            migrationBuilder.DropTable(
                name: "NewsAiExtractionTransfers");

            migrationBuilder.DropTable(
                name: "NewsAiExtractionUsage");

            migrationBuilder.DropIndex(
                name: "IX_NewsArticleExtractions_CopyTransferId",
                table: "NewsArticleExtractions");

            migrationBuilder.DeleteData(
                table: "SystemSettings",
                keyColumn: "Key",
                keyValue: "NewsAiExtractionEnabled");

            migrationBuilder.DeleteData(
                table: "SystemSettings",
                keyColumn: "Key",
                keyValue: "NewsAiExtractionMaxPerDay");

            migrationBuilder.DropColumn(
                name: "CopyTransferId",
                table: "NewsArticleExtractions");

            migrationBuilder.DropColumn(
                name: "RequestBaseUrlOrigin",
                table: "NewsArticleExtractions");

            migrationBuilder.DropColumn(
                name: "RequestDisclosureVersion",
                table: "NewsArticleExtractions");

            migrationBuilder.DropColumn(
                name: "TransferStartedAtUtc",
                table: "NewsArticleExtractions");
        }
    }
}
