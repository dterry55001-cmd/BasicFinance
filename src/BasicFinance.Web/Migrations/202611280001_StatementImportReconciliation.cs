using BasicFinance.Web.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BasicFinance.Web.Migrations;

[DbContext(typeof(ApplicationDbContext))]
[Migration("202611280001_StatementImportReconciliation")]
public sealed class StatementImportReconciliation : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "Decision",
            table: "StatementImportRows",
            type: "INTEGER",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<int>(
            name: "MatchedTransactionId",
            table: "StatementImportRows",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.AddColumn<DateTime>(
            name: "ReconciledUtc",
            table: "StatementImportRows",
            type: "TEXT",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_StatementImportRows_MatchedTransactionId",
            table: "StatementImportRows",
            column: "MatchedTransactionId");

        migrationBuilder.AddForeignKey(
            name: "FK_StatementImportRows_Transactions_MatchedTransactionId",
            table: "StatementImportRows",
            column: "MatchedTransactionId",
            principalTable: "Transactions",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_StatementImportRows_Transactions_MatchedTransactionId",
            table: "StatementImportRows");

        migrationBuilder.DropIndex(
            name: "IX_StatementImportRows_MatchedTransactionId",
            table: "StatementImportRows");

        migrationBuilder.DropColumn(name: "Decision", table: "StatementImportRows");
        migrationBuilder.DropColumn(name: "MatchedTransactionId", table: "StatementImportRows");
        migrationBuilder.DropColumn(name: "ReconciledUtc", table: "StatementImportRows");
    }
}
