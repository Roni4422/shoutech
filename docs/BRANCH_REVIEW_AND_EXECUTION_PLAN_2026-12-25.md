# ShouTech ERP — Independent Branch Review and Execution Plan

**Review date:** 2026-12-25  
**Reference branch:** `reduce-latest-2026-12-04`  
**Implementation branch:** `v3`  
**Purpose:** Preserve the review as an actionable engineering record. This is not a release approval.

## Executive decision

The reference branch is not yet a sale-ready release. The correct response is targeted stabilization and completion on `v3`, not a wholesale branch replacement or a rewrite. Keep the current company database model, preserve SQLite/PostgreSQL parity, and require repeatable Windows and data-integrity evidence before a release claim.

The review findings are separated by evidence source. Failures on the reference branch must not be misreported as failures on `v3`, and static audits must not be represented as runtime verification.

## Owner-confirmed pricing design — not a defect

The removal of selected price levels from the material-unit table was an intentional owner decision. Those prices are to be derived from posted customer, supplier, and online transactions/history as appropriate. Do not restore the removed unit price columns merely to satisfy an earlier audit observation.

Required validation of the chosen design:
- Latest customer sale price is resolved from the correct customer's posted sales history.
- Latest supplier purchase price is resolved from the correct supplier's posted purchase history.
- Online-channel price is resolved from the correct online/channel transaction history.
- Draft, cancelled, reversed, deleted, and unposted documents do not contaminate the latest-price result.
- Company, material, unit/conversion, currency, tax, date, and transaction status are correctly scoped.
- A material with no qualifying history returns an explicit empty/default state, not another party's or another channel's price.
- Batch import/export retains all material units and the owner-approved unit fields; price history remains transaction-derived.
- Historical values removed from unit rows are not silently discarded if they are needed for audit or migration reconstruction.

## 1. Build and data-integrity blockers

### Reference-branch CI evidence
The inspected reference branch had:
- Windows CI run `51808599775`: failed before Windows tests could run, with 47 analyzer/build errors.
- Database parity run `51808599786`: 8 failures out of 186 tests (178 passed). Reported failures covered installment schema fixtures (`party_type`), two Material Card query expectations, barcode table search/print, tracked-file budget (1104 vs 1070), and PostgreSQL Boolean handling of `items.is_deleted`.
- Migrations 199, 200, and 203 intentionally remove selected unit/customer/supplier price fields and tiers. This is not classified as a defect because the owner explicitly chose transaction-derived pricing. The migration must still be reviewed for safe preservation of history, backups, and rollback.

These results belong to the reference branch and must be re-run against the exact current `v3` commit before treating them as current v3 failures.

### Current v3 CI evidence
The inspected v3 Windows CI run `51503661971` failed at the root project build. The compiler could not resolve `AccountingClassificationRequest`, `AccountingSourceKind`, and `AccountingTransactionNature` referenced by `app/SvcApp/ClsSrv.cs`. Later build and test stages were skipped. The branch subsequently received an engineering-index refresh commit; re-run CI after the compile fix.

### Execution order
1. Restore a clean Windows Release build with warnings-as-errors.
2. Run the full solution and focused integration harnesses.
3. Re-run SQLite and PostgreSQL schema/migration parity from fresh databases and from supported upgrade fixtures.
4. Prove backup/restore and migration rollback/recovery on copied company databases.
5. Only then run the WPF end-to-end click-through and installer test on a clean Windows machine.

## 2. Competitive feature gaps — prioritize by product value

Benchmark references: Microsoft Windows/Office/Excel/SQL Server/Defender/Teams/Dynamics 365/Power BI; Al-Ameen ERP v10; Phenix ERP v10; ERPNext; Odoo.

Do not blindly clone competitor menus. Classify each item as core ERP, optional module, vertical package, integration, or owner-side commercial decision.

### Core or high-value operational gaps to validate and close
- Permission templates and reusable role profiles.
- Document-level audit and verification, distinct from a generic activity log.
- Automated-report configuration and dependable scheduled task execution.
- Remote approvals only if a secure, auditable online service is deliberately funded; preserve offline local approval.
- Manufacturing reposting/recalculation controls and complete production/variance reports.
- Reusable helper phrases and terminology/glossary support where they materially reduce operator effort.
- Delivery management family where distribution customers are in the intended market: drivers, delivery charges, pickup orders, dispatch/search, driver cashbox settlement.
- External messaging and ecommerce connectors only with explicit provider, consent, retry, privacy, and offline-queue design.

### Vertical or commercial-scope candidates — not automatic release blockers
- Restaurant POS and restaurant operations.
- Payment-terminal integration (region/device/provider specific).
- Property management.
- Wholesale fabric-shop workflows.
- Workshop/maintenance verticals and specialized delivery workflows.
- Mobile POS and route distribution.

These should be staged as optional modules or market packages after core accounting, inventory, sales, purchasing, security, and reporting are dependable. No silent scope expansion.

## 3. Reporting and financial analysis

The reference audit records 97 `RptBase` report windows plus additional report windows. A central visual/filter pass is documented, but the inventory shows reports with zero native filters; the static audit does not prove every filter works against real data.

