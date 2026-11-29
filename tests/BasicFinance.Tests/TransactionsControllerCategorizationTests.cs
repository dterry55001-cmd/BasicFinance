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

public sealed class TransactionsControllerCategorizationTests
{
    [Fact]
    public async Task SuggestCategory_ReturnsCompatibleRuleSuggestionWithoutCreatingLedgerEntry()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options;
        await using var database = new ApplicationDbContext(options);
        await database.Database.EnsureCreatedAsync();

        var account = new Account { Name = "Checking", Type = AccountType.Checking, CurrencyCode = "USD" };
        var category = new TransactionCategory { Name = "Fuel", Type = TransactionCategoryType.Expense };
        database.AddRange(account, category);
        await database.SaveChangesAsync();
        database.TransactionRules.Add(new TransactionRule
        {
            Name = "Fuel merchant", MatchText = "SHELL", MatchType = TransactionRuleMatchType.Contains,
            TransactionCategoryId = category.Id, TransactionType = TransactionType.Expense
        });
        await database.SaveChangesAsync();

        var controller = CreateController(database);
        var result = await controller.SuggestCategory("SHELL OIL 1234", account.Id, TransactionType.Expense, null, null, null, null, default);

        Assert.IsType<JsonResult>(result);
        Assert.Empty(await database.Transactions.ToListAsync());
    }

    [Fact]
    public async Task Create_LearnsAccountSpecificMerchantRuleOnlyWhenUserOptsIn()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options;
        await using var database = new ApplicationDbContext(options);
        await database.Database.EnsureCreatedAsync();

        var account = new Account { Name = "Checking", Type = AccountType.Checking, CurrencyCode = "USD" };
        var category = new TransactionCategory { Name = "Fuel", Type = TransactionCategoryType.Expense };
        database.AddRange(account, category);
        await database.SaveChangesAsync();

        var controller = CreateController(database);
        var result = await controller.Create(new TransactionInputModel
        {
            AccountId = account.Id, Type = TransactionType.Expense, Description = "SHELL OIL 1234",
            CategoryId = category.Id, Amount = 24.50m, CurrencyCode = "USD",
            TransactionDate = new DateTime(2026, 11, 28), RememberCategoryForMerchant = true
        }, default);

        Assert.IsType<RedirectToActionResult>(result);
        var learned = await database.TransactionRules.SingleAsync();
        Assert.Equal(account.Id, learned.AccountId);
        Assert.Equal(category.Id, learned.TransactionCategoryId);
        Assert.Equal(TransactionRuleMatchType.Exact, learned.MatchType);
        Assert.Equal("SHELL OIL 1234", learned.MatchText);
        Assert.Single(await database.Transactions.ToListAsync());
    }

    [Fact]
    public async Task Edit_CategoryCorrectionDoesNotChangeAmountOrAccountBalance()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options;
        await using var database = new ApplicationDbContext(options);
        await database.Database.EnsureCreatedAsync();

        var account = new Account { Name = "Checking", Type = AccountType.Checking, CurrencyCode = "USD", OpeningBalance = 500m };
        var original = new TransactionCategory { Name = "Other", Type = TransactionCategoryType.Expense };
        var corrected = new TransactionCategory { Name = "Groceries", Type = TransactionCategoryType.Expense };
        database.AddRange(account, original, corrected);
        await database.SaveChangesAsync();
        var transaction = new FinancialTransaction
        {
            AccountId = account.Id, Type = TransactionType.Expense, Description = "MARKET",
            CategoryId = original.Id, Amount = 42.75m, CurrencyCode = "USD",
            TransactionDate = new DateTime(2026, 11, 28)
        };
        database.Transactions.Add(transaction);
        await database.SaveChangesAsync();

        var balances = new AccountBalanceService(database);
        var before = await balances.GetBalanceAsync(account.Id);
        var controller = CreateController(database);
        var result = await controller.Edit(transaction.Id, new TransactionInputModel
        {
            AccountId = account.Id, Type = TransactionType.Expense, Description = "MARKET",
            CategoryId = corrected.Id, Amount = 42.75m, CurrencyCode = "USD",
            TransactionDate = transaction.TransactionDate
        }, default);

        Assert.IsType<RedirectToActionResult>(result);
        var saved = await database.Transactions.SingleAsync();
        var after = await balances.GetBalanceAsync(account.Id);
        Assert.Equal(corrected.Id, saved.CategoryId);
        Assert.Equal(42.75m, saved.Amount);
        Assert.Equal(before, after);
    }

    [Fact]
    public async Task SuggestCategory_ReturnsProjectedMonthlyBudgetImpactForSelectedCategory()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options;
        await using var database = new ApplicationDbContext(options);
        await database.Database.EnsureCreatedAsync();

        var account = new Account { Name = "Checking", Type = AccountType.Checking, CurrencyCode = "USD" };
        var category = new TransactionCategory { Name = "Groceries", Type = TransactionCategoryType.Expense };
        database.AddRange(account, category);
        await database.SaveChangesAsync();
        var today = DateTime.Today;
        database.BudgetPeriods.Add(new BudgetPeriod
        {
            Name = today.ToString("MMMM yyyy"), Year = today.Year, Month = today.Month, CurrencyCode = "USD",
            Lines = [new BudgetLine { CategoryId = category.Id, PlannedAmount = 100m, RolloverAmount = 10m }]
        });
        database.Transactions.Add(new FinancialTransaction
        {
            AccountId = account.Id, Type = TransactionType.Expense, Description = "Existing groceries",
            CategoryId = category.Id, Amount = 50m, CurrencyCode = "USD", TransactionDate = today
        });
        await database.SaveChangesAsync();

        var controller = CreateController(database);
        var result = Assert.IsType<JsonResult>(await controller.SuggestCategory(
            "New grocery purchase", account.Id, TransactionType.Expense, category.Id, 25m, today, "USD", default));
        var impact = result.Value!.GetType().GetProperty("budgetImpact")!.GetValue(result.Value)!;
        var impactType = impact.GetType();
        Assert.Equal(60m, (decimal)impactType.GetProperty("remainingBefore")!.GetValue(impact)!);
        Assert.Equal(35m, (decimal)impactType.GetProperty("remainingAfter")!.GetValue(impact)!);
    }

    [Fact]
    public async Task UpdateCategory_ChangesLedgerCategoryAndBudgetClassificationWithoutChangingAmount()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options;
        await using var database = new ApplicationDbContext(options);
        await database.Database.EnsureCreatedAsync();

        var account = new Account { Name = "Checking", Type = AccountType.Checking, CurrencyCode = "USD", OpeningBalance = 500m };
        var oldCategory = new TransactionCategory { Name = "Uncategorized", Type = TransactionCategoryType.Expense };
        var groceries = new TransactionCategory { Name = "Groceries", Type = TransactionCategoryType.Expense };
        database.AddRange(account, oldCategory, groceries);
        await database.SaveChangesAsync();

        var transaction = new FinancialTransaction
        {
            AccountId = account.Id, Type = TransactionType.Expense, Description = "MARKET",
            CategoryId = oldCategory.Id, Category = oldCategory.Name, Amount = 42.75m,
            CurrencyCode = "USD", TransactionDate = new DateTime(2026, 11, 28)
        };
        database.Transactions.Add(transaction);
        await database.SaveChangesAsync();

        var balances = new AccountBalanceService(database);
        var before = await balances.GetBalanceAsync(account.Id);
        var controller = CreateController(database);
        var result = await controller.UpdateCategory(
            transaction.Id, groceries.Id, account.Id, null, null, null, null, null, default);

        Assert.IsType<RedirectToActionResult>(result);
        var saved = await database.Transactions.SingleAsync();
        Assert.Equal(groceries.Id, saved.CategoryId);
        Assert.Equal("Groceries", saved.Category);
        Assert.Equal(42.75m, saved.Amount);
        Assert.Equal(before, await balances.GetBalanceAsync(account.Id));
    }

    [Fact]
    public async Task UpdateCategory_RejectsCategoryWithWrongTransactionType()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options;
        await using var database = new ApplicationDbContext(options);
        await database.Database.EnsureCreatedAsync();

        var account = new Account { Name = "Checking", Type = AccountType.Checking, CurrencyCode = "USD" };
        var expense = new TransactionCategory { Name = "Groceries", Type = TransactionCategoryType.Expense };
        var income = new TransactionCategory { Name = "Salary", Type = TransactionCategoryType.Income };
        database.AddRange(account, expense, income);
        await database.SaveChangesAsync();
        var transaction = new FinancialTransaction
        {
            AccountId = account.Id, Type = TransactionType.Expense, Description = "MARKET",
            CategoryId = expense.Id, Category = expense.Name, Amount = 42.75m,
            CurrencyCode = "USD", TransactionDate = DateTime.Today
        };
        database.Transactions.Add(transaction);
        await database.SaveChangesAsync();

        var controller = CreateController(database);
        var result = await controller.UpdateCategory(
            transaction.Id, income.Id, account.Id, null, null, null, null, null, default);

        Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal(expense.Id, (await database.Transactions.SingleAsync()).CategoryId);
        Assert.Equal("Choose an active category that matches this transaction type.", controller.TempData["ErrorMessage"]);
    }

    private static TransactionsController CreateController(ApplicationDbContext database)
    {
        var controller = new TransactionsController(database, new TransactionRuleService(database))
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
