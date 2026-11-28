# Statement import and budget integration

## Workflow

1. Statement upload creates a durable preview batch. It does not write financial transactions.
2. Source-category mappings and configured categorization rules are applied first. When neither provides a category, the preparation service checks the account's recent 12-month transaction history for an exact normalized merchant match and uses the most frequent compatible active category as a suggestion.
3. The preview lets the user accept, change, or clear the suggested category. Category choices remain staged on statement rows until confirmation.
4. The preview calculates budget impact for eligible categorized expense rows. It starts with the monthly budget line's planned amount plus rollover, subtracts existing posted expense transactions, then subtracts each eligible row in statement order. Each row displays the cumulative remaining amount after that row.
5. The user explicitly confirms the import. Only approved new rows create ledger transactions. Rows matched to existing ledger entries and rows skipped by the user do not create another transaction.

## Accounting controls

- Budget impact is a preview only; it does not reserve budget or update actual spending.
- Existing ledger actuals are queried from posted expense transactions in the same account currency and month.
- Duplicate, invalid, unresolved-review, matched, skipped, and already-imported rows are excluded from projected new spending.
- Import confirmation runs in a database transaction and rechecks duplicate fingerprints and legacy duplicate signatures.
- Repeated confirmation of a completed batch does not post the rows again.
- Budget actuals continue to be calculated from ledger transactions, not statement import rows. This ensures a newly imported transaction is counted once and a matched existing transaction is not counted a second time.

## Regression coverage

StatementImportBudgetIntegrationTests exercises the SQLite-backed workflow:
- staged statement rows display cumulative budget impact;
- confirming the batch adds approved rows to the ledger;
- budget actuals include the existing transaction and each newly imported transaction exactly once;
- confirming the already-completed batch again does not add duplicate ledger entries.

## Validation

The integration is committed to the Development branch. Final acceptance depends on the GitHub Actions workflow for the latest commit completing successfully.
