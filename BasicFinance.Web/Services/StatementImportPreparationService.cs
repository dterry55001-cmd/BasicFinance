using BasicFinance.Web.Data;
using BasicFinance.Web.Models;
using Microsoft.EntityFrameworkCore;

namespace BasicFinance.Web.Services;

/// <summary>
/// Creates a durable, unposted import batch. This service never writes ledger transactions.
/// </summary>
public sealed class StatementImportPreparationService(
    ApplicationDbContext database,
    InstitutionStatementParser parser, TransactionRuleService ruleService)
{
    public async Task<StatementImport> PrepareAsync(
        int accountId,
        string fileName,
        string csv,
        StatementSourceProfile selectedProfile = StatementSourceProfile.Unknown,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(fileName))
            throw new ArgumentException("A statement filename is required.", nameof(fileName));
        if (string.IsNullOrWhiteSpace(csv))
            throw new InvalidDataException("The uploaded statement is empty.");

        // The database transaction is the authoritative single-active-import guard.
        // Keep the check and creation in one serializable operation so two concurrent
        // upload requests cannot both create an open preview batch.
        await using var importTransaction = await database.Database.BeginTransactionAsync(
            System.Data.IsolationLevel.Serializable, cancellationToken);
        var activeImportId = await database.StatementImports.AsNoTracking()
            .Where(batch => batch.Status == StatementImportStatus.Preview)
            .OrderBy(batch => batch.CreatedUtc)
            .Select(batch => (int?)batch.Id)
            .FirstOrDefaultAsync(cancellationToken);
        if (activeImportId.HasValue)
            throw new InvalidOperationException(
                $"Statement import #{activeImportId.Value} is still awaiting review. Complete or resolve it before starting another import.");

        var account = await database.Accounts
            .SingleOrDefaultAsync(a => a.Id == accountId, cancellationToken)
            ?? throw new InvalidOperationException("The selected account does not exist.");

        var profile = selectedProfile == StatementSourceProfile.Unknown
            ? parser.DetectProfile(csv)
            : selectedProfile;
        if (profile == StatementSourceProfile.Unknown)
            throw new InvalidDataException("The statement format could not be identified. Select the institution profile manually.");

        var accountKey = account.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var parsedRows = profile switch
        {
            StatementSourceProfile.OfxBanking => parser.ParseOfx(csv, accountKey),
            StatementSourceProfile.QifBanking => parser.ParseQif(csv, accountKey),
            _ => parser.Parse(csv, profile, accountKey)
        };
        var import = new StatementImport
        {
            FileName = Path.GetFileName(fileName),
            AccountId = account.Id,
            AccountKey = account.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
            Profile = ToModelProfile(profile),
            Status = StatementImportStatus.Preview,
            CreatedUtc = DateTime.UtcNow
        };

        var modelProfile = ToModelProfile(profile);
        var mappings = await database.TransactionCategoryMappings.AsNoTracking()
            .Include(mapping => mapping.TransactionCategory)
            .Where(mapping => mapping.Profile == modelProfile && mapping.IsActive && mapping.TransactionCategory.IsActive)
            .ToListAsync(cancellationToken);
        var mappingLookup = mappings.ToDictionary(
            mapping => mapping.NormalizedSourceCategory,
            mapping => mapping.TransactionCategory,
            StringComparer.OrdinalIgnoreCase);

        var validDates = parsedRows.Where(row => row.TransactionDate.HasValue)
            .Select(row => row.TransactionDate!.Value.Date).ToArray();
        List<FinancialTransaction> existingTransactions = [];
        if (validDates.Length > 0)
        {
            existingTransactions = await database.Transactions.AsNoTracking()
                .Where(transaction => transaction.AccountId == account.Id
                    && transaction.TransactionDate >= validDates.Min()
                    && transaction.TransactionDate <= validDates.Max())
                .ToListAsync(cancellationToken);
        }

        var existingFingerprints = existingTransactions
            .Where(transaction => !string.IsNullOrWhiteSpace(transaction.ImportFingerprint))
            .Select(transaction => transaction.ImportFingerprint!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var recentMerchantCategories = await database.Transactions.AsNoTracking()
            .Where(transaction => transaction.AccountId == account.Id
                && transaction.CategoryId != null
                && transaction.TransactionDate >= DateTime.Today.AddMonths(-12))
            .OrderByDescending(transaction => transaction.TransactionDate)
            .Take(1000)
            .Select(transaction => new { transaction.Description, transaction.CategoryId })
            .ToListAsync(cancellationToken);
        var activeCategories = await database.TransactionCategories.AsNoTracking()
            .Where(category => category.IsActive)
            .ToDictionaryAsync(category => category.Id, cancellationToken);
        // Atomic supplies its own Transaction Category value. When that value
        // exactly matches one active BasicFinance category, map it automatically.
        // Ambiguous names and incompatible category types are deliberately left
        // for the user to map in the import preview.
        var categoryNameLookup = activeCategories.Values
            .GroupBy(category => NormalizeCategory(category.Name), StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Key.Length > 0 && group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.Single(), StringComparer.OrdinalIgnoreCase);

        var seenInFile = new HashSet<string>(StringComparer.Ordinal);
        foreach (var parsed in parsedRows)
        {
            var row = StatementImportRowMapper.ToImportRow(parsed, 0, profile);
            var sourceCategory = NormalizeCategory(row.SourceCategory);
            if (sourceCategory.Length > 0 && mappingLookup.TryGetValue(sourceCategory, out var mappedCategory)
                && IsCompatible(mappedCategory.Type, row.Type))
            {
                row.CategoryId = mappedCategory.Id;
                row.Category = mappedCategory.Name;
            }

            // Atomic's Transaction Category should populate the BasicFinance
            // category when the source label exactly matches an active category.
            if (!row.CategoryId.HasValue && sourceCategory.Length > 0 &&
                categoryNameLookup.TryGetValue(sourceCategory, out var exactCategory) &&
                IsCompatible(exactCategory.Type, row.Type))
            {
                row.CategoryId = exactCategory.Id;
                row.Category = exactCategory.Name;
            }

            if (!row.CategoryId.HasValue)
            {
                var suggestion = await ruleService.SuggestAsync(row.Description, account.Id, row.Type, cancellationToken);
                if (suggestion is not null)
                {
                    row.CategoryId = suggestion.Id;
                    row.Category = suggestion.Name;
                    row.CategorySuggestedByRule = true;
                }
                else
                {
                    var normalizedMerchant = TransactionRuleService.NormalizeMerchantDescription(row.Description);
                    var historical = recentMerchantCategories
                        .Where(item => TransactionRuleService.NormalizeMerchantDescription(item.Description) == normalizedMerchant)
                        .GroupBy(item => item.CategoryId)
                        .OrderByDescending(group => group.Count())
                        .Select(group => group.Key)
                        .FirstOrDefault();
                    if (historical.HasValue && activeCategories.TryGetValue(historical.Value, out var historicalCategory)
                        && StatementImportPreparationService.IsCompatible(historicalCategory.Type, row.Type))
                    {
                        row.CategoryId = historicalCategory.Id;
                        row.Category = historicalCategory.Name;
                        row.CategorySuggestedByRule = true;
                    }
                }
            }
            if (!string.IsNullOrWhiteSpace(row.DuplicateFingerprint))
            {
                row.IsDuplicate = !seenInFile.Add(row.DuplicateFingerprint)
                    || await database.StatementImportRows.AnyAsync(
                        existing => existing.DuplicateFingerprint == row.DuplicateFingerprint && existing.IsImported,
                        cancellationToken)
                    || existingFingerprints.Contains(row.DuplicateFingerprint);
            }

            // Secondary reconciliation protects legacy/manual ledger entries that
            // predate import fingerprints. Only a complete, unambiguous signature
            // is auto-skipped; similar but non-identical entries remain reviewable.
            if (!row.IsDuplicate && row.TransactionDate.HasValue)
            {
                row.IsDuplicate = IsUnambiguousLedgerMatch(
                    row.TransactionDate.Value, row.Amount, row.Type, row.Description, existingTransactions);
            }
            import.Rows.Add(row);
        }

        var firstUbsRow = parsedRows.FirstOrDefault(r => !string.IsNullOrWhiteSpace(r.ExternalAccountNumberLast4));
        import.ExternalAccountNumberLast4 = firstUbsRow?.ExternalAccountNumberLast4;
        import.FriendlyAccountName = parsedRows.FirstOrDefault(r => !string.IsNullOrWhiteSpace(r.FriendlyAccountName))?.FriendlyAccountName;

        database.StatementImports.Add(import);
        await database.SaveChangesAsync(cancellationToken);
        await importTransaction.CommitAsync(cancellationToken);
        return import;
    }

    /// <summary>
    /// Matches legacy/manual ledger entries that do not have an import fingerprint.
    /// A match is considered safe only when exactly one ledger transaction has the
    /// same account-scoped date, amount, type, and normalized merchant description.
    /// </summary>
    public static bool IsUnambiguousLedgerMatch(
        DateTime transactionDate,
        decimal amount,
        TransactionType type,
        string? description,
        IEnumerable<FinancialTransaction> existingTransactions)
    {
        var merchant = TransactionRuleService.NormalizeMerchantDescription(description);
        if (merchant.Length == 0) return false;

        return existingTransactions.Where(existing =>
            existing.TransactionDate.Date == transactionDate.Date
            && existing.Amount == amount
            && existing.Type == type
            && TransactionRuleService.NormalizeMerchantDescription(existing.Description) == merchant)
            .Take(2).Count() == 1;
    }

    public static string NormalizeCategory(string? value) => string.Join(" ", (value ?? string.Empty)
        .Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();

    public static bool IsCompatible(TransactionCategoryType categoryType, TransactionType transactionType) => categoryType switch
    {
        TransactionCategoryType.Income => transactionType is TransactionType.Income or TransactionType.Deposit,
        TransactionCategoryType.Expense => transactionType is TransactionType.Expense or TransactionType.Withdrawal,
        TransactionCategoryType.Transfer => transactionType == TransactionType.Transfer,
        _ => false
    };

    private static StatementImportProfile ToModelProfile(StatementSourceProfile profile) => profile switch
    {
        StatementSourceProfile.UbsBrokerage => StatementImportProfile.UbsBrokerage,
        StatementSourceProfile.LifeSightRetirement => StatementImportProfile.LifeSightRetirement,
        StatementSourceProfile.AtomicBanking => StatementImportProfile.AtomicBanking,
        StatementSourceProfile.RobinhoodBrokerage => StatementImportProfile.RobinhoodBrokerage,
        StatementSourceProfile.RobinhoodBank => StatementImportProfile.RobinhoodBank,
        StatementSourceProfile.ChaseBanking => StatementImportProfile.ChaseBanking,
        StatementSourceProfile.OfxBanking => StatementImportProfile.OfxBanking,
        StatementSourceProfile.QifBanking => StatementImportProfile.QifBanking,
        StatementSourceProfile.GenericCsv => StatementImportProfile.GenericCsv,
        _ => StatementImportProfile.Unknown
    };
}
