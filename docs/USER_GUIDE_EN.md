# ShouTech ERP — User Guide

**Purpose:** Help users perform routine tasks safely in ShouTech ERP. This guide is written for operators, accountants, warehouse staff, managers, and company administrators.

> **Important:** Available commands depend on the installed build, enabled modules, company configuration, user permissions, and database setup. A menu item described here may not be available in every installation. Do not assume a transaction is saved or posted until the application confirms it.

## 1. Getting help

- Press **F1** in the main window or a supported ShouTech window to open this guide.
- Use the section list on the left to jump to a topic.
- If a command is unavailable, ask your ShouTech administrator to check the license, module availability, company settings, and your permissions.
- Before entering live transactions, ask your administrator which company, fiscal year, warehouse, currency, and numbering rules are active.

## 2. First sign-in

1. Start ShouTech ERP.
2. Select the interface language when prompted. You can change it later if your account has access to language settings.
3. Select the company you are authorized to work in.
4. Sign in using the username and password supplied by your administrator.
5. Confirm the company name and user shown in the main window before entering or viewing business data.

Never share your password. Do not use development/demo accounts for real company operations.

## 3. Understanding the main window

The main window provides the menu bar, Ribbon commands, work area, and status information.

- **Menu bar:** Opens the major business areas.
- **Ribbon:** Shows commands grouped by task. Select a tab, then choose the command you need.
- **Work area:** Displays the dashboard, module workspace, or opened windows.
- **Status area:** Helps identify the current working context.

The exact tabs and commands depend on the installed build and your permissions. If you are unsure which command to use, press F1 and consult the relevant topic.

## 4. Company and working context

Before creating records, verify:
- The selected company is correct.
- The active fiscal year and accounting period are open.
- The required currency and exchange-rate policy are configured.
- The correct warehouse or branch is selected where relevant.
- Your user account has the permissions required for the task.

Company setup and database configuration should be performed by an authorized administrator. Do not create a second company or change database settings to work around an access problem.

## 5. Master data: customers, suppliers, items, and accounts

Master data is reused by transactions and reports. Keep it accurate and avoid creating duplicate records.

### Customer and supplier records

1. Open the relevant customer or supplier area from the menu or Ribbon.
2. Choose the command for a new record.
3. Enter the identifying information required by your company.
4. Check contact details, tax/registration details (only when applicable), currency, payment terms, and credit settings.
5. Save the record and verify that it can be found using the list/search screen.

### Item and item records

1. Open Inventory and select the item/item card command.
2. Enter the item code and description.
3. Select the correct unit, item group, and default warehouse where required.
4. Enter barcode, costing, pricing, and tax information only when applicable and authorized.
5. Save, then search for the item to confirm the saved values.

Use a consistent item code and unit policy. Do not create a new item merely because an existing item is difficult to find; search by code, barcode, and description first.

### Chart of accounts

The chart of accounts is foundational accounting data. Only authorized accounting administrators should create or modify accounts. Confirm account type, parent account, currency rules, and posting restrictions before using a new account in a transaction.

## 6. Entering business documents

The application may provide entry windows for invoices, vouchers, orders, stock documents, and other records.

1. Open the required entry window.
2. Start a new document using its New command.
3. Confirm the document date, company, fiscal period, currency, and document number.
4. Select the customer, supplier, account, item, warehouse, or other required references.
5. Enter quantities, prices, discounts, charges, and notes.
6. Review totals, tax treatment, and account/warehouse effects.
7. Save the document.
8. Reopen or search for the saved document and verify its status.

### Document numbering

Where automatic numbering is enabled, a new entry should receive the next available number according to the configured sequence. Do not manually reuse a number or change a saved document number unless your administrator's approved procedure allows it.

### Draft, saved, approved, and posted states

These states are not interchangeable. Saving a draft does not necessarily post it to accounting or inventory. Before posting or approving, review the date, accounts, quantities, totals, tax treatment, and supporting references. If the application displays a confirmation or validation message, read it before continuing.

## 7. Accounting documents and corrections

Before posting a journal, receipt, payment, or other accounting document:
- Confirm debit and credit totals balance where applicable.
- Check account codes, dates, descriptions, currency, and references.
- Confirm the accounting period is open.
- Confirm the document belongs to the correct company.

**Do not delete a posted financial transaction to correct an error.** Follow your organization's approved cancellation or reversal procedure so the original transaction and its audit history remain traceable. If you cannot find the reversal command, stop and contact the accounting administrator.

## 8. Inventory and warehouse operations

Before recording a stock receipt, issue, transfer, or adjustment:
- Verify the item and unit of measure.
- Verify source and destination warehouses.
- Check the document date and quantity.
- Review available stock and any lot/serial requirements used by your company.
- Confirm the reason and supporting reference for adjustments.

A warehouse transfer is not the same as a purchase or sale. Use the correct transaction type so stock quantities and accounting effects are recorded correctly. Never use a stock adjustment to conceal an unexplained difference; investigate and document the reason.

### Item specifications

**Inventory → Edit item specifications** (also **Other tools → Define item
specifications**) lists every item. Type part of an item name and press
Enter to insert/tick it, or tick several items for a bulk edit. Below the
table are the standard specification fields (brand, model, colour,
size/spec, grade, origin, manufacturer, weights, dimensions, volume,
warranty, description, spec sheet, tags) and free specification rows
(group, name, value, unit, type Text/Number/Integer/Bool/Date/List,
required, allowed values). For one item the rows replace its whole set;
for many items only the filled fields and rows are applied to every
ticked item in one save, leaving their other specifications untouched.

## 9. Point of Sale

### Define the terminal first

An administrator defines each till in **Tools → Define POS terminals**, in
**Options → POS → Define POS terminals**, or from **POS → Administration →
Define POS**. A definition binds the warehouse, cash and bank/card accounts,
closing account, drawer, receipt printer, default customer and customer
group, price level, currency, sales document kind, touch-product layout,
per-terminal task rail, print designs, and the users permitted on that till.

In the same definition, set the **POS entry password**. It must be different
from every permitted user's application password and from every other
terminal's entry password. Only a protected hash is stored. Clear the entry
password in the definition when direct entry must be disabled.

### Enter POS directly

After definition, the cashier signs in with the **user name plus that
terminal's POS entry password**. ShouTech opens only the defined POS window;
the main window is not opened or reachable from that route, and closing POS
returns to sign-in. The user must still be active, permitted on the terminal,
not locked out, and hold POS selling permission. Direct entry, password
changes, and refusals are audited without recording the password.

The application password keeps its normal route: a POS-only user opens POS,
while a full-application user opens the main window.

### Sell, hold, return, and close

