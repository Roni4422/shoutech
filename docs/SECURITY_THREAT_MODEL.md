# Security threat model — issue 41 (security, permissions, audit, backup)

Status date: 2026-12-25. Plain verdict: **not sale-ready** on the
security side until the external items at the end are done by their
owners. This document is the issue-41 acceptance record: threats
with severity and mitigation, what was fixed in code, what remains
as residual risk, and the exact external actions still owed.
Nothing here claims protection is complete; an offline desktop
program can be made expensive to attack, never impossible.

Settled owner decisions this document does not reopen: password
minimum **4 characters** (composition free, maximum 128); offline
signed local licence, no heartbeat/time lock; trial 15 days or 100
journal vouchers; telemetry/backup-to-vendor (max 3 copies) as an
EULA condition; dongle module licensing postponed until the ribbon
windows are finished; bundled mini PostgreSQL installed/activated
only by ShouTech employees; branch sync by secure API, never a
direct remote database; VPN only Windows built-in or router
built-in, never PPTP.

## Assets and trust boundaries

- Company data (SQLite file or bundled PostgreSQL) on the user's
  device; branch databases syncing to the main branch's device.
- Credentials: user password hashes, branch sync keys, backup
  package key (DPAPI), STEI signing key, bundled-PostgreSQL
  password (DPAPI), licence signing (vendor private key offline).
- Integrity of posted accounting: journal, stock, ledgers, audit
  logs. Availability: backups and restore.

Boundaries: (1) unauthenticated person at the login window;
(2) authenticated low-privilege user; (3) person with filesystem
access to the device/profile; (4) network attacker against the
branch-sync receiver; (5) recipient of exported files (Excel/CSV,
design files, backup packages); (6) supplier of imported files.

## Threats, severity, mitigation (implemented unless stated)

