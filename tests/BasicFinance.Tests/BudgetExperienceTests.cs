using BasicFinance.Web.Controllers;
using BasicFinance.Web.Data;
using BasicFinance.Web.Models;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace BasicFinance.Tests;

public sealed class BudgetExperienceTests
{
    [Fact]
    public async Task Index_ReportsPreviousMonthActualsAndAdjustedBudget()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options;
        await using var database = new ApplicationDbContext(options);
        await database.Database.MigrateAsync();

        var current = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        var previous = current.AddMonths(-1);
        var account = new Account { Name = "Checking", Type = AccountType.Checking, CurrencyCode = "USD", Status = AccountStatus.Active };
        var category = new TransactionCategory { Name = "Groceries", Type = TransactionCategoryType.Expense, IsActive = true };
        database.AddRange(account, category);
        await database.SaveChangesAsync();

        database.BudgetPeriods.AddRange(
            new BudgetPeriod { Name = previous.ToString("MMMM yyyy"), Year = previous.Year, Month = previous.Month, CurrencyCode = "USD", Lines = [new BudgetLine { CategoryId = category.Id, PlannedAmount = 500m }] },
            new BudgetPeriod { Name = current.ToString("MMMM yyyy"), Year = current.Year, Month = current.Month, CurrencyCode = "USD", RolloverEnabled = true, Lines = [new BudgetLine { CategoryId = category.Id, PlannedAmount = 600m, RolloverAmount = 50m }] });
        database.Transactions.AddRange(
            new FinancialTransaction { AccountId = account.Id, Type = TransactionType.Expense, Description = "Previous groceries", Amount = 125m, CurrencyCode = "USD", TransactionDate = previous.AddDays(2), CategoryId = category.Id },
            new FinancialTransaction { AccountId = account.Id, Type = TransactionType.Expense, Description = "Current groceries", Amount = 75m, CurrencyCode = "USD", TransactionDate = current.AddDays(2), CategoryId = category.Id });
        await database.SaveChangesAsync();

        var controller = new BudgetsController(database);
        var result = Assert.IsType<ViewResult>(await controller.Index(current.Year, current.Month, CancellationToken.None));
        var model = Assert.IsType<BudgetIndexViewModel>(result.Model);
        var line = Assert.Single(model.Lines);
        Assert.Equal(125m, line.PreviousActualAmount);
        Assert.Equal(75m, line.ActualAmount);
        Assert.Equal(650m, line.AdjustedBudget);
        Assert.Equal(575m, model.TotalRemaining);
        Assert.Equal(125m, model.PreviousTotalActual);
    }

    [Fact]
    public async Task History_ReportsPlannedRolloverAndLedgerActualsByMonth()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options;
        await using var database = new ApplicationDbContext(options);
        await database.Database.MigrateAsync();

        var current = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        var account = new Account { Name = "Checking", Type = AccountType.Checking, CurrencyCode = "USD", Status = AccountStatus.Active };
        var category = new TransactionCategory { Name = "Dining", Type = TransactionCategoryType.Expense, IsActive = true };
        database.AddRange(account, category);
        await database.SaveChangesAsync();
        database.BudgetPeriods.Add(new BudgetPeriod
        {
            Name = current.ToString("MMMM yyyy"), Year = current.Year, Month = current.Month, CurrencyCode = "USD",
            Lines = [new BudgetLine { CategoryId = category.Id, PlannedAmount = 400m, RolloverAmount = 25m }]
        });
        database.Transactions.Add(new FinancialTransaction
        {
            AccountId = account.Id, Type = TransactionType.Expense, Description = "Dinner",
            Amount = 100m, CurrencyCode = "USD", TransactionDate = current.AddDays(1), CategoryId = category.Id
        });
        await database.SaveChangesAsync();

        var result = Assert.IsType<ViewResult>(await new BudgetsController(database).History(12, CancellationToken.None));
        var model = Assert.IsType<BudgetHistoryViewModel>(result.Model);
        var row = Assert.Single(model.Rows);
        Assert.Equal(400m, row.Planned);
        Assert.Equal(25m, row.Rollover);
        Assert.Equal(425m, row.Adjusted);
        Assert.Equal(100m, row.Actual);
        Assert.Equal(325m, row.Remaining);
    }
}
