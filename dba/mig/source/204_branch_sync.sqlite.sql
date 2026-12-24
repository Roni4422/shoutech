-- 204 - Man 2026-12-24: multi-branch sync. The central receiver
-- runs on the main-branch device (svc SyncApi, HTTPS + HMAC) and
-- stores every accepted branch POS document once, keyed by the
-- checkout idempotency key, so consolidated branch reporting is a
-- query over sync_received and redelivery can never double-count.
-- sync_master_state holds the branch-side down-sync cursor for
-- master data / prices / customers pulled from the centre.

CREATE TABLE IF NOT EXISTS sync_received (
    idempotency_key TEXT PRIMARY KEY,
    payload_sha256 TEXT NOT NULL,
    company TEXT NOT NULL DEFAULT '',
    branch_name TEXT NOT NULL DEFAULT '',
    warehouse_name TEXT NOT NULL DEFAULT '',
    device_id TEXT NOT NULL DEFAULT '',
    event_kind TEXT NOT NULL DEFAULT '',
    doc_no TEXT NOT NULL DEFAULT '',
    doc_date TEXT NOT NULL DEFAULT '',
    currency TEXT NOT NULL DEFAULT '',
    grand_total NUMERIC NOT NULL DEFAULT 0,
    paid_amount NUMERIC NOT NULL DEFAULT 0,
    payload TEXT NOT NULL,
    received_at TEXT NOT NULL DEFAULT (datetime('now'))
);

CREATE INDEX IF NOT EXISTS ix_sync_received_branch_date
    ON sync_received (company, branch_name, doc_date);

CREATE TABLE IF NOT EXISTS sync_master_state (
    state_key TEXT PRIMARY KEY,
    state_value TEXT NOT NULL DEFAULT '',
    updated_at TEXT NOT NULL DEFAULT (datetime('now'))
);
