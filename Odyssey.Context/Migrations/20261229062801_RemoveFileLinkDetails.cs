using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Odyssey.Context.Migrations
{
    /// <summary>
    /// Drops the document details from the finance attachments, now that <c>AddFileDetails</c> has moved them to the file
    /// (issue #792 §11.2). <see cref="Down"/> restores the columns empty; the values come back from a backup only.
    /// </summary>
    public partial class RemoveFileLinkDetails : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_AccountFiles_Contacts_IssuedBy",
                table: "AccountFiles");

            migrationBuilder.DropForeignKey(
                name: "FK_ContractFiles_Contacts_IssuedBy",
                table: "ContractFiles");

            migrationBuilder.DropForeignKey(
                name: "FK_PropertyFiles_Contacts_IssuedBy",
                table: "PropertyFiles");

            migrationBuilder.DropCheckConstraint(
                name: "CK_TransactionFiles_Type_AllowedValues",
                table: "TransactionFiles");

            migrationBuilder.DropIndex(
                name: "IX_PropertyFiles_IssuedBy",
                table: "PropertyFiles");

            migrationBuilder.DropIndex(
                name: "IX_ContractFiles_IssuedBy",
                table: "ContractFiles");

            migrationBuilder.DropIndex(
                name: "IX_AccountFiles_IssuedBy",
                table: "AccountFiles");

            migrationBuilder.DropColumn(
                name: "Type",
                table: "TransactionFiles");

            migrationBuilder.DropColumn(
                name: "FileType",
                table: "TaxStatementFiles");

            migrationBuilder.DropColumn(
                name: "FileType",
                table: "PropertyFiles");

            migrationBuilder.DropColumn(
                name: "IssuedAt",
                table: "PropertyFiles");

            migrationBuilder.DropColumn(
                name: "IssuedBy",
                table: "PropertyFiles");

            migrationBuilder.DropColumn(
                name: "ValidFrom",
                table: "PropertyFiles");

            migrationBuilder.DropColumn(
                name: "ValidTo",
                table: "PropertyFiles");

            migrationBuilder.DropColumn(
                name: "FileType",
                table: "ContractFiles");

            migrationBuilder.DropColumn(
                name: "IssuedAt",
                table: "ContractFiles");

            migrationBuilder.DropColumn(
                name: "IssuedBy",
                table: "ContractFiles");

            migrationBuilder.DropColumn(
                name: "ValidFrom",
                table: "ContractFiles");

            migrationBuilder.DropColumn(
                name: "ValidTo",
                table: "ContractFiles");

            migrationBuilder.DropColumn(
                name: "FileType",
                table: "AccountFiles");

            migrationBuilder.DropColumn(
                name: "IssuedAt",
                table: "AccountFiles");

            migrationBuilder.DropColumn(
                name: "IssuedBy",
                table: "AccountFiles");

            migrationBuilder.DropColumn(
                name: "ValidFrom",
                table: "AccountFiles");

            migrationBuilder.DropColumn(
                name: "ValidTo",
                table: "AccountFiles");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "Type",
                table: "TransactionFiles",
                type: "int",
                nullable: false,
                defaultValue: 2);

            migrationBuilder.AddColumn<int>(
                name: "FileType",
                table: "TaxStatementFiles",
                type: "int",
                nullable: false,
                // Other in the retired list. Its 0 was TaxReturn, which a restored row must not claim to be.
                defaultValue: 3);

            migrationBuilder.AddColumn<int>(
                name: "FileType",
                table: "PropertyFiles",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTime>(
                name: "IssuedAt",
                table: "PropertyFiles",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "IssuedBy",
                table: "PropertyFiles",
                type: "char(36)",
                nullable: true,
                collation: "ascii_general_ci");

            migrationBuilder.AddColumn<DateTime>(
                name: "ValidFrom",
                table: "PropertyFiles",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ValidTo",
                table: "PropertyFiles",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "FileType",
                table: "ContractFiles",
                type: "int",
                nullable: false,
                defaultValue: 3);

            migrationBuilder.AddColumn<DateTime>(
                name: "IssuedAt",
                table: "ContractFiles",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "IssuedBy",
                table: "ContractFiles",
                type: "char(36)",
                nullable: true,
                collation: "ascii_general_ci");

            migrationBuilder.AddColumn<DateTime>(
                name: "ValidFrom",
                table: "ContractFiles",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ValidTo",
                table: "ContractFiles",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "FileType",
                table: "AccountFiles",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTime>(
                name: "IssuedAt",
                table: "AccountFiles",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "IssuedBy",
                table: "AccountFiles",
                type: "char(36)",
                nullable: true,
                collation: "ascii_general_ci");

            migrationBuilder.AddColumn<DateTime>(
                name: "ValidFrom",
                table: "AccountFiles",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ValidTo",
                table: "AccountFiles",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_TransactionFiles_Type_AllowedValues",
                table: "TransactionFiles",
                sql: "`Type` IN (0, 1, 2, 3, 4, 5, 6)");

            migrationBuilder.CreateIndex(
                name: "IX_PropertyFiles_IssuedBy",
                table: "PropertyFiles",
                column: "IssuedBy");

            migrationBuilder.CreateIndex(
                name: "IX_ContractFiles_IssuedBy",
                table: "ContractFiles",
                column: "IssuedBy");

            migrationBuilder.CreateIndex(
                name: "IX_AccountFiles_IssuedBy",
                table: "AccountFiles",
                column: "IssuedBy");

            migrationBuilder.AddForeignKey(
                name: "FK_AccountFiles_Contacts_IssuedBy",
                table: "AccountFiles",
                column: "IssuedBy",
                principalTable: "Contacts",
                principalColumn: "ContactId",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_ContractFiles_Contacts_IssuedBy",
                table: "ContractFiles",
                column: "IssuedBy",
                principalTable: "Contacts",
                principalColumn: "ContactId",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_PropertyFiles_Contacts_IssuedBy",
                table: "PropertyFiles",
                column: "IssuedBy",
                principalTable: "Contacts",
                principalColumn: "ContactId",
                onDelete: ReferentialAction.SetNull);
        }
    }
}
