# Transaction categorization

## Current capabilities

- Transaction rules support contains, exact, and starts-with matching.
- Rules can be global or scoped to an account and transaction type.
- Rules are ordered by priority and only return categories compatible with the transaction type.
- Merchant normalization removes common statement prefixes and punctuation noise.
- Suggestions are read-only: evaluating a rule does not create or alter ledger transactions.
- Transaction type hints recognize common payroll, purchase, and transfer phrases. Hints are advisory and must be confirmed by the user.
- Transaction entry exposes a category suggestion endpoint and a reviewable suggestion message.
- Users can opt in to remember a merchant/category choice. The application creates an account-specific exact-match rule, without duplicating an existing identical rule.
- Transfer categories remain separate from income and expense categories.

## Design safeguards

- A suggestion never posts a transaction or changes account balances.
- Category suggestions must be compatible with the selected transaction type.
- A user-selected category is not overwritten by a later suggestion.
- Type identification is advisory; ambiguous descriptions are not automatically reclassified.
- Learning is opt-in and creates a rule only after the transaction has been saved.
- Learned rules are visible and manageable through Automation Rules.

## Remaining validation

- Run CI for the current implementation.
- Add controller integration tests for suggestion endpoint behavior and opt-in rule learning.
- Add regression coverage for transfer and payroll description hints.
- Consider a bulk "review suggested categories" queue for imported transactions before ledger confirmation.