Open a session on the defined terminal and declare the opening float. Scan a
barcode or search by code/name, verify quantity, unit, price, tax, customer,
and discount, then take cash, card, credit, points, or a permitted split
tender. Hold and recall bills within the configured limit. Session sales can
be reviewed, reprinted, returned, or exchanged through the linked return
document. Service and non-stock items sell normally but never move stock.

Use **X** for a non-closing snapshot. At shift end use **Z** with the
denomination count; ShouTech compares counted cash with expected cash from
real tenders, paid-ins, paid-outs, and expenses, and records the variance.
POS cash, performance, session, discount, and sync functions are grouped on
the POS tab under Sales, Sessions & Cash, Administration, Reports, and
Maintenance.

If a payment is declined or the terminal loses connectivity, verify the
transaction status before attempting the payment again. This helps prevent
duplicate charges or duplicate sales.

## 10. Reports and search

1. Open the relevant report or list.
2. Set the company, date range, fiscal period, warehouse, customer, supplier, or other available filters.
3. Run or refresh the report.
4. Check the filter criteria and report date before interpreting the result.
5. Export or print only when the command is available and your role permits it.

A report with no rows may mean that the filters are too restrictive; it does not necessarily mean that no transactions exist. Check the company, period, status, and date range.

Search works the same way in fields and tables. Press Ctrl+K in the main window and type part of a window, report, setting, or help name in any program language; favorites and recent commands appear first, and Ctrl+D adds or removes a favorite. In any window, Ctrl+F opens the schedule search (or focuses the window search field): type part of a code, barcode, or name, optionally choose one column, keep Filter rows on to hide non-matching rows or turn it off to only find, then use Enter or F3 for the next match and Shift+Enter or Shift+F3 for the previous one. Matching cells are highlighted, and your column and filter choices are remembered for that window. The Options window has its own settings search above the section list. In designated search fields and grid cells (customer/supplier, item, account, warehouse, sales rep, cost center, currency, tax), type part of the code, barcode, or name: suggestions narrow as you type, and Enter places an exact or unique match in place with its related data. If nothing or several records match, Enter opens that field's own search window with your typed text (F9 opens it directly); choosing a record fills the field or cell. Other fields do not search.

## 11. Tax settings

Selecting a country does **not** by itself mean the company's tax system is enabled. Tax functionality should only be activated by an authorized user after the company has decided to use it and completed the required country-specific registration and configuration.

If tax is disabled for the company, do not manually add tax codes or tax postings as a workaround. If tax is enabled, verify the registration details, applicable tax rules, effective dates, accounts, and reporting requirements with the company's tax adviser or responsible authority.

Tax rules change. The software configuration does not replace professional advice or the official requirements of the relevant tax authority.

