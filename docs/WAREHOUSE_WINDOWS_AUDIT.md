# Warehouse / inventory ribbon windows audit (2026-12-16)

Owner report: warehouse menu windows almost all did not work, no
close/basic buttons, chaos; item search Enter must search/open;
selection must change the table row color.

Base: `reduce-latest-2026-12-04` at c8fc2213. Branch:
`fix/warehouse-windows` (local only, not pushed).

## Central causes found and fixed

1. **No close-button guarantee.** `BaseWin.ApplyButtonMinimum` only
   capped bars that already existed; windows shipped without a
   Close/Cancel button stayed without one (every `RptBase` report,
   item directory, barcode create/design). Fix:
   `BaseWin.EnsureBottomCloseBar` adds a bottom Close bar (Esc =
   IsCancel) to any window with no visible Close/Cancel/OK action,
   and wires Esc to an existing one. Overflow ranking now puts
   Close/Cancel directly after Save/Post so the More menu can never
   bury Close.
2. **Report windows had no Close and Enter did nothing.**
   `RptBase` bottom bar was Refresh/Columns/Export/Print only.
   Now Refresh/Columns/Export/Print/Close at the bottom, Refresh is
   the default button (Enter in any filter searches), and Enter in
   the item filter opens the item search on the typed text,
   places the pick, and re-runs the report.
3. **Selection did not change the row color.** `GridEngine` forced
   `CellOrRowHeader` selection on every grid (overriding RptBase's
   FullRow), and the central cell style painted a selected cell
   Transparent while DataGrid RowBackground local values override
   the row-style trigger — so no row highlight was visible and the
   selection appeared to jump cell to cell. Fix: read-only grids
   select the whole row (GridEngine + RptBase), and the selected
   cell paints `TableSelectedBrush`.
4. **Item search Enter dead ends.** `LookupSuggest` Enter only
   worked when a contextual search window was supplied and the
   debounce popup had opened; now Enter always searches (unique
   match placed in place, several open the suggestion list).
   Per-window Enter search added: item directory (select +
   highlight first match, focus tree, Enter opens), barcode
   generate, items groups, barcode create (code/name opens
   item search), stock count/adjustment item filter,
   item-history transfer source/target. Posting buttons in
   stock count and item transfer were `IsDefault`, so Enter in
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

Legend: Close = visible bottom Close/Cancel; Enter = item/
filter search Enter searches/opens; Row = selected row color.

| # | Ribbon button | Window | Before | After |
|---|---|---|---|---|
| 1 | Item card | MatCard | Close/save bottom OK; serial Enter OK | unchanged, Esc wired |
| 2 | Class card | ClsWin | Close/save bottom OK | unchanged, Esc wired |
| 3 | Warehouse card | WhsWin | Close/save/delete/bins bottom OK | unchanged, Esc wired |
| 4 | Items groups | MatGroupWin | Close/save bottom; search Enter dead | Enter selects first match |
| 5 | Generate barcode | BcdGenWin | Close bottom; search Enter dead | Enter selects first match |
| 6 | Design and print barcode | BcdDesWin | **No Close** (8 buttons, overflow) | central bottom Close, ranked visible |
| 7 | Create barcode | BarWin | **No Close**; button keys were localized text (relocalize broken); code Enter dead | central Close; keys fixed; Enter opens item search |
| 8 | Price list | PriceListWin (RptBase) | **No Close**; filter Enter dead; no row color | Close + Enter search + full-row color |
| 9 | End of period stock | EndOfPeriodWin (RptBase) | same | same |
| 10 | Shortage list | ShortListWin (RptBase) | same | same |
| 11 | Transfer item movement | MatMergeWin | OK/Cancel; Enter in item field triggered OK/move | Enter searches/opens item; OK not default |
| 12 | Inventory adjustment | WhsWin.OpenStockCount | Post/Close; Enter in item filter **posted the count** | Enter searches/selects row; Post not default |
| 13 | Item Tree | MatDirWin | **No bottom buttons at all**; search Enter dead | bottom Open/Edit/Refresh/Close; Enter searches, selects, focuses tree |
| 14 | Search items | MatListWin (RptBase) | No Close; Enter dead; no row color | Close + Enter + row color |
| 15 | Warehouse inventory | StkBalWin (RptBase) | same | same |
| 16 | Item movement | MatMoveWin (RptBase) | same | same |
| 17 | Item movement chart | MatMoveChartWin (RptBase) | same | same |
| 18 | Expired items | ExpiredWin (RptBase) | same | same |
| 19 | Invoice aging | InvoiceAgeWin (RptBase) | same | same |
| 20 | Item profits | ItemProfitWin (RptBase) | same | same |
| 21 | Item price history | PriceHistoryWin (RptBase) | same | same |
| 22 | Service items reports | ServiceMatWin (RptBase) | same | same |
| 23 | Item statistics | MatStatsWin (RptBase) | same | same |
| 24 | Stagnant items | StagnantWin (RptBase) | same | same |
| 25 | Most active items | MostActiveWin (RptBase) | same | same |
| 26 | Item comparison | MatCompareWin (RptBase) | same | same |
| 27 | Item list | MatListWin (RptBase) | same | same |
| 28 | Item and group movement | GroupMoveWin (RptBase) | same | same |
| 29 | Negative output | NegativeStockWin (RptBase) | same | same |
| 30 | Customers/item intersection | InvCustomersWin (RptBase) | same | same |
| 31 | Serial numbers report | was empty SerWin | **Empty window, OK/Cancel dead/crash** | SerialMoveWin report with Close/Enter/row color |
| 32 | Edit serial number | was empty SerWin | **Empty, nothing editable** | serial editor: load, search Enter, edit persists, Close |
| 33 | Branch items | BranchMatWin (RptBase) | No Close; Enter dead; no row color | Close + Enter + row color |
| 34 | Sales report | SalListWin (RptBase) | same | same |
| 35 | Edit item specs | DefManagerWin | Close/save/delete bottom OK | unchanged, Esc wired |
| 36 | Item discounts | DefManagerWin | Close/save/delete bottom OK | unchanged, Esc wired |

