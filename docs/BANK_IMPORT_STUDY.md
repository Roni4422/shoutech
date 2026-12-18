# Bank Statement Import Study

Batch 2 of the all-sections upgrade program. Owner definition
(2026-12-01): an upgrade makes the app better in all sections and all
parts — code, tests, UI, and operations for all windows.

## 1. Audit of the existing ShouTech model

The statement side already exists and is real (migration 063):

- `bank_statements` — one statement per company + bank GL account,
  with statement date/reference, period, opening balance, closing
  balance as printed by the bank, and Open/Closed status.
- `bank_statement_lines` — the bank's own movements: date, reference,
  description, and a signed amount (positive = money into the account
  = a book debit; negative = money out = a book credit). A line may
  carry `matched_journal_line_key`, linking it one-to-one to a posted
  journal line.
- `bank_reconciliation_marks` — the cleared mark for a book line,
  linked back to the statement and statement line that cleared it.
- `OperationsService` / `OperationsRepository` — company-scoped,
  parameterized, transactional. Matching requires equal amounts and
  an open statement; closing refuses while the difference is non-zero
  (ACC-5016); an already-matched line refuses re-matching (ACC-5017).
  The Difference (closing − opening − matched book total) is a real
  computed quantity, not a tautology.
- `BankRecWin` — two-sided window: posted journal lines above,
  statement lines below, manual statement-line entry, match/unmatch,
  legacy bare marks, close statement. Permissions:
  `BANK.RECONCILIATION.VIEW` to open, `BANK.RECONCILIATION.EXECUTE`
  to change anything.

Gaps this batch closes:

1. Statement lines can only be typed by hand. There is no file
   import, no column mapping, no preview.
2. There is no duplicate protection: the same movement can be
   entered or (once import exists) imported twice.
3. There is no import provenance: nothing records which file a line
   came from, who imported it, or how many lines were duplicates.
4. Matching is fully manual: the window never suggests which book
   line a statement line belongs to, although cheque numbers,
   references, amounts, and dates usually identify it.
5. No import-specific error codes exist; failures would fall back to
   generic messages instead of the numbered catalog.

What must not change: import is statement-side evidence only. It
never creates journal entries, never alters posted lines, and never
marks anything cleared by itself. Book-side corrections stay in the
journal/voucher windows where they belong.

## 2. Benchmark comparison

| Aspect | ERPNext | Odoo | Al-Ameen V10 | Phenix v10 |
|---|---|---|---|---|
| Import formats | Statement import with template/column mapping; Data Import/API; bank sync | CAMT.053, CSV, XLSX, OFX, QIF, CODA | unverifiable | unverifiable |
| Column mapping | Bank-master transaction mapping reused across imports; mapping editable per import | Import widget maps file columns to fields; CSV/XLSX need formatting options, structured formats map automatically | unverifiable | unverifiable |
| Preview before commit | Guidance: check date/amount formats, test a few rows, compare imported total with the statement | Test step before Import for mapped formats | unverifiable | unverifiable |
| Duplicate handling | Transaction ID / reference used for traceability and duplicate control; process guidance to prevent loading the same period twice | Statement grouping and ending-balance checks; exact duplicate rule unverifiable from the docs read | unverifiable | unverifiable |
| Matching | Match statement lines to Payment/Journal Entries by amount, date, reference, party, description; auto-reconcile requires equal reference (cheque no) | Bank Matching view; reconcile against recorded transactions, unmatched stay visible | unverifiable | unverifiable |
| Reconciliation effect | Records clearance against vouchers; statement transaction does not replace the accounting voucher | Reconciled transactions link to journal items; statement ending balance must agree with computed balance | unverifiable | unverifiable |
| Missing book entries | Create missing voucher only after checking it does not exist; fees/interest recorded explicitly | Reconcile with account action for bank-only items | unverifiable | unverifiable |

Sources read for this study (accessed 2026-12-01):

- ERPNext: https://docs.frappe.io/erpnext/bank-transaction
- ERPNext: https://docs.frappe.io/erpnext/bank-reconciliation
- ERPNext: https://docs.frappe.io/erpnext/banking-in-erpnext
- Odoo: https://www.odoo.com/documentation/master/applications/finance/accounting/bank/transactions.html

