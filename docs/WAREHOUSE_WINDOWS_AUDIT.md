# Warehouse / inventory ribbon windows audit (2026-12-16)

Owner report: warehouse menu windows almost all did not work, no
close/basic buttons, chaos; material search Enter must search/open;
selection must change the table row color.

Base: `reduce-latest-2026-12-04` at c8fc2213. Branch:
`fix/warehouse-windows` (local only, not pushed).

## Central causes found and fixed

1. **No close-button guarantee.** `BaseWin.ApplyButtonMinimum` only
   capped bars that already existed; windows shipped without a
   Close/Cancel button stayed without one (every `RptBase` report,
   material directory, barcode create/design). Fix:
   `BaseWin.EnsureBottomCloseBar` adds a bottom Close bar (Esc =
   IsCancel) to any window with no visible Close/Cancel/OK action,
   and wires Esc to an existing one. Overflow ranking now puts
   Close/Cancel directly after Save/Post so the More menu can never
   bury Close.
2. **Report windows had no Close and Enter did nothing.**
   `RptBase` bottom bar was Refresh/Columns/Export/Print only.
   Now Refresh/Columns/Export/Print/Close at the bottom, Refresh is
   the default button (Enter in any filter searches), and Enter in
   the material filter opens the material search on the typed text,
   places the pick, and re-runs the report.
3. **Selection did not change the row color.** `GridEngine` forced
   `CellOrRowHeader` selection on every grid (overriding RptBase's
   FullRow), and the central cell style painted a selected cell
   Transparent while DataGrid RowBackground local values override
   the row-style trigger — so no row highlight was visible and the
   selection appeared to jump cell to cell. Fix: read-only grids
   select the whole row (GridEngine + RptBase), and the selected
   cell paints `TableSelectedBrush`.
4. **Material search Enter dead ends.** `LookupSuggest` Enter only
   worked when a contextual search window was supplied and the
   debounce popup had opened; now Enter always searches (unique
   match placed in place, several open the suggestion list).
   Per-window Enter search added: material directory (select +
   highlight first match, focus tree, Enter opens), barcode
   generate, material groups, barcode create (code/name opens
   material search), stock count/adjustment material filter,
   material-history transfer source/target. Posting buttons in
   stock count and material transfer were `IsDefault`, so Enter in
   a search field posted/moved instead of searching — removed.
5. **Serial windows opened an empty picker.** Serial numbers
   report and Edit serial number both opened an unconfigured
   `SerWin` (no items, OK dead, Cancel set DialogResult on a
   non-modal window and threw). Report now opens the real
   `SerialMoveWin`; edit opens a standalone serial editor loading
   `stock_serials` (`MatRepo.LoadSerials`), Enter/Edit renames the
   selected serial with duplicate check and persists it
   (`MatRepo.RenameSerial`). DialogResult is only set when modal.

## Per-window table (36 Inventory ribbon buttons)

Legend: Close = visible bottom Close/Cancel; Enter = material/
filter search Enter searches/opens; Row = selected row color.

