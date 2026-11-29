using BasicFinance.Web.Data;
using BasicFinance.Web.Models;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using BasicFinance.Web.Services;
using Xunit;

namespace BasicFinance.Tests;

public sealed class TransactionCategoryMappingTests
{
    [Theory]
    [InlineData("  Food   and Dining ", "FOOD AND DINING")]
    [InlineData("salary", "SALARY")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void NormalizeCategory_ProducesStableLookupKey(string? source, string expected)
    {
        Assert.Equal(expected, StatementImportPreparationService.NormalizeCategory(source));
    }

    [Theory]
    [InlineData(TransactionCategoryType.Income, TransactionType.Income, true)]
    [InlineData(TransactionCategoryType.Income, TransactionType.Deposit, true)]
    [InlineData(TransactionCategoryType.Income, TransactionType.Expense, false)]
    [InlineData(TransactionCategoryType.Expense, TransactionType.Expense, true)]
    [InlineData(TransactionCategoryType.Expense, TransactionType.Withdrawal, true)]
    [InlineData(TransactionCategoryType.Expense, TransactionType.Income, false)]
    [InlineData(TransactionCategoryType.Transfer, TransactionType.Transfer, true)]
    [InlineData(TransactionCategoryType.Transfer, TransactionType.Deposit, false)]
    [InlineData(TransactionCategoryType.Transfer, TransactionType.Withdrawal, false)]
    public void IsCompatible_OnlyAllowsMatchingTransactionTypes(
        TransactionCategoryType categoryType,
        TransactionType transactionType,
        bool expected)
    {
        Assert.Equal(expected,
            StatementImportPreparationService.IsCompatible(categoryType, transactionType));
    }
    [Fact]
    public async Task PrepareAtomicImport_MapsSourceTransactionCategoryToBudgetCategory()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlite(connection).Options;
        await using var database = new ApplicationDbContext(options);
        await database.Database.EnsureCreatedAsync();

        var account = new Account
        {
            Name = "Atomic Checking", Type = AccountType.Checking,
            CurrencyCode = "USD", Status = AccountStatus.Active, OpeningBalance = 0m
        };
        var groceries = new TransactionCategory
        {
            Name = "Groceries", Type = TransactionCategoryType.Expense, IsActive = true
        };
        await database.AddRangeAsync(account, groceries);
        await database.SaveChangesAsync();

        const string statement = """
            Transaction ID,Posting Date,Effective Date,Transaction Type,Posting Status,Amount,Check Number,Reference Number,Description,Transaction Category,Type,Balance,Memo,Extended Description
            atomic-001,11/25/2026,11/25/2026,Debit,Posted,-84.35,,,GROCERY MARKET,  groceries  ,Purchase,1200.00,Weekly shop,
            """;

        var preparation = new StatementImportPreparationService(
            database, new InstitutionStatementParser(), new TransactionRuleService(database));
        var batch = await preparation.PrepareAsync(
            account.Id, "atomic.csv", statement, StatementSourceProfile.AtomicBanking);

        var row = Assert.Single(batch.Rows);
        Assert.Equal("  groceries  ", row.SourceCategory);
        Assert.Equal(groceries.Id, row.CategoryId);
        Assert.Equal("Groceries", row.Category);
        Assert.False(row.CategorySuggestedByRule);
    }

    [Fact]
    public async Task PrepareAtomicImport_DoesNotMapIncompatibleSourceCategory()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlite(connection).Options;
        await using var database = new ApplicationDbContext(options);
        await database.Database.EnsureCreatedAsync();

        var account = new Account
        {
            Name = "Atomic Checking", Type = AccountType.Checking,
            CurrencyCode = "USD", Status = AccountStatus.Active, OpeningBalance = 0m
        };
        var income = new TransactionCategory
        {
            Name = "Salary", Type = TransactionCategoryType.Income, IsActive = true
        };
        await database.AddRangeAsync(account, income);
        await database.SaveChangesAsync();

        const string statement = """
            Transaction ID,Posting Date,Effective Date,Transaction Type,Posting Status,Amount,Check Number,Reference Number,Description,Transaction Category,Type,Balance,Memo,Extended Description
            atomic-002,11/25/2026,11/25/2026,Debit,Posted,-84.35,,,GROCERY MARKET,Salary,Purchase,1200.00,Weekly shop,
            """;

        var preparation = new StatementImportPreparationService(
            database, new InstitutionStatementParser(), new TransactionRuleService(database));
        var batch = await preparation.PrepareAsync(
            account.Id, "atomic.csv", statement, StatementSourceProfile.AtomicBanking);

        var row = Assert.Single(batch.Rows);
        Assert.Equal("Salary", row.SourceCategory);
        Assert.Null(row.CategoryId);
    }

    [Fact]
    public async Task ApplicationModel_CreatesCategoryAndMappingSchema()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlite(connection)
            .Options;

        await using var database = new ApplicationDbContext(options);
        await database.Database.EnsureCreatedAsync();

        var tables = new List<string>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table'";
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
                tables.Add(reader.GetString(0));
        }

        Assert.Contains("TransactionCategories", tables);
        Assert.Contains("TransactionRules", tables);
        Assert.Contains("TransactionCategoryMappings", tables);
        Assert.Contains("Transactions", tables);
        Assert.Contains("StatementImportRows", tables);
    }

}
