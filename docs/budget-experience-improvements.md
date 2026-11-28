# Budget experience improvements

## Delivered

### Category suggestions from transaction history
- Transaction category suggestions first evaluate the configured categorization rules.
- If no rule matches an expense/withdrawal description, the application looks for exact normalized merchant descriptions among the account's recent 12-month transaction history.
- Historical matches are ranked by frequency; the selected category must still be active.
- Existing user category selections are not overwritten.

### Budget impact during categorization
- The transaction suggestion endpoint accepts the selected category, proposed amount, transaction date, and currency.
- For a matching monthly expense budget line, it reports planned amount, rollover, posted actual spending, remaining balance before the proposed transaction, and projected remaining balance after it.
- The transaction form refreshes the impact when description, account, type, category, amount, date, or currency changes.
- The endpoint is read-only; it does not reserve budget or post a transaction.
- A missing budget line is clearly reported rather than treated as unlimited funds.

### Monthly budget comparisons
- Budget dashboard now compares each category's actual spending with the previous month.
- Summary totals include adjusted budget (planned plus rollover), current posted spending, and remaining adjusted budget.
- Previous-month planned and actual totals are surfaced for context.
- Actuals continue to come from categorized posted expense transactions only; transfers, income, future-dated transactions, and uncategorized expenses do not inflate category actuals.

### Rollover and historical reporting
- Existing rollover calculation remains planned plus prior rollover minus posted actual spending when enabled; it returns zero when disabled.
- The dashboard's remaining amount now uses adjusted budget, not planned budget alone.
- Added a 3–36 month history screen showing planned, rollover, adjusted budget, posted actuals, remaining amount, and utilization.
- Historical reporting includes configured budget periods and categorized posted expense transactions only.

## Regression coverage added
- Monthly dashboard reports previous-month actuals, current actuals, and adjusted budget.
- Historical reporting reconciles planned, rollover, adjusted, actual, and remaining values.
- Transaction categorization returns projected remaining budget before and after a proposed expense.
- Existing budget actual and rollover source-of-truth tests remain in place.

## Accounting boundaries
- Budget allocations and rollover are planning metadata.
- Posted transactions remain the authoritative source for actual spending.
- A previewed transaction does not affect budget actuals until it is posted.
- Budget impact is informational and does not block a transaction or alter account balances.

## Validation status
GitHub Actions is the authoritative build/test gate. This report describes implemented behavior; final module sign-off is conditional on the workflow for the latest Development commit completing successfully.
