using BasicFinance.Web.Data;
using BasicFinance.Web.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using BasicFinance.Web.Services;

namespace BasicFinance.Web.Controllers;

public sealed class TransactionsController(ApplicationDbContext database, TransactionRuleService ruleService) : Controller
{
    public async Task<IActionResult> Index(
        int? accountId, DateTime? from, DateTime? to, string? search, int? categoryId, string? period, CancellationToken cancellationToken)
    {
        var today = DateTime.Today;
        if (!from.HasValue && !to.HasValue)
        {
            switch (period?.Trim().ToLowerInvariant())
            {
                case "this-month":
                    from = new DateTime(today.Year, today.Month, 1);
                    to = today;
                    break;
                case "last-month":
                    from = new DateTime(today.Year, today.Month, 1).AddMonths(-1);
                    to = new DateTime(today.Year, today.Month, 1).AddDays(-1);
                    break;
                case "last-30-days":
                    from = today.AddDays(-29);
                    to = today;
                    break;
                case "year-to-date":
                    from = new DateTime(today.Year, 1, 1);
                    to = today;
                    break;
            }
        }

        var query = database.Transactions.AsNoTracking()
            .Include(transaction => transaction.Account)
            .Include(transaction => transaction.RelatedAccount)
            .Include(transaction => transaction.TransactionCategory)
            .AsQueryable();

        if (accountId.HasValue)
            query = query.Where(transaction => transaction.AccountId == accountId || transaction.RelatedAccountId == accountId);
        if (from.HasValue)
            query = query.Where(transaction => transaction.TransactionDate >= from.Value.Date);
        if (to.HasValue)
            query = query.Where(transaction => transaction.TransactionDate < to.Value.Date.AddDays(1));
        if (categoryId.HasValue)
            query = query.Where(transaction => transaction.CategoryId == categoryId);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(transaction => transaction.Description.Contains(term)
                || (transaction.Category != null && transaction.Category.Contains(term))
                || (transaction.TransactionCategory != null && transaction.TransactionCategory.Name.Contains(term))
                || (transaction.Reference != null && transaction.Reference.Contains(term))
                || (transaction.Symbol != null && transaction.Symbol.Contains(term))
                || (transaction.Cusip != null && transaction.Cusip.Contains(term))
                || (transaction.Activity != null && transaction.Activity.Contains(term)));
        }

        ViewData["Accounts"] = new SelectList(
            await database.Accounts.AsNoTracking().Where(a => a.Status != AccountStatus.Archived).OrderBy(a => a.Name).ToListAsync(cancellationToken),
            "Id", "Name", accountId);
        var filterCategories = await database.TransactionCategories.AsNoTracking()
            .Include(category => category.ParentCategory)
            .OrderBy(category => category.Type).ThenBy(category => category.ParentCategoryId)
            .ThenBy(category => category.DisplayOrder).ThenBy(category => category.Name)
            .ToListAsync(cancellationToken);
        ViewData["Categories"] = new SelectList(filterCategories.Select(category => new
        {
            Id = category.Id,
            Name = category.ParentCategory == null ? category.Name : $"{category.ParentCategory.Name} — {category.Name}"
        }), "Id", "Name", categoryId);
        ViewData["AccountId"] = accountId;
        ViewData["CategoryId"] = categoryId;
        ViewData["From"] = from?.ToString("yyyy-MM-dd");
        ViewData["To"] = to?.ToString("yyyy-MM-dd");
        ViewData["Search"] = search;
        ViewData["Period"] = period;
        ViewData["TransactionCategories"] = filterCategories;

