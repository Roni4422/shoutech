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

## 2026-12-30 — why grids still were not smooth (Man's live verdict)

Inventory at development `20372bad8`: 181 DataGrid creation sites in
105 files (132 display/report/picker, 49 entry); RptBase's one grid
serves 97 report windows; 9 XAML grids; late/tab/programmatic grids
attach through BaseWin Loaded + logical-tree walk.

Root causes found by audit, fixed centrally (not per window):

1. **Selection contract by construction order.** `F2Ui.ConfigureGrid`
   applied the editable `CellOrRowHeader/Extended` contract before
   `IsReadOnly = true`, and attach only filled unset values — so ~98
   report grids selected cells, never the whole one-colour row, and
   entry grids flipped back from read-only stayed `FullRow/Single`.
   Fix: `NormalizeSelectionContract` derives selection from
   `IsReadOnly` (report = FullRow/Single, entry =
   CellOrRowHeader/Extended), re-runs when `IsReadOnly` flips, and
   only two declared exceptions preserve their own contract (pivot
   heat-map, commission multi-settle).
2. **Style not guaranteed.** `VisuDataGridStyle` carried no
   Row/Cell/Header/RowHeader setters and attach never assigned them;
   a grid not referencing all five keys fell back to WPF defaults
   (grid lines, focus rectangle, two-colour selection, bordered
   editors). Fix: the keyed style now carries the sub-styles,
   `EnsureCentralStyles` fills any unset local style, and scoped
   editor styles cover Text/Combo/Date/Password/CheckBox borderless.
   Range selection paints the same one orange/red; the writing cell
   paints the plain surface, never the selection colour.
3. **Queued activation raced typing.** Click/arrow/typing queued
   `BeginEdit` at Background/Loaded/ApplicationIdle; fast characters
   were overwritten by the queued `SelectAll`. Fix: synchronous
   `BeginEditSync`, typed-text buffer that appends and is consumed
   by `PreparingCellForEdit`, coalesced move activation (only the
   latest arrow/Enter target edits), per-Enter diagnostic logging
   removed.
4. **Hit testing.** Row-header clicks materialized blank lines,
   empty-area clicks always landed in the first column, read-only
   and button cells left stale selection/anchor, right-click in an
   already-selected row left Copy/Clear/Paste on a stale column, and
   clicking inside the editing cell restarted the edit. All fixed:
   row header selects, empty area lands in the clicked column
   (RTL-aware), selection/anchor follow every click, right-click
   makes the clicked cell current (range preserved), editing click
   places the caret natively.
