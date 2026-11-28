using BasicFinance.Web.Models;
using BasicFinance.Web.Services;
using Xunit;

namespace BasicFinance.Tests;

public sealed class StatementImportParserTests
{
    private readonly InstitutionStatementParser _parser = new();

    [Fact]
    public void DetectProfile_RecognizesGenericDebitCreditCsv()
    {
        const string statement = """
            Transaction Date,Merchant,Debit,Credit,Running Balance
            11/25/2026,GROCERY MARKET,84.35,,1200.00
            11/26/2026,PAYROLL,,2500.00,3700.00
            """;

        Assert.Equal(StatementSourceProfile.GenericCsv, _parser.DetectProfile(statement));
        var rows = _parser.Parse(statement, StatementSourceProfile.GenericCsv, "account-11");

        Assert.Equal(2, rows.Count);
        Assert.Equal(-84.35m, rows[0].SignedAmount);
        Assert.Equal("GROCERY MARKET", rows[0].Description);
        Assert.Equal(1200.00m, rows[0].RunningBalance);
        Assert.Equal(2500.00m, rows[1].SignedAmount);
    }

    [Fact]
    public void ParseGenericCsv_RejectsRowsWithBothDebitAndCredit()
    {
        const string statement = """
            Date,Description,Debit,Credit
            11/25/2026,INVALID ROW,25.00,25.00
            """;

        var row = Assert.Single(_parser.Parse(statement, StatementSourceProfile.GenericCsv, "account-11"));

        Assert.NotNull(row.ValidationError);
        Assert.Null(row.DuplicateFingerprint);
    }

    [Fact]
    public void ParseOfx_ExtractsPostedTransactionAndStableProviderIdentity()
    {
        const string statement = """
            OFXHEADER:100
            DATA:OFXSGML
            <OFX><BANKMSGSRSV1><STMTTRNRS><STMTRS><BANKTRANLIST>
            <STMTTRN>
            <TRNTYPE>DEBIT
            <DTPOSTED>20261125120000[-5:EST]
            <TRNAMT>-42.19
            <FITID>bank-transaction-1001
            <NAME>GROCERY MARKET
            <MEMO>Weekly groceries
            </STMTTRN>
            </BANKTRANLIST></STMTRS></STMTTRNRS></BANKMSGSRSV1></OFX>
            """;

        var row = Assert.Single(_parser.ParseOfx(statement, "account-7"));

        Assert.Equal(new DateTime(2026, 11, 25), row.TransactionDate);
        Assert.Equal(-42.19m, row.SignedAmount);
        Assert.Equal("GROCERY MARKET", row.Description);
        Assert.Equal("Weekly groceries", row.Memo);
        Assert.Equal("bank-transaction-1001", row.SourceReference);
        Assert.False(string.IsNullOrWhiteSpace(row.DuplicateFingerprint));
    }

    [Fact]
    public void ParseOfx_SupportsSgmlRecordsWithoutClosingTags()
    {
        const string statement = """
            OFXHEADER:100
            DATA:OFXSGML
            <OFX>
            <BANKTRANLIST>
            <STMTTRN>
            <TRNTYPE>DEBIT
            <DTPOSTED>20261125
            <TRNAMT>-18.50
            <FITID>sgml-transaction-1
            <NAME>COFFEE SHOP
            <STMTTRN>
            <TRNTYPE>CREDIT
            <DTPOSTED>20261126
            <TRNAMT>125.00
            <FITID>sgml-transaction-2
            <NAME>REFUND
            </BANKTRANLIST>
            </OFX>
            """;

        var rows = _parser.ParseOfx(statement, "account-7");

        Assert.Equal(2, rows.Count);
        Assert.Equal(-18.50m, rows[0].SignedAmount);
        Assert.Equal("COFFEE SHOP", rows[0].Description);
        Assert.Equal(125.00m, rows[1].SignedAmount);
        Assert.Equal("REFUND", rows[1].Description);
    }

    [Fact]
    public void ParseOfx_UsesProviderIdForDuplicateFingerprint()
    {
        const string first = "<STMTTRN><DTPOSTED>20261125<TRNAMT>-10.00<FITID>same-id<NAME>SHOP A</STMTTRN>";
        const string changed = "<STMTTRN><DTPOSTED>20261126<TRNAMT>-12.00<FITID>same-id<NAME>SHOP B</STMTTRN>";

        var firstFingerprint = Assert.Single(_parser.ParseOfx(first, "account-7")).DuplicateFingerprint;
        var changedFingerprint = Assert.Single(_parser.ParseOfx(changed, "account-7")).DuplicateFingerprint;

        Assert.Equal(firstFingerprint, changedFingerprint);
    }

