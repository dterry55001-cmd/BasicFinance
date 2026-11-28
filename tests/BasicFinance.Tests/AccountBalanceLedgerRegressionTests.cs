using BasicFinance.Web.Data;
using BasicFinance.Web.Models;
using BasicFinance.Web.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace BasicFinance.Tests;

public sealed class AccountBalanceLedgerRegressionTests
{
    [Fact]
    public async Task GetBalanceAtAsync_ReconcilesAssetLiabilityAndTransferEntriesWithoutDoubleCounting()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlite(connection)
            .Options;
        await using var database = new ApplicationDbContext(options);
        await database.Database.EnsureCreatedAsync();

        var checking = new Account
        {
            Name = "Checking", Type = AccountType.Checking, CurrencyCode = "USD",
            OpeningBalance = 1000m, Status = AccountStatus.Active
        };
        var savings = new Account
        {
            Name = "Savings", Type = AccountType.Savings, CurrencyCode = "USD",
            OpeningBalance = 200m, Status = AccountStatus.Active
        };
        var loan = new Account
        {
            Name = "Loan", Type = AccountType.Debt, CurrencyCode = "USD",
            OpeningBalance = 500m, Status = AccountStatus.Active
        };
        var creditCard = new Account
        {
            Name = "Credit card", Type = AccountType.CreditCard, CurrencyCode = "USD",
            OpeningBalance = 300m, Status = AccountStatus.Active
        };
        database.Accounts.AddRange(checking, savings, loan, creditCard);
        await database.SaveChangesAsync();

        var cutoff = new DateTime(2026, 11, 15);
        database.Transactions.AddRange(
            new FinancialTransaction
            {
                AccountId = checking.Id, Type = TransactionType.Expense, Description = "Groceries",
                Amount = 50m, CurrencyCode = "USD", TransactionDate = cutoff.AddDays(-3)
            },
            new FinancialTransaction
            {
                AccountId = checking.Id, Type = TransactionType.Income, Description = "Paycheck",
                Amount = 100m, CurrencyCode = "USD", TransactionDate = cutoff.AddDays(-2)
            },
            new FinancialTransaction
            {
                AccountId = checking.Id, RelatedAccountId = savings.Id, Type = TransactionType.Transfer,
                Description = "Move to savings", Amount = 200m, CurrencyCode = "USD",
                TransactionDate = cutoff.AddDays(-1)
            },
            new FinancialTransaction
            {
                AccountId = checking.Id, RelatedAccountId = loan.Id, Type = TransactionType.Transfer,
                Description = "Loan principal", Amount = 75m, CurrencyCode = "USD",
                TransactionDate = cutoff
            },
            new FinancialTransaction
            {
                AccountId = checking.Id, RelatedAccountId = creditCard.Id, Type = TransactionType.Transfer,
                Description = "Card payment", Amount = 25m, CurrencyCode = "USD",
                TransactionDate = cutoff
            },
            new FinancialTransaction
            {
                AccountId = checking.Id, Type = TransactionType.Expense, Description = "Future expense",
                Amount = 500m, CurrencyCode = "USD", TransactionDate = cutoff.AddDays(1)
            });
        database.Transactions.Add(new FinancialTransaction
        {
            AccountId = checking.Id, Type = TransactionType.Income, Description = "Mismatched currency entry",
            Amount = 9999m, CurrencyCode = "EUR", TransactionDate = cutoff
        });
        await database.SaveChangesAsync();

        var service = new AccountBalanceService(database);

        Assert.Equal(750m, await service.GetBalanceAtAsync(checking.Id, cutoff));
        Assert.Equal(400m, await service.GetBalanceAtAsync(savings.Id, cutoff));
        Assert.Equal(425m, await service.GetBalanceAtAsync(loan.Id, cutoff));
        Assert.Equal(275m, await service.GetBalanceAtAsync(creditCard.Id, cutoff));

        Assert.Equal(250m, await service.GetBalanceAsync(checking.Id));
        Assert.Equal(400m, await service.GetBalanceAsync(savings.Id));
        Assert.Equal(425m, await service.GetBalanceAsync(loan.Id));
        Assert.Equal(275m, await service.GetBalanceAsync(creditCard.Id));

        var transferCount = await database.Transactions.CountAsync(x => x.Type == TransactionType.Transfer);
        Assert.Equal(3, transferCount);
    }
}
