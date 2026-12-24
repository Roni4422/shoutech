# Service row-number column + audit line marks (Man 2026-12-24)

Man's direction: accounting programs put a service row-numbers
column first in the table; its benefits are audit line colouring
and right-click on it. Implemented centrally, own identity —
benchmarks are functional reference only, nothing copied.

## Comparison (purpose / fields / actions / workflow)

| Dimension | Al-Ameen / Phenix / Sahli (local desktop) | Microsoft Dynamics | Excel | Odoo | ERPNext | ShouTech after this batch |
|---|---|---|---|---|---|---|
| First column | numbered service column before the name (help-index/vendor evidence, thin) | stored Line No. on journal/sales lines (stepped 10000 in BC; LINENUMBER key in F&O), no service gutter | row-number header gutter, click selects whole row | sequence handle (drag dots) first, number hidden; serial-number add-ons exist | child-table `idx` (1-based position), Sr No. in print | fixed row-header service column before the name column in entry tables and every other table, Western digits, RTL-mirrored |
| Number meaning | line position | stored identity/order | sheet position | stored order, rewritten on drag | stored position, used in error messages | display position only (1-based view index); stored LineNo identity unchanged |
| Right-click on it | row actions (vendor behaviour) | line actions via ribbon/menu | Insert/Delete rows, clear, format | row menu (duplicate/delete) | row menu in grid | ROW menu: audit mark colours first, then family line actions |
| Line colour/mark | audit colouring is the local-program benefit Man named | conditional formatting, no stored audit mark | fill colour, stored in file | decoration classes, not a stored mark | indicator colours, not a stored mark | 6 fixed colours; strong on number cell + tint across line; persisted on the stored document line |
| Mark on posted doc | auditor marks while reviewing | n/a | n/a | n/a | n/a | yes: direct stored-line write + audit event, amounts/stock/GL untouched |
| Insert/delete/duplicate | line verbs | New/Delete line | Insert/Delete from row header | add/duplicate/delete row | add/delete row | insert above/below, duplicate (mark/identity never copied), move, delete, clear — editable families only |

Sources consulted 2026-12-24: Microsoft Support "Insert or
delete rows and columns in Excel"; Microsoft Learn LedgerJournalLine
entity and BC Gen. Journal Line table (Line No.); Frappe/ERPNext
child-table `idx` documentation; Odoo handle-widget/sequence
behaviour. Al-Ameen/Phenix/Sahli evidence is the existing
GRID_PROGRAM.md record (help-index/vendor level, stated plainly)
plus Man's own direction, which governs.

## What was built

- Central (`app/GrdTbB.cs`, theme `VisuId.xaml`/`App.xaml`,
  `GridEngine`): row numbers forced on (a window-local
  `HeadersVisibility=Column`/`RowHeaderWidth=0` no longer hides
  them — that is how invoice lines had lost theirs); numbers in
  Western digits in every language (was CurrentCulture, which
  turns Arabic-Indic under ar); numbers restamp after
  insert/delete/move/sort; row-header style from central tokens
  (header surface, cell borders only); recycled rows cleared.
- Local opt-outs removed: invoice lines + unit picker, order
  invitations, POS grid, RMA lines, item-card units, items-group
  grids. Units default columns unchanged (الوحدة، المعادل، بيع،
  نصف جملة، جملة، الباركود) — the number column is chrome
  before them, not a data column, and never enters Table
  Properties, export, or print designs.
- Audit marks: yellow/green/red/blue/orange/purple + clear,
  swatches in the menu, current colour checked, multi-row
  selection marks together. Row model with a writable
  `MarkColor` carries it; other tables (reports/pickers) mark
  for the session only — no pretend persistence.
- Persistence (migration 201, SQLite + PostgreSQL):
  `mark_color` on `sales_document_lines`,
  `purchase_document_lines`, `journal_entry_lines`.
  Invoice/stock/quotation/POS lines and journal lines save/load
  it; a mark on a saved line (posted included) writes straight
  to the stored line with a document/journal audit event naming
  line + colour. Item-card unit rows carry it in `units_json`.
- Row-number right-click menu by family: marks everywhere;
  insert above/below (window blank-line factory defaults),
  duplicate, move up/down, delete, clear on editable families;
  debit/credit swap on vouchers; copy row / select all / search
  everywhere. Report/picker: marks + read-only actions only.
  The same mark submenu also sits in the cell menu and the
  invoice line menu. Column-header right-click (show/hide,
  expand, reorder, drag, persist) unchanged and still wins on
  headers. Excel table rules unchanged: cell borders only,
  immediate typing, Enter horizontal wrap, arrows, name-search
  first data column.

## Gaps (named, not hidden)

- Cash/cheque voucher lines, order lines beyond the shared
  document tables, BOM/budget/settlement/HR lines: session mark
  only until their line model carries `MarkColor`.
- Marks do not print (audit annotation, not document content)
  and are not in export files.
- Windows click-through (RTL position of the gutter, colour
  contrast in dark theme, menu placement) needs Man's run.

## Verification

- Build Release 0 errors / 0 warnings (command in commit).
- Guard tests `tests/Kern.Tests/RowNumT.cs`; migration bundle
  verify + checksum manifest regenerated for 201 only.