    [Fact]
    public void ParseQif_ParsesSignedAmountDatePayeeMemoAndCheckNumber()
    {
        const string statement = """
            !Type:Bank
            D11/25'2026
            T-84.35
            CX
            N1042
            PGROCERY MARKET
            MWeekly groceries
            LFood:Groceries
            ^
            """;

        var row = Assert.Single(_parser.ParseQif(statement, "account-9"));

        Assert.Equal(new DateTime(2026, 11, 25), row.TransactionDate);
        Assert.Equal(-84.35m, row.SignedAmount);
        Assert.Equal("GROCERY MARKET", row.Description);
        Assert.Equal("Weekly groceries", row.Memo);
        Assert.Equal("1042", row.CheckNumber);
        Assert.Equal("Food:Groceries", row.SourceCategory);
        Assert.Null(row.ValidationError);
    }

    [Fact]
    public void ParseQif_KeepsMalformedRowsForPreviewWithValidationError()
    {
        const string statement = """
            !Type:Bank
            Dnot-a-date
            Tnot-an-amount
            PUnusable row
            ^
            """;

        var row = Assert.Single(_parser.ParseQif(statement, "account-9"));

        Assert.Null(row.TransactionDate);
        Assert.Null(row.SignedAmount);
        Assert.NotNull(row.ValidationError);
        Assert.Null(row.DuplicateFingerprint);
    }

    [Fact]
    public void ParseChaseCsv_ParsesNegativeAmountAndPostingDate()
    {
        const string statement = """
            Transaction Date,Post Date,Description,Category,Type,Amount,Memo
            11/25/2026,11/26/2026,GROCERY MARKET,Groceries,Sale,-84.35,Weekly shop
            """;

        var row = Assert.Single(_parser.Parse(statement, StatementSourceProfile.ChaseBanking, "account-2"));

        Assert.Equal(new DateTime(2026, 11, 25), row.TransactionDate);
        Assert.Equal(new DateTime(2026, 11, 26), row.PostingDate);
        Assert.Equal(-84.35m, row.SignedAmount);
        Assert.Equal("GROCERY MARKET", row.Description);
        Assert.Equal("Groceries", row.SourceCategory);
    }

    [Fact]
    public void ParseCsv_RejectsUnterminatedQuotedField()
    {
        const string statement = """
            Transaction Date,Post Date,Description,Category,Type,Amount,Memo
            11/25/2026,11/26/2026,"GROCERY MARKET,Groceries,Sale,-84.35,Weekly shop
            """;

        Assert.Throws<InvalidDataException>(() =>
            _parser.Parse(statement, StatementSourceProfile.ChaseBanking, "account-2"));
    }

    [Fact]
    public void Reconciliation_MatchesOneExistingLedgerTransactionWithNormalizedMerchant()
    {
        var existing = new[]
        {
            new FinancialTransaction
            {
                AccountId = 1,
                TransactionDate = new DateTime(2026, 11, 25),
                Amount = 84.35m,
                Type = TransactionType.Expense,
                Description = "POS DEBIT GROCERY MARKET"
            }
        };

        var matched = StatementImportPreparationService.IsUnambiguousLedgerMatch(
            new DateTime(2026, 11, 25), 84.35m, TransactionType.Expense,
            "GROCERY MARKET", existing);

        Assert.True(matched);
    }

    [Fact]
    public void Reconciliation_DoesNotAutoMatchWhenMoreThanOneLedgerEntryFits()
    {
        var existing = new[]
        {
            new FinancialTransaction { TransactionDate = new DateTime(2026, 11, 25), Amount = 12m, Type = TransactionType.Expense, Description = "COFFEE SHOP" },
            new FinancialTransaction { TransactionDate = new DateTime(2026, 11, 25), Amount = 12m, Type = TransactionType.Expense, Description = "POS DEBIT COFFEE SHOP" }
        };

        var matched = StatementImportPreparationService.IsUnambiguousLedgerMatch(
            new DateTime(2026, 11, 25), 12m, TransactionType.Expense, "COFFEE SHOP", existing);

        Assert.False(matched);
    }

    [Fact]
    public void Reconciliation_DoesNotMatchDifferentAmountOrTransactionType()
    {
        var existing = new[]
        {
            new FinancialTransaction
            {
                TransactionDate = new DateTime(2026, 11, 25),
                Amount = 12m,
                Type = TransactionType.Income,
                Description = "COFFEE SHOP"
            }
        };

        Assert.False(StatementImportPreparationService.IsUnambiguousLedgerMatch(
            new DateTime(2026, 11, 25), 12m, TransactionType.Expense, "COFFEE SHOP", existing));
        Assert.False(StatementImportPreparationService.IsUnambiguousLedgerMatch(
            new DateTime(2026, 11, 25), 13m, TransactionType.Income, "COFFEE SHOP", existing));
    }

    [Fact]
    public void DuplicateFingerprint_IsScopedToAccount()
    {
        var row = new ParsedStatementRow
        {
            TransactionDate = new DateTime(2026, 11, 25),
            PostingDate = new DateTime(2026, 11, 26),
            Description = "GROCERY MARKET",
            SignedAmount = -84.35m
        };

        var first = InstitutionStatementParser.BuildFingerprint(StatementSourceProfile.ChaseBanking, "account-1", row);
        var second = InstitutionStatementParser.BuildFingerprint(StatementSourceProfile.ChaseBanking, "account-2", row);

        Assert.NotEqual(first, second);
    }
}
