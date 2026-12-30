# Button contract — current rule (Man 2026-12-25)

- Entry windows and cards: **New, Edit, Delete, Cancel, Close**.
  Save replaces Edit while a new/edit flow is active; the row
  never expands for Save.
- Invoices, vouchers and printable entry documents (Cash
  Journal included): the five plus **Preview, Print**.
- Reports: **Preview, Print, Close** only.
- Tool/dialog windows: their real essential actions + Close;
  no fake entry buttons.
- **No More button in any window.** Secondary actions live on
  right-click, invoking the original buttons with their
  handlers, permissions and enabled state.
- Only Delete is near-red; all other buttons one central color.
- Buttons fit their text, equal in a row by average label.

The census/study below is history; its six-button and More
overflow rules are superseded by the contract above.

---
## Census method

Static census of every window in `app/Views` (123 windows): action
buttons are buttons carrying a localization key (`StyleButton` in
code, `LocProps.Key` in XAML). The bottom-bar count is the largest
action-bar panel population (`F2Ui.BottomBar(...)` arguments or a
bar-like panel's button adds). Field/grid affordances — record
navigation arrows, the column chooser, search icons — are classified
separately and never count as action buttons. XAML windows whose
bars are assembled in markup are covered by the same runtime pass;
their static bottom count reads 0 here and is bounded by the pass
at load.

## Census result (before)

28 windows carried more than 6 bottom action buttons:

| Window | Bottom buttons |
|---|---|
| OrdWin | 21 |
| InvDesWin | 13 |
| InvoiceWin | 13 |
| MfgWin | 12 |
| PurchaseRequisitionWin | 12 |
| BudgetWin | 11 |
| ContractWin | 11 |
| CustomReportsWin | 11 |
| SalesDeliveryWin | 11 |
| BankRecWin | 10 |
| ChqWin | 10 |
| DeliveryDeskWin | 10 |
| HrEmployeeWin | 10 |
| JrnWin | 10 |
| CshWin | 9 |
| QcTemplateWin | 9 |
| BcdDesWin | 8 |
| BomWin | 8 |
| CcListWin | 8 |
| ChqListWin | 8 |
| PurchaseLandedCostWin | 8 |
| QcInspectWin | 8 |
| RecurWin | 8 |
| CrmOppWin | 7 |
| CstCard | 7 |
| DocSearchWin | 7 |
| ProjWin | 7 |
| SalesReturnWin | 7 |

All other windows already sit at 6 or fewer (95 windows).

## Benchmark comparison (fields and buttons together)

- **ERPNext / Odoo** keep a small set of primary actions visible on
  a document (save, submit/post, print) and place secondary actions
  (duplicate, delete, links, reports) in a menu. Entry grids carry
  their own row affordances, not extra bar buttons.
- **Phenix v10** (owner screenshots): card windows end in a short
  bottom button row; document windows keep save/post/print-class
  actions visible with document actions grouped. Exact per-window
  counts beyond the photographed windows are **unverified**.
- **Al-Ameen** (help text): document windows expose save/post/print
  class actions; secondary operations live in menus and context
  actions. Per-window button counts are **unverified** from the
  help text alone.

The shared pattern: 3-6 essential verbs visible, everything else
one menu away. ShouTech's over-limit windows (up to 21 on OrdWin)
trail all four on ease without adding power, because the extra
buttons duplicate menu-level actions at bar level.

## Reduction rule (as built)

One central pass in `BaseWin` (`ApplyButtonMinimum`, run at load
after the primary-button convention):

- Any horizontal action panel with more than 6 action buttons keeps
  5 essentials visible plus one overflow ("More", `Common.More` ×4)
  button — 6 visible total.
- Essentials are chosen by the window's declared
  `EssentialActionKeys` first, then the central priority ranking
  (Post, Save, New, Add, Create, Delete, Print, Collect, Approve,
  Close, Cancel, OK, Refresh, Search, Edit, Open), preserving the
  window's own button order.
- Overflow entries invoke the original buttons (command or Click
  event), so handlers, permission-driven enabled state, and
  visibility rules behave exactly as before; enabled/visibility
  refresh each time the menu opens, and labels re-localize on
  language change.
- Buttons stay at the bottom; no handler, field, or posting
  behavior changes.

## Justified exceptions

- **PosWin** — POS touch surface; its buttons are the interface.
  Exempt via `ButtonMinimumExempt` override.
- **MatDirWin** (items directory, owner 2026-12-18) — bottom bar
  carries ONLY Close; all operations are right-mouse and happen in
  MatCard/ClsWin. Exempt from the six-main-buttons injection via the
  central `CloseOnlyActionBar` override (the overflow cap and the
  bottom-close guarantee still apply).
- **ComWin** — exempt by the owner's standing rule (its buttons
  stay as they are); it does not derive `BaseWin`.
- **MWin** — main shell chrome, out of scope.
- **Startup chain** (SplWin, LogWin, Lang) — no action bar beyond
  two buttons; not `BaseWin` windows.
- **BkpWin** (5 buttons) and **RestoreCoWin** (3 buttons) —
  standalone windows already within the limit.

No window needed more than the central rule to keep an essential
verb reachable: every secondary action remains one click away in
the overflow menu.

## After

Every `BaseWin` window shows at most 6 visible action buttons in
any action panel, by construction. `tools/verify_button_minimum.py`
asserts the pass exists with cap 6 and that every statically
over-limit window is covered or a documented exception.

Windows visual check owed: overflow menu feel and Arabic RTL
placement on Man's Windows run.

## Main buttons (owner rule 2026-12-17)

Every non-report window — cards and windows without a table
included — carries the six main buttons New / Edit / Delete /
Preview / Save / Close, guaranteed centrally by
`BaseWin.EnsureMainButtons` at load. A verb provided under a
synonym (Add, Post, Open, Remove) gets a main button invoking
that action; otherwise a real central fallback applies (Edit
focuses/begins editing, Preview opens a visual preview, Delete
removes the selected editable grid row after confirmation, New
adds a grid row) or the button is disabled with an explanatory
tooltip where the operation does not exist. Secondary actions
overflow into More.

Report windows carry only Preview / Refresh / Print / Close.
Refresh (icon + the word Refresh inside the button) sits at the
top inside the window and always re-queries rows and filter
choices, so operations another user posted appear. Preview opens
the paged print preview; Columns/Export/Search and report extras
overflow into More. Census at the rule date: 230 concrete windows
(132 non-report, 98 reports); only CoaWin already carried all six
verbs by key, and all 98 reports lacked Preview — hence the
central guarantee rather than per-window edits.
