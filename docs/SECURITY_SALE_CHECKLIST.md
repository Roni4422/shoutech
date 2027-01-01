# Security, licensing & distribution — sale-readiness checklist

Status date: 2026-12-25. Plain verdict: **not sale-ready** on the
security/distribution side yet. The code-side protections below are
implemented and guard-tested, but the external items (certificate,
obfuscator licence, servers, penetration test, lawyer-approved EULA)
and the clean-Windows proof are still owed. Nothing in this document
claims protection is complete; an offline desktop program can be
made expensive to attack, never impossible.

Settled owner decisions this checklist does not reopen: password
minimum 4 characters; offline signed local licence with no heartbeat
or time lock; demo limit 50 issued vouchers total (posted journal
vouchers + posted invoices), no time limit; telemetry / backup-to-vendor (max 2 copies, owner 2026-12-30) as an EULA condition; dongle module
licensing postponed until the ribbon windows are finished; the
vendor private key stays in the owner's offline custody and is never
recorded in the repo; bundled mini PostgreSQL is installed/activated
only by ShouTech employees, never the end user.

## Done in code (guard-tested; see tests/Kern.Tests/SecDistT.cs)

1. **Bundled PostgreSQL pinned**: PostgreSQL 17.12 (EDB Windows
   x64 build 17.12-1, `postgresql-17.12-1-windows-x64-binaries.zip`,
   SHA-256
   `a2cd8a774389347b70be7748ac4a37ef43cb6ee539c5fc3e85ae264b15e4a04c`,
   read from the official EDB `.sha256` sidecar beside the zip).
   `pkg/build-installer.ps1` verifies the hash before staging,
   refuses any other version or a mismatch, never reuses a
   previously staged `pkg\pgsql` folder unverified, and runs the
   staged `postgres.exe --version` to prove 17.12 before packaging.
   `pkg/THIRD-PARTY-NOTICES.txt` names the exact version and hash.
   Employee activation: the installer's unchecked post-install step
   **Activate bundled PostgreSQL (ShouTech employees only)** runs
   `--vendor-activate-postgres`; the installing employee sets the
   password, stored only as a DPAPI-protected blob under
   `%LOCALAPPDATA%\ShouTech\ERP\Settings`; without activation the
   wizard's bundled choice refuses (CO-3012). The customer never
   sets, sees, or changes that password.
2. **Password storage**: PBKDF2-HMAC-SHA512, 600,000 iterations,
   64-byte random salt, versioned hash format, constant-time
   compare, iteration bounds against tamper-driven CPU exhaustion,
   rehash-on-login. Minimum length 4 (owner decision), maximum 128,
   composition free; password-only sign-in additionally requires
   password uniqueness and a persisted throttle.
3. **Login lockout + security audit**: per-account failed count /
   locked-until persisted (default 5 attempts / 15 minutes),
   locked accounts refused before password verification, generic
   failure text that does not leak account existence; security
   audit log records LOGIN_SUCCESS / LOGIN_FAILURE /
   ACCOUNT_LOCKED / LOGIN_LOCKED / DATA_EXPORT events, never
   passwords.
4. **Encrypted resources and design files**: app-owned data ships
   encrypted in `ShouTech.stpk` (AES-256-GCM, decrypted in memory,
   plaintext deleted, fail-closed audit; docs/PROTECTION.md).
   Design files are AES-256-GCM encrypted, program-bound (not
   device-bound), each window type with its own exactly-three-letter
   extension (unique across window types, guard-tested), embedded
   target key checked on import, tampered/foreign files refused.
5. **Branch sync security**: per-branch keys (each at least 32
   characters, unique per branch, malformed/shared keys refuse
   startup), HMAC-SHA256 over timestamp.key.body with a 5-minute
   window and constant-time compare, per-IP failed-auth lockout
   (20 failures / 15 minutes) plus rate limiting, HTTPS required
   off loopback, public-port bind warns and refuses to start until
   explicitly acknowledged, VPN route refuses a public bind, and
   startup guidance requires VPN MFA/2FA (Windows built-in or
   router VPN only, never PPTP, L2TP not a default, IKEv2 with
   certificates or SSTP with SSL preferred) and SMB
   encryption/signing with no guest SMB.
6. **Installer robustness**: upgrade/repair in place with company
   data outside the program folder and untouched; **downgrade
   refused by Setup itself** (older setup over a newer install
   stops before touching anything, silent runs included, message
   in the four setup languages); only one Setup instance at a time
   (`SetupMutex`); legacy plaintext program files are deleted only
   after a successful install, so a cancelled or rolled-back
   upgrade leaves the previous installation intact (Inno rollback
   covers the replaced program files; re-running the same setup
   repairs); silent install refused without explicit
   `/ACCEPTEULA`; uninstall keeps company data by default (No is
   the default button, deletion needs a second confirmation, a
   silent uninstall never deletes data); a `-Sale` build refuses
   to proceed without Authenticode signing and the licensed
   obfuscator, and the template EULA blocks customer builds.
