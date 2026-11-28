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

public sealed class SavingsReconciliationControllerTests
{
    [Fact]
    public async Task Run_RecognizesIncomingTransferAndAllowsExplicitMatch()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlite(connection)
            .Options;
        await using var database = new ApplicationDbContext(options);
        await database.Database.MigrateAsync();

        var sourceAccount = new Account
        {
            Name = "Checking",
            Type = AccountType.Checking,
            CurrencyCode = "USD",
            OpeningBalance = 2000m,
            Status = AccountStatus.Active
        };
        var savingsAccount = new Account
        {
            Name = "Emergency savings",
            Type = AccountType.Savings,
            CurrencyCode = "USD",
            OpeningBalance = 1000m,
            Status = AccountStatus.Active
        };
        database.Accounts.AddRange(sourceAccount, savingsAccount);
        await database.SaveChangesAsync();

        var goal = new SavingsGoal
        {
            Name = "Emergency reserve",
            TargetAmount = 5000m,
            CurrencyCode = "USD",
            StartDate = new DateTime(2026, 1, 1),
            Status = SavingsGoalStatus.Active,
            LinkedAccountId = savingsAccount.Id
        };
        database.SavingsGoals.Add(goal);
        await database.SaveChangesAsync();

        var transactionDate = new DateTime(2026, 11, 5);
        var transaction = new FinancialTransaction
        {
            AccountId = sourceAccount.Id,
            RelatedAccountId = savingsAccount.Id,
            Type = TransactionType.Transfer,
            Description = "Transfer to emergency savings",
            Amount = 125m,
            CurrencyCode = "USD",
            TransactionDate = transactionDate
        };
        var contribution = new SavingsContribution
        {
            SavingsGoalId = goal.Id,
            Amount = 125m,
            Type = SavingsContributionType.Contribution,
            ContributionDate = transactionDate
        };
        database.Transactions.Add(transaction);
        database.SavingsContributions.Add(contribution);
        await database.SaveChangesAsync();

        var controller = new SavingsReconciliationController(
            database, new AccountBalanceService(database), new SavingsGoalService(),
            new SavingsNotificationService(database, new SavingsGoalService()));
        controller.TempData = new TempDataDictionary(new DefaultHttpContext(), new InMemoryTempDataProvider());

        var runResult = await controller.Run(goal.Id, new DateTime(2026, 11, 1), DateTime.Today,
            1125m, CancellationToken.None);
        var redirect = Assert.IsType<RedirectToActionResult>(runResult);
        Assert.Equal(nameof(SavingsReconciliationController.Details), redirect.ActionName);

        var session = await database.SavingsReconciliationSessions
            .Include(x => x.Items).SingleAsync();
        Assert.Equal(1125m, session.CalculatedAccountBalance);
        Assert.Equal(0m, session.Difference);
        var transactionItem = Assert.Single(session.Items, x => x.TransactionId == transaction.Id);
        Assert.Equal(SavingsReconciliationItemStatus.UnmatchedTransaction, transactionItem.Status);
        var exceptionAlert = await database.SavingsNotifications.SingleAsync();
        Assert.Equal("Reconciliation exceptions", exceptionAlert.Category);
        Assert.Contains("1 unmatched transaction", exceptionAlert.Message);

        var matchResult = await controller.Match(session.Id, transaction.Id, contribution.Id, CancellationToken.None);
        Assert.IsType<RedirectToActionResult>(matchResult);

        await database.Entry(contribution).ReloadAsync();
        Assert.Equal(transaction.Id, contribution.TransactionId);
        await database.Entry(transactionItem).ReloadAsync();
        Assert.Equal(SavingsReconciliationItemStatus.Matched, transactionItem.Status);
        await database.Entry(session).ReloadAsync();
        Assert.Equal(1, session.MatchedCount);
        Assert.Equal(0, session.UnmatchedContributionCount);

        var duplicateContribution = new SavingsContribution
        {
            SavingsGoalId = goal.Id,
            Amount = 125m,
            Type = SavingsContributionType.Contribution,
            ContributionDate = transactionDate
        };
        var duplicateSession = new SavingsReconciliationSession
        {
            SavingsGoalId = goal.Id,
            AccountId = savingsAccount.Id,
            PeriodStart = transactionDate,
            PeriodEnd = transactionDate,
            StatementClosingBalance = 1125m,
            CalculatedAccountBalance = 1125m,
            Difference = 0m
        };
        var duplicateItem = new SavingsReconciliationItem
        {
            TransactionId = transaction.Id,
            Status = SavingsReconciliationItemStatus.UnmatchedTransaction,
            Amount = 125m,
            EventDate = transactionDate,
            Description = transaction.Description
        };
        duplicateSession.Items.Add(duplicateItem);
        database.SavingsContributions.Add(duplicateContribution);
        database.SavingsReconciliationSessions.Add(duplicateSession);
        await database.SaveChangesAsync();

        await controller.Match(duplicateSession.Id, transaction.Id, duplicateContribution.Id, CancellationToken.None);

