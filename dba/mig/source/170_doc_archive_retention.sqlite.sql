-- 170 - Document archiving, retention policy and legal hold (SQLite).
-- Design (compared Microsoft Purview / Dynamics 365 retention labels
-- and legal hold, ERPNext/Odoo archive flags, adapted as ShouTech's
-- own): one archive-state registry covers the three posting subjects
-- that carry business records - sales_documents and
-- purchase_documents (invoices, returns, stock documents and chain
-- documents) and journal_entries (journals and cash/payment/receipt
-- vouchers, which are journal entries in this schema). No parallel
-- per-table flag columns: the registry is the one place purge, bin
-- and eligibility checks consult, inside the same transaction as the
-- guarded action. doc_archive_events is the append-only audit of
-- archive / unarchive / hold / release; it survives purge of the
-- subject (the state row is removed with the subject, the history
-- is not). Retention lives on company_options beside the other
-- company file options: doc_retention_days is the minimum age
-- (from doc_date / entry_date) before a binned record may be
-- permanently purged, doc_archive_after_days is the age at which a
-- posted record becomes eligible for the archive sweep. Zero means
-- the policy is off (manual archive only, no retention floor) so an
-- upgrade never suddenly blocks an existing workflow; a legal hold
-- blocks purge regardless of retention. PostgreSQL counterpart:
-- postgresql/170_doc_archive_retention.sql.

-- @if-column-missing company_options.doc_retention_days
ALTER TABLE company_options ADD COLUMN doc_retention_days INTEGER NOT NULL DEFAULT 0;
-- @if-column-missing company_options.doc_archive_after_days
ALTER TABLE company_options ADD COLUMN doc_archive_after_days INTEGER NOT NULL DEFAULT 0;

CREATE TABLE IF NOT EXISTS doc_archive_state (
    archive_id TEXT NOT NULL PRIMARY KEY,
    company_id TEXT NOT NULL,
    subject_table TEXT NOT NULL
        CHECK (subject_table IN ('sales_documents', 'purchase_documents', 'journal_entries')),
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
CREATE INDEX IF NOT EXISTS ix_doc_archive_state_company
    ON doc_archive_state(company_id, is_archived, legal_hold);
CREATE INDEX IF NOT EXISTS ix_doc_archive_state_subject
    ON doc_archive_state(subject_table, subject_key);

CREATE TABLE IF NOT EXISTS doc_archive_events (
    event_id TEXT NOT NULL PRIMARY KEY,
    company_id TEXT NOT NULL,
    subject_table TEXT NOT NULL
        CHECK (subject_table IN ('sales_documents', 'purchase_documents', 'journal_entries')),
    subject_key TEXT NOT NULL,
    doc_kind TEXT NOT NULL DEFAULT '',
    doc_no TEXT NOT NULL DEFAULT '',
    action TEXT NOT NULL
        CHECK (action IN ('ARCHIVE', 'UNARCHIVE', 'HOLD', 'RELEASE')),
    actor TEXT NOT NULL DEFAULT '',
    reason TEXT,
    created_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP
);
CREATE INDEX IF NOT EXISTS ix_doc_archive_events_subject
    ON doc_archive_events(company_id, subject_table, subject_key, created_at);

INSERT OR IGNORE INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('SYS.ARCHIVE.VIEW','Document Archive - View','SYSTEM','ARCHIVE','VIEW','Document Archive - View','Document Archive - View','View archived documents, retention eligibility and legal holds (migration 170)',362,0);
UPDATE permissions SET group_code='SYSTEM',feature_code='ARCHIVE',operation_code='VIEW',name_ar='Document Archive - View',name_en='Document Archive - View',display_order=362,is_sensitive=0 WHERE permission_code='SYS.ARCHIVE.VIEW';
INSERT OR IGNORE INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('SYS.ARCHIVE.MANAGE','Document Archive - Manage','SYSTEM','ARCHIVE','MANAGE','Document Archive - Manage','Document Archive - Manage','Archive and unarchive documents and run the retention archive sweep (migration 170)',363,1);
UPDATE permissions SET group_code='SYSTEM',feature_code='ARCHIVE',operation_code='MANAGE',name_ar='Document Archive - Manage',name_en='Document Archive - Manage',display_order=363,is_sensitive=1 WHERE permission_code='SYS.ARCHIVE.MANAGE';
INSERT OR IGNORE INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('SYS.ARCHIVE.LEGAL_HOLD','Document Archive - Legal Hold','SYSTEM','ARCHIVE','LEGAL_HOLD','Document Archive - Legal Hold','Document Archive - Legal Hold','Place and release legal holds that block permanent deletion (migration 170)',364,1);
UPDATE permissions SET group_code='SYSTEM',feature_code='ARCHIVE',operation_code='LEGAL_HOLD',name_ar='Document Archive - Legal Hold',name_en='Document Archive - Legal Hold',display_order=364,is_sensitive=1 WHERE permission_code='SYS.ARCHIVE.LEGAL_HOLD';

INSERT OR IGNORE INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code = 'ROLE_ADMINISTRATOR' AND r.is_active = 1 AND p.is_active = 1
  AND p.permission_code IN ('SYS.ARCHIVE.VIEW', 'SYS.ARCHIVE.MANAGE', 'SYS.ARCHIVE.LEGAL_HOLD');
INSERT OR IGNORE INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code = 'ROLE_USER' AND r.is_active = 1 AND p.is_active = 1
  AND p.permission_code IN ('SYS.ARCHIVE.VIEW');
INSERT OR IGNORE INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code = 'ROLE_VIEWER' AND r.is_active = 1 AND p.is_active = 1
  AND p.permission_code IN ('SYS.ARCHIVE.VIEW');
