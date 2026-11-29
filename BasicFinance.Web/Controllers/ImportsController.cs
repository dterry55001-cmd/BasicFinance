using BasicFinance.Web.Data;
using BasicFinance.Web.Models;
using BasicFinance.Web.Services;
using BasicFinance.Web.ViewModels;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;

namespace BasicFinance.Web.Controllers;

public sealed class ImportsController(ApplicationDbContext database, StatementImportPreparationService preparation, TransactionRuleService ruleService) : Controller
{
    public async Task<IActionResult> Index(CancellationToken cancellationToken)
    {
        var imports = await database.StatementImports.AsNoTracking().Include(x => x.Account).Include(x => x.Rows)
            .OrderByDescending(x => x.CreatedUtc).Take(100).ToListAsync(cancellationToken);
        return View(imports);
    }

    [HttpGet]
    public async Task<IActionResult> CategoryReview(CancellationToken cancellationToken)
    {
        var rows = await database.StatementImportRows.AsNoTracking()
            .Include(row => row.StatementImport).ThenInclude(batch => batch.Account)
            .Where(row => row.StatementImport.Status == StatementImportStatus.Preview
                && row.CategoryId == null && row.ValidationError == null
                && !row.IsDuplicate && !row.IsImported && !row.RequiresReview
                && row.Decision != StatementImportRowDecision.MatchExisting
                && row.Decision != StatementImportRowDecision.Skip)
            .OrderByDescending(row => row.StatementImport.CreatedUtc)
            .ThenBy(row => row.RowNumber)
            .Take(500)
            .ToListAsync(cancellationToken);

        var items = new List<ImportedTransactionReviewItem>(rows.Count);
        foreach (var row in rows)
        {
            var suggested = await ruleService.SuggestAsync(
                row.Description, row.StatementImport.AccountId, row.Type, cancellationToken);
            items.Add(new ImportedTransactionReviewItem { Row = row, SuggestedCategory = suggested });
        }

        ViewBag.Categories = new SelectList(
            await database.TransactionCategories.AsNoTracking().Where(category => category.IsActive)
                .OrderBy(category => category.Type).ThenBy(category => category.Name).ToListAsync(cancellationToken),
            "Id", "Name");
        return View(new ImportedTransactionReviewViewModel { Items = items });
    }

    public async Task<IActionResult> Create(CancellationToken cancellationToken)
    {
        // Enforce a single active statement-import workflow across the application.
        // A user must finish, skip, or otherwise resolve the current preview before
        // starting another account's statement import.
        var activeImportId = await database.StatementImports.AsNoTracking()
            .Where(import => import.Status == StatementImportStatus.Preview)
            .OrderBy(import => import.CreatedUtc)
            .Select(import => (int?)import.Id)
            .FirstOrDefaultAsync(cancellationToken);
        if (activeImportId.HasValue)
        {
            TempData["ErrorMessage"] = "Finish or resolve the active statement import before starting another import.";
            return RedirectToAction(nameof(Preview), new { id = activeImportId.Value });
        }

        await PopulateAccountsAsync(null, cancellationToken);
        PopulateProfiles(StatementSourceProfile.Unknown);
        return View();
    }