| # | Ribbon button | Window | Before | After |
|---|---|---|---|---|
| 1 | Material card | MatCard | Close/save bottom OK; serial Enter OK | unchanged, Esc wired |
| 2 | Category card | CatWin | Close/save bottom OK | unchanged, Esc wired |
| 3 | Warehouse card | WhsWin | Close/save/delete/bins bottom OK | unchanged, Esc wired |
| 4 | Material Groups | MatGroupWin | Close/save bottom; search Enter dead | Enter selects first match |
| 5 | Generate barcode | BcdGenWin | Close bottom; search Enter dead | Enter selects first match |
| 6 | Design and print barcode | BcdDesWin | **No Close** (8 buttons, overflow) | central bottom Close, ranked visible |
| 7 | Create barcode | BarWin | **No Close**; button keys were localized text (relocalize broken); code Enter dead | central Close; keys fixed; Enter opens material search |
| 8 | Price list | PriceListWin (RptBase) | **No Close**; filter Enter dead; no row color | Close + Enter search + full-row color |
| 9 | End of period stock | EndOfPeriodWin (RptBase) | same | same |
| 10 | Shortage list | ShortListWin (RptBase) | same | same |
| 11 | Transfer material movement | MatMergeWin | OK/Cancel; Enter in material field triggered OK/move | Enter searches/opens material; OK not default |
| 12 | Inventory adjustment | WhsWin.OpenStockCount | Post/Close; Enter in material filter **posted the count** | Enter searches/selects row; Post not default |
| 13 | Material Tree | MatDirWin | **No bottom buttons at all**; search Enter dead | bottom Open/Edit/Refresh/Close; Enter searches, selects, focuses tree |
| 14 | Search materials | MatListWin (RptBase) | No Close; Enter dead; no row color | Close + Enter + row color |
| 15 | Warehouse inventory | StkBalWin (RptBase) | same | same |
| 16 | Material movement | MatMoveWin (RptBase) | same | same |
| 17 | Material movement chart | MatMoveChartWin (RptBase) | same | same |
| 18 | Expired materials | ExpiredWin (RptBase) | same | same |
| 19 | Invoice aging | InvoiceAgeWin (RptBase) | same | same |
| 20 | Material profits | ItemProfitWin (RptBase) | same | same |
| 21 | Material price history | PriceHistoryWin (RptBase) | same | same |
| 22 | Service materials reports | ServiceMatWin (RptBase) | same | same |
| 23 | Material statistics | MatStatsWin (RptBase) | same | same |
| 24 | Stagnant materials | StagnantWin (RptBase) | same | same |
| 25 | Most active materials | MostActiveWin (RptBase) | same | same |
| 26 | Material comparison | MatCompareWin (RptBase) | same | same |
| 27 | Material list | MatListWin (RptBase) | same | same |
| 28 | Material and group movement | GroupMoveWin (RptBase) | same | same |
| 29 | Negative output | NegativeStockWin (RptBase) | same | same |
| 30 | Customers/material intersection | InvCustomersWin (RptBase) | same | same |
| 31 | Serial numbers report | was empty SerWin | **Empty window, OK/Cancel dead/crash** | SerialMoveWin report with Close/Enter/row color |
| 32 | Edit serial number | was empty SerWin | **Empty, nothing editable** | serial editor: load, search Enter, edit persists, Close |
| 33 | Branch materials | BranchMatWin (RptBase) | No Close; Enter dead; no row color | Close + Enter + row color |
| 34 | Sales report | SalListWin (RptBase) | same | same |
| 35 | Edit material specs | DefManagerWin | Close/save/delete bottom OK | unchanged, Esc wired |
| 36 | Material discounts | DefManagerWin | Close/save/delete bottom OK | unchanged, Esc wired |

Fields persist / posting: card windows (1-4, 35-36) already save
through their repos; stock count/adjustment posts through
`StkPost.PostCount`, material transfer through
`StkPost.MoveMaterialHistory`, barcode create/generate/design save
through MatRepo/design store — none of those paths changed except
Enter no longer triggering them accidentally. Serial rename is the
one new persisted write, transactional with duplicate check.
RTL: all new bars use `FlowAlign.End` / `AlignEnd` and central
styles, so they mirror with the window FlowDirection; new strings
(`Buttons.Open`, `Inventory.SerialEditDuplicate`) added to
en/ar/fr/tr.

## Verification

- Build: see commit message (0 errors / 0 warnings required).
- Tests: `tests/Kern.Tests/WhWinT.cs` guards the central wiring,
  Enter-search paths, row-selection painting, serial routing, and
  that every Inventory ribbon key is routed.
- Still owed: Man's Windows visual run (Arabic RTL + English,
  click-through of the 36 buttons, Enter search, row color).
  WPF cannot run on this Linux host; build/test success here is
  not Windows proof.

