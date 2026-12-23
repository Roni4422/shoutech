# Contextual name-column search — comparison (2026-12-23)

Owner rule: first column of every entry table is the name column; its
cells are search cells; the chosen thing appears in the name cell and
its data fills the same row per the table columns.

| Program | Pattern found | Strength | Weakness |
|---|---|---|---|
| Al-Ameen 10 | Type part of name/code in the item cell, Enter; unique match fills unit/price/warehouse, many matches open search window | Fast keyboard flow, row fills in place | Enter-first, no live suggestions |
| Phenix / Sahli (local) | Name cell search with picker window, row fill | Familiar locally | Picker-heavy |
| Microsoft Dynamics | Type any part of number/search name/product/variant in item field, suggestions; configurable criteria (sales/purchase); other screens one-column filter | Multi-field suggest | Inconsistent across screens |
| Odoo | Many2one name search: reference then name as one block; word-order/Arabic-aware only via add-ons | Inline dropdown | Whole-block matching |
| ERPNext | Link field autocomplete by name/code | Inline, fast | Web latency |
| SAP | F4 help / matchcode, code-first | Powerful filters | Modal, slow for entry |

Chosen (original ShouTech): Al-Ameen keyboard flow + Dynamics
multi-field matching + Odoo word-order lesson:
1. Exact barcode/code wins immediately.
2. All typed words (any order) match name/short/search name.
3. Unique match fills the same row in place, cursor to quantity/next.
4. Many matches open the search window with the typed text; choosing
   fills the same row. Empty Enter opens search.
5. Unit/color/size/barcode cells open their list in place only —
   never another window (Print Barcode defect 2026-12-23).

Sources: Al-Ameen docs (create-an-invoice), Dynamics community/ideas,
Odoo name-search add-on docs — functional reference only, no copied
text/windows/code.
# Entry tables (Excel-like) — study 2026-12-23

Sources: Telerik RadGridView keyboard command provider + keyboard
support; Syncfusion SfDataGrid editing/selection docs.

Best pattern found, implemented centrally in `app/GrdTbB.cs` for
every table without exception:

- Single click / arrow arrival enters edit immediately (EditTrigger
  OnTap equivalent); no double-click activation.
- Editor text is SelectAll on entry, so typing replaces at once
  (EditorSelectionBehavior.SelectAll); caret visible in the cell.
- Enter = CommitEdit + move horizontally (Man override, not
  Excel's move-down) + BeginEdit on the next cell; at the last
  column it wraps to the reading-start column of the next row.
- Arrows move cell-by-cell in all directions and begin edit on
  arrival; read-only tables navigate/select without writing.
- Cell borders only, no outer frame, no inner editor borders.
- First column of entry tables is a name search cell (not combo):
  partial text brings the unique match or opens search, filling
  the row. MatCard units table is an ordinary entry table under
  the same rules; unit cell searches existing units or accepts a
  new unit typed as-is.