5. **Keyboard semantics.** Escape cancelled the whole row (now the
   cell only, refocused), Ctrl+C/X/V/A inside a text editor hit the
   grid clipboard (now the editor's), Ctrl+D/Delete acted on an
   uncommitted model (commit first), F2 selected all (now caret at
   end; typing replaces), arrows died when focus was on the grid
   itself (now navigate; header focus still yields). Tab is owned
   by the keyboard/shortcuts session per Man 2026-12-30 (window
   field order, first cell, then exit below) — not changed here.
6. **Empty lines.** Materialization required a name+code pair, so
   definition/units/settings entry grids had dead empty areas; a
   generic blank with typed qty/price/notes was silently deleted on
   focus loss. Fix: any writable entry grid with an editable
   identity column or two editable data columns grows the next real
   numbered line (sourced qty/amount/check-only grids never do),
   and blank deletion compares editable cells against fresh-line
   defaults.
7. **Studied picks from `work/quality-gate-37-42`** (their row 20
   and dashed in-cell frame rejected — Man's rules are 22/bold 11,
   no in-cell frame): column layout persists only on a real user
   change (`UserLayoutChanged`; opening a window no longer saves the
   central shape as a user layout defeating name-first), and
   `LookupSuggest` is non-focusable with stale-focus results dropped.

Guards: `GrdNvT.ExcelLikeGridGuardTests` gained selection-contract,
synchronous-activation, central-style, layout/suggest facts plus a
program-wide scan (no local `SelectionUnit.Cell`, no local grid
lines). Still owed: Man's Windows run — click/type/arrow/Enter
speed, numbering, one-colour row, writing cell uncoloured, empty
area, in Arabic and English. Linux/CI cannot prove WPF behaviour.

### Search fields/cells behave one way everywhere (Man 2026-12-30)

«كل حقول البحث وخلايا جدول البحث يجب ان تتصرف بنفس الطريقة» —
the «كي نت» completion is not invoice/account-specific. Inventory:
central `ContextualSearchAutoWire` classifies fields and first
search cells by signal (item/account/party/warehouse/class/group/
unit/employee/…) in every BaseWin window including late/tab grids;
29 explicit `LookupSuggest` wirings in 11 files for window-owned
fields; `GridSrchCell` search-and-insert columns for fixed sets
(never combo); report grids stay fixed display with double-click
source. Classification: self-searching field/cell, legitimate
fixed choice outside grids, or free entry — search is never wired
into a field that does not ask for it, and excluded windows
(pickers, login, company) stay excluded.

One behaviour: partial/multi-part any-order completion with
Arabic-Indic digits folded, no side search button, no freeze, no
focus steal (suggestion list non-focusable, stale-focus results
dropped, 120 ms debounce, async version-guarded search); exact/
unique match fills in place bound to the real identity and fills
the linked row/fields, then Enter/arrows continue (Tab path owned
by the keyboard session); several matches show suggestions or the
contextual search window that knows the field/cell source; no
match never silently clears text or binds a wrong identity.
Transliteration aliases («كي نت»=KNET, فيزا=Visa, كاش=Cash,
ماستركارد=Mastercard) canonicalize in `SrchTok.MatchScore` for
every in-memory search and as an alternative token set in party
SQL search, so either stored form matches. Guard:
`LookupSearchTests.MatchScore_ArabicTransliterationCompletesLatinAccount`
plus the existing multi-part/Arabic-digit facts. Active cell: its
own border darkens slightly (`BorderStrongBrush`, 1px, padding
compensated) — no outer frame, no inner editor border, no fill;
guard `ActiveCellBorderSlightlyDarkerNoExtraFrameNoFill`.

## Issue 40 classification pass (2026-12-31)

Research/comparison first: Microsoft WPF ComboBox guidance
(IsEditable/TextSearch — editable combo selects by entering a
string; non-editable limits to the list), Excel (choice lives in
the cell itself, typed/searched in place, never a floating
control over the grid), Al-Ameen/Phenix functional reference
(name search first cell, schedule presentation). ShouTech rule
from Man: no table anywhere is a combo; search fields search in
place; fixed choices may be dropdowns.

Classification of the textual census (620 ComboBox hits / 98
files, 652 MessageBox.Show / 128 files):

- Grid combos: zero `DataGridComboBoxColumn` anywhere — already
  compliant, now guarded.
- Entity pickers (bound records: parent/warehouse/class/cost
  center/currency/...): were non-editable scroll-only dropdowns
  in several cards — violation of search-in-place. Central fix
  in `BaseWin.ApplyFieldStyle`: a combo with
  DisplayMemberPath/SelectedValuePath becomes editable with
  text search on the display path; fixed-choice string lists
  (status/type/format/language) stay dropdowns.
- Raw MessageBox: 652 calls bypassed central `DlgSvc`
  (Windows 11 shape, theme/Dark, RTL, safe destructive
  default). All converted: OK notices to Info/Warning/Error,
  computed icons to `DlgSvc.ShowImage`, YesNo to Confirm,
  delete confirms to ConfirmDestructive (safe default),
  OKCancel to ConfirmOkCancel, YesNoCancel to AskYesNoCancel.
  Only the pre-shell fatal reporter in root `App.xaml.cs`
  stays raw, by design. Guard:
  `WinLayT.NoRawMessageBoxOrGridCombo_EntityCombosSearchInPlace`.

Still owed: Man's Windows run — entity combo typing search in
item/account/class cards, dialog shape/theme/RTL in Arabic and
Dark, delete-confirm safe default; grids/search/Enter/arrows
verdict is his. Issue 40 not closed on source guards alone.

## Window settle performance (2026-12-31)

Man: program generally slow, windows need 1-2s to settle.
Cause family in the central open path: heavy passes were
deferred in four Background-priority slices, so the window
visibly morphed slice by slice (layout+render between turns),
and ApplyGridDominantLayout ran twice (pre-paint and slice 0).
Fix: slices run in one dispatcher turn after first paint (one
layout settle), duplicate grid-layout pass removed, per-slice
and settle-total timing logged (WindowOpenTiming, >=50ms).
Budget: settle-total should stay under ~300ms on Man's machine;
the log line per window is the evidence. Guard in WinLayT.
Windows proof owed: open item card/invoice/report/DatWin and
feel instant settle; send log.log WindowOpenTiming lines if
any window still lags.
