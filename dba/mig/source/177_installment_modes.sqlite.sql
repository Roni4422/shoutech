-- 177 - Add persisted installment operation modes and manual independent payments.
-- Existing plans remain legacy-unlinked until an operator verifies their source.
ALTER TABLE installments ADD COLUMN mode TEXT NOT NULL DEFAULT 'LegacyUnlinked';

CREATE TABLE installment_manual_payments (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    installment_id TEXT NOT NULL,
    schedule_id TEXT NOT NULL,
    amount NUMERIC NOT NULL CHECK (amount > 0),
    paid_date TEXT NOT NULL,
    reference_no TEXT NULL,
    notes TEXT NULL,
    created_by TEXT NOT NULL,
    created_at TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now')),
    is_deleted INTEGER NOT NULL DEFAULT 0 CHECK (is_deleted IN (0,1)),
    FOREIGN KEY (installment_id) REFERENCES installments(id),
    FOREIGN KEY (schedule_id) REFERENCES installment_schedule(id)
);

CREATE INDEX ix_installment_manual_payments_schedule
    ON installment_manual_payments(company_id, schedule_id, is_deleted);
CREATE INDEX ix_installment_manual_payments_plan
    ON installment_manual_payments(company_id, installment_id, paid_date, created_at);
