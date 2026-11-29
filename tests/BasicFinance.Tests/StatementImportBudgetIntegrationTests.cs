using BasicFinance.Web.Controllers;
using BasicFinance.Web.Data;
using BasicFinance.Web.Models;
using BasicFinance.Web.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace BasicFinance.Tests;

public sealed class StatementImportBudgetIntegrationTests
{
    [Fact]
    public async Task PreviewShowsCumulativeBudgetImpact_ConfirmPostsOnceAndBudgetActualCountsOnce()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options;
        await using var database = new ApplicationDbContext(options);
        await database.Database.MigrateAsync();

        var account = new Account
        {
            Name = "Checking", Type = AccountType.Checking, CurrencyCode = "USD",
            Status = AccountStatus.Active, OpeningBalance = 500m
        };
        var category = new TransactionCategory
        {
            Name = "Groceries", Type = TransactionCategoryType.Expense, IsActive = true
        };
        await database.AddRangeAsync(account, category);
        await database.SaveChangesAsync();

        var month = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        database.BudgetPeriods.Add(new BudgetPeriod
        {
            Name = month.ToString("MMMM yyyy"), Year = month.Year, Month = month.Month,
            CurrencyCode = "USD",
            Lines = [new BudgetLine { CategoryId = category.Id, PlannedAmount = 200m, RolloverAmount = 25m }]
        });
        database.Transactions.Add(new FinancialTransaction
        {
            AccountId = account.Id, Type = TransactionType.Expense, Description = "Existing groceries",
            CategoryId = category.Id, Amount = 50m, CurrencyCode = "USD", TransactionDate = DateTime.Today
        });
        var batch = new StatementImport
        {
            FileName = "checking.csv", AccountId = account.Id, Profile = StatementImportProfile.GenericCsv,
            Status = StatementImportStatus.Preview,
            Rows =
            [
                new StatementImportRow
                {
                    RowNumber = 2, TransactionDate = DateTime.Today, Description = "Market purchase",
                    Amount = 30m, Type = TransactionType.Expense, CategoryId = category.Id,
                    Decision = StatementImportRowDecision.ImportAsNew, DuplicateFingerprint = "fingerprint-1"
                },
                new StatementImportRow
                {
                    RowNumber = 3, TransactionDate = DateTime.Today, Description = "Grocery store",
                    Amount = 20m, Type = TransactionType.Expense, CategoryId = category.Id,
                    Decision = StatementImportRowDecision.ImportAsNew, DuplicateFingerprint = "fingerprint-2"
                }
            ]
        };
        database.StatementImports.Add(batch);
        await database.SaveChangesAsync();

        var rules = new TransactionRuleService(database);
        var preparation = new StatementImportPreparationService(database, new InstitutionStatementParser(), rules);
        var controller = CreateController(database, preparation, rules);

        var preview = Assert.IsType<ViewResult>(await controller.Preview(batch.Id, default));
        var impacts = Assert.IsType<Dictionary<int, ImportBudgetImpactViewModel>>(
            controller.ViewData["BudgetImpacts"]);
        Assert.Equal(145m, impacts[batch.Rows.OrderBy(row => row.RowNumber).First().Id].RemainingAfterImportRows);
        Assert.Equal(125m, impacts[batch.Rows.OrderBy(row => row.RowNumber).Last().Id].RemainingAfterImportRows);
        Assert.IsType<StatementImport>(preview.Model);

        var confirmed = Assert.IsType<RedirectToActionResult>(await controller.Confirm(batch.Id, default));
        Assert.Equal("Details", confirmed.ActionName);
        Assert.Equal(3, await database.Transactions.CountAsync());
        Assert.All(await database.Transactions.Where(transaction => transaction.Description == "Market purchase"
            || transaction.Description == "Grocery store").ToListAsync(),
            transaction => Assert.Equal(category.Name, transaction.Category));
        Assert.Equal(100m, await database.Transactions
            .Where(transaction => transaction.CategoryId == category.Id
                && transaction.Type == TransactionType.Expense
                && transaction.TransactionDate >= month
                && transaction.TransactionDate < month.AddMonths(1))
            .SumAsync(transaction => transaction.Amount));

