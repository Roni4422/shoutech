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

## Issue 40 re-audit (same day, verification pass)

The stage-2 commit above was verified, not assumed: census of
142 BaseWin windows, 158 grids with parsed columns (975 column
adds), every central mechanism read end to end. The four
residuals hold in design, but the family still had holes a
Windows run would have found again:

1. **Header right-click had no Sort ascending/descending**
   (add/remove/reorder only; sorting was header-click toggle
   only). Now both directions on the clicked column through
   the same central sort mechanism, offered only when the
   column can really sort; strings in all four catalogs.
2. **Tab / combo Enter / search-cell Enter past the last
   editable cell dead-ended** on the filled last row; only
   Navigate's Enter/Down materialized the next line. All
   advance paths now open the real blank line.
3. **A late grid's persisted identity depended on Loaded
   order** (ordinal = count at attach time), so saved layout/
   search preferences could land on the wrong table between
   sessions. Ordinal is now the grid's position in one
   deterministic logical-first order, selected tab or not.
4. **Name-first shape overrode the user's saved column
   order** on every reopen/tab switch and re-saved over it,
   breaking the header-drag reorder contract. Name-first is
   now the default; a saved user order survives.
5. **Entry schedules beyond item/account/party semantics**
   (landed-cost Code+Description charges, payroll
   ComponentName+ComponentCode stem pairs) got no blank-row
   materialization. Stem pairs and Code+Description qualify;
   blank identity detection follows the same stems so a typed
   line is never removed on focus loss.
6. **Painted empty-row numbers misaligned after scrolling**:
   item-unit scroll offset (rows) was divided by row height
   as if pixels. Fill now respects the scroll unit.
7. **Template/combo name or code columns were invisible** to
   entry-shape and first-cell inference (bound columns only);
   both now use the central column-path resolver.

Benchmark note (functional reference, own identity): Excel
sets the cell contract (borders only, immediate write,
horizontal Enter wrap, arrows, sort/filter header menu);
Al-Ameen/Phenix set the schedule presentation (numbered
banded empty rows, name search first cell, document tints);
ERPNext/Odoo/Dynamics confirm header column chooser + sort
and row-number service column as table chrome. ShouTech keeps
its slate/orange-red identity and Arabic-first metrics
(24 Arabic / 22 other, dynamic).

Honest gaps still owed: Man's Windows run is the only visual
proof (Linux cannot open WPF) — header sort menu, Tab past
the last cell in returns/orders, saved column order surviving
reopen, unselected-tab proportions in Arabic/English, POS
main grid (lines by scan/entry, no blank materialization by
design), allocation/statement grids that must not grow lines.
Guards are source-level; no headless test can prove WPF
focus/edit behaviour.

## Windows CI screen-fit failure (run 51842305687)

The only failing step was `Verify window screen-fit
constraints`: MsgWin minimum 680x420 over the 684x384 cap;
every other window passed, Database Parity and Index green.
Root cause: the minimum-vs-cap contract was declaration-only —
`BaseWin.ClampToWorkArea` floored at the declared minimum, so
one window declaring MinHeight 420 defeated the 50% cap, and
the harness sequence scan only saw one declaration shape.

Fix, centrally: MsgWin declares 680x360 (its settings/queue
content scrolls, nothing unreachable); `BaseWin` clamps any
non-exempt window's declared minimum to 684x384 at load
(`ScreenFitMinWidthCap`/`ScreenFitMinHeightCap`), so a future
window cannot reintroduce it; `tools/verify_screenfit.py`
additionally scans bare MinWidth/MinHeight assignments in any
order or alone. The check was not weakened — the cap is
unchanged and the scan is wider. Guard:
`StkIoT.WindowMinimumCannotDefeatScreenFitCap`.
