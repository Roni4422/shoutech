# Sale-readiness phase — 2026-12-09

Comparison first, then the chosen ShouTech pattern. Benchmarks:
Al-Ameen 10, Phenix 10, Sahli Soft (local evidence in
`docs/SUPERIORITY_2026-12-09.md`; public automation detail for
Phenix/Sahli is thin and is not overclaimed), Microsoft
(Business Central job queue/report inbox, Finance workspaces,
Windows 11 appearance/accessibility, Office dialogs), and strong
global ERP patterns (ERPNext/Odoo scheduled reports and role
homes, Power BI subscriptions, QuickBooks/Xero confirmation and
theme practice). No protected window, code, or text was copied.

| Part | Benchmark pattern | ShouTech choice |
|---|---|---|
| Migration safety | Fail-closed checksum manifests, advisory locks, refuse unknown schema (mature desktop/server upgraders) | Manifest validated before opening the database; PostgreSQL advisory lock / SQLite lock file; unknown applied migrations rejected in app and standalone migrator |
| Sale package | Installer license page, no inert phone-home client in customer builds | Bilingual EULA template in Inno Setup, customer build fails on bracketed items, `StDevId` excluded by default |
| Dialogs | Office/Windows: verb buttons, safe default | One central dialog service; every Yes/No confirmation routed through it, destructive verbs named, Cancel focused |
| Appearance | Windows 11 Light/Dark/System + high contrast always wins | Central theme tokens, system following, DWM dark title bars, schedule tints preserved |
| AI assistant | Computed answers, proposals before posting | Amount/period/intent parsing fixed, currencies never mixed, answers localized in four languages |
| Automation | Business Central job queue + report inbox + log; Power BI named subscriptions | Schedule → generate → held outbox with preview/approve/reject → run log; no external sending, no credentials, recipients stored only |
| Role Center | Business Central role centers, Finance workspaces | Separate window, saved job profile, permission-gated cues, recent documents; main-window landing untouched |
| Help | Al-Ameen-scope in-app help, task-based guides | Original F1 sections for scheduled reports, Role Center, AI, appearance/dialogs |

## Pillars

- UI: `RptSchWin` (schedules/runs/outbox), `RoleWin`, ribbon
  entries in Reports and Tools, bottom buttons (six maximum,
  More menu for the rest), central styles/tints, RTL through the
  shell context.
- Database: migration 158 in SQLite and PostgreSQL
  (`report_schedules`, recipients, runs with idempotency key,
  held outbox + files with SHA-256, role profiles/assignment),
  checksum manifest updated.
- Linking: scheduler loop starts with the main window and always
  filters by the current company; one catch-up run per schedule.
- Posting: none — report generation never posts and never sends;
  approval only stamps the held item.
- Persistence: every editor field saves; profile assignment saves
  per user/company.
- Reports/permissions/audit: seven new permissions seeded for
  administrator/user/viewer; run log and approve/reject audit.
- Localization/help: four-language keys for dialogs, theme, AI
  answers/periods, scheduled reports, and Role Center; F1 aliases
  and guide sections 44–47.

## Evidence and limits

Recorded in the phase report to the owner: local build result,
migration check, fresh/upgrade/rerun SQLite evidence, and CI on
both branches. Still owed: Windows visual/click-through proof,
clean-machine installer proof, live PostgreSQL, printer/POS
proof, lawyer-reviewed EULA, signing certificate, vendor-key
custody, support/pricing/hosting decisions, and a pilot customer.
The program is therefore not yet ready for sale.
