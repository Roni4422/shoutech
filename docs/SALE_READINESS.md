# ShouTech ERP — Sale Readiness

What is built, and what still blocks a paid release, in order.
No customers, prices, or dates are stated here; commercial decisions
belong to the owner.

## Built in this phase

- **Installer** (`packaging/`): Inno Setup script, self-contained
  win-x64 publish profile, and a Windows build script. Upgrades
  preserve company data; uninstall asks before deleting it. The
  installer compiles on Windows only — see the checklist in
  `packaging/README.md`.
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
  `packaging/README.md`.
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
   encrypted license files, module entitlements and the 15-day /
   100-journal-voucher trial are in the shipped tree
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
