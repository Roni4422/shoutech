# Materials Directory (دليل المواد) — right-mouse commands research

Owner directive (2026-12-18): the materials directory opens taller, its
bottom buttons are deleted leaving only Close, all work is by right-mouse
(بطاقة المادة / تعديل مادة / حذف مادة all open MatCard), materials are
ordered and renumbered according to their class, and other right-mouse
commands are to be researched (web/GitHub/Microsoft Dynamics/ERPNext/
Odoo/Al-Ameen/Phenix) and the best original set implemented.

## Comparison (functional scope only; ShouTech's form is its own)

| Command family | Dynamics 365 BC (item list/card) | ERPNext (Item) | Odoo (product) | Al-Ameen / Phenix (owner evidence in product rules) | ShouTech directory after |
|---|---|---|---|---|---|
| Open card / edit / delete | Item card is the editor | Item form | Product form; Actions: Duplicate, Archive, Delete | Material card is the deep editor; directory tree is navigation | بطاقة المادة / تعديل مادة / حذف مادة all open **MatCard** (view / edit mode / Delete focused); class equivalents open ClsWin. No edit/delete in the directory itself |
| New / duplicate | New item from list | Duplicate creates a copy | Duplicate | New material under selected class | New material (parent class preset, next class number previewed), Duplicate material (new unsaved MatCard copy, blank barcodes/GTIN, no stock) |
| Movement / ledger | Item ledger entries; availability by event/period/location | View: Stock Balance, Stock Ledger, Projected Qty | In & Out (product moves), on-hand/forecast smart buttons | Material movement window | Material Movement (preset material), Stock by Warehouse (preset material); both disabled for service/non-stock materials |
| Barcode / label | Item references/barcodes | Barcodes per UOM; label printing | Print Labels wizard | Print Barcode table window | Print Barcode / Label opens BarWin with the material queued (sale-usage unit priority) |
| Information | FactBox / availability overview | Connections tab | Smart buttons | Program-wide Information window (F9) | Information (F9) for the material |
| Copy / export | Export to Excel from lists | Export | Export / pricelist report | English-only export files | Copy Code / Name / Barcode; Export Directory CSV (English headers, empty columns omitted, no stock for service materials); Print directory |
| Tree housekeeping | — | Item group tree | Category filters | Expand/collapse, refresh, search material/class | Expand All / Collapse All / Refresh; Enter search selects + highlights |
| Renumber per class | Number series per item category (setup-driven) | Naming series | Internal reference manual | Class-scoped numbering already in MatCard | Renumber per Class opens MatCard edit + the OK/Cancel question; assigning a parent class to a randomly-numbered material asks the same question in MatCard |

Sources consulted 2026-12-18: Microsoft Learn, "Get an availability
overview" (Business Central item availability by location/event/period,
item ledger entries); ERPNext Item documentation (docs.frappe.io:
Maintain Stock off for services, View Stock Balance/Ledger/Projected,
Duplicate); Odoo product documentation summaries (Actions menu:
Duplicate/Archive/Delete/Print Labels; on-hand, forecasted, moves smart
buttons). Al-Ameen/Phenix scope is from the owner's standing product
rules and earlier photo studies in this repo — functional reference
only, no copied text, layout, or code.

## Built

- **Tall opening**: 620x860 via `WorkAreaCapExempt`; BaseWin now trims
  exempt windows to the work area itself and pulls them inside it, so a
  small screen still shows the whole window incl. Close. Minimum stays
  420x360 (inside the 684x384 screen-fit cap); free resize/maximize;
  geometry key bumped once so the old short saved size cannot mask the
  new default.
- **Close only**: bottom bar carries only Close. New central
  `BaseWin.CloseOnlyActionBar` exemption stops `EnsureMainButtons`
  re-adding the six main buttons or Design to this window.
- **Right-mouse set** (above), acting on the node under the mouse
  (right-click now selects it first — WPF TreeView does not).
  Picker mode keeps operations disabled (it is a search surface).
- **Ordering**: classes before materials, then code (natural order),
  then name, at every tree level — same order as the Class Card
  directory section.
- **Renumbering**: a material whose code does not follow its parent
  class scheme (class code + numeric sequence) triggers, when added to
  that class in MatCard (new or edit), the small OK/Cancel dialog
  «هل تريد إعادة ترقيم المادة وفق الصنف الأب» showing current → next
  number. OK renumbers to the next free number under the class
  (collision-checked against all materials); Cancel keeps the number.
  New material from the directory presets the parent **class** (not the
  items group — that conflation is fixed) with the next class number
  previewed, so no question is needed there. MatCard's new-code preview
  is class-based everywhere now, matching how Save allocates.
- **Service materials** are marked in the tree (glyph + "Service ·
  Active/Inactive"); stock commands are disabled for them and export
  carries no stock quantity for them.

## Gaps / not built

- Archive/activate toggle from the directory: deliberately not added —
  status is edited in MatCard like every other material operation.
- Multi-select bulk commands: the tree is single-select by design.
- Windows visual proof (tall opening, RTL menu, dialog) is owed on the
  owner's Windows run; build/tests here are not that proof.
