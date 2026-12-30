# Ultimate Cycles Plan — interconnection audit, cycle by cycle (2026-12-30)

Owner: Family 7 (interconnection and cycles), an independent axis above the
six window families. Governing directives (Man, 2026-12-30): examine and
repair every cycle from its first document to its last as one connected
chain, never as isolated windows; inventory every cycle that exists in the
program from code, ribbon and database — financial, accounting, HR,
manufacturing, sales, purchases, inventory, POS, branches, projects,
assets, CRM, messaging, system, backup, printing and whatever else the
inventory reveals; close every gap in the whole project; issues 37–42 and
every open issue are a binding axis whose gaps intersect the cycles; this
plan in `docs/` comes first, with each cycle's acceptance file as items in
the plan, and no scattered implementation before it.

**Verdict rule:** no section is declared complete while its cycle is broken.
A cycle is "closed with proof" only when its acceptance items below pass
with expected numbers (stock, journals, balances, reports) on SQLite and
PostgreSQL, build 0/0, CI green on the development branch, and Man's
Windows full-cycle run confirms it. Anything else is a named remaining gap
with its cause: code gap, Man decision needed, or external proof owed.

## 1. Inventory method and evidence (base `99bc1c01a`, development only)

Inventoried from the tree itself, not from memory:

- **Ribbon:** `app/RibModMap.cs` (18 tabs) and `docs/ribbon_census.tsv`
  (287 entries, census dated 2026-12-26 — re-verify against `MWin` during
  execution): File 7, Inventory 32, Accounts 32, Bonds/Vouchers 14,
  Invoices 24, POS 13, Orders 12, Customers 21, SalesRep 11,
  Manufacturing 14, HR 13, Banks 4, Reports 44, Tools 30, View 5,
  Help 8, Exit 4. Census verdicts: 201 window class found, 78 routed
  targets needing resolution, 9 fallthrough placeholders — the 9 + 78 are
  inventory items to re-check, not assumed dead or alive.
- **Windows:** 188 files in `app/Views` (incl. CRM, quality, warranty, RMA,
  loyalty, contracts, recurring, budgets, maintenance, AI, support —
  several have no ribbon tab of their own and hide under Customers/Tools).
- **Database:** ~300 `CREATE TABLE` names across `dba/mig/sqlite/*.sql`
  (10 files, mirrored in `dba/mig/postgresql/`), migrations to 218.
  Table families reveal cycles the ribbon hides: quality inspections,
  budgets, approvals, legal/audit chain, e-invoicing chain, loyalty,
  contracts, recurring schedules, handheld routes, driver settlements,
  sync receiver, outbound messaging, report schedules/outbox.
- **Services/repos:** `app/SvcApp` (~85 files), `src/Infra` (~55 repos),
  `src/Dom`, `svc/` background workers (outbox, sync receiver).
- **Tests:** 157 files / ~1,569 `[Fact]`/`[Theory]` in `tests/Kern.Tests`;
  cycle-specific: `CycMxT` (gate scenario matrix), `CycVerT` (service-layer
  permission denial). Test execution is Windows CI; Linux proves build only.
- **Open issues (GitHub, checked 2026-12-30):** exactly six, #37–#42, all
  OPEN. No other open issue exists; "every open issue" = these six.

## 2. Benchmark pattern (document sequence and interconnection)

Functional reference only; ShouTech keeps its own identity and window shape.

