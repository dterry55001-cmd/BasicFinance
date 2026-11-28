using BasicFinance.Web.Models;

namespace BasicFinance.Web.ViewModels;

public sealed class ImportedTransactionReviewViewModel
{
    public IReadOnlyList<ImportedTransactionReviewItem> Items { get; init; } = [];
}

public sealed class ImportedTransactionReviewItem
{
    public StatementImportRow Row { get; init; } = null!;
    public TransactionCategory? SuggestedCategory { get; init; }
}
