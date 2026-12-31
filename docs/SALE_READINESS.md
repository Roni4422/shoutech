# ShouTech ERP — Sale Readiness

What is built, and what still blocks a paid release, in order.
No customers, prices, or dates are stated here; commercial decisions
belong to the owner.

**Verdict 2026-12-31 (Stage 0 ledger audit, head `075acb072`):
not sale-ready, issue 42 gate FAIL, issues 37-42 all open.**
CI is green on development and `reduce` at `6d9feecae`
(Windows/Parity/Index); green CI is not Windows proof and closes
no Ultimate stage. The living ledger is
`docs/ULTIMATE_PLAN_2026-12-30.md` (200 numbered items, stages
0-17); this file is its sale-gate summary, not a second ledger.

## Built in this phase

- **Installer** (`pkg/`): Inno Setup script, self-contained
  win-x64 publish profile, and a Windows build script. Upgrades
  preserve company data; uninstall asks before deleting it. The
  installer compiles on Windows only — see the checklist in
  `pkg/README.md`.
- **Demo company**: **Create Demo Company** in the company window
  builds a separate, clearly-marked demo company through the real
  company-creation and posting paths (sign in as `demo` /
  `Demo@1234`). Proven headlessly by `tools/DemoHarness`.
- **Quick-start guide**: `docs/QUICK_START.md` (install, first
  company, first invoice, backup/restore, licensing, error codes).
- **Sale-readiness phase (2026-12-09)**: migration manifest/checksum
  validation, migration concurrency lock, and unknown-applied
  migration rejection in app and standalone migrator; bilingual
  installer EULA template with the telemetry/daily-backup condition
  (lawyer review still required; customer builds fail while
  bracketed items remain); `StDevId` excluded from the customer
  package by default until a receiving server exists; central
  dialogs for every Yes/No confirmation with safe defaults;
  Light/Dark/System/High Contrast appearance; AI assistant amount,
  period, intent, and localization fixes; scheduled reports with a
  held outbox (migration 158, no external sending); a separate
  Role Center window; and F1 help sections for the new windows.
  Comparison and evidence: `docs/SALE_PHASE_2026-12-09.md`.

## Benchmark comparison (power + ease)

Each sale-readiness choice was compared against Al-Ameen, Phenix,
ERPNext, and Odoo practice and current Windows desktop distribution
patterns; the strongest pattern for the user was chosen.

- **Installer.** Al-Ameen and Phenix installer behavior is not
  publicly verifiable (local evidence covers their windows, not
  their setup programs), so no claim is made about them. ERPNext and
  Odoo are server/web products; their installers do not apply to a
  Windows desktop ERP. Among Windows patterns, Inno Setup was chosen
  over MSIX (Store-oriented, containerized storage, sideloading
  needs a trusted certificate per machine), WiX/MSI (enterprise
  strength, steep authoring, custom actions for the data prompt),
  and ClickOnce (per-user, weak offline media). Inno Setup gives a
  single offline `setup.exe`, in-place upgrades that preserve
  company data, and an explicit uninstall data prompt — the most
  power with the least friction for this product. Details in
  `pkg/README.md`.
- **First run.** ERPNext opens a setup wizard (language, country,
  currency, fiscal year, company, country chart of accounts) before
  anything else; Odoo asks language, country, and admin credentials
  at database creation. ShouTech follows the same proven shape with
  its own rules: language picker first (English default), then the
  company window, then the setup wizard (company, fiscal year,
  currency, COA template, administrator, database). Nothing is
  dropped into a dashboard before the company exists.
- **Demo data.** ERPNext's wizard offers demo data as a **separate
  demo company** with real transactions, deletable at any time.
  Odoo loads demonstration data **into the same database** and warns
  it must never be used for production. ShouTech adopts the ERPNext
  pattern, which is stronger: a separate demo company database,
  created through the real creation and posting paths, clearly
  marked, and removable through company management — demo records
  can never contaminate a real company.
- **Guide structure.** ERPNext and Odoo documentation is task-based:
  install, first company, first transaction, then operations.
  `docs/QUICK_START.md` follows that structure; the full
  `USER_GUIDE_EN.md` remains the F1 reference, in the in-app-help
  tradition Al-Ameen's help system established.

## Remaining blockers, in order

1. **Windows verification run.** Kern.Tests execution, a WPF
   click-through of the main windows (including the new demo-company
   button and the installer on a clean machine), and a live
   PostgreSQL migration run. Headless gates cannot replace this;
   readiness must not be claimed before it passes.