| Reference | Pattern adopted as the bar |
|---|---|
| ERPNext | Quotation (no GL) → Sales Order (commitment, no GL) → Delivery Note (stock + COGS) → Sales Invoice (receivable, revenue, tax) → Payment Entry (money + allocation); partial delivery/billing tracked as percentages on the order; direct invoice with stock update is the explicit shortcut, never a second stock issue. Purchase mirror: Material Request → RFQ → PO → Purchase Receipt (stock + GRNI) → Purchase Invoice → Payment. Sources: https://docs.frappe.io/erpnext/accounting-workflows-by-business-type , https://docs.frappe.io/erpnext/sales-order , https://docs.frappe.io/erpnext/sales-invoice , https://docs.frappe.io/erpnext/payment-entry |
| Odoo | Bill control on received quantities; 3-way matching (PO + receipt + vendor bill) sets Should-Be-Paid Yes/No/Exception; editing a matched bill flips it to Exception; payment only after receipt. Source: https://www.odoo.com/documentation/16.0/applications/inventory_and_mrp/purchase/manage_deals/control_bills.html |
| Dynamics 365 Business Central | Receive and invoice are separate postings (partial both); invoicing more than received is blocked; expected-cost posting puts receipt value in interim/GRNI accounts and invoicing reverses it, differences to variance; posted documents are corrected by credit memo/reversal, never edited. Sources: https://usedynamics.com/finance-essentials/purchase-invoicing/ , https://www.business-software.com/blog/goods-received-not-invoiced/ |
| Al-Ameen 10 | Power + simplicity bar: invoice/voucher families, stock entry/exit documents, cost centers, commercial papers, branch file merge, invoice-to-payment linking, control reports that reconcile invoice lines to their journal at cost (the "verify bill entries" report pattern), report generator over invoices/vouchers/papers. Sources: https://alameenksa.com/features-2/ , https://docs.alameensoft.com/amn10/materials/reports/verify-bill-entries-activity/ |
| Phenix v10 | Completeness bar: widest field/tool set per window, manufacturing models with raw/finished cost change, HR loans/shifts/leave, branch linking, sales-rep commissions/targets, serial/expiry, unlimited units. Sources: https://www.phenixuae.com/ar/why-phenix/ , https://phenixsoft.com/ar/Jeddah |

Cross-cutting invariants every cycle must satisfy (the interconnection
contract): one source identity per document, carried into stock movement,
journal, party ledger, allocation, audit event and report row; posted =
immutable, correction = linked reversal/credit document; every transition
checks state, permission, period lock, company scope and remaining
quantity/amount inside the posting transaction; subledger = GL control;
stock quantity/value = inventory control account; report row double-click
opens the source document; audit mark binds to source identity and drops
on source edit.

### 2.1 Research gate (Man, 2026-12-30): no implementation without it

Before any phase/cycle implementation: documented research and comparison
from large approved sources, an alternatives table, and the best choice
named with its reason. The table below is that gate for the seam decisions
Family 7 will implement; a new decision area not listed here stops for its
own research row first. Sources are official vendor documentation where
available (Microsoft Learn, Frappe/ERPNext docs, Odoo docs, Al-Ameen docs,
Phenix vendor pages) — functional patterns only, never copied text/windows.

| Decision | Alternatives considered | Chosen (best for ShouTech) | Why / source |
|---|---|---|---|
| When stock+COGS post in sales | (a) at invoice always; (b) at delivery, invoice bills only; (c) both paths with explicit flag | (c) delivery posts stock, delivery-linked invoice posts AR/revenue/tax/COGS from delivery cost, direct invoice issues stock itself; mixing blocked | ERPNext milestone model: order=no GL, delivery=stock, invoice=due, payment=money; partials tracked on order. https://docs.frappe.io/erpnext/accounting-workflows-by-business-type |
| Purchase receipt vs invoice | (a) invoice-only; (b) receipt accrues GRNI, invoice clears; (c) pay on PO | (b) GRNI interim, header terms allocated at receipt, true diff to variance, 3-way Should-Be-Paid gate | Dynamics expected-cost/GRNI + Odoo 3-way on received quantities. https://www.odoo.com/documentation/16.0/applications/inventory_and_mrp/purchase/manage_deals/control_bills.html |
| Correction of posted documents | (a) edit in place; (b) delete+recreate; (c) linked reversal/credit document | (c) compensating document, original immutable, audit chain | Dynamics/ERPNext submitted-document rule; Al-Ameen control report reconciles invoice line to its journal. https://docs.alameensoft.com/amn10/materials/reports/verify-bill-entries-activity/ |
| POS session accounting | (a) post each sale immediately; (b) consolidate at close; (c) immediate post + session reconciliation of tenders | (c) offline-first needs immediate local stock/GL; session open/close reconciles counted vs expected per tender, over/short to GL | ERPNext opening/closing entry with payment reconciliation; ShouTech adds offline outbox + idempotent sync. https://docs.frappe.io/erpnext/pos-workflows |
| Payroll posting | (a) one net journal; (b) accrual journal per component account + separate bank entry; (c) pay without accrual | (b) earnings Dr expense (CC split), deductions Cr liabilities, net Cr payroll payable; bank entry Dr payable / Cr bank; cancel mirrors | Frappe HR payroll entry model. https://docs.frappe.io/hr/payroll-entry |
| Manufacturing scrap | (a) absorb silently in unit cost; (b) scrap document to virtual location with reason; (c) expense immediately | (b) scrap tied to order (component before done, finished after), reason required, cost stays traceable in WIP/variance | Odoo scrap orders. https://www.odoo.com/documentation/14.0/applications/inventory_and_mrp/manufacturing/management/scrap_manufacturing.html |
| Fixed-asset depreciation | (a) auto-post monthly; (b) calculate batch -> review journal -> post; (c) manual only | (b) calculate, review, post; ending book value floor; disposal last, gain/loss from NBV | Dynamics Business Central FA depreciation books. https://learn.microsoft.com/en-gb/dynamics365/business-central/fa-how-depreciate-amortize |
| Branch sync | (a) direct remote DB; (b) shared folder/SMB; (c) signed HTTPS API + outbox idempotency | (c) local sale first, per-branch keys, dedupe by idempotency key, VPN or public HTTPS with warning | Man's settled architecture; Phenix/Al-Ameen branch linking as functional bar only. https://www.phenixuae.com/ar/why-phenix/ |
| Report-to-source audit | (a) report totals only; (b) drill-through + audit mark bound to source identity | (b) double-click opens source; audit checkbox/highlight drops on source edit, who/when logged | Al-Ameen report generator over invoices/vouchers/papers + Man's 2026-12-30 audit-mark rule. https://alameenksa.com/advanced-features-2/ |
| Cycle proof harness | (a) unit tests only; (b) one-company story with expected numbers after each step; (c) manual Windows only | (b) extend `tools/CycMx` per cycle + Windows run as final proof; unit tests guard seams | Issue 42 gate: E2E expected/actual balances; build/CI never equals Windows proof. |


