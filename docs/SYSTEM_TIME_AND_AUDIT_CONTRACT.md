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

## 7. Historical operation context in the main status bar
- The main status bar already shows the active company, signed-in user, database, and the live current date/time. Preserve those identity fields and the existing shell layout.
- When the user opens or navigates to a historical business operation/document, show that selected operation's recorded occurrence date and time in the date/time area of the status bar, beside the company and user identity fields.
- The displayed historical timestamp must come from the immutable audit/event timestamp for the selected operation, not from the document's editable business date and not from the workstation's current clock.
- Make the mode unambiguous: distinguish the selected operation's timestamp from the live clock (for example, a localized “Operation time” label or equivalent accessible tooltip). When no historical operation is selected, restore the live clock.
- When the user changes the selected record, navigates to another operation, closes the historical window, or returns to the dashboard, refresh the status bar context immediately and safely. Multiple open windows must not overwrite one another unpredictably: the active/foreground operation window determines the displayed historical context.
- If a record has no trustworthy event timestamp (legacy/imported data), show an explicit unavailable/legacy indication; never substitute the current time or silently treat a business date as an event timestamp.
- Format the timestamp using the active company time zone and current UI language/date-time preferences, while retaining the stored UTC instant unchanged.
- The status-bar historical context is a display feature only; it must not change the record, audit trail, or current system-time anchor.

## 8. Verification gates for status-bar behavior
1. Verify the live clock remains visible when no historical operation is active.
2. Verify opening an older document shows its immutable event timestamp, even when its business date was backdated.
3. Verify moving between records and switching active windows updates the timestamp to the active record only.
4. Verify closing the historical window restores the live clock.
5. Verify company switching, language/direction changes, and company time-zone changes re-render the same UTC instant correctly without mutating it.
6. Verify legacy records without event timestamps never display a fabricated timestamp.

## 9. Scope: every data-entry window
This behavior applies to **all data-entry and transaction-entry windows**, not only a selected subset of document screens. This includes every sales, purchase, return, inventory, warehouse, cash/bank, receipt/payment, journal, reconciliation, HR, manufacturing, POS, and master-data entry window, plus any future entry window added to the application.
- Use one shared shell/status-context contract rather than implementing different timestamp rules in individual windows.
- Each entry window must publish its currently selected/loaded record context (record identity and immutable event timestamp, where available) to the shared status-context service when it becomes active or changes its selected record.
- The active entry window is authoritative. A background or inactive window must never replace the timestamp shown for the foreground window.
- New/unsaved records show the live clock, clearly distinguished from a saved record's historical event time. After save, refresh the displayed event time from the committed audit record.
- When a saved record is reopened, loaded from search, or navigated through previous/next controls, show its recorded event time. For edits, the status area should identify the relevant event being shown (such as last modified or posted time) and must not conflate creation time with modification time.
- Provide consistent behavior for windows deriving from BaseWin and windows deriving directly from Window; central window activation/context wiring must cover both.
- A window that cannot supply a trustworthy event timestamp must explicitly report that the timestamp is unavailable; it must not fall back to the business date or current workstation time as though either were the historical event time.

## 10. Status-bar implementation progress (v3)
The first shared UI layer is now present:
- `OperationStatusContext` holds the selected record event timestamp for the foreground window and rejects updates from inactive windows.
- The global window-loaded hook attaches activation/close tracking for both `BaseWin` windows and windows deriving directly from `Window`.
- `BaseWin.SetStatusOperationTime` is the common entry-window API for publishing the immutable UTC event time after record load/navigation/save.
- The main shell status bar switches between localized live-time and record-time labels; returning to the shell restores the live clock.
- English, Arabic, French, and Turkish labels have been added.

This is infrastructure, **not yet proof of complete all-window data integration**. Each entry window's load, previous/next navigation, successful save, and record switch must call the common API with the correct event timestamp. The active-window routing is centralized, but legacy screens have not all been audited and wired yet. The current formatter uses the workstation local time zone; company-specific time-zone resolution must be connected before claiming the company-time-zone requirement complete. Windows CI is required before accepting this change.
