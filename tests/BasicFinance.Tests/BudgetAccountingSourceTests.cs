using BasicFinance.Web.Controllers;
using BasicFinance.Web.Data;
using BasicFinance.Web.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace BasicFinance.Tests;

public sealed class BudgetAccountingSourceTests
{
    [Fact]
    public async Task Index_UsesOnlyPostedCategorizedExpenseTransactionsAsActuals()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlite(connection)
            .Options;
        await using var database = new ApplicationDbContext(options);
        await database.Database.MigrateAsync();

        var account = new Account
        {
            Name = "Checking",
            Type = AccountType.Checking,
            CurrencyCode = "USD",
            OpeningBalance = 2000m,
            Status = AccountStatus.Active
        };
        var category = new TransactionCategory
        {
            Name = "Groceries",
            Type = TransactionCategoryType.Expense,
            IsActive = true
        };
        var inactiveCategory = new TransactionCategory
        {
            Name = "Archived dining",
            Type = TransactionCategoryType.Expense,
            IsActive = false
        };
        database.Accounts.Add(account);
        database.TransactionCategories.AddRange(category, inactiveCategory);
        await database.SaveChangesAsync();

        var today = DateTime.Today;
        var period = new BudgetPeriod
        {
            Name = today.ToString("MMMM yyyy"),
            Year = today.Year,
            Month = today.Month,
            CurrencyCode = "USD",
            Lines =
            [
                new BudgetLine { CategoryId = category.Id, PlannedAmount = 1000m },
                new BudgetLine { CategoryId = inactiveCategory.Id, PlannedAmount = 300m }
            ]
        };
        database.BudgetPeriods.Add(period);
        database.Transactions.AddRange(
            new FinancialTransaction
            {
                AccountId = account.Id,
                Type = TransactionType.Expense,
                Description = "Posted grocery expense",
                Amount = 75m,
                CurrencyCode = "USD",
                TransactionDate = today,
                CategoryId = category.Id
            },
            new FinancialTransaction
            {
                AccountId = account.Id,
                Type = TransactionType.Expense,
                Description = "Future-dated grocery expense",
                Amount = 900m,
                CurrencyCode = "USD",
                TransactionDate = today.AddDays(1),
                CategoryId = category.Id
            },
            new FinancialTransaction
            {
                AccountId = account.Id,
                Type = TransactionType.Transfer,
                Description = "Transfer",
                Amount = 125m,
                CurrencyCode = "USD",
                TransactionDate = today,
                CategoryId = category.Id
            },
            new FinancialTransaction
            {
                AccountId = account.Id,
                Type = TransactionType.Income,
                Description = "Income",
                Amount = 500m,
                CurrencyCode = "USD",
                TransactionDate = today,
                CategoryId = category.Id
            },
            new FinancialTransaction
            {
                AccountId = account.Id,
                Type = TransactionType.Expense,
                Description = "Archived category expense",
                Amount = 40m,
                CurrencyCode = "USD",
                TransactionDate = today,
                CategoryId = inactiveCategory.Id
            },
            new FinancialTransaction
            {
                AccountId = account.Id,
                Type = TransactionType.Expense,
                Description = "Uncategorized expense",
                Amount = 25m,
                CurrencyCode = "USD",
                TransactionDate = today
            });
        await database.SaveChangesAsync();

        var controller = new BudgetsController(database);
        var result = await controller.Index(today.Year, today.Month, CancellationToken.None);

        var view = Assert.IsType<ViewResult>(result);
        var model = Assert.IsType<BudgetIndexViewModel>(view.Model);
        Assert.Equal(2, model.Lines.Count);
        var line = Assert.Single(model.Lines, x => x.CategoryId == category.Id);
        var inactiveLine = Assert.Single(model.Lines, x => x.CategoryId == inactiveCategory.Id);
        Assert.Equal(1000m, line.PlannedAmount);
        Assert.Equal(75m, line.ActualAmount);
        Assert.Equal(300m, inactiveLine.PlannedAmount);
        Assert.Equal(40m, inactiveLine.ActualAmount);
        Assert.Equal(115m, model.TotalActual);
    }

    [Fact]
    public async Task CopyPreviousMonth_RolloverUsesOnlyPostedCategorizedExpenseActuals()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlite(connection)
            .Options;
        await using var database = new ApplicationDbContext(options);
        await database.Database.MigrateAsync();

        var today = DateTime.Today;
        var previousStart = new DateTime(today.Year, today.Month, 1).AddMonths(-1);
        var account = new Account
        {
            Name = "Checking", Type = AccountType.Checking, CurrencyCode = "USD",
            OpeningBalance = 2000m, Status = AccountStatus.Active
        };
        var category = new TransactionCategory
        {
            Name = "Groceries", Type = TransactionCategoryType.Expense, IsActive = true
        };
        database.Accounts.Add(account);
        database.TransactionCategories.Add(category);
        await database.SaveChangesAsync();

        database.BudgetPeriods.Add(new BudgetPeriod
        {
            Name = previousStart.ToString("MMMM yyyy"),
            Year = previousStart.Year,
            Month = previousStart.Month,
            CurrencyCode = "USD",
            RolloverEnabled = true,
            Lines = [new BudgetLine { CategoryId = category.Id, PlannedAmount = 1000m }]
        });
        database.Transactions.AddRange(
            new FinancialTransaction
            {
                AccountId = account.Id, Type = TransactionType.Expense, Description = "Posted expense",
                Amount = 75m, CurrencyCode = "USD", TransactionDate = previousStart.AddDays(5),
                CategoryId = category.Id
            },
            new FinancialTransaction
            {
                AccountId = account.Id, Type = TransactionType.Expense, Description = "Future expense",
                Amount = 900m, CurrencyCode = "USD", TransactionDate = today.AddDays(1),
                CategoryId = category.Id
            },
            new FinancialTransaction
            {
                AccountId = account.Id, Type = TransactionType.Transfer, Description = "Transfer",
                Amount = 125m, CurrencyCode = "USD", TransactionDate = previousStart.AddDays(6),
                CategoryId = category.Id
            },
            new FinancialTransaction
            {
                AccountId = account.Id, Type = TransactionType.Income, Description = "Income",
                Amount = 500m, CurrencyCode = "USD", TransactionDate = previousStart.AddDays(7),
                CategoryId = category.Id
            });
        await database.SaveChangesAsync();

        var controller = new BudgetsController(database)
        {
            TempData = new TempDataDictionary(new DefaultHttpContext(), new InMemoryTempDataProvider())
        };
        var result = await controller.CopyPreviousMonth(today.Year, today.Month, CancellationToken.None);

        Assert.IsType<RedirectToActionResult>(result);
        var copied = await database.BudgetPeriods
            .Include(x => x.Lines)
            .SingleAsync(x => x.Year == today.Year && x.Month == today.Month && x.CurrencyCode == "USD");
        Assert.Equal(925m, Assert.Single(copied.Lines).RolloverAmount);
    }

}