## 3. Cycle register (18 cycles found in code/ribbon/database)

Status vocabulary: **Closed-proof** / **Connected-unproven** (chain exists,
proof owed) / **Broken-gap** (named break) / **Decision** (Man) /
**External** (proof outside this machine). At plan time **no cycle is
Closed-proof**: Windows full-cycle runs and live PostgreSQL are owed for
all, so the honest ceiling today is Connected-unproven.

| # | Cycle | Start → end | Status at plan | Issues |
|---|---|---|---|---|
| C1 | Sales-to-cash | CRM/quote → order/reserve → delivery → invoice/POS → return → receipt/installment/cheque → commission/tax → statement/aging → close | Connected-unproven, gaps §4.1 | 37, 39, 40, 42 |
| C2 | Purchase-to-pay | requisition → RFQ/compare → PO → receipt/QC → GRNI/3-way → landed/withholding → payment/return → statement | Connected-unproven, gaps §4.2 | 38, 39, 42 |
| C3 | Inventory & warehouse | opening → in/out/transfer → count/settle → batch/serial/expiry/reserve → valuation → shortage/movement | Connected-unproven, gaps §4.3 | 38, 40, 42 |
| C4 | Accounting & statements | COA → vouchers/journal → ledger/statement → TB/FS → period/year close → rollover/opening | Connected-unproven, gaps §4.4 | 39, 42 |
| C5 | Cash, bank, cheques, FX | payment types → receipt/payment → cheque lifecycle → bank import/reconcile → FX revalue | Connected-unproven | 39, 41 |
| C6 | POS & branches | terminal/session → offline sale/split pay → return → Z/shift close → sync/conflict → consolidated | Connected-unproven, external proof | 41, 42 |
| C7 | Manufacturing & quality | BOM/routing → plan → order/issue/stages/scrap → WIP/finished → actual cost/variance → QC | Connected-unproven, gaps §4.7 | 42 |
| C8 | Projects, cost centers, budgets | project/CC/budget → cost capture → WIP/billing → profitability/variance | Broken-gap (WIP, dimension) | 39 |
| C9 | Fixed assets | acquire → depreciate → transfer/impair → dispose → GL/register | Connected-unproven | 39 |
| C10 | HR & payroll | card/contract → attendance/shift/leave/loan → payroll → pay/journal → EOS → reports | Connected-unproven, proof owed | 41, 42 |
| C11 | CRM, service, warranty, RMA, loyalty, contracts, recurring | lead → opportunity → quote; service request → parts/labor → invoice; claim/RMA; points; contract/recurring billing | Connected-unproven, gaps §4.11 | 42 |
| C12 | Sales reps, handheld, delivery drivers | rep/route/device → visit/order/collect → driver cash close → commission/targets | Broken-gap (visit execution) | 42 |
| C13 | Tax & e-invoicing (GCC packs) | settings/pack → invoice tax → return/report → e-invoice submit/chain | Connected-unproven, external | 39 |
| C14 | Reports, analytics, audit-marking | filters → query → drill to source → audit mark → schedule/send | Connected-unproven | 39, 40 |
| C15 | System: company, users, permissions, approvals, audit, legal hold | setup → login/session → RBAC/templates → approval tiers → audit chain → hold | Connected-unproven | 40, 41 |
| C16 | Backup, restore, export/import, migration parity | backup → restore clean → export/import round-trip → SQLite⇄PostgreSQL | Connected-unproven, external | 38, 41 |
| C17 | Print, design, barcode, messaging | design → preview/print; label template → print; queue → send/retry | Connected-unproven, external | 40, 41 |
| C18 | Licensing, entitlements, updates, support, AI | trial/activate → module gate → update → support ticket → AI approved action | Connected-unproven, external | 41, 42 |

