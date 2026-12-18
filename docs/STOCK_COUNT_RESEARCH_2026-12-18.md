# Material Inventory Count (جرد المواد) — Research & Comparison

Date: 2026-12-18. Owner directive: research the count window well
(web / GitHub / Microsoft Dynamics, plus ERPNext / Odoo / Al-Ameen /
Phenix standing method), comparison table before building, clicking a
material opens its movement window, right-mouse menu with the best
original set. Functional reference only — ShouTech keeps its own
identity, no copied text or screens.

## Sources

- Al-Ameen ERP 10 docs: «جرد المخزون ومقارنته مع الدفاتر» and
  «جرد المواد» (docs.alameensoft.com). Count comparison window:
  warehouse (blank = all, settlement needs one), material or group,
  current count vs count-until-date, unit usage (first/second/third/
  default), price display for variance value, manual count entry with
  book qty proposed as counted, row coloring (red shortage, blue
  surplus), F5 marks an equal row verified, save/open count file,
  import count from file/device, preview, shortage settlement /
  surplus settlement / combined settlement generating real stock
  in/out invoices with journal. The جرد المواد report conditions:
  material, group, warehouse, cost center (restricts to that
  center's invoices), category, from/to period, price type/policy,
  unit usage, currency, show options.
- Microsoft Dynamics 365 SCM: counting journals (on-hand snapshot,
  counted, variance = counted − on-hand, posting creates receipt/
  issue transactions + inventory profit/loss), line generation by
  item query / on-hand / counting groups (manual, period, zero
  on-hand, minimum), lock items during count, reason codes, tag
  counting for wall-to-wall, cycle-count plans/thresholds, blind
  counting, discrepancy thresholds routing to supervisor pending
  review, mobile counting.
- ERPNext: Stock Reconciliation — fetch items from warehouse as of
  posting date/time, item filter, ignore empty stock, current qty +
  valuation rate, quantity/amount difference, difference account,
  spreadsheet upload template, barcode-scanner counting, serial/
  batch rows. Community counting apps add blind counts, zones,
  recount by another person, optional freeze, approval before the
  reconciliation is created.
- Odoo: Inventory Adjustments / Physical Inventory — one line per
  product/location/lot-serial, on-hand, counted (blank default),
  difference, UoM, optional columns via settings (frequency, last
  count, scheduled date, user, accounting date, expiry), apply one/
  many/all with inventory reason + counting date, stock moves to the
  inventory-loss location, set-to-zero, relocate, barcode app.
- Phenix: no public count-window documentation found in this pass;
  standing benchmark remains options/tools richness (owner rule),
  applied here as column chooser, export, and context actions.

## Comparison

| Capability | Al-Ameen | Dynamics 365 | ERPNext | Odoo | ShouTech count window |
|---|---|---|---|---|---|
| Scope: warehouse | yes, blank=all | dimensions | default warehouse | location | warehouse picker (one) |
| Scope: material / class-group | material or group | item query/group | item filter | product | material search + class search (incl. sub-classes) |
| Scope: cost center | restricts to center invoices | dimension | — | — | cost-center field; recorded on posting/print (no material↔center link in schema yet — gap) |
| Dates | current / until date | journal date | posting date/time | accounting/scheduled date | from/to; book qty as of To |
| Counting unit | 1st/2nd/3rd/default | UoM dimension | stock UoM | UoM column | unit position picker, unlimited units, equivalent conversion |
| Book vs counted vs difference | yes, colored | yes | qty + amount difference | yes | yes, qty + value |
| Verified/recount mark | F5 verified | pending review | recount by another | — | context menu: mark verified / recount |
| Blind count | — | yes | community app | — | gap (future) |
| Freeze/lock during count | — | lock items | optional freeze (app) | — | gap (future; snapshot book qty already fixed at load) |
| Variance approval | permissions | thresholds + supervisor | approval (app) | apply step | reason required; approval workflow gap |
| Settlement posting | shortage/surplus invoices + journal | journal → profit/loss | difference account | loss-location moves | PostCount delta movements + valuation (existing engine) |
| Save/resume count | count file | journal persists | draft document | lines persist | gap (future) |
| Import count | file/device | data entities | spreadsheet | barcode app | gap (future) |
| Preview/print | preview report | journal print | print | — | Preview/Print bottom buttons |
| Columns chooser | show options | dimensions | — | settings columns | Columns chooser, many material columns |
| Click material → movement | — | on-hand inquiries | stock ledger | forecasted/moves | click code/name opens material movement |
| Right-mouse menu | — | — | — | — | original set below |

## Decisions for ShouTech (original set)

Implemented now: owner field layout (dates mirrored side, search
fields other side), counting-unit position with equivalent
conversion, big table + column chooser, click code/name opens
material movement for that material, right-mouse menu: material
movement, material card, enter count, mark verified, recount
(clear verified + focus count), counted = book, counted = zero,
show only differences, export Excel, export PDF, columns, preview,
print. Barcode label printing stays with the barcode agent's
windows (not duplicated here).

Named future gaps: blind count mode, freeze/lock during count,
variance approval thresholds, save/resume count session, import
count from file/scanner, cost-center row scoping (needs a
material/document link decision), lot/serial/batch count lines.

## Inventory settlement — تسوية جردية (owner definition, 2026-12-18)

Owner spec, implemented exactly: comparison columns جرد البرنامج
(program/book count), الجرد الفعلي (actual count), الفرق
(difference = program − actual, positive or negative).

- Positive difference (program qty GREATER than actual) generates a
  stock EXIT invoice (فاتورة إخراج مواد) for the difference,
  matching the program quantity down to the actual.
- Negative difference (program qty LESS than actual) generates a
  stock ENTRY invoice (فاتورة إدخال مواد) for the difference.
- Pressing Save issues BOTH invoices — each only when its
  differences exist (mixed → both, one-sided → one, zero → none) —
  atomically with the settlement record and audit events: one
  transaction, rollback of everything on any failure.
- Bottom of the settlement window: the main buttons
  (New/Edit/Delete/Preview/Save/Close), a Print button, Preview
  (Office-style print-preview preparation through XptServ), and two
  buttons to VIEW the entry and exit invoices.
- Stock entry/exit invoices are inventory-only, NO journal voucher
  (standing owner rule). This deliberately differs from Al-Ameen's
  shortage/surplus settlement (invoices + journal), Dynamics
  counting-journal profit/loss posting, ERPNext Stock
  Reconciliation difference account, and Odoo inventory-loss
  location moves: ShouTech keeps the GL untouched for stock
  documents and records the settlement itself as the audit trail.
- Reversal is compensating only: a new linked settlement with
  program/actual swapped (entry/exit swap), the original marked
  Reversed and kept; no silent edit or delete of a saved
  settlement. Permission `INV.STOCK.SETTLE` is enforced in the
  service layer (StlSvc), not only on the button.
- Integration: counted quantities feed settlement from the جرد
  المواد window (its action button now opens تسوية جردية); count
  entry is not duplicated in the settlement window. Right-mouse
  menu and click-material-opens-حركة-مادة mirror the count window.
- Columns (owner, same day): basic columns first — material name,
  unit, code (الرمز), barcode — then addable basic material columns
  through the Columns chooser, then program/actual/difference.
  PRICE is not a field of the count/settlement table: no price or
  cost column in either window or chooser (internal valuation cost
  still feeds stock value, never displayed as a column). The count
  window table was aligned to the same order and sign.
- Service/non-stock materials never appear in settlement stock
  lines (excluded by the count load, rejected again in StlSvc).
  Counting unit is any of the material's unlimited units; the
  invoice line carries that unit and StkPost converts by its
  equivalent (المعادل) into base-unit stock.

Implementation: `app/SvcApp/StlSvc.cs` (plan/save/reverse/list),
`InvRepo.PostStockDocInTx` (posted stock entry/exit inside the
caller's transaction, no GL), `app/Views/SetlWin.cs`, migration
`192_inventory_settlement` (settlements + lines + audit events,
SQLite + PostgreSQL), guard tests `tests/Kern.Tests/StlT.cs`
(positive→exit only, negative→entry only, mixed→both, zero→none,
atomic rollback, no GL voucher, reversal, service rejection,
unit equivalent, permission).

Named gaps: batch/serial capture on settlement surplus lines
(tracked materials fail posting through the valuation engine
rather than silently skipping — capture UI is future work);
cost-center row scoping (same schema gap as the count window);
blind count / freeze / approval thresholds remain future gaps
from the count research above.
