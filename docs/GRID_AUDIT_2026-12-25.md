# Whole-program grid audit — 2026-12-25

Man: "Review the tables in the whole program. Why do they begin
from the middle of the window, why are only the first two rows
numbered, why does the first cell of the first column not
search, and many whys — for two months I have been trying with
you to improve the program, then I am surprised that many
windows suffer the same problem."

He is right. The contract existed, but it was opt-in per
window, so every window that did not opt in shipped the defect.
Audit scope: 131 BaseWin windows, 115 files with grids, 162
grid fields, 69 XAML grids.

## Why each defect happened

1. **Table begins mid-window / half empty on maximize.**
   Columns carry fixed pixel widths and usually no star column;
   the grid itself often sat at column width (alignment not
   stretched, explicit Width/Height left over). The fill
   behaviour existed but only where a window called
   `GridEngine.ApplyStandard` or set the style. Some generated
   windows declare the name column 2px wide.
2. **Only the first two rows numbered, void below inactive.**
   The schedule fill painted a two-row tile; row numbers were
   stamped only on realized data rows (two lines = numbers 1, 2)
   and the banded area below was decoration: no numbers, click
   did nothing. Row numbers + fill were opt-in per grid
   (`ShowRowNumbers` / `EnableScheduleFill` default false).
3. **First cell of the first column does not search.** Three
   stacked causes:
   - The central classifier explicitly excluded `ItemName`.
   - Entry tables binding the name column to a generic path
     (`Description`, `Name`) matched no designated path, so no
     search was wired — unless that window hand-wired its own
     (invoice, orders, POS return, purchase requisition only).
   - Generated windows put `LineNo` / `ItemId` / code first and
     the name later, sometimes read-only, so the first cell was
     a line number or a code, never the name search.

## Central fix (one place, every window)

- `BaseWin.AttachTableGrid` (runs for every grid in every
  BaseWin window, visual + logical tree): stretch, clear fixed
  Width/Height, row numbers on, schedule fill on,
  `EnforceEntryTableShape`, `EnsureGridFillColumn`; re-applied
  after layout restore on Loaded and on resize.
- `EnforceEntryTableShape`: editable grids only — internal
  LineNo/LineId/ItemId/SourceLineNo columns hide (the service
  numbering column numbers the rows), the name-search column
  moves first and becomes writable when it sits beside a code
  column. Read-only reports untouched.
- `EnsureGridFillColumn`: name-search column takes remaining
  width first, else widest; no narrow-width bail-out.
- `GridEngine.ApplyStandard`: same stretch contract for grids
  configured outside BaseWin's pass.
- `GrdTbB` schedule fill: full-height bands, empty rows
  numbered continuing after the last real row, click on the
  empty area activates the next line in its first editable
  column.
- `LookupSuggest`: `ItemName` is a name-search cell again;
  `InferFirstCellSearch` — Description/Name beside ItemCode
  (or Barcode+Unit) = item name search, beside AccountCode =
  account, beside Party/Customer/SupplierCode = party.
  Windows with their own item wiring are excluded from
  inference so nothing double-wires. Definition cards
  (Name beside Code only) are never inferred: their name is
  their identity.

Guard: `StkIoT.EveryTableFillsNumbersAndActivatesCentrally` +
`StkIoT.FirstCellSearchesInEveryEntryTable`.

Still owed: Man's Windows run — maximize a transfer/opening/
stock window (table fills, numbers continue, empty area
clickable), and type part of a name in the first cell of
several entry tables (voucher, requisition, returns).

## Residuals closed centrally (stage 2, same day)

1. **Late-created grids.** One `DataGrid.Loaded` class handler in
   `BaseWin` routes every grid to its owning window's
   `AttachTableGrid` exactly once whenever it is created (tab
   content, late dialogs, rebuilt boards); re-Loaded and late
   columns (`Columns.CollectionChanged`) refresh entry shape,
   tint, ancestors and fill column coalesced at Background.
2. **Real empty active rows.** The painted schedule fill stays
   visual (one row of drawing per visible band, virtualization
   untouched), but clicking the empty area — or Enter/Down past
   the last cell — materializes ONE real blank entry line,
   numbered sequentially by the service column, and activates
   its first editable/search cell. It never edits the last
   filled row. Entry schedules qualify by column semantics
   (name-search beside its code sibling, editable, writable
   collection); reports/sourced grids never grow a line, and a
   still-blank generic line is removed when focus leaves the
   grid so it can never count or post. Painted bands follow the
   measured row height (24 Arabic / 22 other at 11pt, dynamic).
3. **First-cell search on returns.** Sales/purchase/POS returns
   and POS exchange bind `Code + Description + Unit`; that
   Description is now inferred as the item name search
   (`Name + Code + Unit` is not — POS/QC/barcode definition
   identity), the row fill writes plain `Code`, and POS return
   is no longer excluded as own-wired (it wires only its header
   field). Purchase-side fill now keys on real class names
   (`PurchaseReturnWin` etc., not file names). A sourced line
   (read-only code column, identity from the source document)
   is searched and activated, never re-identified; a blank or
   walk-in line takes the normal search-and-insert fill.
4. **Unselected tabs measured.** Compact fields, label styles,
   proportions and `UiScaleSvc` walk logical + visual trees
   (deduplicated, item containers pruned), so header fields on
   unselected tabs get the same proportional measurement and
   24/22 dynamic height before first selection; a tab whose
   content is created late gets the same pass on selection.

Guards: `StkIoT.LateCreatedGridsGetFullCentralContract`,
`EmptyAreaMaterializesRealBlankRow`,
`ReturnsFirstCellSearchesByColumnSemantics`,
`UnselectedTabsAreMeasuredCentrally`.

Still owed: Man's Windows run (Linux cannot open WPF) —
late tab grids, empty-area click in returns/orders, first-cell
name search in sales/purchase/POS returns (walk-in insert and
sourced-line activation), unselected-tab field proportions in
Arabic and English.