## 4. Acceptance file per cycle (items are the ledger; check = proof)

Common items for every cycle (not repeated below): permission denial at
service layer, closed-period refusal, foreign-currency path, reversal/
cancellation mirror, audit event with source identity, report drill-through,
SQLite + PostgreSQL parity, build 0/0, CI green, Man Windows run.

### 4.1 C1 Sales-to-cash — governing: Sales_Cycle.txt §18
Chain: customer card/groups/branches/contacts/price/credit → quotation
(revisions, approve/reject/expire) → sales order (reserve, credit check,
partial) → picking/delivery (partial, batch/serial, driver) → invoice
(cash/credit/order/delivery/direct/partial/consolidated/recurring/export/
service; tax, FX, rep, CC, project) → return/credit note (cumulative by
original line, quarantine/damaged, tax/COGS reversal) → receipt allocation
(multi-invoice, advance, on-account, settlement discount, FX diff, bounced
cheque) → installments (tracking-only vs advanced linked) → commission
(sale/collection/profit, clawback on return) → statement/aging/reports.
Known breaks/gaps to close or name: partial invoicing of one delivery note
(line-level delivery-cost allocation missing — `docs/SALES_TO_CASH_CYCLE.md`
§5); direct partial invoicing from order; delivery-linked allocations and
cheque-register for allocations; POS category tabs/FX/rep persistence
(C6 overlap); installment residuals (service permission context, source
reversal guard, excessive voucher rejection — dev 896a5fb9a, issue 37);
§18 functional list (contracts, promotions depth, CRM extras) item-by-item.
Numeric scenario: quote 10×100 → order 10, reserve 10 → deliver 6+4 →
invoice 6 (stock −6, COGS at cost 60×6=360, AR 600+tax) → receipt 400
allocated, 200+tax open → return 1 (stock +1, AR −100−tax, COGS −60) →
installment plan on remainder, collect 1 installment → statement = AR
control; cancel paths refused after posting, reversal mirrors exactly.

### 4.2 C2 Purchase-to-pay — governing: Purchase_cycle.txt §12
Chain: requisition (sequential approval) → RFQ/invitations → comparison →
PO (amend, partial) → receipt (batch/serial, QC accept/reject/scrap
1% warn / 5% payment block) → GRNI accrual → supplier invoice 3-way
(header terms allocated at receipt, variance only true diff) → landed
costs (value/qty/weight/volume/manual; no duplicate supplier liability) →
withholding/TDS → payment allocation → return/debit note (original receipt
link, batch/serial) → supplier statement/aging/GRNI aging.
Known breaks/gaps: landed-cost liability duplication risk (Purchase §4.3 —
re-verify on current code, may be closed); GRNI exception workbench +
period-end reconciliation + rounding true-up; withholding/TDS code exists (`src/Infra/Withholding.cs`, wired in
InvRepo/TaxEngine) — completeness vs §12 unproven, named gap; attachment audit lifecycle; §12 checklist item-by-item.
Numeric scenario: PO 10×50 + header discount 20 → receipt 6 (stock 6×48=288,
GRNI Cr 288) → invoice 6×50 (GRNI cleared 288, AP 288 after discount share)
→ landed freight 30 allocated → stock unit cost rises, COGS on later sale
carries it → pay 200, AP 88 open → return 1 at net cost; over-billing and
no-receipt payment blocked.