Required work:
- Audit each report against its actual business question and source tables.
- Add meaningful filters only where the underlying data supports them; do not add decorative or nonfunctional filters.
- Validate totals, opening/movement/closing balances, returns, tax, currency, zero-balance handling, and date boundaries.
- Ensure double-click/Enter navigates to the exact source document where one exists.
- Verify export/print uses the visible columns and filtered rows, and includes the applied-filter summary.
- Verify report windows remain read-only and expose only Preview, Print, and Close as the primary buttons.
- Validate General Ledger, Trial Balance, Balance Sheet, Income Statement, Cash Flow, AR/AP aging/statements, inventory valuation/movement, sales/purchases, tax, and manufacturing reports with seeded end-to-end datasets.
- Complete the Financial Analysis dashboard with drill-down, comparison periods, trend/variance, and role-gated access; normal users must not receive privileged management analytics unless explicitly permitted.
- Preserve offline reporting; online features may enrich but must not be prerequisites for local company reports.

## 4. Security and commercial release readiness

Current security documentation reports PBKDF2-HMAC-SHA512 with 600,000 iterations, versioned hashes, rehash-on-login, login lockout, security audit events, and parameterized SQL/allow-listed identifiers. These are positive foundations, not a substitute for a complete security review.

Priority improvements:
1. Review password policy. The documented 4-character minimum is a deliberate owner-approved usability setting, but it is below a modern enterprise baseline. Do not silently override that product decision. Present a stricter configurable policy (recommended 12-character minimum for new/changed passwords, long passphrases allowed, no arbitrary character-class rules) for explicit owner approval; retain existing hashes and avoid forced resets unless an approved migration policy is adopted.
2. Enforce MFA for privileged/remote access where supported; keep local/offline operation available with appropriate local controls.
3. Audit session lifecycle, privilege escalation, role changes, exports, backups/restores, company switching, and sensitive configuration changes.
4. Review file import/upload surfaces, archive extraction, path traversal, oversized files, formula injection in exports, and untrusted document handling.
5. Validate encryption at rest and in transit for PostgreSQL/network deployments, DPAPI/key storage, backup protection, license key custody, and secret rotation.
6. Add dependency/SBOM review, reproducible release artifacts, signed binaries/installer, and a documented vulnerability-response process.
7. Run threat modeling and independent penetration testing before enterprise security claims.

Owner-side commercial prerequisites:
- Authenticode signing certificate and secure signing process.
- Vendor license private-key custody and issuance procedure.
- Receiving/licensing server decision for online check-ins; local signed licenses must continue to work offline.
- Final EULA/legal review, support terms, backup responsibility, package/module scope, and pricing.
These are owner decisions or external prerequisites, not code defects to fabricate.

## 5. Architecture, UI, and Microsoft-quality gates

- Continue separating UI, application services, domain rules, and infrastructure; remove direct database access from view code incrementally.
- Keep one shared window shell for company database, theme, language, RTL/LTR direction, ownership, startup positioning, and foreground restoration.
- Use Excel-like editing consistently for entry grids while keeping reports read-only.
- Validate keyboard navigation, single-click editing, name lookup, row/column resizing, clipboard, undo/redo, print preview, and large-data performance on Windows.
- Use Microsoft Office/Excel as the interaction benchmark, Windows 11 as the desktop/windowing benchmark, SQL Server/PostgreSQL discipline for data integrity, Defender principles for protection, and Dynamics 365/Power BI for workflow and analysis.
- Compare ERP operations with Al-Ameen v10, Phenix v10, ERPNext, and Odoo using tested workflows, not menu counts.
- Preserve English-only source code, identifiers, comments, and exported column headers. Localized text belongs in resource files.

## 6. Definition of release evidence

A release candidate is not accepted until all of the following are attached to the exact commit:
- Windows Release build succeeds with warnings-as-errors.
- Full automated test suite passes; failed/skipped tests are explained.
- SQLite and PostgreSQL migration/parity suites pass.
- Accounting integration tests reconcile to expected balances and source documents.
- WPF click-through passes for startup, company creation, core transactions, reports, POS, backup/restore, permissions, RTL/LTR, theme, resizing, and window ownership.
- Clean-machine installer, upgrade, uninstall-data prompt, and offline activation tests pass.
- Security checks and signing verification pass.
- No release claim is based solely on a static source audit.

## 7. Working plan on v3

1. Fix the current v3 compile blocker and establish a green baseline.
2. Validate transaction-derived price lookups and migration safety; preserve the owner's pricing design.
3. Close high-priority accounting, inventory, sales, purchasing, and reporting correctness gaps.
4. Implement permission templates, document audit, scheduled task/report reliability, and manufacturing report/repost controls.
5. Strengthen security defaults and audit coverage without breaking offline-first operation.
6. Complete UI/runtime verification, installer, signing, licensing, and support readiness.

**Working rule:** Make focused, testable changes on `v3`; do not wholesale-merge `reduce-latest-2026-12-04`, create new branches, or open pull requests without owner approval. Update this document with commit references and test evidence as work progresses.
