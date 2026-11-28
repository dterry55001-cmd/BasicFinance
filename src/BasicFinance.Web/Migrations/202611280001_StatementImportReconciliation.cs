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

        migrationBuilder.Sql(
            "ALTER TABLE \"StatementImportRows\" ADD COLUMN \"MatchedTransactionId\" INTEGER NULL REFERENCES \"Transactions\" (\"Id\") ON DELETE RESTRICT;");

        migrationBuilder.AddColumn<DateTime>(
            name: "ReconciledUtc",
            table: "StatementImportRows",
            type: "TEXT",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_StatementImportRows_MatchedTransactionId",
            table: "StatementImportRows",
            column: "MatchedTransactionId");

    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_StatementImportRows_MatchedTransactionId",
            table: "StatementImportRows");

        migrationBuilder.DropColumn(name: "Decision", table: "StatementImportRows");
        migrationBuilder.DropColumn(name: "MatchedTransactionId", table: "StatementImportRows");
        migrationBuilder.DropColumn(name: "ReconciledUtc", table: "StatementImportRows");
    }
}