### 4.3 C3 Inventory & warehouse
Chain: item/class/group/units (unlimited, equivalent, basic sale/purchase
priority) → opening stock → entry/exit (no journal) → transfer warehouse/
branch (in-transit) → reservation → count → settlement → batch/serial/
expiry → valuation (FIFO/average, revaluation, repost) → shortage/movement/
stagnation/profit reports; service items never stock, everywhere.
Known breaks/gaps: in-transit transfer between separate databases;
serial residuals (unique-index duplicate check, Reserved/InTransit/Used
states, tickets, count scanning, trade-in — dev 2026-12-30 deep treatment);
cost center does not filter stock-count rows (Man decision: item↔CC link);
large-DB performance proof; bin putaway/reservation completeness.
Numeric scenario: opening 100×10 → transfer 30 (source 70, in-transit 30,
dest 0 → receive dest 30) → reserve 20, available 50 → count finds 68,
settlement −2 with journal → sell 10 in unit of 6 (base −60 refused/
allowed per stock) → valuation = GL inventory account.

### 4.4 C4 Accounting & statements
Chain: COA (type/role/system-role classification only) → voucher types →
receipt/payment/cheque/journal vouchers (origin view-only elsewhere) →
general journal → ledger/statement (cash+deferred) → trial balance →
income/balance/cash-flow/ratios (n/a when source missing) → period close →
year close (closing entry) → rollover (cards full, accounts via opening
journal, open-item detail travels) → FX rates/revaluation.
Known breaks/gaps: closing-entry generator (design decision named);
rollover open-item detail does not travel; report–GL tie-outs exhaustive;
issue 39 classification proof on PostgreSQL + printing.
Numeric scenario: opening journal Dr cash 1000 / Cr capital 1000 → sale,
purchase, expense → TB balanced → close period (backdated posting refused)
→ year close revenue/expense to retained → rollover: new DB balances =
opening journal + opening stock at cost, item prices unchanged.

### 4.5 C5 Cash, bank, cheques, FX
Chain: banks/cashboxes/payment types (commission legs) → receipt/payment
vouchers → incoming/outgoing cheque (issue → deposit → collect/bounce/
endorse, atomic transitions) → bank statement import → matching marks →
reconciliation → estimated statement → currency bulletin/rates → FX
gain/loss on settlement and revaluation.
Gaps: cheque-register for allocations; split print/settlement report;
legal-hold subjects for cheques (C15 overlap).
Numeric: cheque 500 received (Dr notes receivable / Cr customer) → deposit
→ collect (Dr bank / Cr notes) → second cheque bounces (mirror + fee) →
bank rec: statement 1,450 = ledger 1,450 with 2 unmatched named.

### 4.6 C6 POS & branches
Chain: POS definition/terminal → session open (float) → sale (barcode,
scale weight, split tender incl. points/deferred, discount/price override
permission) → hold/resume → return/exchange → cash expense/drawer →
Z report/shift close (over/short to GL) → offline outbox → branch sync
(signed HTTPS, idempotency, per-branch keys, conflict/no-duplicate) →
master down-sync → consolidated branch report.
Gaps/external: real-certificate two-branch Windows proof; POS movement rows
open source document; category tabs/FX/rep persistence; unsigned-sender
risk named; restaurant/mobile-shop verticals are add-ons, not core gaps.
Numeric: float 100 → sales 1,000 (600 cash, 400 card −2.5% commission:
Dr cash 600, Dr bank 390, Dr commission 10 / Cr sales 1,000) → return 50
cash → counted 645 vs expected 650 → short 5 to GL; offline sale synced
twice = one document.

