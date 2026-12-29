using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Odyssey.Context.Migrations
{
    /// <summary>
    /// Moves the document details from the finance attachments onto the file (issue #792 §11.1).
    /// <see cref="Down"/> drops the columns only: the values the backfill discarded come back from a backup.
    /// </summary>
    public partial class AddFileDetails : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "FileType",
                table: "FileMetadata",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTime>(
                name: "IssuedAt",
                table: "FileMetadata",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "IssuedBy",
                table: "FileMetadata",
                type: "char(36)",
                nullable: true,
                collation: "ascii_general_ci");

            migrationBuilder.AddColumn<DateTime>(
                name: "ValidFrom",
                table: "FileMetadata",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ValidTo",
                table: "FileMetadata",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_FileMetadata_IssuedBy",
                table: "FileMetadata",
                column: "IssuedBy");

            migrationBuilder.AddForeignKey(
                name: "FK_FileMetadata_Contacts_IssuedBy",
                table: "FileMetadata",
                column: "IssuedBy",
                principalTable: "Contacts",
                principalColumn: "ContactId",
                onDelete: ReferentialAction.SetNull);

            // The link columns stay until RemoveFileLinkDetails, so an interruption here loses nothing.
            migrationBuilder.Sql(FileDetailsBackfill.Apply);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_FileMetadata_Contacts_IssuedBy",
                table: "FileMetadata");

            migrationBuilder.DropIndex(
                name: "IX_FileMetadata_IssuedBy",
                table: "FileMetadata");

            migrationBuilder.DropColumn(
                name: "FileType",
                table: "FileMetadata");

            migrationBuilder.DropColumn(
                name: "IssuedAt",
                table: "FileMetadata");

            migrationBuilder.DropColumn(
                name: "IssuedBy",
                table: "FileMetadata");

            migrationBuilder.DropColumn(
                name: "ValidFrom",
                table: "FileMetadata");

            migrationBuilder.DropColumn(
                name: "ValidTo",
                table: "FileMetadata");
        }
    }
}
