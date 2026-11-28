# Cross-module accounting source-of-truth rules

## Purpose

Financial Planning, dashboards, forecasts, and reports are read models. They may aggregate source-module data, but must not create competing balances or write forecast values back into the ledger.

## Authoritative sources and invariants

| Domain | Authoritative source | Derived/read-model behavior | Must not become |
|---|---|---|---|
| Accounts and cash | Active `Account` records plus posted `FinancialTransaction` ledger entries; `AccountBalanceService` calculates balances at an as-of date | Financial Planning groups balances by currency; cash-flow forecasting starts from active checking, savings, and cash account balances | A dashboard-entered balance or a forecast balance persisted as an actual balance |
| Debt | Debt and credit-card `Account` records, their ledger transactions, and account debt terms (rate, minimum payment, due day) | Debt payoff and net-worth views derive liabilities from the account balance; missing terms remain explicit gaps | A second debt balance maintained by the planning module or a payment schedule counted as a posted payment |
| Budgets | `BudgetPeriod` and `BudgetLine` records, including planned and rollover amounts | Budget totals are planning limits and are currency-filtered in the dashboard; actual spend should be derived from categorized ledger transactions in the budget module | An account balance, cash asset, or posted transaction |
| Savings goals | `SavingsGoal` and dated `SavingsContribution` records; linked `FinancialTransaction` is the reconciliation reference when present | Goal progress is net contributions (contributions less withdrawals) through the as-of date; recurring contributions are future plans | An additional asset on top of the linked account balance |
| Cash flow | Posted `FinancialTransaction` entries for actuals; active `RecurringCashFlow` schedules for future expectations | Forecasts combine a current cash-account balance with future schedule occurrences; transfers move cash between accounts and are not income/expense | A posted transaction, debt payment, budget actual, or change to an account balance |

## Required accounting controls

1. Use `AccountBalanceService.GetBalanceAtAsync` for account balances. Do not reimplement transaction sign rules in controllers or reporting services.
2. Calculate balances as of the requested date; exclude future-dated ledger entries.
3. Keep currencies separate unless a dated, explicit FX conversion is available. Never sum unlike currencies.
4. Treat debt as a liability sourced from debt/credit account balances. Debt terms enrich payoff calculations but do not create a second liability.
5. Keep budget plan values separate from actual spending. Actuals come from categorized posted transactions and must be matched by category, period, and currency.
6. Treat savings progress as goal tracking. A linked account's balance remains the asset; savings progress must not be added to net worth again.
7. Treat recurring savings and cash-flow schedules as forecasts only until a corresponding transaction is posted and reconciled.
8. Exclude transfers from income and expense totals. Apply each transfer once to each side of the account balance.
9. Keep dashboards and planning providers read-only with respect to source records.
10. Surface missing source data and currency mismatches as warnings; do not silently substitute zero or infer conversion rates. Ledger transactions whose currency differs from either linked account are excluded from that account's calculated balance and surfaced as reconciliation warnings.

## Validation coverage

The Financial Planning provider and dashboard tests cover historical cutoffs, currency separation, debt terms gaps, savings contribution as-of calculations, linked-account non-double-counting warnings, recurring schedule eligibility, transfers, debt/retirement balance signs, inactive/archived records, dashboard net-worth aggregation, and read-only behavior.

Cash-flow forecasting tests cover recurring occurrence windows, currency selection, and projected balance behavior. The cash-flow controller now delegates opening-balance calculation to `AccountBalanceService`, removing its duplicate ledger sign implementation.

## Known follow-up

Budget actual-versus-plan reporting should continue to use categorized posted transactions as its actual source. Any savings reconciliation workflow must link a contribution to its existing transaction rather than create a second ledger entry for the same movement. These are module-level workflows and should be validated separately from the Financial Planning read model.