### 4.7 C7 Manufacturing & quality
Chain: BOM (multi-level, scrap %) + routing/work centers → planning/MRP
suggestions → production order → material issue (batch/serial) → job cards/
stages/time → scrap/halk → finished goods receipt → WIP → actual cost
(material+labor+overhead) → variance (raw/finished/overhead) → repost;
quality templates → inspection on receipt/production → accept/reject/
quarantine → alerts.
Gaps: capacity-load-over-time report; batch-tracked warranty/service parts
input (C11); planning depth proof.
Numeric: BOM 2×A(10)+1×B(5) → order 100 → issue 200A+100B (WIP 2,500) →
scrap 2 finished → receive 98, unit cost = (2,500+labor 400+overhead 196)/98;
variance vs standard named; WIP zero after close.

### 4.8 C8 Projects, cost centers, budgets
Chain: CC card (creates/links accounts) → project (tasks, budget) →
cost capture from invoices/vouchers/payroll/stock → allocation rules →
WIP → progress billing → profitability; budgets (lines/periods, control
events, guard warn/block).
Gaps: projects WIP + project dimension on invoice lines (Phenix P0);
CC report completeness; budget guard proof.
Numeric: project budget 10,000 → costs 6,000 (material 4,000, labor 2,000)
→ bill 7,000 → margin 1,000, WIP cleared; budget overrun blocked/warned
per policy.

### 4.9 C9 Fixed assets
Chain: asset card (accounts, rate, method, life, scrap) → acquisition
(from purchase invoice or opening) → depreciation schedule → periodic
voucher (expense → accumulated, editable only from origin window) →
transfer/impair → disposal (gain/loss) → register = GL.
Numeric: cost 12,000, life 5y, scrap 2,000 → straight-line 2,000/y →
after 2y accumulated 4,000 → sell 7,500 → gain 500? (NBV 8,000 → loss 500);
stops at cost.

### 4.10 C10 HR & payroll
Chain: department/designation → employee card/contract/salary structure →
attendance/shifts → leave (balances, approve, override permission) →
loans/advances + recovery → payroll run (components, formula engine, tax
slabs) → payslip → payment (cash/bank file) → payroll journal (CC split) →
final settlement/EOS tiers → reports (summary, attendance, leave).
Gaps: HR proof owed end-to-end; statutory country rules scope (Man
decision per country); privacy/RBAC proof (issue 41).
Numeric: salary 1,000 + allowance 200 − loan recovery 100 − absence 50 =
net 1,050; journal Dr salary expense 1,200 / Cr loans 100 / Cr payable
1,050 (+absence leg); EOS after 3y per tier table; reverse run mirrors.

### 4.11 C11 CRM, service, warranty, RMA, loyalty, contracts, recurring
Chain: lead → opportunity (stages, funnel) → quotation/customer conversion
(no duplicates) → activities/campaigns → service request → parts+labor →
invoice; warranty claim (repair parts issue stock+GL, replace decrements
bins) → RMA (authorize → receive → inspect → credit/replace); loyalty earn/
redeem/refund; sales contract (quantities, schedule, fulfillment) →
recurring schedule → generated invoice.
Gaps: warranty parts window UI; remote approvals outside LAN; workshop/
repair-order vertical (add-on); contract profitability proof.
Numeric: lead→customer once; claim repair part cost 50 + external 10 =
Dr expense 60 / Cr inventory 50 / Cr payable 10; points earn 100, redeem
40 as tender, return refunds points.

### 4.12 C12 Sales reps, handheld, delivery drivers
Chain: rep card/groups/targets → handheld device/route → visit → order/
invoice/receipt on device → sync → driver assignment → delivery request/
proof (signature, received-by) → driver cash close (collected − fees =
net) → commission settlement → target/collection reports.
Gaps: visit execution, van loading/return, route settlement document
(distribution vertical); handheld sync proof.
Numeric: driver collects 800, fees 30 → net 770 to cashbox, difference
named; rep commission on collection 2% = 16, clawback on bounce.

### 4.13 C13 Tax & e-invoicing
Chain: country pack opt-in (explicit per company; Kuwait no VAT/ZATCA,
Qayd XBRL separate) → tax settings/programs → invoice tax field default →
tax transactions → period report/return → e-invoice config → submission
chain (hash/UUID) → official-source daily check, rates never auto-changed.
Gaps/external: Qayd taxonomy/portal; ZATCA live clearance (Saudi only,
external); Tax Period Report deletion ordered by Man — pending, scope
excludes tax data/posting (decision already made, execution owed).
Numeric: invoice 1,000 + VAT 15% (where pack active) = 1,150, Dr AR /
Cr sales 1,000 / Cr tax 150; return reverses; Kuwait company shows no
VAT/ZATCA surface.