        await database.Entry(duplicateContribution).ReloadAsync();
        await database.Entry(duplicateItem).ReloadAsync();
        Assert.Null(duplicateContribution.TransactionId);
        Assert.Equal(SavingsReconciliationItemStatus.UnmatchedTransaction, duplicateItem.Status);
        Assert.Contains("must be unlinked", controller.TempData["ErrorMessage"]?.ToString());
    }

    [Fact]
    public async Task Run_RejectsInvalidPeriodAndUnlinkedGoal()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlite(connection)
            .Options;
        await using var database = new ApplicationDbContext(options);
        await database.Database.MigrateAsync();

        var goal = new SavingsGoal
        {
            Name = "Vacation",
            TargetAmount = 1000m,
            CurrencyCode = "USD",
            StartDate = new DateTime(2026, 1, 1),
            Status = SavingsGoalStatus.Active
        };
        database.SavingsGoals.Add(goal);
        await database.SaveChangesAsync();

        var controller = new SavingsReconciliationController(
            database, new AccountBalanceService(database), new SavingsGoalService(),
            new SavingsNotificationService(database, new SavingsGoalService()));
        controller.TempData = new TempDataDictionary(new DefaultHttpContext(), new InMemoryTempDataProvider());

        var result = await controller.Run(goal.Id, DateTime.Today, DateTime.Today.AddDays(1), 0m, CancellationToken.None);

        Assert.IsType<RedirectToActionResult>(result);
        Assert.Empty(await database.SavingsReconciliationSessions.ToListAsync());
    }
}


internal sealed class InMemoryTempDataProvider : ITempDataProvider
{
    public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
    public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }

    [Fact]
    public async Task Run_RecognizesOutgoingTransferAsWithdrawalAndAllowsExplicitMatch()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options;
        await using var database = new ApplicationDbContext(options);
        await database.Database.MigrateAsync();

        var savingsAccount = new Account
        {
            Name = "Emergency savings", Type = AccountType.Savings, CurrencyCode = "USD",
            OpeningBalance = 1000m, Status = AccountStatus.Active
        };
        var checkingAccount = new Account
        {
            Name = "Checking", Type = AccountType.Checking, CurrencyCode = "USD",
            OpeningBalance = 500m, Status = AccountStatus.Active
        };
        database.Accounts.AddRange(savingsAccount, checkingAccount);
        await database.SaveChangesAsync();

        var goal = new SavingsGoal
        {
            Name = "Emergency reserve", TargetAmount = 5000m, CurrencyCode = "USD",
            StartDate = new DateTime(2026, 1, 1), Status = SavingsGoalStatus.Active,
            LinkedAccountId = savingsAccount.Id
        };
        database.SavingsGoals.Add(goal);
        await database.SaveChangesAsync();

        var transactionDate = new DateTime(2026, 11, 10);
        var transaction = new FinancialTransaction
        {
            AccountId = savingsAccount.Id, RelatedAccountId = checkingAccount.Id,
            Type = TransactionType.Transfer, Description = "Emergency withdrawal",
            Amount = 150m, CurrencyCode = "USD", TransactionDate = transactionDate
        };
        var withdrawal = new SavingsContribution
        {
            SavingsGoalId = goal.Id, Amount = 150m, Type = SavingsContributionType.Withdrawal,
            ContributionDate = transactionDate
        };
        database.Transactions.Add(transaction);
        database.SavingsContributions.Add(withdrawal);
        await database.SaveChangesAsync();

        var service = new SavingsGoalService();
        var controller = new SavingsReconciliationController(database,
            new AccountBalanceService(database), service,
            new SavingsNotificationService(database, service));
        controller.TempData = new TempDataDictionary(new DefaultHttpContext(), new InMemoryTempDataProvider());

        var runResult = await controller.Run(goal.Id, new DateTime(2026, 11, 1), DateTime.Today,
            850m, CancellationToken.None);
        var redirect = Assert.IsType<RedirectToActionResult>(runResult);
        Assert.Equal(nameof(SavingsReconciliationController.Details), redirect.ActionName);

        var session = await database.SavingsReconciliationSessions.Include(x => x.Items).SingleAsync();
        Assert.Equal(850m, session.CalculatedAccountBalance);
        Assert.Equal(0m, session.Difference);
        var item = Assert.Single(session.Items, x => x.TransactionId == transaction.Id);
        Assert.Equal(SavingsReconciliationItemStatus.UnmatchedTransaction, item.Status);

        var matchResult = await controller.Match(session.Id, transaction.Id, withdrawal.Id, CancellationToken.None);
        Assert.IsType<RedirectToActionResult>(matchResult);
        await database.Entry(withdrawal).ReloadAsync();
        await database.Entry(item).ReloadAsync();
        Assert.Equal(transaction.Id, withdrawal.TransactionId);
        Assert.Equal(SavingsReconciliationItemStatus.Matched, item.Status);
        Assert.Equal(850m, await new AccountBalanceService(database).GetBalanceAsync(savingsAccount.Id));
    }

    [Fact]
    public async Task ManualSavingsContribution_ChangesGoalProgressButNotLedgerAccountBalance()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options;
        await using var database = new ApplicationDbContext(options);
        await database.Database.MigrateAsync();

        var account = new Account
        {
            Name = "Savings", Type = AccountType.Savings, CurrencyCode = "USD",
            OpeningBalance = 1000m, Status = AccountStatus.Active
        };
        database.Accounts.Add(account);
        await database.SaveChangesAsync();
        var goal = new SavingsGoal
        {
            Name = "Reserve", TargetAmount = 2000m, CurrencyCode = "USD",
            StartDate = new DateTime(2026, 1, 1), Status = SavingsGoalStatus.Active,
            LinkedAccountId = account.Id
        };
        goal.Contributions.Add(new SavingsContribution
        {
            Amount = 250m, Type = SavingsContributionType.Contribution,
            ContributionDate = new DateTime(2026, 11, 1),
            Notes = "Manually recorded, not yet matched to bank activity"
        });
        database.SavingsGoals.Add(goal);
        await database.SaveChangesAsync();

        var ledgerBalance = await new AccountBalanceService(database).GetBalanceAsync(account.Id);
        var progress = new SavingsGoalService().CalculateProgress(goal, new DateTime(2026, 11, 28));

        Assert.Equal(1000m, ledgerBalance);
        Assert.Equal(250m, progress.CurrentAmount);
        Assert.Null(goal.Contributions.Single().TransactionId);
    }
}