Fields persist / posting: card windows (1-4, 35-36) already save
through their repos; stock count/adjustment posts through
`StkPost.PostCount`, item transfer through
`StkPost.MoveItemHistory`, barcode create/generate/design save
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
| 1 | ClsWin arrows opposite + schedules start middle | Local nav style forced Right/Left against central FlowAlign/RTL mirroring; 12,10 margin and star split pushed schedule down; cell selection | Local alignment removed (central mirroring owns arrows); margin 0, details Auto, items schedule fills remaining height; FullRow selection |
| 2 | MatGroup tables middle | Root margin 4, group padding, unequal sections, centered buttons | Margin/padding 0, equal vertical sections tight to edge, bottom buttons AlignEnd, Enter selects first item |
| 3 | Barcode generation save fails but says saved | Whole item-card save could fail on unrelated card validation; if any row saved, every changed row was marked Saved | Narrow `MatRepo.SaveBarcode` updates only barcode (and optional retail price), read-back verifies; each row marked Saved/Save failed from its own verified outcome; summary counts verified outcomes |
| 4 | Barcode design fields incomplete | Only name/price/barcode code | Designer elements + persisted design + label rendering for company name, phone, address, barcode, retail/wholesale prices, item code, unit, class, brand, expiry date, production date, print date; company values from company record, item values from item, print date generated (Western digits) |
| 5 | Create-barcode print schedule essential | Single item/copies print only | BarWin schedule grid (code/name/barcode/price/copies), Add to print schedule, editable copies, delete rows, Print prints whole schedule when non-empty via `BarcodeLabelPrinter.PrintSchedule` |
| 6 | Price list no close, search Enter | RptBase had no Close; Enter dead | Bottom Close (Esc), Enter refresh/search, item Enter opens search and jumps |
| 7 | Year-end inventory missing items, no close | Query started from movements, so stocked items with no movements vanished; no Close | Query starts from stocked non-service items LEFT JOIN movement aggregates; no-movement items show card qty/cost; Close added |
| 8 | Settlement SYS-0002 | `Guid.Parse(companies.company_id)` could throw FormatException for non-Guid legacy company ids, surfacing as dispatcher SYS-0002 | `Guid.TryParse` guard; non-Guid skips period lookup instead of crashing (Windows reproduction still owed) |
| 9 | COA small | BaseWin capped first open to 50% work area despite 1280x780 design | `WorkAreaCapExempt` central opt-out; CoaWin exempt except picker/directory modes |
| 10 | Item list Enter no jump | Enter dead; cell selection | Item Enter searches/opens, places pick, refreshes; full-row color jump |
| 11 | Warehouse count no name/data | Name column hardcoded empty for name_en, name/unit/qty had no fallbacks | Real name fallback name/name_ar/name_en/short_name/code, name_en, unit fallback default_unit/unit1, qty fallback balance/qty_on_hand; all stocked non-service items listed |
| 12 | Item movement no close | RptBase no Close | Bottom Close + Enter + full-row |
| 13 | Item planning empty | Shortage query required min_qty > 0; unset minimums made planning empty | Effective threshold min_qty/safety_stock/reorder_qty; every stocked item is a planning row even with no threshold (interpretation: shortage/reorder planning) |
| 14 | Expired items no close | RptBase no Close | Bottom Close + Enter + full-row |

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

---

# Warehouse windows purpose audit (2026-12-25)

Man's live verdict: all Warehouse-menu windows have many problems and
do not express what they are for; Item Comparison's first window had
no choice of two or more items, only unrelated fields. This audit
checked every Inventory ribbon window against its name/purpose and
against Al-Ameen V10, Phenix-style options-first reports, Odoo
inventory analytics and ERPNext stock reports. Benchmarks are
functional reference only; ShouTech keeps its own identity.

## Benchmark comparison (purpose / fields / columns / actions)