### 4.14 C14 Reports & analytics
Chain: report opens direct with purpose filters (Options = same fields
vertical) → preset periods, from≤to validation, last options per
company/user/report → fixed display grid → double-click source document →
audit checkbox+highlight bound to source identity (permission, who/when,
auto-remove on edit) → export/print → scheduled generation → held outbox
→ approve → send.
Gaps: numbering/report-audit implementation (Man confirmed dev 07d9778e3,
started); report–GL tie-outs; AI analysis offline/permission proof.
Numeric: sales-by-customer total = GL sales account for period; filtered
export total = on-screen total; audit mark survives restart, drops after
source edit.

### 4.15 C15 System, permissions, approvals, audit
Chain: company create/select (isolation) → users/roles/permission
templates → login (4-char password rule stands, hide-username unique
passwords, lockout) → session/context (language/company/theme/currency
live) → approval policies/tiers/delegation/expiry → audit chain
(login/logout/backup/restore/permission/voucher denial) → legal hold →
activity log → preferences in DB (none in %local%).
Gaps: legal hold extended by migration 186 to cheques, mfg orders/job
cards, HR employees/payroll/settlements, fixed assets and CRM records
(verified in `src/Infra/DocArc.cs` subject registry + GuardMutation
callers); POS sessions remain a non-subject. MFA/remote approval; issue 40/41
acceptance; signing/obfuscator/license server/penetration test (external).
Numeric: user without POST permission denied at service layer with
cataloged error + audit event; approval tier 2 cannot self-approve;
hold blocks edit/reverse/delete on every subject type.

### 4.16 C16 Backup, restore, exchange, parity
Chain: complete company backup (all data incl. users/roles/permissions,
signed/encrypted, schema-discovered) → restore full-replacement on clean
device → old backups labeled incomplete → export English-only dynamic
units, empty columns omitted → import header-matched, checked vs DB
columns, exact decimals → SQLite⇄PostgreSQL conversion (balances verify)
→ migrations fresh + upgrade, fingerprint refusal.
Gaps/external: live PostgreSQL restore, clean install/upgrade/uninstall,
SQLite→PostgreSQL merge proof; issue 38 workflow-file permission.
Numeric: backup company with 3 users/2 roles → restore clean → login all
3, balances identical; export 7-unit item → import → 7 units, prices exact
(2305.72 stays 2305.72).

### 4.17 C17 Print, design, barcode, messaging
Chain: designer per window type (encrypted design, 3-letter suffix,
portable) → Print/Design/Close → Office-style preview, page setup,
numbered pages → barcode generation (every item) → label template
(company/item/prices, scale weight) → print per item/unit/copies;
messaging settings (secret references only) → queue → dispatcher retry/
backoff → audit; consumers: invoice/voucher send, installment alerts,
scheduled reports, support.
Gaps/external: real printer proof; real SMTP/SMS/WhatsApp provider send;
central preview single-page named gap; QR in barcode designer.
Numeric: invoice 3 pages numbered 1/3..3/3, totals carry; label prints
code+weight readable back into POS quantity; message queued offline,
sent once on reconnect, retry does not duplicate.

### 4.18 C18 Licensing, updates, support, AI
Chain: trial → activation request (fingerprint, modules, limits) → vendor
issue signed license → import verify → module entitlement gate → renewal/
upgrade merge (never silently remove modules) → update check/file →
support ticket (+queue when messaging configured) → AI assistant
(permission-scoped, human approval, provenance, offline-safe failure).
Gaps/external: dongle module licensing postponed by Man until ribbon
complete; license server/key custody; Authenticode signing; commercial
catalog/pricing workflow not in app (by design).
Numeric: BASIC license blocks HR window with cataloged message; upgrade to
PRO-HR keeps BASIC modules; tampered license refused.

## 5. Issues 37–42 intersection (binding axis)

