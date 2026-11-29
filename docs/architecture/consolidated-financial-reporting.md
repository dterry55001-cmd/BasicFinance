# Consolidated financial reporting

## Purpose

The Financial Planning dashboard provides a read-only, as-of-date view across accounts, budgets, debt, savings, and cash flow. It is a reporting composition layer, not a second ledger.

## Reporting rules

- **Accounts:** balances come from `AccountBalanceService.GetBalanceAtAsync`, using the account's opening balance and compatible ledger entries through the selected date.
- **Currencies:** totals are grouped by currency. Reporting-currency budget, savings, debt, and cash-flow totals exclude other currencies; no implicit FX conversion is performed.
- **Debt:** debt and credit-card liabilities come from the same account balances used by the account module. APR and minimum payment are data-quality inputs for planning, not alternate balances.
- **Budgets:** planned and rollover values come from the selected month's budget lines. Actuals come from categorized posted expense transactions in the same month, category, and currency, through the selected date. Remaining budget is adjusted budget less actual spending.
- **Savings:** goal contributions less withdrawals are shown as progress metadata. A linked savings account remains the asset source; goal progress is never added to account assets or net worth a second time.
- **Cash flow:** actual income and expenses are aggregated from ledger transactions through the selected date. Transfers are excluded from income and expense totals. Net cash flow is actual income less actual expenses. Recurring schedules remain forecasts, not actual ledger activity.
- **Read-only boundary:** report queries do not create, update, or delete source-module records.

## Regression coverage

- Dashboard service tests verify per-currency net worth, debt totals, budget actuals and remaining amounts, savings non-double-counting, cash-flow actuals, missing debt terms, and source warnings.
- SQLite provider tests verify budget actuals from posted categorized ledger expenses, cash-flow actuals from posted income/expense entries, and exclusion of future-dated activity and transfers.
- Existing provider tests cover historical as-of balance cutoffs, transfer effects on both account balances, currency separation, and read-only behavior.
- Existing savings and debt module tests continue to cover their module-specific reporting and calculations.

## Known limitations

- The consolidated dashboard is a current-month summary as of the selected date; it is not a full historical financial statement or a consolidated multi-currency conversion.
- Savings goal progress can differ from linked account balance until contribution/withdrawal reconciliation is complete. Warnings must be retained where linked accounts are unavailable or currencies disagree.
- Cash-flow actuals represent transaction types classified as income and expense. Transfer activity remains visible in account balances but does not inflate operating cash flow.