Al-Ameen V10 and Phenix v10: no public documentation of bank
statement file import was found, and the owner's local Al-Ameen help
dump and Phenix evidence notes contain no bank-statement-import
item. Every Al-Ameen/Phenix cell above is therefore marked
unverifiable rather than guessed. ShouTech's own statement model
(063) already follows the shared accounting pattern those products
use for manual reconciliation; this batch adds the file-import layer
on the ERPNext/Odoo pattern, adapted to ShouTech's model.

## 3. Design decisions for ShouTech

Formats (all parsed locally, no bank-specific claims):

- **CSV** with column mapping: delimiter auto-detection
  (comma/semicolon/tab/pipe), quoted fields, optional header row,
  mapping by header name or column position, signed amount column or
  separate debit/credit columns, common date formats, decimal
  point/comma, thousands separators, parenthesised negatives.
  Header aliases cover English and Arabic column names.
- **OFX** (SGML and XML flavours): `STMTTRN` blocks — posted date,
  amount, FITID as the external id, check number as reference,
  name/memo as description; statement period and ledger balance are
  read as preview metadata.
- **QIF**: `!Type:Bank` records — D/T/N/P/M fields, `^` terminator,
  configurable date order.
- CAMT.053 and XLSX are deliberately NOT claimed in this batch;
  adding them without a real parser and proof would be fake support.

Flow:

1. The user saves/opens a statement in BankRecWin (existing flow),
   then chooses Import and picks a file.
2. **Preview** parses the file and writes nothing. Each row shows
   date, reference, description, amount, and a status: New,
   Duplicate, or Error (with the reason). Totals and any parsed
   statement metadata (period, closing balance) are shown so the
   user can compare against the paper statement before committing.
3. **Commit** re-validates inside one transaction: the statement
   must belong to the current company and be Open; duplicates are
   re-checked against the live lines; only new lines are inserted.
   The import batch (file name, SHA-256 of the file, format, counts)
   is recorded, and a security-audit row names the actor and result.
4. **Suggestions**: for each unmatched statement line, uncleared
   posted GL lines of the same account with the exact amount are
   scored (reference/cheque-number match first, then date distance,
   then description overlap). Suggestions are one-to-one and change
   nothing until the user confirms; confirmation goes through the
   existing match path, which re-validates amounts and state.
   Unmatched lines stay visible in the statement grid.

Duplicate rule: a line's identity is its external bank id when the
format provides one (OFX FITID); otherwise company + account + date
+ amount + normalized reference + normalized description, counted
with multiplicity inside the file so two genuinely identical bank
fees on one day both import once, while re-importing the same file
(or an overlapping period) imports zero new lines. A unique index
on the stored import key is the database backstop.

Company isolation: every read and write is scoped by company; an
import aimed at another company's statement is refused and writes
nothing. Import requires `BANK.RECONCILIATION.EXECUTE`.

Errors (new catalog codes, next free ACC numbers):

- ACC-5027 — statement file could not be parsed.
- ACC-5028 — statement file has no importable lines.
- ACC-5029 — import target statement is missing, closed, or belongs
  to another company.
- ACC-5030 — import mapping is incomplete or invalid.

Schema (migration 141, both dialects): import provenance columns on
`bank_statement_lines` (`import_key`, `external_id`, `import_batch_id`)
plus a `bank_statement_imports` batch table. No applied migration is
edited; the new migration is appended to the vch bundles.

## 4. Acceptance criteria

- A real CSV statement file imports through the service into an open
  statement; preview writes nothing.
- Re-importing the same file imports zero new lines; duplicates are
  reported, not silently dropped.
- OFX and QIF files parse to the same line model (FITID/check
  number preserved).
- Suggestions match statement lines to posted GL lines (including a
  cleared cheque's GL line by cheque number); confirming a
  suggestion reconciles through the existing match path and moves
  the Difference by the matched amount.
- An import aimed at another company's statement is refused with
  ACC-5029 and writes nothing.
- Import creates no journal entries and no marks by itself.
- Full gates green: build 0/0, audits exit 0, Errors exact ×4, no
  new Lang gaps, harnesses green, Kern.Tests builds, migrations
  fresh + idempotent.