## Owner handwritten 14 warehouse defects (2026-12-16)

| # | Defect | Before | After |
|---|---|---|---|
| 1 | CatWin arrows opposite + schedules start middle | Local nav style forced Right/Left against central FlowAlign/RTL mirroring; 12,10 margin and star split pushed schedule down; cell selection | Local alignment removed (central mirroring owns arrows); margin 0, details Auto, materials schedule fills remaining height; FullRow selection |
| 2 | MatGroup tables middle | Root margin 4, group padding, unequal sections, centered buttons | Margin/padding 0, equal vertical sections tight to edge, bottom buttons AlignEnd, Enter selects first material |
| 3 | Barcode generation save fails but says saved | Whole material-card save could fail on unrelated card validation; if any row saved, every changed row was marked Saved | Narrow `MatRepo.SaveBarcode` updates only barcode (and optional retail price), read-back verifies; each row marked Saved/Save failed from its own verified outcome; summary counts verified outcomes |
| 4 | Barcode design fields incomplete | Only name/price/barcode code | Designer elements + persisted design + label rendering for company name, phone, address, barcode, retail/wholesale prices, item code, unit, category, brand, expiry date, production date, print date; company values from company record, item values from material, print date generated (Western digits) |
| 5 | Create-barcode print schedule essential | Single material/copies print only | BarWin schedule grid (code/name/barcode/price/copies), Add to print schedule, editable copies, delete rows, Print prints whole schedule when non-empty via `BarcodeLabelPrinter.PrintSchedule` |
| 6 | Price list no close, search Enter | RptBase had no Close; Enter dead | Bottom Close (Esc), Enter refresh/search, material Enter opens search and jumps |
| 7 | Year-end inventory missing items, no close | Query started from movements, so stocked items with no movements vanished; no Close | Query starts from stocked non-service materials LEFT JOIN movement aggregates; no-movement items show card qty/cost; Close added |
| 8 | Settlement SYS-0002 | `Guid.Parse(companies.company_id)` could throw FormatException for non-Guid legacy company ids, surfacing as dispatcher SYS-0002 | `Guid.TryParse` guard; non-Guid skips period lookup instead of crashing (Windows reproduction still owed) |
| 9 | COA small | BaseWin capped first open to 50% work area despite 1280x780 design | `WorkAreaCapExempt` central opt-out; CoaWin exempt except picker/directory modes |
| 10 | Material list Enter no jump | Enter dead; cell selection | Material Enter searches/opens, places pick, refreshes; full-row color jump |
| 11 | Warehouse count no name/data | Name column hardcoded empty for name_en, name/unit/qty had no fallbacks | Real name fallback name/name_ar/name_en/short_name/code, name_en, unit fallback default_unit/unit1, qty fallback balance/qty_on_hand; all stocked non-service materials listed |
| 12 | Material movement no close | RptBase no Close | Bottom Close + Enter + full-row |
| 13 | Material planning empty | Shortage query required min_qty > 0; unset minimums made planning empty | Effective threshold min_qty/safety_stock/reorder_qty; every stocked material is a planning row even with no threshold (interpretation: shortage/reorder planning) |
| 14 | Expired materials no close | RptBase no Close | Bottom Close + Enter + full-row |

New strings (`BarcodeTool.AddToSchedule`, `BarcodeGen.SaveFailed`,
`BarcodeDesign.Show*` element labels) added to en/ar/fr/tr with
the earlier keys; designer checkboxes relocalize on language
change.

Follow-up verification pass (same day): generation printing now
fills phone/address from the company record and expiry (card
shelf life) / production (print day) dates, not only the designer
preview; `BarcodeGen.SaveFailed` added to en/ar/fr/tr (it was
missing, falling back to English); central Esc wiring never
targets an OK button (Esc must close, never save/confirm).