| Reference | Pattern taken | ShouTech application |
|---|---|---|
| Al-Ameen V10 materials reports | Options/conditions window first (item, group, warehouse, period); movement reports show sale/purchase/return quantities and values, opening/closing stock, stagnant and most-active lists | Options first for every report; comparison chooses items + period + warehouse + stagnation days before running |
| Phenix | Many small options, tabs, checkboxes, columns chooser | Filter tabs (items / period), column chooser for secondary metrics |
| Odoo inventory analytics | Turnover, days of cover, dead/slow stock with tied-up value and days since last out, ABC/FSN thinking | Comparison and stagnant windows show turnover, days cover, days since last sale/out, stock value, stagnation status |
| ERPNext | Stock balance (qty+value per warehouse), stock ledger (every movement, running balance), ageing, projected qty, item-wise sales history | Warehouse inventory / item movement already follow this; comparison reuses the same movement + document aggregates so figures tie to those windows |

## Per-window audit

| Window | Purpose | Gap found | Fix in this batch |
|---|---|---|---|
| Item card / Class card / Warehouse card / Items groups | Master cards | Covered by same-day live fixes (picture, groups open error) | No change here |
| Generate / Design / Print barcode | Barcode lifecycle | Covered by same-day live fixes (search-insert fields, design list) | No change here |
| Shortage list | What must be ordered | Already item/class/period/warehouse | No change |
| Transfer item movement | Move an item's history | Enter-search fixed earlier | No change |
| Inventory adjustment (stock count) | Count and post differences | INV-CNT-002 fixed same day | No change |
| Item tree / Item search | Find an item | Self-searching fields already | No change |
| Warehouse inventory | Stock now, qty+value, ranking | Rich filters already (raw-key labels are the parallel report-options fix) | No change here |
| Item movement | Every movement of an item, running balance | Filter tabs already | No change |
| Item movement chart | Graph, not a table | Parallel same-day rebuild | No change here |
| Expired items | Batches expired / near expiry | **No options at all** | Item, warehouse, batch, max days remaining |
| Invoice aging | Open invoice age buckets per customer | **No options; age always today** | As-of date, customer, minimum age |
| Item profits | Profit per item | Date + sales filters already | No change |
| Item price history | Prices paid/charged over time | No party/kind narrowing | Party and document-kind search fields |
| Service items | Service sale/purchase (never stock) | **Showed stock movement qty in/out, no period** | Period + item; sold/purchased qty+value, invoice counts, last dates; stock columns removed |
| Item statistics | Sale/purchase/cost/margin per item | Date only | Item search + class filter, class column |
| Stagnant items | Stock that does not move | Days only; no idle age | Stagnation days, warehouse, class, minimum value; days-idle column |
| Most active items | Fastest movers | Date + limit only, ranked by qty only | Warehouse, class, rank by qty/value/move count |
| **Item comparison** | **Compare chosen items** | **Compared two periods for all items; no item choice** | **First window chooses 2–6 items (self-searching fields, first = base), period, warehouse, stagnation days; columns: stock/value, sold/revenue/avg price/share/vs-base, sales returns, purchased/amount/avg price, purchase returns, profit/margin, movements in/out/stock-in/stock-out/transfer/adjustment, turnover, days cover, last sale/purchase/movement, days since, stagnation status; double-click opens item movement** |
| Item & group movement | Movement totals per items group | No group choice | Items-group filter |
| Negative output | Negative balances | **No options at all** | Item + warehouse search |
| Customers/item intersection | Who bought what | Date only | Customer + item filters |
| Serial numbers report | Serial trace | Date only | Item, serial, warehouse, status search |
| Edit serial number | Rename a serial | Fixed earlier | No change |
| Branch items | Stock per branch | **No options at all** | Branch + item search |
| Sales report (inventory) | Sales lines | Sales filters already | No change |
| Edit item specs / Item discounts | Definitions | Card-style windows already | No change |
| Batch balances (routed, not on ribbon) | Stock by batch | **No options at all** | Item, warehouse, batch, status search |

## Rules honoured

- Report = options window first, OK runs it (Al-Ameen pattern).
- Tables are fixed display; double-click opens the operation behind
  the row (comparison row → item movement).
- No combo cells in tables; item fields search themselves
  (multi-part, any order, Arabic-Indic digits folded by the central
  search); typed-but-unpicked comparison items resolve by search.
- Service item is sellable/purchasable, never stock — in comparison
  it carries no stock figures, and its own report shows no stock
  columns.
- Quantities are base-unit quantities from documents/movements, the
  same aggregates item statistics/profits use, so windows tie out.
- New strings in en/ar/fr/tr; Western digits only.

## Still owed

Man's Windows run: open Item Comparison, pick two or more items in
the first window, run, and check sale/purchase/movement/stagnation
figures against item movement and item statistics for the same
period; spot-check the newly-optioned windows above. WPF cannot run
on the Linux build host; build/CI is not Windows proof.