| # | Threat | Severity | Mitigation in code |
|---|--------|----------|--------------------|
| T1 | Password guessing at login | High | PBKDF2-HMAC-SHA512, 600,000 iterations, 64-byte salt, versioned format, constant-time compare, iteration bounds vs tamper-driven CPU exhaustion, rehash-on-login; per-account lockout 5 attempts / 15 minutes persisted in DB, locked refused before verification, generic failure text; password-only sign-in requires uniqueness + persisted throttle. Minimum 4 characters is the owner's settled decision — the lockout, not length, is the guessing defence. |
| T2 | Privilege escalation by a signed-in user | High | RBAC at UI **and** service boundaries: role grants ∪ template grants ∪ per-user allows − per-user denies (deny wins, administrators included); administrator role gets the catalog except explicit denies; permission administration requires administrator + SYS.PERMISSIONS.MANAGE, template administration administrator + SYS.PERMISSION_TEMPLATES.MANAGE, reading a permission matrix, explaining a user's grants, and reading permission templates/catalog/company users administrator + the matching right at the service (issue 41); administrator permissions cannot be edited from the user editor; the admin-only voucher monitor is refused in ribbon, route, window **and** the query service (issue 41), denial audited; backup create/restore/verify each require their BACKUP.* right in the service. |
| T3 | Silent tampering with history | High | Both audit streams (security_audit_log, sau_document_events) are SHA-256 hash-chained (migration 179): sequence + previous hash reserved under the head-row lock inside the writer's transaction; edit/delete/truncate/fork all detected by verification; legacy pre-179 rows reported, never counted as proven. Journal reversal is a compensating linked entry, never a silent edit. |
| T4 | Audit gaps (who did what) | Medium | Chained log covers login success/failure/lockout, export/import and their denials, posting/reversal/bin/restore document events, permission-template changes, and — added by issue 41 — **LOGOUT, BACKUP_CREATED/CREATE_FAILED/RESTORED/RESTORE_FAILED/DENIED, PERMISSION_CHANGED (actor, target, changed codes, same transaction as the change), ACCESS_DENIED for the voucher monitor**. Passwords/secrets are never written. |
| T5 | Backup theft / unrestorable backup | High | AES-256-GCM encrypted, signed packages; secret columns redacted by name (password/secret/private_key/api_key/token/credential/cert_ref), identity tables (users/roles/permissions) never exported; restore drill at creation (SQLite: real restore into a throwaway migrated DB, integrity + foreign-key checks, control totals vs package and source; a package that cannot restore is not retained); retention rotation keeps the newest N (clamped 1–1000) and prunes only after the new package proves restorable; recovery-key export for a new Windows profile, corrupt/wrong-profile key refused loudly, never silently replaced. PostgreSQL creation keeps the simulation check — a throwaway database needs CREATEDB the employee-managed server does not grant (named gap). |
| T6 | Malicious imported file | Medium | Dataset import is permission-gated and classified (a spreadsheet upsert bypasses posting engines, so full-package completeness is validated before any row is written); STEI packages must be signed by a trusted/pinned key — self-signed refused and audited; issue 41 adds workbook bounds (file ≤128 MB, worksheet/shared-strings ≤256 MB uncompressed, ≤1,000,000 rows, ≤1024 columns, ≤100,000 chars/cell) with a localized refusal, closing zip-bomb / giant-column allocation freezes; workbook XML is parsed with DTDs prohibited and no resolver (no entity expansion or external entities). |
| T7 | Exported file attacks its recipient | Medium | XLSX cells are inlineStr, never formulas; issue 41 neutralizes CSV/TXT formula injection (leading `= + - @` after spaces gets an apostrophe prefix; genuine numbers untouched so exact decimals/negatives round-trip). Design files are AES-256-GCM, program-bound, exactly-three-letter extension per window type, tampered/foreign refused. App resources ship encrypted (AES-256-GCM pack, decrypted in memory). |
| T8 | Branch-sync network attack | High | Per-branch keys (≥32 chars, unique, malformed/shared refuse startup), HMAC-SHA256 over timestamp.key.body, 5-minute window, constant-time compare, per-IP failed-auth lockout (20/15 min) + rate limiting, HTTPS required off loopback, public-port bind warns and refuses until acknowledged, VPN route refuses a public bind, guidance requires VPN MFA/2FA (IKEv2 certificates or SSTP/SSL; never PPTP, L2TP not a default) and SMB encryption/signing, no guest SMB. |
| T9 | Installer / supply chain | Medium | Bundled PostgreSQL pinned 17.12 with SHA-256 verified before staging, mismatch/other version refused, staged server version proven; downgrade refused by Setup itself, one Setup instance, legacy plaintext deleted only after successful install (rollback leaves the previous install runnable), silent install refused without /ACCEPTEULA, uninstall keeps data by default; a `-Sale` build refuses without Authenticode signing and the licensed obfuscator, template EULA blocks customer builds. |
| T10 | Session left open | Medium | Per-user auto-lock preference (idle minutes, clamped 0–480) in the main window; logout clears session, loaded permissions and company context; permission set is per company database and dropped on company switch. |
| T11 | Secrets in logs/database | Medium | No log call carries passwords/tokens/connection strings (audited by grep in issue 41); audit details never include secrets; DPAPI protects the backup key and bundled-PostgreSQL password; vendor licence private key never in the repo. |
| T12 | Licence/trial bypass | Medium | Offline signed licence, trial limits, dev artifacts fail the packaging audit. Residual: without obfuscation/signing (external items) IL is readable — stated plainly, never claimed otherwise. |

## Benchmark comparison (design reference, own identity kept)

- **Microsoft (Dynamics 365 Business Central / Entra)**: role-based
  permission sets, change log, approval workflows, MFA via Entra.
  ShouTech matches permission sets (roles + templates + per-user
  overrides with deny-wins, which BC permission sets do not have)
  and goes further with hash-chained audit; it does **not** match
  Entra MFA/conditional access — an offline desktop program has no
  identity provider, which is exactly the MFA gap below.
- **ERPNext**: role permissions per DocType, document versioning,
  user permissions. ShouTech's per-document DOC keys + generic
  fallback and explicit-deny subtraction cover the same ground;
  versioning there is prunable and unchained, ShouTech's chain is
  tamper-evident.
- **Odoo**: groups, record rules, chatter. Record-level rules
  (own-records-only) exist in ShouTech where the cycle needs them
  (e.g. POS search scope); a general record-rule engine is not
  built and is not claimed.
- **Al-Ameen / Phenix (local benchmarks)**: user permissions and
  audit exist; ShouTech's chained audit, restore-drill-at-creation
  and service-boundary RBAC are the differentiators, kept in
  ShouTech's own windows and naming.

## MFA and remote approval — identified need, not built

MFA/remote approvals **cannot be fabricated internally**: they need
an identity channel the product does not yet have. Decision needed
from the owner, in order of fit for an offline-first desktop ERP:
(1) TOTP authenticator codes verified locally (no server; secret
stored DPAPI/encrypted; recovery codes) for administrator login
and for sensitive approvals (permission change, backup restore,
period reopen); (2) remote approval through the future
licence/backup server or the branch-sync channel (approver device
signs the request) — depends on the external server item;
(3) Windows Hello / platform credential as a second factor on the
device. Until the owner chooses, the compensating controls are
lockout, auto-lock, admin-only sensitive windows and the chained
audit. VPN MFA/2FA for branch access is already required by the
sync guidance (T8).

