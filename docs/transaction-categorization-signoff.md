# Transaction categorization — module sign-off report

## Scope delivered

- Configurable categorization rules support exact, contains, and starts-with matching, with priority, account scope, and transaction-type compatibility.
- Merchant descriptions are normalized before matching.
- Transaction entry requests read-only category suggestions and leaves existing user selections intact.
- Users may opt in to learning an account-specific merchant rule from a confirmed category selection.
- Transaction type hints identify common transfer, income/deposit, and expense/withdrawal descriptions. Hints are advisory; they do not change transaction type automatically.
- The imported-transaction category review queue lists eligible uncategorized rows from open statement-import batches, displays rule suggestions, and applies user-approved categories before ledger confirmation.
- Category corrections update category metadata only; they do not change amount, account, date, or transaction type.

## Regression coverage added

- Controller suggestion endpoint returns JSON and does not create ledger transactions.
- Opt-in merchant learning creates a normalized, account-specific exact-match rule.
- Editing a transaction's category preserves its amount and account balance.
- Service-level type-hint cases cover payroll/direct deposit, ACH deposit, expense purchases, ATM withdrawals, transfers, and unknown descriptions.
- Existing rule service tests continue to cover matching, priority, type compatibility, and no ledger posting.

## Accounting and safety boundaries

- The transaction ledger remains the source of truth for actual financial activity.
- Category suggestions and rules are metadata only.
- The bulk review queue operates on staged rows in batches with Preview status; it does not post transactions.
- The user must confirm an import separately to create ledger entries.
- Transfer hints are advisory. A true transfer still requires the linked-account transaction workflow.

## CI / sign-off status

The changes are committed to the Development branch. GitHub Actions is the authoritative build and test gate; this report must not be treated as a passing sign-off until the workflow for the latest commit completes successfully.

## Follow-up considerations

- Add a dedicated bulk-select/apply action to the queue if users need to categorize multiple different imported rows in one operation; the existing statement preview already supports compatible bulk category assignment.
- Consider richer merchant canonicalization rules for descriptors with variable terminal IDs and location suffixes, backed by user-reviewed examples.