7. **Issue 41 audit/RBAC/export hardening** (see
   docs/SECURITY_THREAT_MODEL.md): LOGOUT, backup
   created/failed/restored/denied, PERMISSION_CHANGED (same
   transaction, changed codes named) and voucher-monitor
   ACCESS_DENIED now land in the hash-chained security log;
   the admin-only voucher monitor is refused at the query
   service, not only hidden in the ribbon; reading a permission
   matrix is privileged at the service; CSV/TXT formula
   injection is neutralized; workbook import refuses
   oversized/malformed files within stated bounds, localized
   in four languages. MFA/remote approval is an identified
   need awaiting the owner's channel decision (TOTP-local,
   server/branch approval, or Windows Hello) — not built, not
   claimed.
8. **Licensing shape**: offline signed local licence; demo permits
   50 issued vouchers total across posted journal vouchers and posted
   invoices, with no time limit. Drafts do not count; each posted
   invoice counts once because posting emits its accounting voucher.
   The signed usage counter is monotonic and the live journal count
   reconciles it, so deleting transactions cannot restore allowance.
   No heartbeat/time lock. Developer artifacts (dev folder, licence
   creator, developer licence) fail the packaging audit if they reach
   the publish output.

## Needs the owner / external parties (priority order)

1. **Authenticode certificate** (OV or EV, vendor legal name):
   without it every installer triggers SmartScreen warnings and
   there is no publisher identity or tamper evidence. Then build
   with `-Sign -Sale` and let SmartScreen reputation accumulate.
   Owner purchase + identity validation; the thumbprint is passed
   by environment variable, never committed.
2. **Lawyer-approved EULA**: replace the bracketed template in
   `pkg/EULA.txt` (vendor legal entity, jurisdiction, commercial
   terms, telemetry/backup-to-vendor condition, trial/licence
   terms) and confirm the repository-root Apache `LICENSE.txt`
   position. Customer builds already fail while brackets remain.
3. **Licensed obfuscator**: choose/configure a commercial .NET
   obfuscator for WPF, wire `SHOUTECH_OBFUSCATOR_CMD`, prove
   startup on Windows. Until then first-party IL is readable by
   decompilers — stated plainly, and `-Sale` refuses without it.
4. **Licence/backup server**: no receiving server exists yet, so
   online activation/check-in, telemetry/backup-to-vendor (max 2
   copies), auto-update, and the device-identity agent stay inert
   and excluded from customer packages. Needs server deployment,
   enrolment, privacy notice, and key-rotation procedure before
   any of it is enabled.
5. **Independent penetration test**: none has been performed.
   Scope at minimum: licence/trial enforcement, design-file and
   pack extraction cost, branch sync receiver (auth, lockout,
   replay), bundled PostgreSQL activation and ACLs, installer
   upgrade/downgrade/uninstall paths, backup encryption/recovery.
6. **Dongle module licensing**: postponed by owner decision until
   the ribbon windows are finished; do not start it as part of
   sale-readiness work before then.

## Needs clean-Windows proof (owner's Windows run is ground truth)

- Fresh install on a clean Windows 10/11 VM (no .NET runtime):
  wizard order, four languages, Arabic RTL, keyboard-only use,
  recorded installer language, company creation, first invoice.
- Bundled PostgreSQL: employee activation sets the password,
  bundled company opens/posts/reopens, switching to SQLite stops
  the server, unactivated wizard choice refuses with CO-3012,
  `pgsql` license file present, Settings/Database ACLs correct,
  and the staged server reports 17.12.
- Upgrade over the previous version (data intact, legacy plaintext
  gone), same-version repair, **cancel mid-install and confirm
  rollback leaves the previous installation runnable**, downgrade
  attempt refused with the localized message, second concurrent
  Setup refused.
- Uninstall answering No (data kept), Yes+Yes (data deleted),
  silent uninstall (data kept), silent install without/with
  `/ACCEPTEULA`.
- Trial/licence: unlicensed message; demo start; 49 issued documents
  still permits the next issuance, the 50th exhausts the demo, and
  the 51st is refused; posted journal vouchers and posted invoices
  share one counter; drafts do not consume it; valid licence import;
  no dev artifacts in the package.
- Signed build (once the certificate exists): SmartScreen
  behaviour, signature verification of every first-party binary
  and the setup exe, obfuscated build startup in all four
  languages.

Until the external items and the Windows proof above are done, the
honest status stays: protections implemented in code, distribution
not yet sale-ready.