A company can run several **tax programs** side by side (for example VAT, withholding tax, and another country's tax system). Open **Tax programs** to define each program, its country, calculation basis, and liability/recoverable accounts, or add a country pack as its own program. Tax codes belong to a program and are maintained in Tax Configuration. On an invoice, the tax field first selects the **tax system** (such as Jordan tax or KSA tax); the tax-code lookup then offers only that system's codes, and the chosen system is stored with the invoice so posting, reversals, and the tax report all follow it. Starter country-pack rules are marked review-required: review the rate and account mapping and save the rule before posting with it.

## 12. Backup and restore

Backups protect company data against hardware failure, accidental changes, and other incidents.

- Follow your organization's backup schedule.
- Confirm that a backup completed successfully and that the backup file is stored in an approved secure location.
- Keep backup copies separate from the computer hosting the live database.
- Restrict access to backup files because they may contain confidential company and personal information.
- Test restoration periodically using an approved test environment.

Restore operations can replace or overwrite data. Only an authorized administrator should restore a backup. Before restoring, confirm the target company/database and the backup date, and preserve a copy of the current database where possible.

## 13. Users, roles, and security

- Use an individual account; do not share accounts.
- Give each user only the permissions needed for their job.
- Lock your computer when away from your desk.
- Report unexpected access, missing records, or suspicious activity to the administrator.
- Do not send database files, backups, passwords, or exported customer data through unapproved channels.

Administrators should review user access when employees change roles or leave the organization.

## 14. Language and display

ShouTech supports language and right-to-left/left-to-right interface behavior where the relevant language resources are installed. Changing the interface language changes labels and layout direction; it does not change the underlying business data or accounting values.

If a label is missing or appears as a resource key, report the window name, selected language, and a screenshot to support.

## 15. Troubleshooting

### I cannot see a menu or command
Your role, license, company configuration, or enabled modules may not include it. Ask the administrator to verify access; do not use another user's credentials.

### I cannot save a document
Read the validation message. Check required fields, document date, open accounting period, referenced master records, number sequence, and permissions. Do not repeatedly submit the same document without checking whether it was already saved.

### A report is empty or incorrect
Check the company, date range, fiscal period, document status, warehouse, currency, and other filters. Confirm that the underlying documents were saved or posted as required.

### A document appears more than once
Stop entering further copies. Check the document list and status, then ask an administrator to investigate before deleting or reversing anything.

### The application closes or displays an error
Record the time, window, action being performed, exact error text/code, and whether the issue can be repeated. Send this information to your administrator or ShouTech support. Do not include passwords or confidential customer data in the report.

## 16. Safe daily checklist

- Confirm the company and fiscal period before work.
- Search before creating a new customer, supplier, or item.
- Review documents before saving, approving, or posting.
- Use the correct transaction type for accounting and stock movements.
- Never delete posted financial history to correct an error; use the approved reversal process.
- Verify payment and POS status before retrying.
- Review report filters before relying on totals.
- Protect passwords, exports, and backups.
- Press F1 whenever you need help.

---

**This guide describes safe operating practices.** Screen labels and available workflows can vary by installed version, enabled modules, permissions, and company configuration. The in-app help should be updated whenever a user-facing workflow changes.


## Daily learning library

The main dashboard can show short learning cards from the local help library when an internet connection is unavailable. Users can choose which subjects appear in the dashboard settings menu. The local library covers the following subjects:

### Accounting education
Accrual accounting recognizes revenue when earned and expenses when incurred. Double-entry bookkeeping requires total debits to equal total credits. Reconcile subsidiary ledgers with their control accounts and investigate differences before closing a period.

### Stock exchanges and markets
A market index tracks a defined basket of securities and does not represent every listed company. Market capitalization is generally calculated as the share price multiplied by shares outstanding. Market data shown by external providers must display its source and timestamp.

### International accounting standards
IAS 1 addresses the presentation of financial statements. IAS 2 covers inventory measurement at the lower of cost and net realizable value. IAS 7 classifies cash flows into operating, investing and financing activities. IFRS 15 provides a framework for revenue from customer contracts. IFRS 16 addresses lease accounting.

### Excel skills
Use Excel Tables (Ctrl+T) for structured datasets that expand with new rows. Use named ranges and clear column headings. Validate imported data, preserve source values, and check formulas after sorting or filtering.

### Professional reporting
A professional report should identify its reporting period, scope, filters, currency, preparation date and data source. Separate summary indicators from detailed transactions, and make totals traceable to their underlying records.

### Financial analysis
Compare actual results with budget and prior periods. Investigate item variances, consider seasonality, and distinguish cash flow from accounting profit. Explain assumptions and avoid presenting forecasts as actual results.

### Cost accounting
Separate direct costs from indirect costs before selecting a consistent allocation basis. Document the allocation method and apply it consistently across comparable production batches and periods.

### Inventory management
Reconcile physical counts with system quantities. Review slow-moving and obsolete stock, maintain traceable receipts and issues, and investigate differences before posting stock adjustments.

### Internal control and audit
A reliable audit trail records the user, timestamp, changed values and reason for each important change. Separate authorization, custody and recording duties where practical, and review unusual adjustments.

### ShouTech help and tips
Company data is isolated in the database selected for that company. Posted commercial documents feed the accounting journal and retain source references. User dashboard preferences are stored separately by company and user.

# Professional knowledge library

This reference section expands the short daily dashboard cards into practical learning item. It is educational guidance, not a substitute for the applicable accounting standards, local tax law, a company's approved accounting policy, or professional advice. Examples use fictional amounts and generic account names. Configure account mappings, tax treatment, currencies, and approval limits for each company before using any workflow.

## 17. Accounting foundations

### 17.1 The accounting equation

The basic equation is:

`Assets = Liabilities + Equity`

Every posted transaction must preserve this relationship. Revenue and expenses affect equity through the period's result. A journal entry is balanced when the total debit equals the total credit; balance alone does not prove that the accounts, date, amount, or business purpose are correct.

### 17.2 Accrual accounting and cash accounting

Accrual accounting records income when it is earned and expenses when they are incurred, subject to the applicable recognition rules. Cash accounting focuses on when cash is received or paid. The two views answer different questions.

Example: a business completes a service for 1,000 on credit. Under accrual accounting, it records a receivable and revenue when the recognition conditions are met. When the customer pays later, the business records cash and clears the receivable; it does not recognize the same revenue a second time.

### 17.3 Debit and credit orientation

Debit and credit are sides of an account, not synonyms for increase and decrease across every account type.

- Assets and expenses normally increase with debits.
- Liabilities, equity and revenue normally increase with credits.
- A contra account normally has the opposite balance orientation of the account it offsets.

Always inspect the account type and normal balance before interpreting a ledger movement.

### 17.4 Source documents and audit trail

A reliable posting can be traced from the journal to its originating invoice, receipt, payment, stock movement, or approved adjustment. Preserve document number, date, party, currency, user, approval/posting status, and source reference. Correct posted history through an authorized reversal, credit note, or adjustment workflow rather than silently rewriting the original event.

## 18. Chart of accounts design

### 18.1 Build a useful hierarchy

A chart of accounts should reflect the reporting needs of the organization without becoming unnecessarily granular. A typical high-level structure is:

- Assets: cash, bank, receivables, inventory, prepayments, property and equipment.
- Liabilities: payables, accrued expenses, taxes payable, loans and other obligations.
- Equity: capital, reserves and retained earnings.
- Revenue: sales, service income and other operating income.
- Expenses: cost of sales, payroll, occupancy, utilities, depreciation and administrative costs.

Use parent accounts for grouping and posting accounts for transactions. Do not post directly to a summary account if the accounting design requires it to remain non-postable.

### 18.2 Account codes and naming

Choose a stable numbering convention with room for future accounts. Use consistent names and avoid embedding temporary department names or employee names into permanent account codes. Document the purpose, normal balance, parent, currency restrictions, and reconciliation owner for important control accounts.

### 18.3 Control accounts and subsidiary ledgers

Receivables, payables and inventory control accounts should reconcile to their supporting customer, supplier and item records. A difference may indicate a missing posting, duplicate transaction, incorrect account mapping, unauthorized journal, or timing issue. Investigate the transaction detail; do not force the control account to match by posting an unexplained balancing amount.

## 19. Journals, adjustments and period close

### 19.1 Before posting a journal

Confirm the legal entity and company database, accounting date, open fiscal period, currency, account validity, debit and credit totals, narration, supporting evidence, and approval. Use a clear line description that explains the business purpose.

### 19.2 Common adjusting entries

Examples of adjustments that may be required under the company's accounting policy include:

- Accrued expenses for services received but not yet invoiced.
- Prepayment amortization for benefits consumed over time.
- Depreciation of depreciable assets over their useful lives.
- Allowance for expected credit losses where required.
- Inventory write-downs when the applicable measurement test requires them.
- Foreign-currency remeasurement of monetary balances at the appropriate reporting date.

The amount and account mapping depend on evidence, policy, itemity and the applicable reporting framework. Do not copy a prior-period adjustment without checking whether the underlying facts still apply.

### 19.3 Period-end review checklist

1. Confirm all expected sales, purchase, payroll, inventory and bank documents are entered.
2. Review unposted drafts, rejected documents and transactions dated outside the intended period.
3. Reconcile bank accounts, cash accounts, customer balances, supplier balances and inventory.
4. Review suspense, clearing, GRNI and other temporary accounts.
5. Review accruals, prepayments, depreciation, provisions and foreign-currency balances.
6. Compare the trial balance with the prior period and budget; investigate unusual movements.
7. Produce the required financial statements and retain supporting schedules.
8. Obtain the required review and approval before closing the period.

Close periods in the order required by the company's accounting controls. A closed period should not be reopened informally; use a separately authorized, documented process.

## 20. Receivables, payables and settlement

### 20.1 Invoice, payment and allocation are separate events

An invoice recognizes the commercial and accounting obligation. A receipt or payment records movement of money. Allocation links the settlement to one or more open invoices. Keeping these events distinct supports partial payments, advance balances, credit notes and accurate aging.

### 20.2 Customer receivables review

Review the customer statement and aging by due date, not only by invoice date. Confirm unapplied receipts, credit notes, disputed invoices, unapplied advances and subsequent receipts. Contact the customer using approved communication procedures and record dispute outcomes.

### 20.3 Supplier payables review

Reconcile supplier statements to posted invoices, credit notes, payments and allocations. Investigate missing supplier invoices, duplicate invoices, unmatched credits, payment-in-transit and differences in currency or rounding. Do not pay an invoice twice because a payment voucher has not yet been allocated.

### 20.4 Aging analysis

Aging groups open balances into time bands such as current, 1–30, 31–60, 61–90 and over 90 days. Define whether the report uses invoice date or due date, and make that basis visible. Aging is a prioritization tool; it does not by itself establish collectability or impairment.

## 21. Cash, bank and reconciliation

### 21.1 Cash controls

Assign cash drawers or cash accounts to responsible users. Record opening float, receipts, payments, counted cash and closing differences. Investigate variances promptly and retain the cashier, terminal, business date and approval trail.

### 21.2 Bank reconciliation method

1. Obtain the bank statement for the exact account and period.
2. Match statement deposits and withdrawals to the cashbook or bank ledger.
3. Identify outstanding payments, deposits in transit, bank fees, interest and direct debits.
4. Enter supported missing transactions through the correct voucher or journal process.
5. Investigate duplicates, incorrect dates, wrong accounts and amount differences.
6. Confirm that the adjusted bank balance agrees with the adjusted book balance.
7. Review and approve the reconciliation; retain the statement and matching evidence.

Never create a journal merely to eliminate an unexplained difference. Record the cause and use the appropriate source transaction.

## 22. Inventory and cost management

### 22.1 Quantity and value are different controls

A stock quantity can be correct while its valuation is wrong, and a correct total value can conceal item-level quantity errors. Reconcile both quantities and values by item, warehouse, unit and valuation method.

### 22.2 Stock movement discipline

Use distinct documents for receipts, issues, transfers, returns and adjustments. Each movement should identify the item, unit, quantity, source and destination warehouse where relevant, date, responsible user, and originating document. Transfers should reduce one warehouse and increase another without creating a sale or purchase.

### 22.3 Physical stock count

Prepare a count scope and cutoff, control movements during the count, count independently where practical, record damaged and obsolete items separately, compare counted quantities with system quantities, recount item differences, and approve adjustments before posting. Retain the count sheet and reason for each adjustment.

### 22.4 Costing concepts

Common inventory cost formulas include FIFO and weighted average; the permitted method depends on the reporting framework and company policy. Apply the chosen method consistently to comparable inventory. Include costs necessary to bring inventory to its present location and condition where required, and exclude costs that the applicable standard does not permit to be capitalized.

### 22.5 Slow-moving and obsolete inventory

Review stock age, last movement, expected demand, expiry, damage and expected selling price. Compare cost with net realizable value where IAS 2 applies. A dashboard warning is a review signal, not an automatic write-down decision.

## 23. Financial statements and management reports

### 23.1 Trial balance

The trial balance lists account balances at a point in time or over a selected period. Equal debit and credit totals are a necessary arithmetic check, not proof that every transaction is correctly classified or complete. Review unusual balances, inactive accounts with activity, suspense balances and unexpected sign changes.

### 23.2 Income statement

The income statement explains financial performance over a period. Present revenue, cost of sales, gross profit, operating expenses and other item items with consistent classifications. Compare current results with budget and prior periods and explain significant variances.

### 23.3 Statement of financial position

The statement of financial position reports assets, liabilities and equity at a specific date. Review classification, current/non-current presentation, supporting schedules and reconciliation of item balances.

### 23.4 Cash flow statement

Cash flows are generally classified as operating, investing and financing activities under IAS 7. Profit is not the same as cash generated. Explain item non-cash items and reconcile cash and cash equivalents to the relevant statement-of-financial-position balances.

### 23.5 Report quality checklist

Every professional report should show its title, entity, reporting period, currency, filters, preparation timestamp, data status and source. Use clear units and negative-number conventions. Distinguish totals from subtotals, provide drill-through where supported, and make export columns traceable to the displayed report.

## 24. Excel and data analysis

### 24.1 Prepare data before analysis

Keep one header row, one record per row, consistent data types, stable identifiers, and no merged cells inside the dataset. Preserve the original export as a read-only source before cleaning or transforming it.

### 24.2 Useful Excel tools

- Excel Tables (Ctrl+T) expand automatically and provide consistent filtering.
- XLOOKUP can retrieve related values by a stable key; validate missing and duplicate keys.
- SUMIFS can aggregate amounts using multiple criteria such as account, date and branch.
- PivotTables summarize large transaction sets by account, customer, item, month or branch.
- Conditional formatting highlights exceptions but should not replace a documented control.
- Power Query can repeat import and transformation steps; keep the source and transformation steps reviewable.

### 24.3 Analysis tab inside reports (pivot and charts)

Every built-in report and the custom-report designer carry an
**Analysis** tab beside the report grid. It works on the same
filtered rows you already see, so change the report filters first,
then analyze. Choose a row dimension and, optionally, a column
dimension; pick a measure and how it aggregates (sum, count,
average, minimum or maximum). Date dimensions can be grouped by
day, week, month, quarter or year. Use the slicer to keep only
selected values of another field, sort by label or by value, and
flip the axes to swap rows and columns. Conditional formatting
(data bars, color scale, or negatives in red) and the column, bar
or line chart update with every choice. Select any pivot cell to
list its exact source rows underneath. Name the setup and save it
as a private or shared analysis view for this report; saved views
live in the company database and can be reapplied or deleted by
their owner. The pivot matrix exports to Excel or PDF. The tab,
saving views, and exporting are permission-controlled.

### 24.4 Reconciliation with Excel

Use stable document IDs to compare two exports. Check row counts, duplicate IDs, missing records, date ranges, currency, sign conventions and rounding. Compare totals by meaningful dimensions before investigating individual rows. Never overwrite the system database with an Excel calculation.

## 25. Internal control, permissions and fraud prevention

### 25.1 Segregation of duties

Where staffing allows, separate transaction creation, approval, custody of assets, payment release and reconciliation. If full separation is not practical, introduce independent review and exception reporting.

### 25.2 Least privilege

Grant each user only the permissions required for their role. Review access when responsibilities change and remove access promptly when no longer required. Shared accounts make accountability and audit trails unreliable.

### 25.3 High-risk change review

Apply additional review to supplier bank details, customer credit limits, account mappings, tax settings, price lists, stock adjustments, manual journals, refunds, user roles and period reopening. Verify sensitive changes through an independent channel.

### 25.4 Audit evidence

Retain the source document, approval, user identity, timestamp, before/after values where applicable, reason, and resulting journal or stock movement. Logs should avoid passwords, authentication tokens and unnecessary personal data.

## 26. International standards quick reference

This section is a navigation aid only. Always consult the current official standard and the company's adopted reporting framework.

| Standard | Subject | Practical focus |
|---|---|---|
| IAS 1 | Presentation of financial statements | Structure, minimum content and fair presentation |
| IAS 2 | Inventories | Cost and net realizable value |
| IAS 7 | Statement of cash flows | Operating, investing and financing cash flows |
| IAS 10 | Events after the reporting period | Adjusting and non-adjusting events |
| IAS 12 | Income taxes | Current and deferred tax accounting |
| IAS 16 | Property, plant and equipment | Recognition, depreciation and disposal |
| IAS 19 | Employee benefits | Employee benefit obligations |
| IAS 21 | Foreign exchange | Foreign-currency transactions and translation |
| IAS 36 | Impairment of assets | Recoverable amount and impairment indicators |
| IAS 37 | Provisions and contingencies | Recognition and disclosure criteria |
| IFRS 9 | Financial instruments | Classification, measurement and expected credit losses |
| IFRS 15 | Revenue | Recognition for customer contracts |
| IFRS 16 | Leases | Lessee right-of-use assets and lease liabilities |

## 27. Glossary

- **Accrual:** Recognition of income or expense when earned or incurred rather than only when cash moves.
- **Allocation:** Linking a receipt or payment to one or more open invoices.
- **Control account:** General-ledger account reconciled to a detailed subsidiary ledger.
- **Credit note:** Document that reduces or reverses an amount previously invoiced, subject to the applicable process.
- **GRNI:** Goods Received Not Invoiced; a liability/clearing balance for received goods not yet invoiced.
- **Journal:** Accounting record containing debit and credit lines.
- **Net realizable value:** Estimated selling price less estimated completion and selling costs.
- **Posting:** Committing an approved document to its accounting, inventory or other controlled ledgers.
- **Reversal:** A traceable counter-entry linked to the original posted transaction.
- **Trial balance:** Listing of general-ledger account balances used for arithmetic and review controls.

## 28. Practical learning exercises

### Exercise A — Credit sale and later receipt

A company sells goods for 1,200 on credit. Ignore tax for this exercise. When the sale is recognized, debit Accounts Receivable 1,200 and credit Sales Revenue 1,200. When the customer pays, debit Bank 1,200 and credit Accounts Receivable 1,200. Confirm that the receipt clears the receivable and does not create a second sale.

### Exercise B — Supplier invoice and payment

A company receives a supplier invoice for office services of 450 on credit. Debit the relevant expense 450 and credit Accounts Payable 450. When paid, debit Accounts Payable 450 and credit Bank 450. Confirm that the expense is not recorded again at payment.

### Exercise C — Bank reconciliation

The book balance is 8,500. A bank statement shows 8,250. Investigation identifies a bank fee of 50 not yet recorded and a deposit in transit of 300. Record the supported bank fee, then reconcile the adjusted balances using the outstanding deposit and any other identified timing items. Do not assume the example is complete without checking outstanding payments and all statement lines.

### Exercise D — Inventory count variance

The system quantity is 125 units and the physical count is 121 units. Stop and recount the item, check the cutoff and recent movements, inspect unit conversions and warehouse transfers, and obtain approval before recording any four-unit adjustment. The quantity difference alone does not establish its cause or financial value.

## 29. Official learning and reference sources

Use the official publisher or standard setter for authoritative updates:

- IFRS Foundation: https://www.ifrs.org/issued-standards/list-of-standards/
- IFRS educational resources: https://www.ifrs.org/
- Microsoft Excel help and learning: https://support.microsoft.com/excel
- Microsoft Power Query documentation: https://learn.microsoft.com/power-query/
- SEC investor education: https://www.investor.gov/
- Kuwait Ministry of Finance: https://www.mof.gov.kw/

External references may change. Verify the current publication, jurisdiction, effective date and applicability before relying on a rule. Market information must show its provider and timestamp and must never be represented as a guaranteed return or personalized investment recommendation.

## 30. Help content governance

- Every article must have an owner, topic, revision date, language, and review status.
- Separate accounting principles from ShouTech-specific screen instructions.
- Mark features as available, configuration-dependent, planned, or not supported; never document a planned feature as if it works today.
- Link screen instructions to the actual command and F1 topic key. Validate those links when a window or command is renamed.
- Keep offline help bundled with the application. Online item must be retrieved only from verified sources, cached with source and timestamp, and clearly distinguished from the offline reference.
- Review standards, tax and regulatory articles when official sources publish changes.
- Do not copy proprietary third-party text or screenshots. Use any supplied topic index as a coverage checklist and write original ShouTech guidance.

## 31. Purchasing and supplier settlement — detailed operating guide

This chapter consolidates the current purchase-to-pay operating instructions. Follow the company's approval policy and verify the selected company, supplier, currency, warehouse and fiscal period before posting.

### Purchase-to-pay overview

Use this sequence for a normal supplier purchase:

1. Create and post a Purchase Order.
2. Receive the goods or services using one or more Goods Receipts.
3. Create the Supplier Invoice from the received, uninvoiced quantities.
4. Record the supplier payment using a cash or bank payment voucher.
5. Allocate the payment to the open supplier invoice in Payment Reconciliation.

A purchase order is a commitment. It does not increase stock or create a supplier payable by itself.

### 1. Create a Request for Quotation (RFQ)

1. Open **Orders → Request for Quotation**.
2. Enter the request date and response deadline.
3. Add each item or service, the required quantity, and the unit.
4. You may leave the supplier fields empty when the same RFQ will be sent to several suppliers.
5. Save the request as a draft, review the requested lines, and post it when it is ready to be issued.
6. Print the posted RFQ and send it to the invited suppliers.

The RFQ is a sourcing request; posting it does not receive stock, create a supplier payable, or select a supplier. Supplier response entry, comparison, and award are not yet exposed as complete user-interface workflows.

### 2. Create a Purchase Order

1. Open **Purchases → Purchase Orders**.
2. Select the supplier and currency.
3. Add item or service cards, quantities, agreed unit prices, discounts, and the delivery details.
4. Save the order as a draft and review the totals.
5. Post the order when it is approved.

Use a item card for each stock item and for each non-stock service. A service card must be configured as non-stock/service so it is expensed rather than added to inventory.

### 3. Receive goods

1. Open the posted purchase order.
2. Choose **Receive Goods**.
3. The receipt grid starts with the remaining ordered quantities.
4. Enter the quantity physically received now. You can receive less than the remaining quantity.
5. Confirm the warehouse and post the receipt.
6. Repeat with another receipt when the supplier delivers the balance.

The application prevents receiving more than the remaining purchase-order quantity.

### Accounting effect at receipt

- Stock-tracked items increase inventory at discounted purchase cost.
- Non-stock/service items are accrued to the purchase expense account without creating stock movements.
- The other side is credited to the Goods Received Not Invoiced (GRNI) control account.
- A receipt does not create a supplier payable.

### 4. Enter the supplier invoice

1. Open the purchase order after at least one goods receipt is posted.
2. Choose **Create Supplier Invoice**.
3. The grid shows received quantities that have not yet been invoiced.
4. Enter the supplier's actual unit prices and discounts.
5. If the company's tax system is enabled, the tax rate is taken from the company's configured tax rules. If tax is disabled, the tax column is hidden and taxable posting is rejected.
6. Review the totals and post the supplier invoice.

The invoice cannot exceed the quantities already received and not yet invoiced. If a delivery is still outstanding, receive it before invoicing that quantity.

### Accounting effect at invoice

- GRNI is cleared at the historical base value recorded by the receipt.
- Differences in supplier price or exchange rate are posted to the purchase variance account.
- Recoverable input tax is split to the configured input-tax account when available.
- Accounts Payable is credited for the supplier invoice total.
- Inventory is not increased again by the supplier invoice.

### 5. Record a supplier payment

1. Open the cash/bank payment voucher window.
2. Select the supplier as the party.
3. Select the cash or bank account and enter the payment amount, date, currency, and reference.
4. Save and post the voucher.

Posting the voucher records the supplier debit and the cash/bank credit. It does not silently mark a specific invoice as paid.

### 6. Allocate the payment

1. Open **Payment Reconciliation**.
2. Select the supplier.
3. Select the unallocated payment.
4. Select the open supplier invoice.
5. Enter the amount to allocate and confirm.

A payment can be allocated partially or across multiple invoices, subject to the available payment and invoice balances. The invoice's paid amount and the payment's available amount are updated in the same transaction.

### 7. Return goods and create a supplier debit note

1. Open **Purchase Return** from the purchase-invoice actions.
2. Enter the number of the posted supplier invoice and choose **Load Supplier Invoice**.
3. Confirm the supplier, invoice currency, and original invoice details.
4. Enter a return quantity only for the lines being returned. The grid shows invoiced, already returned, and remaining returnable quantities.
5. Enter the return reason. If batch or serial tracking is enabled for a returned item, complete the capture step when prompted.
6. Review the debit-note total and post the return.

The application links each returned line to its original supplier-invoice line, preserves the original price and tax settings, allocates header discounts proportionally, and rejects quantities above the remaining returnable amount. The original invoice is retained; the return is a separate posted document with its own audit trail.

**Important:** this window handles a return against an already-posted supplier invoice. A separate physical return directly from a goods receipt before supplier invoicing is not yet available. Do not use a debit note to represent that pre-invoice event.

### 8. Common messages

| Message | What to do |
|---|---|
| No received quantity available to invoice | Post a goods receipt first. |
| Invoice quantity exceeds received, unbilled quantity | Reduce the invoice quantity or post the missing receipt. |
| Receipt quantity exceeds remaining purchase-order quantity | Check previous receipts and enter only the outstanding quantity. |
| Tax is disabled for this company | Ask an authorized user to review the company's tax activation decision and tax rules. |
| Payment or invoice is not listed in reconciliation | Confirm that the supplier, company, document status, and currency are correct; verify that the voucher and invoice are posted. |

### 9. Audit and corrections

- Do not delete posted purchase orders, receipts, invoices, or payment vouchers to correct accounting history.
- Use the application's authorized reversal, return, or credit-note workflow when available.
- The current purchase invoice workflow does not yet enforce uniqueness of the supplier's external invoice number or attach the original supplier file. Retain those originals in the approved document-control process until that feature is delivered.
- Press **F1** from a purchase window to open the relevant help topic when contextual help is enabled.

# Complete operating reference

This part of the guide describes every working area of ShouTech in
ShouTech's own words. Press F1 inside any window and the guide opens
at the matching topic. Use the search box above the section list to
find a word anywhere in the guide. What you can open always depends
on your permissions, the enabled modules, and the company you are
signed in to.

## 32. Sales cycle in detail

The sales path runs from an offer to money in the bank, and each
step keeps a link to the step before it so nothing is typed twice.

### Quotations and sales orders
- A quotation records what you offered, at what price, and until
  when. It moves no stock and posts no accounting entry.
- Converting a quotation creates a sales order carrying the same
  customer, lines, prices, and discounts. The order reserves stock
  when reservation is switched on, so promised goods are not sold
  twice; free stock in shortage lists already excludes reservations.
- Orders can be delivered in parts. Each delivery shows what
  remains open, and the order closes when everything is delivered
  or the remainder is cancelled by an authorized user.

### Delivery, invoicing, and returns
- A delivery note moves stock out of the chosen warehouse without
  yet recording revenue. The sales invoice records revenue, tax
  where the company's tax system applies, and the customer's debt.
- One invoice window serves every invoice kind. The header holds
  the date, the automatic number with its step arrows, the
  customer, cash/credit/check payment choice, currency and its
  equivalence, sales representative, warehouse, tax system, cost
  center, account, statement, and goods account. Lines hold the
  item, unit and its equivalent quantity, price, discounts, and
  tax. Service and non-stock items can be sold but never touch
  warehouse quantities.
- A sales return refers back to the original invoice lines, brings
  stock back at the original cost basis, and reverses the matching
  part of revenue and tax. Quantities above what remains returnable
  are refused.
- Receipts settle invoices through allocation: receiving money and
  assigning it to invoices are two separate, auditable events.

### Sales reports
Sales by customer, by items group, by warehouse, by period,
returns, exceptions, invoice aging, invoice profit, and item profit
reports read only posted documents for the chosen company and
period. Filter first, then print or export from the report window.

## 33. Point of sale in detail

- A terminal belongs to a warehouse and a cash drawer. Opening a
  session records the starting float; only one session per terminal
  should be open at a time.
- The sales screen is built for speed: scan or type the item,
  quantities and prices fill from the item card and price list,
  held bills wait without blocking the queue, and payment can split
  across cash, card, and check where enabled.
- Drawer paid-ins and paid-outs record money that enters or leaves
  the drawer outside a sale, each with its own number and reason,
  so the expected cash stays explainable.
- A POS return refers to the original receipt and settles back
  through the same drawer rules; a return cannot settle more than
  the original sale.
- Closing produces the session (Z) report with sales, returns,
  paid-ins/outs, expected cash, counted cash, and the variance.
  Cash and performance reports summarize any chosen period.

## 34. Manufacturing in detail

- A bill of items lists what one unit of a finished item
  consumes, including scrap allowance. Work orders plan a quantity
  against a BOM, issue items from a warehouse, record stage
  quantities as production advances, and receive finished goods.
- Item issued by mistake returns through the item-return
  document, re-entering stock at the original rate and batch or
  serial identity, with its own accounting effect.
- Finishing a work order values the received goods from the issued
  item cost plus recorded conversion cost. Variance and cost
  reports compare planned against actual consumption.

## 35. Human resources and payroll in detail

- Employee cards hold identity, department, designation, salary
  structure, and bank details. Attendance and leave records feed
  the payroll run; overlapping approved leave for one employee is
  refused so days are never counted twice.
- Payroll calculates earnings, deductions, and net pay from the
  salary structure and attendance, produces a payslip per employee,
  and posts one summarized accounting entry for the run.
- Employee loans and advances disburse through accounting, then
  recover in fixed instalments as a named payslip line until the
  balance reaches zero. Reversing a disbursement restores the
  balance exactly.

## 36. Customers, follow-up, and service in detail

- Leads record possible customers before they become parties;
  duplicate detection warns before the same lead is entered twice.
  Converting a lead creates or links the customer card and can open
  an opportunity in the sales pipeline.
- Opportunities move through configurable stages with expected
  amount from their lines; funnel, forecast, and win-rate reports
  summarize the pipeline. Activities are the follow-up diary:
  calls, visits, and tasks with due dates and an overdue worklist.
- Service requests register after-sales work against a customer or
  supplier, with kind, priority, contact, assignee, due date, and
  optional warranty or contract links. Resolving requires
  resolution notes. Each request keeps a linked follow-up activity
  that completes or cancels with the request, so the diary and the
  service register never disagree.
- Warranty registration ties a serial number to its sale; claims
  record the decision, and a return claim links to an RMA that can
  become a draft sales return. Sales contracts track agreed
  quantities and fulfilment.

## 37. Assets, projects, and budgets

- Asset cards record purchase cost, useful life, and depreciation
  method; depreciation runs post their accounting entry and the
  asset register shows book value at any date.
- Projects collect cost and revenue through cost centers and
  project-linked documents; project reports compare budget against
  actual. Budgets set expected amounts per account and period, and
  the variance report shows where reality departed from plan.

## 38. Reports in detail

Every report window follows the same pattern: choose the company
context you are already in, set the period and filters, refresh,
then read the schedule. Schedules behave like a spreadsheet:
sortable and resizable columns, range selection, copy and paste of
blocks, fill-down, row numbers, and a totals row that always
reflects the filtered rows.

- Financial reports: trial balance, balance sheet, income
  statement, cash flow, account statements and movement, cost
  center trial and reports, closing accounts, exchange differences,
  and the tax report. They read only real posted entries, so the
  trial balance, balance sheet, and tax report agree with each
  other for the same company and period.
- Party reports: customer and supplier balances, statements,
  aging, due documents, collections, and representative movement.
- Item reports: stock balance, movement, batch and serial
  movement, expiry, stagnant and most-active items, negative
  stock, shortage list on free stock, price history, and item
  statistics.
- Reversed documents net against their originals in every report,
  so a corrected entry never double-counts.

### Designing your own report
Open Reports, then Customize reports. Choose a data source (trial
balance, journal, balances, aging, sales and purchase analysis,
stock, POS cash, cost centres, and more), then New or Edit: the
designer surface opens under the definition with the real rows.
The custom report designer lets an authorized user add, remove, and
reorder columns, hide columns without deleting them, set widths and
captions, and add calculated columns whose Excel-style formula is
calculated per cell at display time, for example `=[Qty]*[Price]`,
with ROUND, ABS, MIN, MAX, IF, COALESCE, SUM, AVERAGE, and COUNT;
a calculated column can feed a later calculated column, and an
unknown or self reference is refused before saving. A totals formula
can summarize a column in the totals row. Header background, header
text, and row banding colors, fonts, paper, margins, and
orientation are part of the design and persist with it. Saving
keeps the design for your company; exporting writes an encrypted
design file that only the same report accepts back.

## 39. Printing and print design in detail

One print designer serves every printable window. Choose the
target first: each sales, purchase, return, stock entry, and stock
exit invoice kind, journal and cash vouchers, the cheque form, POS
receipt, POS cash, performance and session reports, custom reports,
and barcode labels each keep their own design.

- Basic options come first: paper (A4, A5, A3, Letter, Legal,
  custom size, 58 or 80 millimetre thermal roll, adhesive label
  roll), width and height, four margins, landscape, scale, copies,
  repeating header and footer, page numbers, thermal cut, and label
  columns and gap.
- From there the detailed surface opens for that target: invoice
  bands and columns in the invoice designer, columns, formulas,
  and colors in the report designer, label elements in the barcode
  designer.
- Every window's design exports to its own encrypted file type, and
  importing refuses another window's file even if it was renamed,
  because the file itself records which window it belongs to.
- Print preview, the print dialog, PDF, and spreadsheet export all
  use the saved design for that window, including thermal width and
  copies for POS receipts and label columns for label rolls.
- If printed output looks wrong, check the target you edited, the
  paper actually loaded in the printer, and the scale before
  changing the design itself.

### Barcode and label design
The barcode designer's first field is the roll paper size in
millimetres: pick a common roll size such as 25 x 38 or 38 x 50,
or type a custom width and height in millimetres. Use New to
start a fresh design without overwriting the saved one, choose a
saved design from the list to load it, and use Import design to
bring in a design file. The designer arranges item name,
price, barcode, and other fields on the label, and labels print
across the roll columns set in the design.

In Generate barcode, search and select the items first, then
generate for the selected items without a barcode (or
regenerate all selected), save the codes to the item cards,
preview the labels at the default design's roll size, and print
the number of copies you set. Generating barcodes keeps codes
unique within the company.

### Items groups
Items groups has two sections one above the other: group names
above and the selected group's items below, both tight to the
window edges. Choose New, type a group name such as Today offer,
tick the different items that belong to it (for an offer, gifts,
or a similar purpose), then Save. Selecting a group above shows its
items below; a item may belong to more than one group.

## 40. Options, tools, and security in detail

- Options govern behavior across all windows: numbering, posting
  approvals, tax system choice, receipt text, defaults for
  warehouse and currency, and similar company-wide switches. An
  option that appears to do nothing should be reported, not worked
  around.
- Tools include data export and import with validation preview,
  recalculating costs, reposting, period close and year rollover,
  the recycle bin for deleted records, and the activity log that
  records who did what.
- Users sign in with their own password; permissions decide which
  windows and actions each role may use. Hiding the username at
  sign-in requires unique passwords, because the password alone
  then identifies the user. The last-company option opens the
  previous company directly when enabled.
- Branch connections follow strict security rules. A VPN gateway
  requires MFA/2FA with a strong, unique password for each branch,
  with rate limiting and lockout turned on; only Windows built-in
  VPN or the router's built-in VPN Server is used, never PPTP, and
  L2TP is not a default (prefer IKEv2 with certificates or SSTP with
  SSL). If the main-branch Windows device shares files, SMB
  encryption and signing are required and guest/unauthenticated SMB
  is forbidden. Each branch also has its own unique sync key, so one
  branch can be revoked without touching the others.
- Activation uses the license file or dongle for the device. When
  neither is found the program offers its trial limits and a way to
  contact the vendor; an activation file is accepted only when its
  device information matches.

## 41. Keyboard, schedules, and everyday habits

- Arrows and Enter behave the same in every window. In an
  ordinary field Enter confirms the value and moves to the next
  field (Down does the same; Shift+Enter and Up move back); an
  invalid value keeps you in the field, and Enter by itself
  never saves or closes a document — Ctrl+S saves. In a search
  field Enter places a unique match in place (several or no
  matches open that field's search), Down opens the suggestions
  and the arrows choose from them, and after choosing, focus
  continues to the next field. In a date field the arrows step
  the day, month, or year part you are on and Enter moves on.
  Space toggles a check box; Enter moves on. The only
  exceptions: multi-line notes (Enter starts a new line), short
  confirmation dialogs and the login/company windows (Enter is
  the safe default button, Esc cancels), reports (Enter runs
  the report), and the POS till keys below.
- Enter moves across the editable cells of an entry schedule and
  wraps to the next row; Shift+Enter moves back. In Arabic the
  whole window mirrors right-to-left and movement mirrors with it.
- Tab moves from field to field at window level. When Tab reaches
  a schedule it stops on the first cell only; the next Tab leaves
  the schedule for the fields or buttons below it, and Shift+Tab
  reverses. Inside a schedule, move with the arrow keys and Enter.
- Program action shortcuts are Alt + an Arabic letter on the
  left side of the keyboard (ShouTech's own map) and press the
  window's own button (same permission and enabled state as a
  click; the shortcut is shown in the button tooltip). The chord
  is the same physical key in an Arabic or an English keyboard
  layout: Alt+ص New (W), Alt+ت Edit (J), Alt+ف Save (T),
  Alt+ذ Delete (grave key), Alt+غ Cancel (Y), Alt+ق Close (R),
  Alt+ب Search (F), Alt+ش Preview (A), Alt+ط Print (quote key),
  Alt+ث Refresh (E), Alt+س Installments (S), Alt+ل Payment (G),
  Alt+خ Discount (O). Clipboard and undo chords (Ctrl+A/C/V/X/Z)
  keep their text meaning, Ctrl+D stays Excel fill-down inside a
  schedule, and Ctrl+F/F3 still open the schedule search.
- At the POS till the operator keys differ: with a line selected
  and the scan box empty, `+` then a number and Enter sets the
  line's unit price, `*` then a number and Enter sets its
  quantity, and `/` then a number and Enter selects the unit by
  its number in the item's unit list (`/` then Enter alone opens
  the unit list). Esc cancels the command. Price and quantity
  changes need their POS override permissions. Typing `3*code`
  in the scan box still adds three of an item.
- Arrow keys adjust date fields by day, month, and year depending
  on the part of the date you are editing. Invoice numbers step
  with their arrow buttons and cannot be typed over.
- F1 opens this guide at the current window's topic. F11 opens a
  journal voucher and Ctrl+F11 the chart of accounts from most
  windows. Right-click any field, schedule row, or window for its
  context menu: Information/properties first when an item is
  selected, then copy/paste, search, options, and help as they fit.
  Ctrl+K searches commands, Ctrl+F searches the schedule
  or search field, F3 finds the next match, and F6 moves between
  the window's major regions (Shift+F6 moves back).
- Errors carry a catalog number and name. Quote that number when
  asking for support; it identifies the exact situation.
- Back up before period close, year rollover, bulk import, or any
  recalculation, and keep backups away from the working database.

## 42. Window index

Use F1 inside a window for its topic. In short: company and sign-in
windows choose where you work; cards maintain customers, suppliers,
items, accounts, warehouses, currencies, representatives, and
cost centers; invoice, voucher, cheque, and journal windows record
documents; order, quotation, delivery, receipt, and return windows
run the sales and purchase paths; POS windows run the till;
manufacturing, HR, CRM, asset, project, and budget windows run
their cycles; report windows read posted data; the print, invoice,
report, and barcode designers shape printed output; options, tools,
users, backup, and license windows administer the program.

## 43. Representatives, commissions, loyalty, attachments, and custom fields

- Sales representatives have their own card. Invoices can carry the
  representative, and the commissions window calculates what each
  representative earned over a chosen period from posted sales, so
  commission statements agree with the sales reports.
- Loyalty points are earned and redeemed at the point of sale under
  the rates set in Options. The loyalty window shows member
  balances and movement; points applied at the till reduce the
  amount due and are recorded with the sale.
- Documents can carry attachments (for example a supplier invoice
  scan on a purchase document). Attachments stay linked to their
  record, travel with company backup packages, and are found again
  from the document or document search.
- Custom fields defined in the definitions window appear on the
  cards and documents they belong to and save with the record, so
  company-specific data is stored in the database rather than in
  side notes.
- Branches and cost centers classify movement for reporting.
  Assign them on documents where they apply and use the branch and
  cost-center reports to review each unit separately.

## 44. Scheduled reports and held outbox

- Open **Reports → Scheduled reports**. A schedule names one of the
  report sources, a period (today, month to date, last 7 or 30 days,
  year to date, last month), a format (PDF, Excel, or both), and a
  daily, weekly, or monthly recurrence with its run time.
- Recipients are stored with the schedule for a future sending
  phase. In this version nothing is emailed or sent externally:
  each run generates the file into the **held outbox**, where it
  waits for preview and approval or rejection with a reason.
- **Run now** generates immediately. The run log records every
  attempt, its row count, and any error. While the program runs,
  due schedules run once; missed occurrences are caught up once,
  not replayed.
- Permissions separate viewing schedules, managing them, running
  them, viewing the outbox, and approving held items.

## 45. Role Center

- Open **Tools → Role Center**. Choose a job profile
  (administrator, accountant, sales, purchasing, warehouse, or
  cashier) and save it; the choice is stored per user and company.
- The cues shown follow the profile and your permissions: for
  example pending approvals for accountants and held report items
  for users allowed to view the outbox. Recent documents are listed
  below the cues, and the scheduled-reports button drills through
  to the held outbox.
- The Role Center is its own window; the main window landing is
  unchanged.

## 46. AI assistant (free, local)

- Open **Tools → AI Assistant (free, local)** and ask in plain
  language about cash, receivables, payables, sales, purchases,
  low stock, overdue balances, top customers, or a dashboard
  analysis. Periods such as today, yesterday, last week, last
  month, and last year are understood.
- Answers are computed locally from posted data of the current
  company; different currencies are never added together.
  Classify, reconcile, and draft requests produce proposals
  only: approval records the decision, and the document itself is
  created and posted in its own window.

## 47. Appearance, dialogs, and accessibility

- In **Options → Appearance**, choose Light, Dark, System, or
  High contrast. System follows the Windows app theme, and an
  active Windows high-contrast theme always wins. The accent color
  remains the blue-gray default unless you change it.
- Confirmations use one central dialog: destructive actions name
  the verb (Delete, Discard, Purge, and so on) and focus the safe
  Cancel choice, so Enter or Escape never destroys data by
  accident.
