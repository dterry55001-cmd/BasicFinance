using BasicFinance.Web.Models;
using BasicFinance.Web.Services;
using Xunit;

namespace BasicFinance.Tests;

public sealed class StatementImportReconciliationTests
{
    [Fact]
    public void SafeLedgerMatch_RecognizesOneNormalizedAccountScopedCandidate()
    {
        var ledger = new[]
        {
            new FinancialTransaction
            {
                Id = 12,
                AccountId = 4,
                Type = TransactionType.Expense,
                Amount = 42.75m,
                TransactionDate = new DateTime(2026, 11, 10),
                Description = "POS DEBIT ACME MARKET"
            }
        };

        var matched = StatementImportPreparationService.IsUnambiguousLedgerMatch(
            new DateTime(2026, 11, 10),
            42.75m,
            TransactionType.Expense,
            "ACME MARKET",
            ledger);

        Assert.True(matched);
    }

    [Fact]
    public void SafeLedgerMatch_RejectsAmbiguousCandidates()
    {
        var ledger = new[]
        {
            new FinancialTransaction
            {
                Id = 12, AccountId = 4, Type = TransactionType.Expense,
                Amount = 42.75m, TransactionDate = new DateTime(2026, 11, 10),
                Description = "ACME MARKET"
            },
            new FinancialTransaction
            {
                Id = 13, AccountId = 4, Type = TransactionType.Expense,
                Amount = 42.75m, TransactionDate = new DateTime(2026, 11, 10),
                Description = "ACME MARKET"
            }
        };

        Assert.False(StatementImportPreparationService.IsUnambiguousLedgerMatch(
            new DateTime(2026, 11, 10), 42.75m, TransactionType.Expense, "ACME MARKET", ledger));
    }

    [Fact]
    public void SafeLedgerMatch_RequiresExactDateAmountTypeAndNormalizedMerchant()
    {
        var ledger = new[]
        {
            new FinancialTransaction
            {
                Id = 12, AccountId = 4, Type = TransactionType.Expense,
                Amount = 42.75m, TransactionDate = new DateTime(2026, 11, 10),
                Description = "ACME MARKET"
            }
        };

        Assert.False(StatementImportPreparationService.IsUnambiguousLedgerMatch(
            new DateTime(2026, 11, 11), 42.75m, TransactionType.Expense, "ACME MARKET", ledger));
        Assert.False(StatementImportPreparationService.IsUnambiguousLedgerMatch(
            new DateTime(2026, 11, 10), 42.74m, TransactionType.Expense, "ACME MARKET", ledger));
        Assert.False(StatementImportPreparationService.IsUnambiguousLedgerMatch(
            new DateTime(2026, 11, 10), 42.75m, TransactionType.Income, "ACME MARKET", ledger));
        Assert.False(StatementImportPreparationService.IsUnambiguousLedgerMatch(
            new DateTime(2026, 11, 10), 42.75m, TransactionType.Expense, "DIFFERENT MERCHANT", ledger));
    }
}
