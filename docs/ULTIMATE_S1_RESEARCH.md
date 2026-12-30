# Ultimate Stage 1 + 2.11 — Research and Comparison (2026-12-30)

Gate: Man 2026-12-30 — no stage starts implementation without documented
research and comparison. Scope here: Stage 1 (UI/grids/keyboard, issue 40,
items 1.1–1.15, residuals 1.3/1.4) and item 2.11 (company currency is the
program-wide default, incl. rollover). Plan: docs/ULTIMATE_PLAN_2026-12-30.md.

## A. Grids like Excel / Microsoft (Stage 1)

Sources checked 2026-12-30:

- Microsoft Support, Keyboard shortcuts in Excel:
  https://support.microsoft.com/en-us/accessibility/excel/keyboard-shortcuts-in-excel
- Microsoft Support, Enter data manually in worksheet cells (Enter moves
  down, Tab moves right, Tab-then-Enter returns to start of next row;
  Enter direction configurable, Tab direction fixed):
  https://support.microsoft.com/en-us/excel/enter-data-manually-in-worksheet-cells
- Microsoft Support, Basic tasks in Excel:
  https://support.microsoft.com/en-US/Excel/basic-tasks-in-excel
- WPF DataGrid virtualization/recycling behaviour (Microsoft Q&A summary of
  Microsoft docs; recycling reuses row/cell containers, so any state a
  style/trigger sets must be restored on reuse; Standard mode discards
  containers and scrolls slower):
  https://learn.microsoft.com/en-us/answers/questions/5966537/wpf-datagrid-c-net-10

| Alternative | Source | Strength | Decision for ShouTech |
|---|---|---|---|
| Excel cell model: arrows move one cell; Enter commits + down; Shift+Enter commits + up; Tab commits + right; Shift+Tab left; typing replaces, F2/double-click edits in place | Microsoft Support above | The exact model Man ordered ("all tables work like Excel") | Adopt functionally (already the central contract); Tab stays window navigation per Man (grid = one Tab stop), Enter is the in-grid commit/advance key — a deliberate ShouTech deviation, not Excel Tab-in-grid |
| WPF DataGrid with row+column virtualization, Recycling | Microsoft WPF docs via Q&A above | Smooth scroll on large reports; containers reused | Keep central; audit that recycled containers never keep stale brush/selection (1.3 residual: frozen brush, repaint without coalescing) |
| WPF DataGrid Standard virtualization | Same | No stale-container state | Reject as default: slower scroll, Man's complaint is smoothness; fix state restore instead |
| Custom-drawn grid (own canvas) | — | Full control | Reject: huge risk, breaks accessibility/localization/RTL already proven centrally; no evidence DataGrid is the ceiling |
| ComboBox cells for choice columns | — | Familiar | Reject outright: Man's rule — no combo in any table; search cells with instant completion instead |

Stage-1 residuals carried into this stage (plan 1.3/1.4): repaint without
coalescing, no rebuild on font/language/color change, frozen brush,
scrolling; column duplication in RptBase, local restore keys, fill restart,
h-scroll, RTL separator. These need Man's Windows run to judge smoothness;
code-side fixes only where a central defect is provable by guard/test.

## B. Company currency as the one default (2.11)

Plan research (verified and extended 2026-12-30):

- Microsoft Dynamics 365 Business Central: one Local Currency (LCY) in
  General Ledger Setup; GL always posts in LCY; blank currency on a
  document means LCY; foreign currencies are explicit codes with dated
  rates. https://learn.microsoft.com/zh-cn/dynamics365/business-central/finance-currencies
  and LCY fields (code, symbol, description, rounding/decimal places) in
  GL Setup: https://learn.microsoft.com/en-us/training/modules/business-central-configure-general-ledger-setup/2-general
- Odoo: main currency defined by default from the company's country at
  creation, changeable in settings before use; foreign currencies must be
  explicitly activated; documents may carry another currency, entries post
  in company currency with the document amount kept; account/journal
  currency forces its transactions.
  https://www.odoo.com/documentation/master/applications/finance/accounting/get_started/multi_currency.html
