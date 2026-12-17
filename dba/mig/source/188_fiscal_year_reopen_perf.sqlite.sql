-- 188 - Fiscal-year reopen (compensating reversal of year close) +
-- large-database hot-path indexes (SQLite).
-- Year close was terminal: trg_prevent_year_reopen refused every
-- is_closed 1 -> 0 flip, so a mistaken close (or a closing entry
-- that must be reversed) had no audited way back. Mirror the
-- period-reopen design (migration 148): fiscal_year_events is the
-- state-change ledger; the audited reopen path writes a REOPEN row
-- with a mandatory reason in the same transaction as the flip, and
-- the trigger allows the flip only when the year's LATEST event is
-- that REOPEN row recorded at/after closed_at. Direct updates stay
-- refused. Periods are NOT reopened by a year reopen; each period
-- still needs its own audited reopen before anything can post.
-- Indexes: party-ledger as-of tie-outs (AR/AP reconciliation scan
-- company+kind+date) and cheque sharing counts by journal entry.
CREATE TABLE IF NOT EXISTS fiscal_year_events (
    event_id       INTEGER PRIMARY KEY AUTOINCREMENT,
    fiscal_year_id INTEGER NOT NULL,
    company_id     TEXT    NOT NULL,
    event_type     TEXT    NOT NULL CHECK (event_type IN ('CLOSE','REOPEN')),
    actor          TEXT    NOT NULL,
    reason         TEXT    NULL,
    recorded_at    TEXT    NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);
CREATE INDEX IF NOT EXISTS ix_fiscal_year_events_year
    ON fiscal_year_events (fiscal_year_id, event_type, recorded_at);

DROP TRIGGER IF EXISTS trg_prevent_year_reopen;
CREATE TRIGGER trg_prevent_year_reopen
BEFORE UPDATE OF is_closed ON fiscal_years
WHEN OLD.is_closed = 1 AND NEW.is_closed = 0 AND NOT EXISTS (
        SELECT 1 FROM fiscal_year_events e
        WHERE e.fiscal_year_id = OLD.fiscal_year_id
          AND e.event_type = 'REOPEN'
          AND e.recorded_at >= COALESCE(OLD.closed_at, '')
          AND e.event_id = (SELECT MAX(e2.event_id) FROM fiscal_year_events e2
                            WHERE e2.fiscal_year_id = OLD.fiscal_year_id))
BEGIN
    SELECT RAISE(ABORT, 'Closed fiscal years cannot be reopened through direct database updates');
END;

CREATE INDEX IF NOT EXISTS ix_party_ledger_company_kind_date
    ON party_ledger (company_id, party_kind, entry_date);
CREATE INDEX IF NOT EXISTS ix_cheques_company_journal
    ON cheques (company_id, journal_entry_id);
