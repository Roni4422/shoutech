# Date/time storage audit — 2026-12-18

Trigger: Microsoft.Data.Sqlite 10 breaking changes (GetDateTimeOffset
without offset assumes UTC; DateTimeOffset written to REAL is UTC;
GetDateTime with offset returns UTC). Pre10TimeZoneHandling switch
is NOT used and must not become the permanent fix.

Findings:
- No code calls SqliteDataReader.GetDateTimeOffset/GetDateTime;
  no Pre10TimeZoneHandling anywhere in source. The breaking
  reader paths are not exercised.
- Timestamps are stored as ISO text: UTC instants with "O"/"Z"
  format (created_at, audit chain, schedules, trial, backup
  ExportedAtUtc) or Unix seconds (security, POS sync, check-in).
  A few legacy columns store UTC text without offset
  (yyyy-MM-dd HH:mm:ss from DateTime.UtcNow) — consistent UTC,
  display must treat them as UTC, never local.
- Business dates (invoice/doc dates, report ranges) are local
  calendar dates stored/compared as yyyy-MM-dd text; no timezone
  conversion is applied, so no 3-hour Kuwait shift can move an
  invoice to the previous day.
- PostgreSQL: same text/ISO convention via shared SQL; parity
  checks cover schema, live PostgreSQL run still owed.
Guard: Kern.Tests DateTimeStorageGuards (no Pre10 switch, no
GetDateTimeOffset, Kuwait round-trip of a business date).

## 2026-12-25 — one clock, UTC, tamper protection (Man)

Trigger: "review date, time and UTC; they must be the same time,
and protect them from tampering."

Audit found the 2026-12-18 assumption incomplete: no central
clock (541+ DateTime.Today, 62 local Now, 166 UtcNow reads in
app/src), Company.TimeZone decorative with a silent
Asia/Damascus default, PostgreSQL sessions not pinned to UTC
(timestamptz text and now()::text defaults followed the server
zone, unlike SQLite CURRENT_TIMESTAMP), and the rollback guard
consulted only by the license-file provider, written only on a
usable license, with a plain-text fallback that accepted a
forged timestamp replacing the DPAPI file.

Implemented contract (AppClock, src/Dom/NumFmt.cs):
- Instants are UTC: storage, audit, license, trial, lockout,
  sync HMAC timestamps, expiry. Canonical text is ISO-8601 Z.
- Business dates are calendar dates in the COMPANY time zone,
  derived once from the same UTC instant; every window agrees
  on "today" whatever the device zone is. Company zone resolves
  explicit zone -> tax country -> country (migration 215
  companies.time_zone); empty falls back to the device zone,
  never a hardcoded foreign zone. The Damascus default is gone.
- All 784 direct wall-clock reads in app/src/svc now go through
  AppClock (guard test forbids new direct reads). Idle/auto-lock
  and sync rate-limit/lockout windows use monotonic time, so a
  clock change can neither trigger nor defeat them.
- PostgreSQL sessions are pinned to UTC centrally
  (GuardedPgConnection + connection preparation + direct
  NpgsqlConnection sites + svc), so timestamptz text matches
  SQLite UTC text for the same instant on any server zone.
- Tamper protection: persisted high-water mark in two
  DPAPI-protected copies (marker + checksum; plain forgery is
  tamper evidence once the protected format exists, legacy plain
  values upgrade once), ratchet writes only, atomic replace,
  plus an in-database copy (migration 215 clock_guard) observed
  at company open. Observed at startup and every entitlement
  refresh, not only license-file validation. Effective time =
  max(wall, high-water, anchor + same-boot monotonic elapsed)
  beyond a 10-minute correction tolerance; rollback and
  same-boot forward jumps are logged. Branch sync already
  rejects HMAC timestamps >300s from receiver time.

Honest limits: an offline desktop cannot prove true time and a
determined owner/admin can delete every guard copy (indistinguishable
from a fresh install); the defense makes rollback useless and
tampering evident, it does not make the program uncrackable.
Signed server time remains the authority when online. Historical
PostgreSQL TEXT timestamps written under a non-UTC session zone
cannot be re-interpreted safely and were not rewritten.
Windows visual proof and live PostgreSQL proof remain Man's /
CI's; Linux cannot open WPF or run Kern.Tests here.