- ERPNext: Company Default Currency is the base for base debit/credit and
  financial statements; changing it after transactions exist is a migration
  decision, not setup; party billing currency and account currency are
  separate roles that never override the company base.
  https://docs.frappe.io/erpnext/multi-currency-setup

| Alternative | Source | Strength | Decision for ShouTech |
|---|---|---|---|
| Blank = company currency (BC LCY) | Dynamics BC | One source, no wrong code can be typed | Take the one-source principle, reject the blank display: Man must SEE the company currency (KWD) in every window; blank internally = company currency, resolved centrally, never a hardcoded code |
| Main currency from country at creation, foreign = explicit activation (Odoo) | Odoo | Creation choice governs; no silent foreign default | Adopt: currency chosen at company creation governs; other currencies only by explicit document/party choice |
| Company base locked after transactions; party/account roles separate (ERPNext) | ERPNext | Closest to Man: many companies, different currencies, one machine | Adopt roles separation: user preference / company option / app config are NOT a currency role and must never override companies.currency_code |
| Per-user preferred currency default (current ShouTech UsrPref) | ShouTech today | Personal convenience | Reject: this is the live defect — SAR from preference while company is KWD (transfer, opening goods, currency card) |
| Hardcoded SAR/SYP fallback when blank | ShouTech today (~110 of 175 textual SAR/SYP sites in app/src are defaults/fallbacks; rest are catalog/ZATCA-SA/tax-SA/neighbour lists) | Never blank | Reject: silently wrong money; missing company currency is a declared fail-closed error, not a silent currency |

Chosen ShouTech identity: one live central source reading
companies.currency_code of the OPEN company (invalidated by company
switch), shown explicitly everywhere; blank currency anywhere means
"company currency" and is resolved from that source at the boundary;
party/document foreign currency stays an explicit choice; no user
preference, company option, or app config overrides it; rollover carries
the currency definition (code, symbol, fraction) at rate 1 into the new
database and opening journal/goods are in it; a textual guard prevents
SAR/SYP defaults returning outside the declared legitimate list
(currency catalog, Saudi ZATCA/tax pack, neighbour-currency lists,
amount-in-words catalog entries).

## C. Acceptance mapped from the plan

- Create KWD company: transfer / opening goods / currency definition /
  invoice / voucher / POS / options / report / print all open KWD untouched.
- Switch to a company with another currency: everything switches live.
- Save/post GL+stock, reports, print, amount-in-words in KWD (dinar/fils).
- Guard: no SAR/SYP default outside the legitimate list.
- Rollover: create KWD company, roll over, open the rolled company —
  invoices/vouchers/POS/reports/print/currency definition all KWD with
  symbol and fraction, rate 1, no SAR anywhere.
- Proof owed regardless: Man's Windows run, live PostgreSQL, CI on the
  pushed development head. Nothing here closes 2.11 or Stage 1.

## D. Implementation evidence (this batch, not closure)

- Central source: src/Infra/CoCur.cs (resolve/require/catalog/
  definition-at-rate-1) + app/SvcApp/CoCcy.cs live cache keyed by
  company+connection, invalidated on company set/clear.
  ShellContext, all windows that read UsrPref currency, InvoiceWin
  (incl. transfer/stock/opening-goods capture), CurCard, CoOptSvc
  (bound mirror, OptWin field read-only), AppConfig, NumWords,
  print/designer samples, reports COALESCE, GL/party-ledger/POS/
  commercial-document posting boundaries all resolve blank =
  company currency; explicit foreign currency still wins.
- Textual SAR/SYP in app/src: 175 -> 37, all in the declared
  legitimate list; guard test tests/Kern.Tests/CoCurT.cs.
- Rollover: blank company currency fails closed before purge;
  definition (symbol/fraction) + rate-1 row guaranteed in the new
  database; company_options mirror bound; opening journal/goods
  in company currency. Company creation seeds the definition too.
- Stage 1.3 residual: schedule-fill repaint coalesced
  (QueueScheduleFill, one queued rebuild per grid per dispatcher
  pass) instead of synchronous rebuild per scroll/size/items event.
- No new migration. Windows/PostgreSQL/CI proof still owed;
  neither 2.11 nor Stage 1 is closed by this batch.