| Issue | Title | Cycles it blocks | Closure evidence required |
|---|---|---|---|
| 37 | Installment accounting lifecycle | C1, C5, C14 | FX dated fail-closed, partial pay, idempotency, period lock, tracking vs advanced, reversal guard; Windows + live PG collection |
| 38 | Migrations & provider parity | all (C16 first) | fresh+upgrade both engines, fingerprint refusal, PG restore, SQLite→PG conversion, workflow permission |
| 39 | Financial statements correctness | C4, C1, C2, C8, C9, C13, C14 | classification by type/role only, no double-count, ratios n/a, drill-through, PG + print proof |
| 40 | Central WPF UI consistency | all windows (C14, C15, C17) | grid Excel behavior, RTL/LTR, context inheritance — Man Windows verdict decides |
| 41 | Security, permissions, audit, backup | C15, C16, C6, C10, C17, C18 | internal closed on dev; external: signing, EULA, obfuscator, license server, pen test, clean restore, MFA |
| 42 | Workflow integration & release gate | all | E2E expected/actual per cycle, Windows + parity evidence, explicit pass/fail — currently FAIL/unproven |

Coordination: Family 7 owns cycle chains and cross-cycle seams only.
Window families 1–6 own their windows; the issues family owns 37–42
acceptance. Where a gap sits inside one family's window, Family 7 names
it with the broken transition and the family repairs it; Family 7 repairs
only seam defects no family owns (source-identity breaks, double posting,
subledger≠GL, orphan links) in its own worktree, disjoint files.

## 6. Execution order (no scattered implementation)

1. This plan lands first (docs only).
2. Seam audit per cycle in dependency order: C4/C3 foundations → C2 → C1 →
   C5 → C6 → C7 → C10 → C8/C9 → C11/C12 → C13 → C14 → C15/C16/C17/C18.
   Each: trace one real case with expected numbers, list breaks, repair
   cause in Family 7 worktree or hand named item to owning family.
3. Numeric E2E test per cycle added/extended (`CycMxT` matrix grows one
   scenario per cycle; expected stock/journal/balance/report asserted).
4. Build 0/0 locally (test project compile), push development branch only
   (`ultimate7-cycles-20261230`); coordinator merges to
   `reduce-latest-2026-12-04` for CI (Windows + parity + index). Never
   `reduce`, never `v3`/`work/quality-gate-37-42`.
5. Man Windows full-cycle run per cycle (Arabic + English, keyboard,
   printer, POS) + live PostgreSQL pass = closure proof. Until then every
   cycle stays Connected-unproven or Broken-gap in the table above.

Decisions needed from Man (named, not assumed): closing-entry generator
design; item↔cost-center link for stock-count filter; HR statutory scope
per country; external payment terminal vendor; dongle timing (postponed
already). External proof owed: Windows run, live PostgreSQL, clean-device
restore, two-branch certificate sync, real printer, real messaging
provider, signing/pen-test/license server, Qayd/ZATCA live.

## 7. First execution evidence (Family 7, base `99bc1c01a`)

- **Seam defect found and repaired (issue 38 intersection, blocks every
  cycle on a fresh database):** migration 218 (user preferences in DB)
  shipped without its checksum-manifest entries, so a fresh database
  refused to migrate ("Missing from manifest: 218_user_preferences.sql").
  Repaired at cause by regenerating `dba/mig/checksums.json` with
  `python3 tools/migcheck.py --write` (429 migrations, both providers);
  `migcheck.py` then passes. Note: parallel family work on a later dev
  head may carry the same repair — coordinator resolves on merge, the
  manifest content must match either way.
- **Cheque seam added to the cycle matrix** (`tools/CycMx`): customer
  cheque 125 receipt (portfolio Dr 125, receivable 325→200) → deposit
  (no GL) → clear (bank Dr 125, portfolio 0) → bounce after collection
  with 5 fee (receivable reinstated 200→330, bank clawed back to −5).
  Guard names pinned in `tests/Kern.Tests/CycMxT.cs`.
- **Proof run:** harness build 0 warnings / 0 errors; headless run
  **73 passed, 0 failed** (SQLite, one company story: stock entry/exit
  no journal, purchase, sales+service, returns, receipt/payment with
  3-way block + auditor release, POS offline, transfer, manufacturing,
  reversal, cheque cycle, TB + inventory-GL tie-out, company isolation,
  sync idempotency, trial, migration re-run, year close). This is
  headless SQLite evidence only — not Windows, not PostgreSQL, not
  sale-ready. CI runs after coordinator merge to the development branch
  (workflows trigger on `reduce-latest-2026-12-04`, not feature branches).