        var repeated = Assert.IsType<RedirectToActionResult>(await controller.Confirm(batch.Id, default));
        Assert.Equal("Preview", repeated.ActionName);
        Assert.Equal(3, await database.Transactions.CountAsync());
        var actualAfterRepeatedConfirm = await database.Transactions
            .Where(transaction => transaction.CategoryId == category.Id
                && transaction.Type == TransactionType.Expense
                && transaction.TransactionDate >= month
                && transaction.TransactionDate < month.AddMonths(1))
            .SumAsync(transaction => transaction.Amount);
        Assert.Equal(100m, actualAfterRepeatedConfirm);
    }


    [Fact]
    public async Task AtomicImportConfirmation_PersistsTransactionCategoryForBudgetActuals()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options;
        await using var database = new ApplicationDbContext(options);
        await database.Database.MigrateAsync();

        var account = new Account
        {
            Name = "Atomic Checking", Type = AccountType.Checking, CurrencyCode = "USD",
            Status = AccountStatus.Active, OpeningBalance = 0m
        };
        var groceries = new TransactionCategory
        {
            Name = "Groceries", Type = TransactionCategoryType.Expense, IsActive = true
        };
        await database.AddRangeAsync(account, groceries);
        await database.SaveChangesAsync();

        var month = new DateTime(2026, 11, 1);
        database.BudgetPeriods.Add(new BudgetPeriod
        {
            Name = "November 2026", Year = 2026, Month = 11, CurrencyCode = "USD",
            Lines = [new BudgetLine { CategoryId = groceries.Id, PlannedAmount = 300m }]
        });
        await database.SaveChangesAsync();

        const string statement = """
            Transaction ID,Posting Date,Effective Date,Transaction Type,Posting Status,Amount,Check Number,Reference Number,Description,Transaction Category,Type,Balance,Memo,Extended Description
            atomic-101,11/25/2026,11/25/2026,Debit,Posted,-84.35,,,GROCERY MARKET,  groceries  ,Purchase,1200.00,Weekly shop,
            """;
        var rules = new TransactionRuleService(database);
        var preparation = new StatementImportPreparationService(
            database, new InstitutionStatementParser(), rules);
        var batch = await preparation.PrepareAsync(
            account.Id, "atomic.csv", statement, StatementSourceProfile.AtomicBanking);
        var importRow = Assert.Single(batch.Rows);
        Assert.Equal(groceries.Id, importRow.CategoryId);
        Assert.Equal("Groceries", importRow.Category);

        var controller = CreateController(database, preparation, rules);
        var result = Assert.IsType<RedirectToActionResult>(await controller.Confirm(batch.Id, default));
        Assert.Equal("Details", result.ActionName);

        var posted = await database.Transactions
            .Include(transaction => transaction.TransactionCategory)
            .SingleAsync(transaction => transaction.ImportFingerprint == importRow.DuplicateFingerprint);
        Assert.Equal(groceries.Id, posted.CategoryId);
        Assert.Equal("Groceries", posted.Category);
        Assert.NotNull(posted.TransactionCategory);
        Assert.Equal(groceries.Id, posted.TransactionCategory.Id);

        var budgetActual = await database.Transactions
            .Where(transaction => transaction.CategoryId == groceries.Id
                && transaction.Type == TransactionType.Expense
                && transaction.TransactionDate >= month
                && transaction.TransactionDate < month.AddMonths(1))
            .SumAsync(transaction => transaction.Amount);
        Assert.Equal(84.35m, budgetActual);
    }

    private static ImportsController CreateController(
        ApplicationDbContext database,
        StatementImportPreparationService preparation,
        TransactionRuleService rules)
    {
        var controller = new ImportsController(database, preparation, rules)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        controller.TempData = new TempDataDictionary(controller.HttpContext, new TestTempDataProvider());
        return controller;
    }

    private sealed class TestTempDataProvider : ITempDataProvider
    {
        public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
        public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
    }
}
