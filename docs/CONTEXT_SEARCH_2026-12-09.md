# Contextual search — comparison and chosen pattern (2026-12-09)

Owner evidence: Al-Ameen video (functional evidence only; original
ShouTech design). Customer field: typing part of the name opens the
customer selection list when several match; choosing fills the
customer. Material grid cell: typing part of the name opens the
material list, more text narrows it, choosing fills material, unit
and price. Frame inspection: the customer list is its own window
(title/name/note columns, typed search text carried in, OK/New/
Cancel), and the material list is its own window (material code/
name columns, many rows, highlighted selection) — the search
window belongs to the requesting field/cell, it is not a generic
popup.

## Comparison (per part, before development)

| Source | Field/cell lookup behavior | Chosen for ShouTech |
|---|---|---|
| Al-Ameen 10 (video + inventory) | Type part of code/name/barcode; selection list opens in context; F9 client search on invoice; contains vs word-beginnings option | Exact rule: designated fields/cells only; unique placed in place; none/multiple opens that field's search window with typed text |
| Phenix 10 (inventory) | Invoice/voucher common-field custom search windows; material search can show all-warehouse balances | Search window knows entity/column and shows its real schedule, not a generic list |
| Sahli Soft (inventory) | Flexible searchable descriptors/directories; no evidenced field-lookup rule | Arabic-tolerant contains + multi-token matching over code/name/barcode |
| Microsoft Business Central | Tell Me (Alt+Q) finds pages/reports/data, results narrow as you type, keyboard Tab/arrows; list search filters visible columns | Narrow-as-you-type popup, keyboard-first, Tell Me stays for commands |
| Microsoft Dynamics Finance | Search bar auto-recommends the column from the entered value; grid column filters contains/begins-with | The requesting field/cell declares its column; search senses it instead of guessing |
| Excel/Office/Windows | Ctrl+F find next/previous with highlight; instant results | Ctrl+F schedule search unchanged; Enter commits lookup, F9 opens contextual search |

## Implemented rule

Only designated search fields/grid cells search (the LookupSuggest
sites plus invoice/order header lookups). Typing narrows suggestions.
Enter: exact/unique match is placed in place with all related data
(party identity, account display, material unit/price/tax, lookup
code/name); no match or several matches open the contextual search
window directly — party search by kind with the typed code/name,
chart of accounts for account code/name, material search for
code/name/barcode, or the field's own schedule picker (sales rep,
warehouse, cost center, currency, tax). F9 opens it directly.
Arrow-key choice in the suggestion list still selects on Enter.
Cancelling leaves the typed text unresolved; save-time validation
is unchanged.

Windows covered: InvoiceWin (party, party/goods accounts, sales
rep, warehouse, cost center, currency, tax, material name/code
cells), OrdWin (party code/name, material cell), JrnWin/CshWin/
ChqWin account cells and treasury/deposit-bank fields, CshWin party
code/name, PosWin customer, PosReturnWin material.

## Program-wide completion (2026-12-16)

The designated set is no longer only the hand-wired LookupSuggest
sites. `ContextualFieldClassifier` (app/Views/LookupSuggest.cs) is
the central designation table: a field/cell is designated when its
side-label localization key, XAML name, or schedule binding path
names a customer/supplier/party/material/account/warehouse/
sales-rep/cost-center/currency/employee reference (code, name, or
numeric id variant as the field stores it). `BaseWin` auto-wires
every such field on window load and every such schedule cell on
edit (`ContextualSearchAutoWire`), unless the window already wired
its own suggestion/pick there — registered fields are never
double-wired, and fields whose own pick fills sibling fields
(report material filter, barcode material pick, requisition
supplier pick) register that pick as their F9. Combo boxes select
the matching item from their own list; editable combos also get
suggestions. Free-text lookalikes (bank name/account number, party
kind, customer scope/group, supplier reference, own-card identity,
serial-search boxes, read-only fields) are not designated.

F9 routing: a designated field's contextual search wins in the
preview tunnel; otherwise the key is not swallowed — the focused
field's own F9 handler runs, and only an unhandled F9 opens the
Information window (bubble). In a centrally wired schedule cell,
Enter places a unique match or opens the search window for
none/multiple, then the grid commits and advances horizontally;
window-wired cells keep their commit-and-resolve Enter.

Coverage is therefore every BaseWin window with a designated
field/cell (35+ windows by label-key inventory, plus XAML-named
fields and editable schedule columns), on top of the hand-wired
windows above. Assets, projects and employees also gained the
central serial number bar (search-only serial, last+1 new preview,
first/prev-10/prev/next/next-10/last at the reading-direction
end) via `BaseWin.CreateCardNavigator`, like the other cards.