    [HttpPost, ValidateAntiForgeryToken, RequestSizeLimit(10_000_000)]
    public async Task<IActionResult> Create(int accountId, IFormFile? file, StatementSourceProfile profile, CancellationToken cancellationToken)
    {
        // Repeat the guard on POST; the GET page is not a concurrency boundary.
        var activeImportId = await database.StatementImports.AsNoTracking()
            .Where(import => import.Status == StatementImportStatus.Preview)
            .OrderBy(import => import.CreatedUtc)
            .Select(import => (int?)import.Id)
            .FirstOrDefaultAsync(cancellationToken);
        if (activeImportId.HasValue)
        {
            TempData["ErrorMessage"] = "Finish or resolve the active statement import before starting another import.";
            return RedirectToAction(nameof(Preview), new { id = activeImportId.Value });
        }

        await PopulateAccountsAsync(accountId, cancellationToken);
        PopulateProfiles(profile);
        var account = await database.Accounts.FirstOrDefaultAsync(x => x.Id == accountId && x.Status != AccountStatus.Archived, cancellationToken);
        if (account is null) ModelState.AddModelError(nameof(accountId), "Choose an existing, non-archived account.");
        if (file is null || file.Length == 0) ModelState.AddModelError("file", "Choose a statement file.");
        if (file is not null && file.Length > 10_000_000) ModelState.AddModelError("file", "The file must be 10 MB or smaller.");
        var extension = file is null ? string.Empty : Path.GetExtension(file.FileName);
        var isOfx = extension.Equals(".ofx", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".qfx", StringComparison.OrdinalIgnoreCase);
        var isQif = extension.Equals(".qif", StringComparison.OrdinalIgnoreCase);
        if (file is not null && !extension.Equals(".csv", StringComparison.OrdinalIgnoreCase) && !isOfx && !isQif)
            ModelState.AddModelError("file", "Choose a CSV, OFX, QFX, or QIF statement file.");
        if (isOfx) profile = StatementSourceProfile.OfxBanking;
        if (isQif) profile = StatementSourceProfile.QifBanking;
        if (!ModelState.IsValid) return View();

        try
        {
            using var reader = new StreamReader(file!.OpenReadStream(), System.Text.Encoding.UTF8, true);
            var csv = await reader.ReadToEndAsync(cancellationToken);
            var batch = await preparation.PrepareAsync(accountId, file.FileName, csv, profile, cancellationToken);
            return RedirectToAction(nameof(Preview), new { id = batch.Id });
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or InvalidOperationException)
        {
            ModelState.AddModelError("file", ex.Message);
            return View();
        }
    }

