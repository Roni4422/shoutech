# Quick Access Bar (MWin)

A text strip in the main window for the most-used destinations. Its visibility follows the per-user `ShowToolBar` preference (Options → Display); when enabled it sits below the ribbon, and when disabled it is collapsed without removing its commands.
Owner layout directive (2026-12-02): the native ribbon is the **single menu
bar**; the quick bar sits **below the ribbon**.

## Layout (MWin root grid, top → bottom)

| Row | Content |
|---|---|
| 0 | Window chrome bar (min / max / close) |
| 1 | `RibbonControl` — the one visible menu bar |
| 2 | **Quick Access Bar** (`QuickAccessBar`) — visible below the ribbon |
| 3 | Content (`CurrentContent`) + `RecycleBinLayer` overlay (unchanged) |
| 4 | `InternalWindowDock` |
| 5 | `MainStatusBar` |

The previous emoji `ToolBar` was removed: its Save/Undo/Redo/Print/Search buttons
only set status text (no real commands behind them), and a raw `ToolBar` control
is the pattern that crashed this shell at startup once (ToolBar template /
IsItemsHost). The bar is built from the app's flat command-bar pattern instead:
a `Border` + horizontal `StackPanel` of styled `Button`s. The one real feature
the old toolbar carried — the accent-color picker — moved into the quick bar
(last button, after the separator) with its handler unchanged.

## Buttons → navigation key → window

Each navigation button carries the **same action key the ribbon uses** in its
`Tag`, and `MWin.OnQuickAccessClick` routes it through the exact chain a ribbon
click uses (`RibbonReportRouter` → `RibbonNav` → `RptNav` →
`MainShVM.HandleRibbonAction`), so a quick-bar button always opens the same
window as its ribbon counterpart. Tooltips are the window's localized title,
applied by the central localization engine via `loc:LocProps.ToolTipKey`
(re-localized automatically on language change). The bar has no FlowDirection
pin: it inherits the window direction from the central mechanism and mirrors
under Arabic (`MWin.ApplyUiDirection` sets the bar's direction explicitly,
like the menu, ribbon and status bar).

Buttons are logically grouped (sales → inventory → accounts →
customers → cheques/banks → tools) with thin separators. The panel is a
`WrapPanel` and the strip uses `MinHeight` 38, so a narrow window wraps
the routes onto a second line instead of clipping them. The license
navigation notice (`NavGate`) applies to quick routes exactly as it
does to ribbon clicks.

| # | Button | Nav key (Tag) | Router | Window opened | Tooltip key |
|---|---|---|---|---|---|
| 1 | Dashboard | — (`ShowDashboardCommand`) | MainShVM | Dashboard (`DashVw`) in the content area | `Dashboard.Title` |
| 2 | Sales Invoice | `Invoices.SalesInvoice` | RptNav | `InvoiceWin` (SalesInvoice) | `Invoices.SalesInvoice` |
| 3 | Point of Sale | `POS.OpenCashier` | RptNav | `PosWin` | `POS.OpenCashier` |
| 4 | Sales Order | `Orders.SalesOrder` | RptNav | `OrdWin` (Sales) | `Orders.SalesOrder` |
| 5 | Item Card | `Inventory.ItemCard` | MWin special case | `MatCard` (same as the ribbon button) | `Inventory.ItemCard` |
| 6 | Items Directory | `View.ItemTree` | RibbonNav | `MatDirWin` | `Inventory.ItemTree` |
| 7 | Chart of Accounts | `View.ChartOfAccounts` | RibbonNav | `CoaWin` | `Accounts.ChartOfAccounts` |
| 8 | General Ledger | `Accounts.Ledger` | RptNav | `AccStmtWin` | `Accounts.Ledger` |
| 9 | General Journal | `Accounts.GeneralJournal` | RptNav | `JrnListWin` | `Accounts.GeneralJournal` |
| 10 | General Journal Voucher | `Bonds.JournalVoucher` | RptNav | `JrnWin` | `Bonds.JournalVoucher` |
| 11 | Receipt Voucher | `Bonds.ReceiptVoucher` | RptNav | `CshWin` (Receipt) | `Bonds.ReceiptVoucher` |
| 12 | Customer Card | `Customers.CustomerCard` | RptNav | `CstCard` | `Customers.CustomerCard` |
| 13 | Customer Statement | `Accounts.CustomerStatement` | RptNav | `CustStmtWin` | `Accounts.CustomerStatement` |
| 14 | Customer Balance | `Customers.CustomerBalance` | RptNav | `CustBalWin` | `Customers.CustomerBalance` |
| 15 | Receipt Cheque | `Bonds.ReceiptCheque` | RptNav | `ChqWin` (Incoming) | `Bonds.ReceiptCheque` |
| 16 | Banks | `Banks.DefineBanks` | RptNav | `BnkCard` | `Banks.DefineBanks` |
| 17 | Backup | `Tools.Backup` | MWin special case | `BkpWin` (same as File → Backup) | `Tools.Backup` |
| 18 | Information Window | `View.InfoWindow` | MWin special case | `InfoWin.ShowLast` (same as View → Info window) | `View.InfoWindow` |
| 19 | Suggestions | `Help.Suggestions` | RibbonNav | `SupportWin` (Suggestion) | `Help.Suggestions` |
| 20 | Reports | — (`OnQuickReportsClick`) | `ShowRibbonTab("TabReports")` | Opens the ribbon on the Reports tab (same as the Reports menu) | `Menu.Reports` |
| 21 | Recycle Bin | — (`OnRecycleBinClick`) | MWin | `BinWin` (modal); tooltip shows the live item count like the other bin buttons | `RecycleBin.Title` |
| 22 | Accent picker | — (`OnAccentPickerClick`) | MWin | Accent color context menu (unchanged behavior) | (literal "Accent color") |

Navigation failures are reported through the error catalog
(`AppHost.Errors.Report`, `NavigationFailed` / `ShellOperationFailed`) — no
silent catches.

## Captions — text only, no icons

Owner directive (2026-12-02): the quick bar carries **no icons**. Each
button shows its localized caption text — the same key as its tooltip
(`loc:LocProps.Key` + `loc:LocProps.ToolTipKey`, English fallback in
`Content` / `ToolTip`) — re-localized automatically on language change by
the central localization engine. The accent picker keeps its color-swatch
content (the control's value display, not an icon).

## Styling

All styling lives in the central files — nothing is hand-rolled in MWin.xaml:

- `Themes/ShRibn.xaml`: `QuickAccessBarStyle` (strip: shell light surface,
  top divider, min-height 38px so wrapped routes stay visible) and `QuickAccessButtonStyle` (30px-high text button,
  shell chrome font at the startup-shell size, shell
  hover/pressed/disabled states).

## Behavior preserved

- The ribbon is the only menu bar (the duplicate `MainMenu` text bar was
  removed 2026-12-02); every ribbon button works as before, and the quick-bar
  Reports button selects the Reports ribbon tab.
- During company switch (`FreezeForCompanySwitch`) the quick bar is disabled
  while the File ribbon stays visible with Open/Exit usable, and re-enabled
  on unfreeze. Stored preferences migrate once to `ShowToolBar = true`
  (prefs version 2) so the bar is visible again; the Options checkbox still
  governs it afterwards.
- Status bar and the floating Recycle Bin corner button/layer are unchanged.