2. **Licensing is landed; its commercial side is not.** Signed,
   encrypted license files, module entitlements and the demo-50
   mode (which replaced the 15-day / 100-voucher trial by owner
   decision 2026-12-30) are in the shipped tree
   (`app/SvcApp/Entitlements.cs`, `docs/QUICK_START.md` section 6),
   so builds no longer run without activation. What remains is
   owner-side: issuing real customer licenses, the vendor signing
   key custody below, and the receiving server decision.
3. **Authenticode signing certificate.** The owner must purchase an
   OV or EV code-signing certificate in the vendor's name. Without
   it, Windows SmartScreen warns on every install. The build script
   signs with `-Sign` once the certificate exists.
4. **Vendor signing-key custody.** The private key that signs
   customer licenses must be taken offline by the owner and stored
   under vendor control; whoever holds it can issue licenses.
5. **Support terms.** A draft with bracketed choices exists
   (`support-terms-draft.md` in the production-readiness goal
   files). The owner must choose: response times, update policy,
   backup responsibility, and what the license fee covers.
6. **Receiving server for license check-ins.** The client check-in
   and daily-backup upload are inert until a vendor server exists.
   The owner must decide hosting and fund it; local signed licenses
   work offline without it.
7. **Pricing and packaging decisions.** Module bundles, per-company
   vs per-device licensing, trial policy, and prices. Owner
   decisions; nothing here assumes them.

## Honest limits

- A desktop application cannot be made uncrackable; the licensing
  design raises cost and makes tampering evident, it does not make
  copying impossible.
- The demo company is SQLite-only by design (training data); real
  companies choose SQLite or PostgreSQL in the setup wizard.
- The installer and the demo-company button still need their
  Windows visual confirmation as part of blocker 1.

## Commercial release gate (issue 42)

Verdict at this writing: **FAIL — not sale-ready.** The gate is
fail-closed: every row below must move to proven before a paid
release, and a cancelled CI run is never a pass. Deadline frame
(owner): testing ends 27 December 2026, 28-31 December is margin.

### Evidence update 2026-12-31 (Ultimate stage 10, proof)

Supersedes stale counts below where they conflict; the verdict
does not move.

- Man's Windows run 2026-12-30 evening proved: company creation
  and opening succeed, Arabic item card opens, demo-50 visible,
  encrypted company index `coms.stci` present with no plaintext
  index. Window-size/ribbon-popup fix was then pushed; his
  re-run of card/invoice/report/ribbon is still owed.
- CI on `reduce` (runs 52832935329 / 52832935439): Windows build
  succeeded, tests 2116/2121 with 5 failures (four stale textual
  guards, file budget 1074 vs 1071); Database Parity 251/252,
  same file-budget failure. A guard/file-budget fix was pushed
  above that head; CI on the newest heads must be re-read before
  any green claim. The old "52 of 1909" row below is historical.
- Trial is demo-50 (50 documents), not 15 days / 100 vouchers;
  rows below naming the old trial are historical.
- Still owed, unchanged: Man's Windows proof of the latest
  heads, real-printer proof, live PostgreSQL (including
  in-program encryption on Windows 10 Home; local unencrypted
  PostgreSQL creation is refused, CO-3013), clean-device
  install/restore, two-branch certificate proof, and the
  external items (signing certificate, lawyer EULA, obfuscator,
  vendor key/server, penetration test, pilot).

### Smallest proof checklist (one sitting each, in order)

Windows (Man, fresh empty folder, latest `reduce`):
1. Plain `dotnet build` then `dotnet run`; create company,
   select it, sign in — no lock/generic error; second launch
   activates the first window.
2. Item card opens about half screen width; invoice and one
   report open wide with the grid dominant; a ribbon command
   shows its window immediately, not behind the ribbon.
3. Arabic + English: one sales invoice (stocked + service line),
   one purchase, one return, receipt and payment vouchers;
   grid Enter/arrows/search-cell behaviour; totals as entered.
4. `Data` folder photograph: only company database + `log.log`
   readable-named, everything else opaque; no new Roaming/
   Registry/Temp writes.

Printer (same sitting): invoice, barcode label (10 items,
copies each, each label its own data), one report, POS receipt;
print counter increments; designer field cubes print real values.

