using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Odyssey.Context.Migrations
{
    /// <inheritdoc />
    public partial class AddNewsFeedPendingKindCheck : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddCheckConstraint(
                name: "CK_NewsFeeds_PendingKind",
                table: "NewsFeeds",
                sql: "`KindSource` <> 1 OR (`Kind` = 0 AND `AutoDownload` = 0 AND `AutoDeleteEnabled` = 0)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_NewsFeeds_PendingKind",
                table: "NewsFeeds");
        }
    }
}
