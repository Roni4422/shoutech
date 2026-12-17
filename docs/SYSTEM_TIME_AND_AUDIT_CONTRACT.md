# System Time and Operation Audit Contract

Status: implementation contract for the v3 workstream. This document describes required behavior; it is not a claim that every legacy write path is already instrumented.

## 1. One timestamp policy
- Persist event timestamps as UTC instants with explicit offset/precision (ISO 8601 round-trip or database UTC timestamp type).
- Render timestamps in the active company's configured time zone and current UI language; never rewrite stored UTC values when language, direction, or time zone changes.
- Keep a document's business date separate from immutable event timestamps. Backdating a document must not backdate its creation, edit, approval, posting, reversal, or deletion event.
- Every timestamped event records its time provenance: trusted network quorum, monotonic holdover from a trusted sample, or offline estimated/system clock. Unknown confidence must remain explicit.
- Store a monotonic event sequence/ID alongside timestamps where ordering matters; wall-clock time alone is not a safe total order when the clock is adjusted.

## 2. Required lifecycle events
Every business or administrative mutation must be auditable: create, edit, submit, approve, reject, post, reverse, cancel, allocate, soft-delete, restore, permanent-delete, import, export, reconcile, close/reopen period, change master data, change permissions, change security/licensing settings, and execute scheduled jobs.

Each event should include:
- Event ID and per-company sequence.
- Company/database identity and branch/terminal where applicable.
- UTC occurrence timestamp, time-source/confidence, and monotonic sequence.
- Actor/user ID, session ID, device ID, and operation/correlation ID.
- Entity/table/document identity and origin/reference.
- Action, outcome, and reason/details, with secrets and credentials excluded.
- Transaction correlation so a business mutation and its audit event commit or roll back together.

## 3. Application and session lifecycle
Record application process start, startup milestones, login success/failure, logout, company open/switch/close, POS terminal session open/close, background service/job start/end, and graceful application exit.

A process cannot reliably write an exit event after power loss, forced termination, OS crash, or process kill. Therefore:
- Persist a start/heartbeat checkpoint while running.
- On next startup, if a previous process/session has no matching clean-stop event, record an inferred UncleanShutdownDetected event with detection time and the last known checkpoint. Do not invent an exact shutdown timestamp.
- Write the graceful-stop event before disposing the audit/database services.
- A failed optional audit sink must never turn an ordinary offline accounting operation into a hard application outage; security-critical denials and transaction-coupled document events retain their stricter existing behavior.

## 4. Offline and reconciliation behavior
- Business operations continue offline.
- The event is committed locally with its time confidence and local monotonic ordering.
- When a trusted network time becomes available, update the current time anchor; never mutate old event timestamps.
- Do not merge or sort solely by local wall-clock time. Use event IDs, sequence, transaction IDs, and source metadata to resolve ordering.
- Duplicate synchronization must be idempotent.

## 5. Current implementation findings to close
- App.xaml.cs already records application exit-requested/completed lifecycle log entries and calls IAuditService.LogSystemStopAsync() during orderly shutdown.
- AppHost.Initialize() calls IAuditService.LogSystemStartAsync(), but this occurs at service initialization, not necessarily at the earliest process entry.
- App.xaml.cs starts trusted-time auto-refresh in OnStartup.
- DocEvents is a unified per-document event writer for selected high-leverage seams (create/modify/submit/approve/reject/post/reverse/cancel/allocate/access-denied), not yet proof that every ERP mutation is covered.
- EntBase currently assigns CreatedAt, DeletedAt, and ModifiedAt using DateTime.UtcNow; this bypasses the trusted-time provenance service and has no source-confidence/monotonic sequence fields.
- Existing session manager writes start/end text to the operational log, but those lines must be verified for structured timestamps and durable session IDs.
- The audit event row currently exposes a CreatedAt string; all providers and migrations must be verified for UTC semantics, precision, and consistent defaults.

## 6. Implementation and verification gates
Do not call this requirement complete until:
1. Every write path is inventoried and classified as transactional business audit, security audit, or operational telemetry.
2. A central time provider and event envelope are wired without making the Domain layer depend on WPF or network services.
3. All SQLite and PostgreSQL migrations preserve UTC precision and event metadata.
4. App/process/session lifecycle is recorded, including inferred unclean shutdown detection.
5. Offline operation, clock rollback/forward, daylight-saving/time-zone changes, forced kill, power-loss simulation, duplicate sync, and multi-company switching tests pass.
6. Coverage tests prove that each supported mutation emits exactly the required event and that rollback removes both mutation and its transactional audit event.
7. Build and full test suite pass on Windows for the current v3 head.