PostgreSQL (Man's installed server): create company, post the
same invoice/purchase/voucher set, backup, restore, verify
balances match SQLite run; migration 222 applies.

Each line is pass/fail with a photo or log on failure; the gate
stays FAIL until every line and the external rows are proven.

### Proven here (headless, this tree)

- **Cycle matrix 66/66** (`tools/CycMx`, exit 0): one migrated
  SQLite database, expected-vs-actual balances after each step —
  stock entry/exit with no journal voucher; purchase (stock 150,
  payable credit 500); sales with a service line (stock moves only
  for the stocked line, receivable/revenue 850, COGS 300); sales
  return and purchase return; receipt voucher (cash 400,
  receivable 325); no-receipt purchase payment blocked by the
  three-way match, self-release refused, another auditor's
  release then payment (cash 150, payable credit 150); POS cash
  sale offline (cash 400, receivable untouched, nothing queued
  without a sync endpoint); stock transfer 85/20 with no journal;
  manufacturing (raw 90, finished 10); invoice reversal as a
  compensating return restoring stock and receivable; trial
  balance balanced; inventory GL 1250 ties to stock value 1250;
  company-switch isolation (second company has no journals,
  party ledger, or stock); POS sync outbox dedupes by idempotency
  key; licensing demo-50 gate (matrix text predates the demo-50 decision; rerun owed);
  migration re-run (upgrade) preserves journals and stock; year
  close refused while periods open/P&L uncleared, then closes
  after the closing entry (profit 625 to retained earnings).
  Reproduce: build `tools/CycMx/CycMxHarness.csproj` Release;
  on Linux strip the WindowsDesktop entry from the generated
  runtimeconfig (the P2pHarness pattern), then run the dll.
- Database parity and accounting tie-outs are covered by their
  own stages/harnesses in this tree (migrations both providers,
  report-GL tie-outs); this gate does not re-claim them.
- Benchmark bar (owner formula): power like Al-Ameen, complete
  like Phenix, flexible like Sahli Soft, measured also against
  ERPNext/Odoo/Microsoft. The matrix above is the functional
  spine those products all prove before release; window-level
  comparison tables live in their stage documents.

### Proven by CI only

- 2026-12-31: Windows CI, Database Parity and Engineering Index
  all pass on development and `reduce` at `6d9feecae` (runs
  52913641940/52913660375, 52913641909/52913660372,
  52913641929/52913660438). Tracked files were exactly at the
  1070 budget then; the 2026-12-31 integration deleted 25 proven
  stale docs and stands at 1047 tracked files. Earlier red/cancelled runs are
  history, not passes; green CI still does not prove WPF
  behaviour, printing, or live PostgreSQL on the owner's machine.

### Owed: Man's Windows run

- Fresh-folder download, plain `dotnet build` / `dotnet run`,
  click-through in Arabic and English: print gate first (invoice,
  barcode label, report with its options window), then units,
  right-click tables, row-number column, zebra/document colors,
  multi-part search, sales/POS/purchases, finance.
- Real printer proof, POS hardware, keyboard flow, DPI/RTL.
- Live PostgreSQL pass (bundled 17.12 pinned) including upgrade
  of an existing company database; clean install/upgrade/
  uninstall and backup/restore on a clean machine.
- Two-branch proof with a real certificate (VPN/local and public
  HTTPS routes, per-branch keys, public-port warning).
- Grid residuals and any same-family defects his run still finds.

### Owed: external / owner

- Email/SMS/WhatsApp sending: no sending implementation exists
  (scheduled reports sit in a held outbox). This is the main
  general-ERP functional blocker against Al-Ameen/Phenix/Odoo.
- Authenticode certificate purchase; obfuscator/protection
  decision; vendor license-signing key custody offline.
- Lawyer-reviewed EULA (bracketed items), support terms,
  pricing/module packaging decisions.
- Receiving server for license check-ins and backup upload;
  penetration test; one real-customer pilot before launch.
- Invoice-line dimensions (free dimensions vs independent item
  variant) await the owner's decision; PostgreSQL live encryption
  on Windows 10 Home is unproven and local unencrypted PostgreSQL
  creation is refused meanwhile.

### Prioritized defects blocking the gate

1. Owner Windows run owed (window sizes/ribbon, invoice types/header, designer cubes, opaque Data files) despite green CI.
2. No email/SMS/WhatsApp sending path.
3. Print/barcode/report output unproven on a real printer.
4. Live PostgreSQL, clean install/restore, two-branch certificate
   proof all owed.
5. Signing, EULA, server, pen test, pilot (external, above).

### Issue 42 scope, 2026-12-31 (agent 6/6): research, done, gaps

Research/comparison before implementation (functional reference
only, ShouTech identity kept): ERPNext treats Cost Center and
Project as accounting dimensions tagged on GL-creating documents
with dimension-filtered P&L/GL and GL-based project profitability;
Odoo analytic plans/accounts do the same per invoice/journal line.
Serial references (Oracle and ERP state machines) hold serials in
defined/in-stock/reserved/quarantine/in-transit/issued/scrapped
states where held or terminal serials cannot issue or be
resurrected by return/transfer. Chosen direction: project as a
journal-line dimension beside cost center, validated against live
company projects, feeding project budgets and GL profitability;
serial held/terminal states with a guarded manual transition.

Done in this scope (local commit, coordinator merges; not pushed
by this agent):

- **Partial invoicing verified already present**: a delivery note
  can be billed by several invoices, duplicate drafts are blocked,
  posting allocates delivery cost pro-rata and refuses quantities
  beyond delivered; cycle tests already pin exact splits
  (`tests/Kern.Tests/SalPsT.cs`). No duplicate implementation added.
- **Project dimension (migration 223)**: `journal_entry_lines`
  gains `project_id` (SQLite + PostgreSQL, checksums recorded).
  Manual journal window carries a Project column (code resolved to
  the live project on save, unknown code refused before writing);
  document posting and reversal carry the dimension; posting
  validates the project belongs to the company and is not deleted
  (new numbered error ACC-5038, four languages). Same-account
  lines for different projects no longer merge in aggregation.
- **Project budgets now enforce** (they were definable but
  explicitly not enforced): attributed amounts consume the budget,
  project-less lines stay invisible (same documented rule as cost
  centers), variance actuals are real, reversal restores exactly.
  Cycle test pins 400 consumed of 1000, 700 project-less free,
  700 attributed blocked ACC-5018 with Blocked event, unknown
  project ACC-5038, reversal back to 0.
- **Project profitability from GL**: revenue (credit-debit on
  REVENUE), cost (debit-credit on EXPENSE), other-net reconciles
  the rest; test pins revenue 900, cost 400, profit 500,
  other-net 0, unknown project returns no row. No window/report
  surface wired yet — named gap below.
- **Serial lifecycle**: Reserved/Quarantine/Scrapped states with a
  guarded transition service (InStock->Reserved/Quarantine/
  Scrapped, Reserved->InStock/Quarantine,
  Quarantine->InStock/Scrapped; Delivered/Consumed movement-only,
  Scrapped terminal). Held/terminal serials cannot issue and
  cannot be resurrected by return-receipt or transfer-copy. The
  serial editor window exposes Reserve/Release/Quarantine/Scrap
  (stock-adjust permission, scrap confirmation, four languages).
  Cycle test pins reserve-blocks-issue, release-then-issue,
  quarantine->scrap terminal, illegal transitions INV-6007.
- **Designer**: rulers already existed. Find/replace added
  (toolbar + Ctrl+F/Ctrl+H): find selects the next element by
  text or field key wrapping; replace-all rewrites TEXT elements
  only, never field cubes or image payloads, as one undo step.
  Pure-logic test pins exact matches/replacements.

Still gaps in this scope (honest, gate stays FAIL):

- Designer group/ungroup and multi-select/select-all: the surface
  is single-selection today; grouping needs a multi-select model
  change, not done here. Ruler/guide/marks toggles and template
  repair also remain.
- Project profitability has no window/report surface yet; project
  WIP beyond GL dimension (WIP account roles, completion %) is
  not built. Invoice-line dimensions remain **pending the owner's
  decision** (free dimensions vs independent item variant) and
  were deliberately not implemented.
- Journal Project cell is code entry resolved on save; the
  program-wide instant search-suggestion behaviour for that cell
  is not yet wired.
- Build evidence here: `dotnet build tests/Kern.Tests -c Release`
  succeeded with 0 warnings / 0 errors on Linux (analyzers off for
  the WPF/test projects after the shared VM OOM-killed csc under
  six parallel agent builds; Dom/App/Infra/StCore also built with
  analyzers on, 0 warnings, before that kill). Migration 223
  applied on a fresh SQLite database via SqlMigrator and a rerun
  skipped it (column + index verified). Full analyzers-on 0/0 and
  Kern.Tests execution remain Windows CI proof.
- Proof owed: Windows run of journal project column, serial
  editor lifecycle menu, designer find/replace; live PostgreSQL
  migration 223 upgrade + rerun; Kern.Tests execution on Windows
  CI (Linux build is compile proof only); printer proof unchanged.
  Parallel agents may also have taken migration number 223 — the
  coordinator must check for a numbering collision at merge.

No row may be marked proven from a build, a cancelled run, or a
report alone; each needs its named evidence.