        return View(await query.OrderByDescending(t => t.TransactionDate).ThenByDescending(t => t.Id).ToListAsync(cancellationToken));
    }

    [HttpGet]
    public async Task<IActionResult> SuggestCategory(
        string description, int accountId, TransactionType type, int? categoryId,
        decimal? amount, DateTime? transactionDate, string? currencyCode,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(description) || accountId <= 0 || !Enum.IsDefined(type))
            return BadRequest();

        var category = await ruleService.SuggestAsync(description, accountId, type, cancellationToken);
        var source = "rule";
        if (category is null && type is TransactionType.Expense or TransactionType.Withdrawal)
        {
            var normalized = TransactionRuleService.NormalizeMerchantDescription(description);
            var recent = await database.Transactions.AsNoTracking()
                .Where(item => item.AccountId == accountId && item.Type == type
                    && item.CategoryId != null && item.TransactionDate >= DateTime.Today.AddMonths(-12))
                .OrderByDescending(item => item.TransactionDate).Take(300)
                .Select(item => new { item.Description, item.CategoryId })
                .ToListAsync(cancellationToken);
            var historical = recent
                .Where(item => TransactionRuleService.NormalizeMerchantDescription(item.Description) == normalized)
                .GroupBy(item => item.CategoryId)
                .OrderByDescending(group => group.Count())
                .FirstOrDefault();
            if (historical is not null)
            {
                category = await database.TransactionCategories.AsNoTracking()
                    .FirstOrDefaultAsync(item => item.Id == historical.Key && item.IsActive, cancellationToken);
                source = "transaction-history";
            }
        }

        var selectedCategoryId = categoryId ?? category?.Id;
        object? budgetImpact = null;
        var date = (transactionDate ?? DateTime.Today).Date;
        if (selectedCategoryId.HasValue && type is TransactionType.Expense or TransactionType.Withdrawal)
        {
            var selectedCategory = await database.TransactionCategories.AsNoTracking()
                .FirstOrDefaultAsync(item => item.Id == selectedCategoryId.Value, cancellationToken);
            if (selectedCategory?.Type == TransactionCategoryType.Expense)
            {
                var period = await database.BudgetPeriods.AsNoTracking().Include(item => item.Lines)
                    .FirstOrDefaultAsync(item => item.Year == date.Year && item.Month == date.Month
                        && item.CurrencyCode == (currencyCode ?? "USD").ToUpper(), cancellationToken);
                var line = period?.Lines.FirstOrDefault(item => item.CategoryId == selectedCategoryId.Value);
                var spent = await database.Transactions.AsNoTracking()
                    .Where(item => item.Type == TransactionType.Expense
                        && item.CategoryId == selectedCategoryId.Value
                        && item.CurrencyCode == (currencyCode ?? "USD").ToUpper()
                        && item.TransactionDate >= new DateTime(date.Year, date.Month, 1)
                        && item.TransactionDate < new DateTime(date.Year, date.Month, 1).AddMonths(1)
                        && item.TransactionDate <= DateTime.Today)
                    .SumAsync(item => (decimal?)item.Amount, cancellationToken) ?? 0m;
                if (line is not null)
                {
                    var adjusted = line.PlannedAmount + line.RolloverAmount;
                    budgetImpact = new
                    {
                        categoryName = selectedCategory.Name,
                        planned = line.PlannedAmount,
                        rollover = line.RolloverAmount,
                        spent,
                        remainingBefore = adjusted - spent,
                        remainingAfter = adjusted - spent - (amount ?? 0m),
                        proposedAmount = amount ?? 0m,
                        period = date.ToString("MMMM yyyy")
                    };
                }
            }
        }

        return Json(new
        {
            categoryId = category?.Id,
            categoryName = category?.Name,
            suggestionSource = category is null ? null : source,
            suggestedType = TransactionRuleService.SuggestTransactionType(description)?.ToString(),
            budgetImpact
        });
    }

    public async Task<IActionResult> Create(int? accountId, CancellationToken cancellationToken)
    {
        await PopulateFormAsync(accountId, null, null, cancellationToken);
        return View(new TransactionInputModel { AccountId = accountId ?? 0 });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(TransactionInputModel input, CancellationToken cancellationToken)
    {
        var account = await database.Accounts.FindAsync([input.AccountId], cancellationToken);
        var destination = input.RelatedAccountId.HasValue
            ? await database.Accounts.FindAsync([input.RelatedAccountId.Value], cancellationToken)
            : null;

        await ValidateCategoryAsync(input, null, cancellationToken);
        ValidateAccounts(input, account, destination);
        if (!ModelState.IsValid)
        {
            await PopulateFormAsync(input.AccountId, input.Type, input.CategoryId, cancellationToken);
            return View(input);
        }

        var transaction = new FinancialTransaction
        {
            AccountId = input.AccountId,
            RelatedAccountId = input.RelatedAccountId,
            Type = input.Type,
            Description = input.Description.Trim(),
            CategoryId = input.CategoryId,
            Amount = input.Amount,
            CurrencyCode = input.CurrencyCode.Trim().ToUpperInvariant(),
            TransactionDate = input.TransactionDate.Date,
            Reference = Clean(input.Reference),
            CreatedUtc = DateTime.UtcNow,
            UpdatedUtc = DateTime.UtcNow
        };

        database.Transactions.Add(transaction);
        await database.SaveChangesAsync(cancellationToken);
        if (input.RememberCategoryForMerchant && input.Type != TransactionType.Transfer)
            await LearnMerchantRuleAsync(transaction, cancellationToken);
        TempData["SuccessMessage"] = "Transaction recorded.";
        return RedirectToAction(nameof(Index), new { accountId = input.AccountId });
    }

    public async Task<IActionResult> Edit(int id, CancellationToken cancellationToken)
    {
        var transaction = await database.Transactions.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id, cancellationToken);
        if (transaction is null) return NotFound();

        await PopulateFormAsync(transaction.AccountId, transaction.Type, transaction.CategoryId, cancellationToken);
        return View(new TransactionInputModel
        {
            AccountId = transaction.AccountId,
            RelatedAccountId = transaction.RelatedAccountId,
            Type = transaction.Type,
            Description = transaction.Description,
            CategoryId = transaction.CategoryId,
            Amount = transaction.Amount,
            CurrencyCode = transaction.CurrencyCode,
            TransactionDate = transaction.TransactionDate,
            Reference = transaction.Reference
        });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit(int id, TransactionInputModel input, CancellationToken cancellationToken)
    {
        var transaction = await database.Transactions.FindAsync([id], cancellationToken);
        if (transaction is null) return NotFound();

        var account = await database.Accounts.FindAsync([input.AccountId], cancellationToken);
        var destination = input.RelatedAccountId.HasValue
            ? await database.Accounts.FindAsync([input.RelatedAccountId.Value], cancellationToken)
            : null;
        await ValidateCategoryAsync(input, transaction.CategoryId, cancellationToken);
        ValidateAccounts(input, account, destination);

        if (!ModelState.IsValid)
        {
            await PopulateFormAsync(input.AccountId, input.Type, input.CategoryId, cancellationToken);
            return View(input);
        }

        transaction.AccountId = input.AccountId;
        transaction.RelatedAccountId = input.RelatedAccountId;
        transaction.Type = input.Type;
        transaction.Description = input.Description.Trim();
        transaction.CategoryId = input.CategoryId;
        transaction.Amount = input.Amount;
        transaction.CurrencyCode = input.CurrencyCode.Trim().ToUpperInvariant();
        transaction.TransactionDate = input.TransactionDate.Date;
        transaction.Reference = Clean(input.Reference);
        transaction.UpdatedUtc = DateTime.UtcNow;

        await database.SaveChangesAsync(cancellationToken);
        if (input.RememberCategoryForMerchant && input.Type != TransactionType.Transfer)
            await LearnMerchantRuleAsync(transaction, cancellationToken);
        TempData["SuccessMessage"] = "Transaction updated.";
        return RedirectToAction(nameof(Index), new { accountId = input.AccountId });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdateCategory(
        int id, int? categoryId, int? accountId, DateTime? from, DateTime? to,
        string? search, int? filterCategoryId, string? period,
        CancellationToken cancellationToken)
    {
        var transaction = await database.Transactions
            .Include(item => item.TransactionCategory)
            .FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (transaction is null) return NotFound();

        var expectedType = transaction.Type switch
        {
            TransactionType.Income or TransactionType.Deposit => TransactionCategoryType.Income,
            TransactionType.Expense or TransactionType.Withdrawal => TransactionCategoryType.Expense,
            TransactionType.Transfer => TransactionCategoryType.Transfer,
            _ => (TransactionCategoryType?)null
        };

        var category = categoryId.HasValue
            ? await database.TransactionCategories.FirstOrDefaultAsync(item =>
                item.Id == categoryId.Value && (item.IsActive || item.Id == transaction.CategoryId),
                cancellationToken)
            : null;

        if (category is null || !expectedType.HasValue || category.Type != expectedType.Value)
        {
            TempData["ErrorMessage"] = "Choose an active category that matches this transaction type.";
            return RedirectToAction(nameof(Index), new { accountId, from, to, search, categoryId = filterCategoryId, period });
        }

        transaction.CategoryId = category.Id;
        transaction.Category = category.Name;
        transaction.UpdatedUtc = DateTime.UtcNow;
        await database.SaveChangesAsync(cancellationToken);

        TempData["SuccessMessage"] = $"Category updated to {category.Name}. Budget reporting will use the new category.";
        return RedirectToAction(nameof(Index), new { accountId, from, to, search, categoryId = filterCategoryId, period });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(int id, CancellationToken cancellationToken)
    {
        var transaction = await database.Transactions.FindAsync([id], cancellationToken);
        if (transaction is null) return NotFound();

        var accountId = transaction.AccountId;
        database.Transactions.Remove(transaction);
        await database.SaveChangesAsync(cancellationToken);
        TempData["SuccessMessage"] = "Transaction deleted. Account balances have been recalculated.";
        return RedirectToAction(nameof(Index), new { accountId });
    }

    private async Task ValidateCategoryAsync(TransactionInputModel input, int? existingCategoryId, CancellationToken cancellationToken)
    {
        var expectedType = input.Type switch
        {
            TransactionType.Income or TransactionType.Deposit => TransactionCategoryType.Income,
            TransactionType.Expense or TransactionType.Withdrawal => TransactionCategoryType.Expense,
            TransactionType.Transfer => TransactionCategoryType.Transfer,
            _ => (TransactionCategoryType?)null
        };

        if (!input.CategoryId.HasValue)
        {
            if (input.Type != TransactionType.Transfer)
                ModelState.AddModelError(nameof(input.CategoryId), "Choose a category for this transaction.");
            return;
        }

        var category = await database.TransactionCategories
            .FirstOrDefaultAsync(item => item.Id == input.CategoryId.Value, cancellationToken);
        if (category is null || (!category.IsActive && category.Id != existingCategoryId))
            ModelState.AddModelError(nameof(input.CategoryId), "Choose an active category.");
        else if (expectedType.HasValue && category.Type != expectedType.Value)
            ModelState.AddModelError(nameof(input.CategoryId), "The selected category does not match the transaction type.");
    }

    private void ValidateAccounts(TransactionInputModel input, Account? account, Account? destination)
    {
        if (account is null || account.Status == AccountStatus.Archived)
            ModelState.AddModelError(nameof(input.AccountId), "Choose an existing, non-archived account.");
        else if (!string.Equals(account.CurrencyCode, input.CurrencyCode?.Trim(), StringComparison.OrdinalIgnoreCase))
            ModelState.AddModelError(nameof(input.CurrencyCode), "Transaction currency must match the selected account currency.");

        if (input.Type == TransactionType.Transfer)
        {
            if (destination is null || destination.Status == AccountStatus.Archived)
                ModelState.AddModelError(nameof(input.RelatedAccountId), "Choose an existing, non-archived destination account.");
            else if (account is not null && account.CurrencyCode != destination.CurrencyCode)
                ModelState.AddModelError(nameof(input.RelatedAccountId), "Transfers currently require matching account currencies.");
        }
    }

    private async Task PopulateFormAsync(int? selectedAccountId, TransactionType? type, int? selectedCategoryId, CancellationToken cancellationToken)
    {
        var accounts = await database.Accounts.AsNoTracking()
            .Where(a => a.Status != AccountStatus.Archived)
            .OrderBy(a => a.Name).ToListAsync(cancellationToken);
        ViewBag.Accounts = new SelectList(accounts, "Id", "Name", selectedAccountId);

        var categoryQuery = database.TransactionCategories.AsNoTracking().Include(category => category.ParentCategory).Where(category => category.IsActive || category.Id == selectedCategoryId);
        if (type.HasValue)
        {
            var categoryType = type.Value switch
            {
                TransactionType.Income or TransactionType.Deposit => TransactionCategoryType.Income,
                TransactionType.Expense or TransactionType.Withdrawal => TransactionCategoryType.Expense,
                TransactionType.Transfer => TransactionCategoryType.Transfer,
                _ => (TransactionCategoryType?)null
            };
            if (categoryType.HasValue) categoryQuery = categoryQuery.Where(category => category.Type == categoryType.Value);
        }
        var categories = await categoryQuery.OrderBy(category => category.ParentCategoryId)
            .ThenBy(category => category.DisplayOrder).ThenBy(category => category.Name)
            .ToListAsync(cancellationToken);
        ViewBag.Categories = new SelectList(categories.Select(category => new
        {
            Id = category.Id,
            Name = category.ParentCategory == null ? category.Name : $"{category.ParentCategory.Name} — {category.Name}"
        }), "Id", "Name", selectedCategoryId);
    }

    private async Task LearnMerchantRuleAsync(FinancialTransaction transaction, CancellationToken cancellationToken)
    {
        if (!transaction.CategoryId.HasValue) return;
        var merchant = TransactionRuleService.NormalizeMerchantDescription(transaction.Description);
        if (merchant.Length < 3) return;

        var duplicate = await database.TransactionRules.AnyAsync(rule => rule.IsActive
            && rule.AccountId == transaction.AccountId
            && rule.TransactionType == transaction.Type
            && rule.TransactionCategoryId == transaction.CategoryId.Value
            && rule.MatchType == TransactionRuleMatchType.Exact
            && rule.MatchText == merchant, cancellationToken);
        if (duplicate) return;

        var category = await database.TransactionCategories.AsNoTracking()
            .FirstOrDefaultAsync(item => item.Id == transaction.CategoryId.Value && item.IsActive, cancellationToken);
        if (category is null) return;

        var now = DateTime.UtcNow;
        database.TransactionRules.Add(new TransactionRule
        {
            Name = "Learned: " + merchant[..Math.Min(70, merchant.Length)],
            MatchText = merchant,
            MatchType = TransactionRuleMatchType.Exact,
            AccountId = transaction.AccountId,
            TransactionType = transaction.Type,
            TransactionCategoryId = category.Id,
            Priority = 5,
            IsActive = true,
            CreatedUtc = now,
            UpdatedUtc = now
        });
        await database.SaveChangesAsync(cancellationToken);
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
