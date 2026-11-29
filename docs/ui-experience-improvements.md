# BasicFinance user experience improvements

## Navigation
- Highlights the active primary destination and active navigation group using the current MVC controller.
- Retains keyboard-operable native disclosure menus, visible focus, skip-to-content, sticky header, and reduced-motion support.

## Transactions
- Keeps the desktop ledger constrained to the page width without a horizontal scrollbar.
- Adds accessible cell labels for a narrow-screen card layout.
- At small widths, each transaction is presented as a readable card with Date, Description, Account, Type, Category, Amount, and Actions.
- Keeps transaction filters responsive and announces result counts through a polite live region.

## Shared presentation
- Adds consistent panel and dashboard-grid styling for financial overview pages.
- Standardizes responsive table wrappers, form focus states, validation summaries, and success, warning, error, and information notices.
- Other wide tables remain horizontally scrollable within their own bounded wrappers instead of causing page-level overflow.

## Validation
Changes are committed to the Development branch. GitHub Actions is the authoritative build/test result. Browser verification at desktop, tablet, and mobile widths remains a separate release check.
