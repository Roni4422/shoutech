# ShouTech ERP — Enterprise Security Controls (Phase 4)

This document describes the security controls implemented in Phase 4
(now on `reduce-latest-2026-12-04`, synchronized to `reduce`), how an operator configures them
for production, and the honest remaining backlog. It complements
`docs/usr.md` and `docs/ACCOUNTING_CHART_PERIODS_YEAR_CLOSE.md`.

## v3 release-readiness delta (2026-12-15)

The security work below describes implemented controls, but several
commercial deployment dependencies remain open. In particular, the
native dongle provider is not productized:

- `EntitlementService` orders providers as Dongle → LicenseFile →
  Online → Trial → DevMode.
- `DongleProbe` calls `SecEngInterop.ST_IsDonglePresent`, but the
  current native `sec/src/dongle.cpp` is only a shell and
  `sec/src/license.cpp` does not implement signed dongle-session
  validation. The native license test deliberately expects the
  dongle challenge to return `not_implemented`.
- `DongleProvider.TryLoadAsync` therefore returns no entitlement
  and falls through. A dongle-bound license cannot be treated as
  operationally supported until HID serial acquisition, challenge /
  response verification, signed entitlement decoding, and the native
  DLL packaging are implemented and validated against real issued
  hardware.
- The file-based signed license path exists, but it is not a substitute
  for the requested primary dongle workflow where a customer license
  is bound to a dongle.
- The client-side local backup package exists; vendor-server upload is
  separately tracked in `TELEMETRY_BACKUP_STUDY.md` and remains open.

Do not advertise dongle activation or remote backup as production-ready
until those end-to-end dependencies are delivered. The remaining
security controls below should still be reviewed against the active
`v3` source, not the historical branch label in this document.

## 1. Authentication hardening

### Password storage (verified, unchanged)
- `PwdHash` (app/SvcApp/Auth.cs): PBKDF2-HMAC-SHA512, 64-byte random
  salt, **600,000 iterations** (above current OWASP guidance for both
  PBKDF2-HMAC-SHA256 at 600k and PBKDF2-HMAC-SHA512 at 210k).
- Hashes are stored versioned (`v1$PBKDF2-SHA512$<iterations>$<hash>`); Verify
  honors the stored iteration count (bounded 100k–2M to prevent tamper-driven
  CPU exhaustion) and compares with `CryptographicOperations.FixedTimeEquals`.
- **Rehash-on-login (Phase 4):** After a successful database sign-in, a stored hash
  below the current work factor is transparently rehashed (same transaction
  as the lockout reset).

### Login lockout (migration 029)
- `users.failed_login_count` + `users.locked_until` (SQLite + PostgreSQL).
- Limits from configuration: `Security.MaxLoginAttempts` (default 5) and
  `Security.LockoutDurationMinutes` (default 15) in cfg/appset.json.
- Enforced on all database sign-in paths. Locked accounts refused before
  password verification.

### Security audit trail (migration 029)
- Table `security_audit_log`. Events: LOGIN_SUCCESS, LOGIN_FAILURE,
  ACCOUNT_LOCKED, LOGIN_LOCKED, DATA_EXPORT, DATA_EXPORT_DENIED.
- Passwords are never written to the audit log.

### Password policy
- Company administrator passwords require **at least 4 characters** and allow
  up to 128 characters. The user chooses the composition freely: letters,
  digits, symbols, spaces, or any combination. No uppercase/lowercase/digit/
  symbol mixture is required.
- Enforced centrally by `PwdPolicy.ValidateConfigured` before hashing or
  persistence. Passwords shorter than four characters or longer than the
  configured maximum are rejected. Existing configuration files are normalized
  to the four-character floor when loaded; existing stored password hashes are
  not invalidated and users are not forced to reset their passwords.
- Product decision: minimum length is **4** for usability (not the OWASP
  8-character baseline). Operators who need a stricter floor can raise
  `PasswordPolicySettings.MinLength` in configuration; the product default
  stays at 4.
- Not applied to the DatWin dataset-package password (separate rule in UI).

## 2. Secrets management

- Production secrets must come from environment variables or SecEng/DPAPI —
  never from files committed to the repo.
- Relevant variables: `SHOUTECH_CONNECTION_STRING` / `SHOUTECH_DB_CONNECTION`,
  `SHOUTECH_DB_PROVIDER`, `SHOUTECH_PG_SSLMODE`, `SHOUTECH_WEBHOOK_SECRET`.

## 3. SQL identifier safety

Values are parameterized; identifiers are shape-gated and allow-listed via
`SqlIdentifier` before use in dynamic SQL.

## 4. Remaining backlog (honest)

- Formal ISO 27001 / SOC 2 programs are not claimed.
- Password policy product default: minimum **4** characters, maximum 128, no
  character-class requirements unless explicitly enabled by the operator.
- Continuous security review of new UI surfaces that accept file uploads.

---

*Aligned with docs/IntlStd.md. Password length
default is the owner-approved product minimum (4), not a claim of OWASP
baseline compliance on that single control.*
