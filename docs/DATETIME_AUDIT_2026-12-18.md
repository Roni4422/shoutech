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
