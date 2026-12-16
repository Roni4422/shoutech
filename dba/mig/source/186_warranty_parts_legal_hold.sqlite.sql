-- 186 - Warranty repair parts persistence + legal-hold expansion (SQLite).
-- Warranty: an approved Repair claim's spare parts were issued from
-- stock and expensed (migration 182 engine) but the part lines
-- themselves were never stored, and the warranty window never sent
-- any. swa_warranty_claim_parts now persists every issued part
-- (material snapshot, warehouse, qty in base unit, serial, valuation
-- unit/total cost) inside the claim-decision transaction, so the
-- claim register can show exactly what left stock.
-- Legal hold: the doc_archive_state/doc_archive_events registry
-- (migration 170) covered only sales/purchase documents and journal
-- entries. The subject CHECK widens to the record tables of cheques,
-- manufacturing (orders + job cards), HR (employees, payroll runs,
-- final settlements), fixed assets and CRM (leads, opportunities,
-- activities, campaigns, service requests); their canonical
-- delete/bin/mutation/attachment paths consult the same registry.
-- SQLite cannot alter a CHECK in place, so both registry tables are
-- rebuilt preserving every row; events history is copied verbatim.
-- PostgreSQL counterpart: postgresql/186_warranty_parts_legal_hold.sql.

CREATE TABLE IF NOT EXISTS swa_warranty_claim_parts (
    part_id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
    company_id TEXT NOT NULL,
    claim_id INTEGER NOT NULL,
    material_id INTEGER NOT NULL,
    material_code TEXT NOT NULL DEFAULT '',
    material_name TEXT NOT NULL DEFAULT '',
    warehouse_id INTEGER NOT NULL,
    qty NUMERIC NOT NULL CHECK (qty > 0),
    serial_no TEXT,
    unit_cost NUMERIC NOT NULL DEFAULT 0,
    total_cost NUMERIC NOT NULL DEFAULT 0,
    is_deleted INTEGER NOT NULL DEFAULT 0,
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    created_by TEXT
);
CREATE INDEX IF NOT EXISTS ix_swa_claim_parts_claim
    ON swa_warranty_claim_parts(company_id, claim_id) WHERE is_deleted = 0;

CREATE TABLE doc_archive_state_186 (
    archive_id TEXT NOT NULL PRIMARY KEY,
    company_id TEXT NOT NULL,
    subject_table TEXT NOT NULL
        CHECK (subject_table IN ('sales_documents', 'purchase_documents', 'journal_entries',
            'cheques', 'mfg_orders', 'mfg_job_cards', 'hr_employees',
            'hr_payroll_runs', 'hr_final_settlements', 'fixed_assets',
            'crm_leads', 'crm_opportunities', 'crm_activities',
            'crm_campaigns', 'crm_service_requests')),
    subject_key TEXT NOT NULL,
    doc_kind TEXT NOT NULL DEFAULT '',
    doc_no TEXT NOT NULL DEFAULT '',
    doc_date TEXT,
    is_archived INTEGER NOT NULL DEFAULT 0,
    archived_at TEXT,
    archived_by TEXT,
    legal_hold INTEGER NOT NULL DEFAULT 0,
    hold_reason TEXT,
    hold_by TEXT,
    hold_at TEXT,
    created_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    updated_at TEXT,
    updated_by TEXT,
    UNIQUE (company_id, subject_table, subject_key)
);
INSERT INTO doc_archive_state_186
    (archive_id, company_id, subject_table, subject_key, doc_kind, doc_no,
     doc_date, is_archived, archived_at, archived_by, legal_hold,
     hold_reason, hold_by, hold_at, created_at, updated_at, updated_by)
SELECT archive_id, company_id, subject_table, subject_key, doc_kind, doc_no,
     doc_date, is_archived, archived_at, archived_by, legal_hold,
     hold_reason, hold_by, hold_at, created_at, updated_at, updated_by
FROM doc_archive_state;
DROP TABLE doc_archive_state;
ALTER TABLE doc_archive_state_186 RENAME TO doc_archive_state;
CREATE INDEX IF NOT EXISTS ix_doc_archive_state_company
    ON doc_archive_state(company_id, is_archived, legal_hold);
CREATE INDEX IF NOT EXISTS ix_doc_archive_state_subject
    ON doc_archive_state(subject_table, subject_key);

CREATE TABLE doc_archive_events_186 (
    event_id TEXT NOT NULL PRIMARY KEY,
    company_id TEXT NOT NULL,
    subject_table TEXT NOT NULL
        CHECK (subject_table IN ('sales_documents', 'purchase_documents', 'journal_entries',
            'cheques', 'mfg_orders', 'mfg_job_cards', 'hr_employees',
            'hr_payroll_runs', 'hr_final_settlements', 'fixed_assets',
            'crm_leads', 'crm_opportunities', 'crm_activities',
            'crm_campaigns', 'crm_service_requests')),
    subject_key TEXT NOT NULL,
    doc_kind TEXT NOT NULL DEFAULT '',
    doc_no TEXT NOT NULL DEFAULT '',
    action TEXT NOT NULL
        CHECK (action IN ('ARCHIVE', 'UNARCHIVE', 'HOLD', 'RELEASE')),
    actor TEXT NOT NULL DEFAULT '',
    reason TEXT,
    created_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP
);
INSERT INTO doc_archive_events_186
    (event_id, company_id, subject_table, subject_key, doc_kind, doc_no,
     action, actor, reason, created_at)
SELECT event_id, company_id, subject_table, subject_key, doc_kind, doc_no,
     action, actor, reason, created_at
FROM doc_archive_events;
DROP TABLE doc_archive_events;
ALTER TABLE doc_archive_events_186 RENAME TO doc_archive_events;
CREATE INDEX IF NOT EXISTS ix_doc_archive_events_subject
    ON doc_archive_events(company_id, subject_table, subject_key, created_at);