## Residual risks (accepted until external items land)

- Unsigned installer: SmartScreen warnings, no publisher identity.
- Unobfuscated IL: licence/design/pack extraction is a matter of
  effort, not impossibility.
- No independent penetration test has been performed.
- No clean-device restore proof yet (drill proves the package
  restores into a throwaway DB here; a fresh Windows profile +
  recovery key on another device is still owed).
- PostgreSQL backup creation uses simulation validation, not a
  real throwaway-database drill.
- A person with the unlocked Windows profile and the database file
  can read company data; the program cannot defend its own device.
- Audit chain proves tampering after the fact; it cannot stop a
  database administrator from rewriting the whole chain and head
  together — external anchoring (server) is the future answer.

## External blockers — exact owner action (none claimed done)

1. **Authenticode certificate** — owner purchases OV/EV in the
   vendor legal name, completes identity validation, passes the
   thumbprint by environment variable (never committed), builds
   `-Sign -Sale`.
2. **Lawyer-approved EULA** — owner/lawyer replaces the bracketed
   template in `pkg/EULA.txt` (entity, jurisdiction, commercial
   terms, telemetry/backup-to-vendor condition, trial/licence
   terms) and confirms the root Apache `LICENSE.txt` position.
3. **Licensed obfuscator** — owner chooses/licences a commercial
   .NET obfuscator for WPF, wires `SHOUTECH_OBFUSCATOR_CMD`,
   proves startup on Windows in four languages.
4. **Licence/backup server** — owner deploys the receiving server
   (online activation/check-in, telemetry/backup-to-vendor max 3
   copies, auto-update, device identity, audit anchoring, remote
   approval channel) with enrolment, privacy notice and key
   rotation before any of it is enabled.
5. **Independent penetration test** — owner commissions it; scope
   at minimum: licence/trial enforcement, design-file and pack
   extraction cost, branch-sync receiver (auth, lockout, replay),
   bundled PostgreSQL activation and ACLs, installer
   upgrade/downgrade/uninstall, backup encryption/recovery,
   permission boundaries in this document.
6. **Clean-device restore proof** — owner, on a clean Windows
   device/profile: install, import recovery key, restore a backup
   taken on another device, open the company, post, reopen.
7. **MFA/remote approval decision** — owner chooses TOTP-local,
   server/branch-channel approval, or Windows Hello (above), then
   it is built; until then it is a named gap, not a feature.
8. **Dongle module licensing** — postponed by owner decision until
   the ribbon windows are finished; do not start it here.
# Issue 41 — security/permissions/audit/backup (2026-12-31)

## Research / comparison first
- OWASP (desktop/storage guidance): sensitive data at rest must be
  encrypted with authenticated encryption; plaintext local files are
  exposure (CWE-312/313); tampering must fail closed, never reset a
  control to a permissive default.
- Microsoft DPAPI (CryptProtectData): opaque protected blob with a
  MAC; tampering makes unprotection fail; caller must treat failure
  as security-relevant, not recover to a default.
- ERPNext/Odoo role models were compared in earlier stages; service-
  boundary RBAC + audit already implemented and guarded (Perm harness).

## Gap found and fixed
The standalone tools wrote opaque-named state as **plaintext JSON**:
`sup.stc` (support messages), `att.stc` (activation attempt lockout —
editable to reset it), `demo.stc`, and `tol.stc` config read plaintext.
All now go through `ToolState`: AES-256-GCM `StCont` KindLocalState,
legacy plaintext read once and rewritten encrypted, tampered
container fails closed (lockout stays locked, config empty, support
history empty rather than granting anything).
Residual old names closed: ShFix reads encrypted `n.stc` via `SecSt`
(not `error-index.json`), Reset fixture and SelfChk label use `e.stc`.
Support attaches the readable mirror `log.log`; `e.stc` stays encrypted
on disk and is never sent readable.

## External / owed (not internally solvable)
Authenticode signing certificate, lawyer EULA review, vendor
key/server, licensed obfuscator, independent penetration test,
MFA/remote approval with a real server, Windows + live PostgreSQL
backup/restore drill, Man's Windows run. Issue 41 stays open until
that evidence exists; verdict remains not sale-ready.