    public async Task<IActionResult> Preview(int id, CancellationToken cancellationToken)
    {
        var batch = await database.StatementImports.AsNoTracking().Include(x => x.Account)
            .Include(x => x.Rows).ThenInclude(row => row.MatchedTransaction)
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (batch is null) return NotFound();
        await PopulateCategoriesAsync(null, cancellationToken);
        await PopulateReconciliationCandidatesAsync(batch, cancellationToken);
        await PopulateBudgetImpactAsync(batch, cancellationToken);
        return View(batch);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveReconciliationDecision(
        int id, int rowId, StatementImportRowDecision decision, int? matchedTransactionId,
        CancellationToken cancellationToken)
    {
        var batch = await database.StatementImports.Include(x => x.Rows)
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (batch is null) return NotFound();
        if (batch.Status != StatementImportStatus.Preview)
            return BadRequest("Reconciliation decisions can only be changed while an import is awaiting confirmation.");

        var row = batch.Rows.SingleOrDefault(item => item.Id == rowId);
        if (row is null) return NotFound();
        if (row.ValidationError is not null || row.RequiresReview || row.IsImported)
            return BadRequest("Resolve row errors and transaction-code review before reconciling this row.");
        if (!Enum.IsDefined(decision) || decision == StatementImportRowDecision.Undecided)
            return BadRequest("Choose Match Existing, Import as New, or Skip.");

        if (decision == StatementImportRowDecision.MatchExisting)
        {
            if (!matchedTransactionId.HasValue)
                return BadRequest("Choose the existing ledger transaction to match.");
            var match = await database.Transactions.SingleOrDefaultAsync(transaction =>
                transaction.Id == matchedTransactionId.Value &&
                transaction.AccountId == batch.AccountId &&
                transaction.Amount == row.Amount &&
                transaction.Type == row.Type &&
                row.TransactionDate.HasValue &&
                transaction.TransactionDate >= row.TransactionDate.Value.Date.AddDays(-3) &&
                transaction.TransactionDate < row.TransactionDate.Value.Date.AddDays(4),
                cancellationToken);
            if (match is null)
                return BadRequest("The selected transaction is not a valid candidate for this account, amount, type, and date.");
            row.MatchedTransactionId = match.Id;
            row.IsDuplicate = false;
        }
        else
        {
            row.MatchedTransactionId = null;
            if (decision == StatementImportRowDecision.ImportAsNew)
            {
                var hardDuplicate = row.DuplicateFingerprint is not null &&
                    (await database.Transactions.AnyAsync(transaction =>
                        transaction.AccountId == batch.AccountId &&
                        transaction.ImportFingerprint == row.DuplicateFingerprint, cancellationToken)
                     || await database.StatementImportRows.AnyAsync(existing =>
                        existing.Id != row.Id &&
                        existing.DuplicateFingerprint == row.DuplicateFingerprint &&
                        (existing.IsImported ||
                         existing.Decision == StatementImportRowDecision.MatchExisting), cancellationToken));
                if (hardDuplicate)
                    return BadRequest("This row is already present in the ledger. It cannot be forced in as a new transaction.");
                row.IsDuplicate = false;
            }
        }

        row.Decision = decision;
        row.ReconciledUtc = DateTime.UtcNow;
        await database.SaveChangesAsync(cancellationToken);
        TempData["SuccessMessage"] = decision switch
        {
            StatementImportRowDecision.MatchExisting => $"Row {row.RowNumber} linked to an existing ledger transaction.",
            StatementImportRowDecision.ImportAsNew => $"Row {row.RowNumber} approved as a new transaction.",
            _ => $"Row {row.RowNumber} marked to skip."
        };
        return RedirectToAction(nameof(Preview), new { id });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Confirm(int id, CancellationToken cancellationToken)
    {
        var batch = await database.StatementImports.Include(x => x.Rows)
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (batch is null) return NotFound();
        if (batch.Status != StatementImportStatus.Preview) return RedirectToAction(nameof(Preview), new { id });

        var account = await database.Accounts.FirstOrDefaultAsync(x => x.Id == batch.AccountId && x.Status != AccountStatus.Archived, cancellationToken);
        if (account is null) return BadRequest("The selected account is no longer available.");

        var matchedTransactionIds = batch.Rows
            .Where(row => row.Decision == StatementImportRowDecision.MatchExisting)
            .Select(row => row.MatchedTransactionId)
            .Where(transactionId => transactionId.HasValue)
            .Select(transactionId => transactionId!.Value)
            .ToList();
        if (matchedTransactionIds.Count != matchedTransactionIds.Distinct().Count())
            return BadRequest("An existing ledger transaction cannot be matched to multiple rows in the same statement import.");

        foreach (var matchedRow in batch.Rows.Where(row =>
            row.Decision == StatementImportRowDecision.MatchExisting))
        {
            var linkIsStillValid = matchedRow.MatchedTransactionId.HasValue &&
                matchedRow.TransactionDate.HasValue &&
                await database.Transactions.AnyAsync(transaction =>
                    transaction.Id == matchedRow.MatchedTransactionId.Value &&
                    transaction.AccountId == batch.AccountId &&
                    transaction.Amount == matchedRow.Amount &&
                    transaction.Type == matchedRow.Type &&
                    transaction.TransactionDate >= matchedRow.TransactionDate.Value.Date.AddDays(-3) &&
                    transaction.TransactionDate < matchedRow.TransactionDate.Value.Date.AddDays(4),
                    cancellationToken);
            if (!linkIsStillValid)
                return BadRequest($"The existing transaction linked to statement row {matchedRow.RowNumber} is no longer valid for this account, amount, type, and date. Reopen the preview and reconcile it again.");
        }

        await using var confirmationTransaction =
            await database.Database.BeginTransactionAsync(cancellationToken);
        var categoryIds = batch.Rows.Where(row => row.CategoryId.HasValue)
            .Select(row => row.CategoryId!.Value).Distinct().ToList();
        var categoryNames = await database.TransactionCategories.AsNoTracking()
            .Where(category => categoryIds.Contains(category.Id))
            .ToDictionaryAsync(category => category.Id, category => category.Name, cancellationToken);
        var seenDuringConfirmation = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in batch.Rows.Where(x =>
            x.ValidationError is null && !x.IsImported && !x.RequiresReview &&
            x.Decision is not StatementImportRowDecision.MatchExisting and not StatementImportRowDecision.Skip &&
            (!x.IsDuplicate || x.Decision == StatementImportRowDecision.ImportAsNew)))
        {
            var key = $"{row.TransactionDate:yyyy-MM-dd}|{row.Amount}|{row.Description.Trim()}";
            // Recheck both the durable import fingerprint and the legacy
            // account/date/amount/description signature at confirmation time.
            // The preview can become stale if another import or manual entry is
            // saved while this batch is being reviewed.
            var exists = await database.Transactions.AnyAsync(t =>
                t.AccountId == batch.AccountId &&
                ((row.DuplicateFingerprint != null && t.ImportFingerprint == row.DuplicateFingerprint)
                 || (row.Decision != StatementImportRowDecision.ImportAsNew &&
                     t.TransactionDate == row.TransactionDate &&
                     t.Amount == row.Amount &&
                     t.Description == row.Description)), cancellationToken);
            if (exists || !seenDuringConfirmation.Add(key)) { row.IsDuplicate = true; continue; }

            database.Transactions.Add(new FinancialTransaction
            {
                AccountId = batch.AccountId,
                Type = row.Type,
                Description = row.Description,
                Category = row.Category ??
                    (row.CategoryId.HasValue && categoryNames.TryGetValue(row.CategoryId.Value, out var categoryName)
                        ? categoryName : null),
                CategoryId = row.CategoryId,
                Amount = row.Amount,
                CurrencyCode = account.CurrencyCode,
                TransactionDate = row.TransactionDate!.Value,
                Reference = row.Reference,
                Activity = row.Activity,
                Symbol = row.Symbol,
                Cusip = row.Cusip,
                SecurityType = row.SecurityType,
                Quantity = row.Quantity,
                Price = row.Price,
                ExternalAccountNumberLast4 = row.ExternalAccountNumberLast4,
                FriendlyAccountName = row.FriendlyAccountName,
                Source = row.Source,
                FundName = row.FundName,
                UnitCount = row.UnitCount,
                UnitValue = row.UnitValue,
                PostingDate = row.PostingDate,
                EffectiveDate = row.EffectiveDate,
                ActivityDate = row.ActivityDate,
                ProcessDate = row.ProcessDate,
                SettlementDate = row.SettlementDate,
                SourceType = row.SourceType,
                SourceSubType = row.SourceSubType,
                ExtendedDescription = row.ExtendedDescription,
                SourceFieldsJson = row.SourceFieldsJson,
                SourceStatus = row.SourceStatus,
                SourceCategory = row.SourceCategory,
                SourceReference = row.SourceReference,
                Instrument = row.Instrument,
                Memo = row.Memo,
                CheckNumber = row.CheckNumber,
                ReferenceNumber = row.ReferenceNumber,
                TransactionCode = row.TransactionCode,
                SourceSignedAmount = row.SourceSignedAmount,
                RunningBalance = row.RunningBalance,
                ImportFingerprint = row.DuplicateFingerprint,
                CreatedUtc = DateTime.UtcNow,
                UpdatedUtc = DateTime.UtcNow
            });
            row.IsImported = true;
        }

        // MatchExisting and Skip are completed reconciliation outcomes; neither
        // creates a second ledger transaction. Unresolved review rows keep the batch open.
        batch.Status = batch.Rows.Any(x => x.RequiresReview)
            ? StatementImportStatus.Preview
            : batch.Rows.Any(x => x.ValidationError is not null)
                ? StatementImportStatus.CompletedWithErrors
                : StatementImportStatus.Completed;
        batch.CompletedUtc = batch.Status == StatementImportStatus.Preview ? null : DateTime.UtcNow;
        await database.SaveChangesAsync(cancellationToken);
        await confirmationTransaction.CommitAsync(cancellationToken);
        TempData["SuccessMessage"] = $"Import processing saved. {batch.Rows.Count(x => x.IsImported)} transaction(s) added; {batch.Rows.Count(x => x.Decision == StatementImportRowDecision.MatchExisting)} matched to existing transactions; {batch.Rows.Count(x => x.Decision == StatementImportRowDecision.Skip)} row(s) skipped by choice; {batch.Rows.Count(x => x.IsDuplicate && x.Decision == StatementImportRowDecision.Undecided)} duplicate(s) skipped; {batch.Rows.Count(x => x.RequiresReview)} row(s) remain for review.";
        return RedirectToAction(nameof(Details), new { id });
    }


    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> ReviewRobinhoodRow(
        int id, int rowId, TransactionType? normalizedType, CancellationToken cancellationToken)
    {
        var batch = await database.StatementImports.Include(x => x.Rows)
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (batch is null) return NotFound();
        if (batch.Status != StatementImportStatus.Preview ||
            batch.Profile != StatementImportProfile.RobinhoodBrokerage)
            return BadRequest("Only Robinhood Brokerage rows in an open preview can be reviewed here.");

        var row = batch.Rows.SingleOrDefault(x => x.Id == rowId);
        if (row is null) return NotFound();
        if (!row.RequiresReview || row.ValidationError is not null || row.IsDuplicate || row.IsImported)
            return BadRequest("This row is not eligible for manual transaction-code review.");
        if (!normalizedType.HasValue || !Enum.IsDefined(normalizedType.Value) ||
            normalizedType.Value == TransactionType.Transfer)
            return BadRequest("Choose Income, Expense, Deposit, or Withdrawal. Transfers require a separate linked-account workflow.");

        row.Type = normalizedType.Value;
        row.RequiresReview = false;
        await database.SaveChangesAsync(cancellationToken);
        TempData["SuccessMessage"] = $"Row {row.RowNumber} has been mapped to {normalizedType}. Confirm the import when the remaining rows are ready.";
        return RedirectToAction(nameof(Preview), new { id });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> BulkAssignCategory(
        int id, int[]? rowIds, int? categoryId, CancellationToken cancellationToken)
    {
        var batch = await database.StatementImports.Include(x => x.Rows)
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (batch is null) return NotFound();
        if (batch.Status != StatementImportStatus.Preview)
            return BadRequest("Categories can only be changed while an import is awaiting confirmation.");
        if (rowIds is null || rowIds.Length == 0)
        {
            TempData["SuccessMessage"] = "Select at least one eligible transaction.";
            return RedirectToAction(nameof(Preview), new { id });
        }
        if (!categoryId.HasValue)
            return BadRequest("Choose a category before applying the bulk update.");

        var category = await database.TransactionCategories
            .FirstOrDefaultAsync(item => item.Id == categoryId.Value && item.IsActive, cancellationToken);
        if (category is null) return BadRequest("Choose an active category.");

        var selectedIds = rowIds.Distinct().ToHashSet();
        var rows = batch.Rows.Where(row => selectedIds.Contains(row.Id)).ToList();
        if (rows.Count != selectedIds.Count)
            return BadRequest("One or more selected rows do not belong to this import.");

        var eligibleRows = rows.Where(row =>
            row.ValidationError is null && !row.IsDuplicate && !row.IsImported && !row.RequiresReview &&
            row.Decision is not StatementImportRowDecision.MatchExisting and not StatementImportRowDecision.Skip).ToList();
        if (eligibleRows.Count != rows.Count)
            return BadRequest("Remove rows with errors, duplicates, or unresolved review items from your selection.");
        if (eligibleRows.Any(row => !CategoryMatchesTransaction(category.Type, row.Type)))
            return BadRequest("The selected category is not compatible with every selected transaction. Select a compatible group.");

        foreach (var row in eligibleRows)
        {
            row.CategoryId = category.Id;
            row.Category = category.Name;
            row.CategorySuggestedByRule = false;
        }

        await database.SaveChangesAsync(cancellationToken);
        TempData["SuccessMessage"] = $"Applied {category.Name} to {eligibleRows.Count} selected transaction(s).";
        return RedirectToAction(nameof(Preview), new { id });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveCategoryMapping(
        int id, int rowId, int? categoryId, bool applyToFutureImports, CancellationToken cancellationToken)
    {
        var batch = await database.StatementImports.Include(x => x.Rows)
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (batch is null) return NotFound();
        if (batch.Status != StatementImportStatus.Preview)
            return BadRequest("Categories can only be changed while an import is awaiting confirmation.");

        var row = batch.Rows.SingleOrDefault(item => item.Id == rowId);
        if (row is null) return NotFound();
        if (row.ValidationError is not null || row.IsDuplicate || row.IsImported ||
            row.Decision is StatementImportRowDecision.MatchExisting or StatementImportRowDecision.Skip)
            return BadRequest("This row is not eligible for category assignment.");

        TransactionCategory? category = null;
        if (categoryId.HasValue)
        {
            category = await database.TransactionCategories
                .FirstOrDefaultAsync(item => item.Id == categoryId.Value && item.IsActive, cancellationToken);
            if (category is null || !CategoryMatchesTransaction(category.Type, row.Type))
                return BadRequest("Choose an active category that matches the transaction type.");
        }

        row.CategoryId = category?.Id;
        row.Category = category?.Name;
        row.CategorySuggestedByRule = false;
        if (applyToFutureImports && category is not null && !string.IsNullOrWhiteSpace(row.SourceCategory)
            && batch.Profile != StatementImportProfile.Unknown)
        {
            var normalized = StatementImportPreparationService.NormalizeCategory(row.SourceCategory);
            var mapping = await database.TransactionCategoryMappings.FirstOrDefaultAsync(
                item => item.Profile == batch.Profile && item.NormalizedSourceCategory == normalized,
                cancellationToken);
            if (mapping is null)
            {
                database.TransactionCategoryMappings.Add(new TransactionCategoryMapping
                {
                    Profile = batch.Profile,
                    SourceCategory = row.SourceCategory.Trim(),
                    NormalizedSourceCategory = normalized,
                    TransactionCategoryId = category.Id,
                    IsActive = true,
                    CreatedUtc = DateTime.UtcNow,
                    UpdatedUtc = DateTime.UtcNow
                });
            }
            else
            {
                mapping.SourceCategory = row.SourceCategory.Trim();
                mapping.TransactionCategoryId = category.Id;
                mapping.IsActive = true;
                mapping.UpdatedUtc = DateTime.UtcNow;
            }
        }

        await database.SaveChangesAsync(cancellationToken);
        TempData["SuccessMessage"] = applyToFutureImports && category is not null
            ? "Category saved and source mapping will be used for future imports from this institution."
            : "Import row category updated.";
        return RedirectToAction(nameof(Preview), new { id });
    }

    private async Task PopulateBudgetImpactAsync(
        StatementImport batch, CancellationToken cancellationToken)
    {
        var eligibleRows = batch.Rows
            .Where(row => row.TransactionDate.HasValue && row.CategoryId.HasValue
                && row.Type == TransactionType.Expense
                && row.ValidationError is null && !row.IsImported && !row.RequiresReview
                && row.Decision is not StatementImportRowDecision.MatchExisting and not StatementImportRowDecision.Skip
                && (!row.IsDuplicate || row.Decision == StatementImportRowDecision.ImportAsNew))
            .OrderBy(row => row.TransactionDate)
            .ThenBy(row => row.RowNumber)
            .ToList();

        var impacts = new Dictionary<int, ImportBudgetImpactViewModel>();
        if (eligibleRows.Count == 0)
        {
            ViewBag.BudgetImpacts = impacts;
            return;
        }

        var months = eligibleRows.Select(row => new DateTime(row.TransactionDate!.Value.Year, row.TransactionDate.Value.Month, 1))
            .Distinct().ToList();
        var monthKeys = months.Select(month => month.Year * 12 + month.Month).ToHashSet();
        var periods = await database.BudgetPeriods.AsNoTracking().Include(period => period.Lines)
            .Where(period => period.CurrencyCode == batch.Account.CurrencyCode
                && monthKeys.Contains(period.Year * 12 + period.Month))
            .ToListAsync(cancellationToken);
        var periodLookup = periods.ToDictionary(period => (period.Year, period.Month));
        var firstMonth = months.Min();
        var lastMonth = months.Max().AddMonths(1);
        var actuals = await database.Transactions.AsNoTracking()
            .Where(transaction => transaction.Type == TransactionType.Expense
                && transaction.CurrencyCode == batch.Account.CurrencyCode
                && transaction.TransactionDate >= firstMonth && transaction.TransactionDate < lastMonth
                && transaction.TransactionDate <= DateTime.Today && transaction.CategoryId != null)
            .GroupBy(transaction => new
            {
                transaction.TransactionDate.Year,
                transaction.TransactionDate.Month,
                CategoryId = transaction.CategoryId!.Value
            })
            .Select(group => new
            {
                group.Key.Year, group.Key.Month, group.Key.CategoryId,
                Amount = group.Sum(transaction => transaction.Amount)
            })
            .ToListAsync(cancellationToken);

        var remainingByBudget = new Dictionary<(int Year, int Month, int CategoryId), decimal>();
        foreach (var row in eligibleRows)
        {
            var date = row.TransactionDate!.Value;
            var key = (date.Year, date.Month, row.CategoryId!.Value);
            if (!remainingByBudget.TryGetValue(key, out var remaining))
            {
                if (!periodLookup.TryGetValue((date.Year, date.Month), out var period))
                    continue;
                var line = period.Lines.FirstOrDefault(item => item.CategoryId == row.CategoryId.Value);
                if (line is null) continue;
                var spent = actuals.FirstOrDefault(item => item.Year == date.Year
                    && item.Month == date.Month && item.CategoryId == row.CategoryId.Value)?.Amount ?? 0m;
                remaining = line.PlannedAmount + line.RolloverAmount - spent;
            }

            remaining -= row.Amount;
            remainingByBudget[key] = remaining;
            var budgetLine = periodLookup[(date.Year, date.Month)].Lines.First(item => item.CategoryId == row.CategoryId.Value);
            impacts[row.Id] = new ImportBudgetImpactViewModel
            {
                Planned = budgetLine.PlannedAmount,
                Rollover = budgetLine.RolloverAmount,
                RemainingAfterImportRows = remaining,
                CurrencyCode = batch.Account.CurrencyCode
            };
        }

        ViewBag.BudgetImpacts = impacts;
    }

    private async Task PopulateReconciliationCandidatesAsync(
        StatementImport batch, CancellationToken cancellationToken)
    {
        var datedRows = batch.Rows.Where(row => row.TransactionDate.HasValue &&
            row.ValidationError is null && !row.RequiresReview && !row.IsImported).ToList();
        if (datedRows.Count == 0)
        {
            ViewBag.ReconciliationCandidates = new Dictionary<int, List<FinancialTransaction>>();
            return;
        }

        var minDate = datedRows.Min(row => row.TransactionDate!.Value.Date).AddDays(-3);
        var maxDate = datedRows.Max(row => row.TransactionDate!.Value.Date).AddDays(4);
        var ledger = await database.Transactions.AsNoTracking()
            .Where(transaction => transaction.AccountId == batch.AccountId &&
                transaction.TransactionDate >= minDate && transaction.TransactionDate < maxDate)
            .OrderBy(transaction => transaction.TransactionDate)
            .ToListAsync(cancellationToken);

        ViewBag.ReconciliationCandidates = datedRows.ToDictionary(
            row => row.Id,
            row => ledger.Where(transaction =>
                    transaction.Amount == row.Amount &&
                    transaction.Type == row.Type &&
                    transaction.TransactionDate >= row.TransactionDate!.Value.Date.AddDays(-3) &&
                    transaction.TransactionDate < row.TransactionDate.Value.Date.AddDays(4))
                .Take(5).ToList());
    }

    private async Task PopulateCategoriesAsync(int? selected, CancellationToken cancellationToken)
    {
        var categories = await database.TransactionCategories.AsNoTracking()
            .Include(category => category.ParentCategory)
            .Where(category => category.IsActive)
            .OrderBy(category => category.Type).ThenBy(category => category.ParentCategoryId)
            .ThenBy(category => category.DisplayOrder).ThenBy(category => category.Name)
            .ToListAsync(cancellationToken);
        ViewBag.Categories = new SelectList(categories.Select(category => new
        {
            Id = category.Id,
            Name = category.ParentCategory == null ? $"{category.Type}: {category.Name}" : $"{category.Type}: {category.ParentCategory.Name} — {category.Name}"
        }), "Id", "Name", selected);
    }

    private static bool CategoryMatchesTransaction(TransactionCategoryType categoryType, TransactionType transactionType) => categoryType switch
    {
        TransactionCategoryType.Income => transactionType is TransactionType.Income or TransactionType.Deposit,
        TransactionCategoryType.Expense => transactionType is TransactionType.Expense or TransactionType.Withdrawal,
        TransactionCategoryType.Transfer => transactionType == TransactionType.Transfer,
        _ => false
    };

    [HttpGet]
    public async Task<IActionResult> ErrorReport(int id, CancellationToken cancellationToken)
    {
        var batch = await database.StatementImports.AsNoTracking()
            .Include(x => x.Account).Include(x => x.Rows)
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (batch is null) return NotFound();

        static string Csv(string? value)
        {
            var text = value ?? string.Empty;
            return "\"" + text.Replace("\"", "\"\"") + "\"";
        }

        var builder = new System.Text.StringBuilder();
        builder.AppendLine("ImportId,FileName,Account,Profile,RowNumber,TransactionDate,Description,SourceAmount,Error,RequiresReview,IsDuplicate");
        foreach (var row in batch.Rows.Where(row => row.ValidationError is not null || row.RequiresReview || row.IsDuplicate)
                     .OrderBy(row => row.RowNumber))
        {
            builder.Append(batch.Id).Append(',')
                .Append(Csv(batch.FileName)).Append(',')
                .Append(Csv(batch.Account.Name)).Append(',')
                .Append(Csv(batch.Profile.ToString())).Append(',')
                .Append(row.RowNumber).Append(',')
                .Append(Csv(row.TransactionDate?.ToString("yyyy-MM-dd"))).Append(',')
                .Append(Csv(row.Description)).Append(',')
                .Append(Csv(row.SourceSignedAmount?.ToString(System.Globalization.CultureInfo.InvariantCulture))).Append(',')
                .Append(Csv(row.ValidationError)).Append(',')
                .Append(row.RequiresReview).Append(',')
                .Append(row.IsDuplicate).AppendLine();
        }

        var bytes = System.Text.Encoding.UTF8.GetPreamble()
            .Concat(System.Text.Encoding.UTF8.GetBytes(builder.ToString())).ToArray();
        return File(bytes, "text/csv; charset=utf-8", $"statement-import-{id}-issues.csv");
    }

    public async Task<IActionResult> Details(int id, CancellationToken cancellationToken)
    {
        var batch = await database.StatementImports.AsNoTracking().Include(x => x.Account)
            .Include(x => x.Rows).ThenInclude(row => row.MatchedTransaction)
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (batch is null) return NotFound();
        await PopulateCategoriesAsync(null, cancellationToken);
        await PopulateReconciliationCandidatesAsync(batch, cancellationToken);
        return View("Preview", batch);
    }

    private void PopulateProfiles(StatementSourceProfile selected)
    {
        ViewBag.Profiles = new SelectList(
            Enum.GetValues<StatementSourceProfile>()
                .Where(x => x != StatementSourceProfile.Unknown)
                .Select(x => new { Value = x, Text = x.ToString() }),
            "Value", "Text", selected);
    }

    private async Task PopulateAccountsAsync(int? selected, CancellationToken cancellationToken)
    {
        ViewBag.Accounts = new SelectList(await database.Accounts.AsNoTracking()
            .Where(x => x.Status != AccountStatus.Archived).OrderBy(x => x.Name).ToListAsync(cancellationToken),
            "Id", "Name", selected);
    }
}

public sealed class ImportBudgetImpactViewModel
{
    public decimal Planned { get; set; }
    public decimal Rollover { get; set; }
    public decimal RemainingAfterImportRows { get; set; }
    public string CurrencyCode { get; set; } = "USD";
}
