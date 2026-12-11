-- 170 - Document archiving, retention policy and legal hold
-- (PostgreSQL). See the SQLite companion for the design note.
-- Dialect differences only: BOOLEAN flags, TIMESTAMPTZ stamps,
-- ON CONFLICT seed upserts.

ALTER TABLE company_options ADD COLUMN IF NOT EXISTS doc_retention_days INTEGER NOT NULL DEFAULT 0;
ALTER TABLE company_options ADD COLUMN IF NOT EXISTS doc_archive_after_days INTEGER NOT NULL DEFAULT 0;

CREATE TABLE IF NOT EXISTS doc_archive_state (
    archive_id TEXT NOT NULL PRIMARY KEY,
    company_id TEXT NOT NULL,
    subject_table TEXT NOT NULL
        CHECK (subject_table IN ('sales_documents', 'purchase_documents', 'journal_entries')),
    subject_key TEXT NOT NULL,
    doc_kind TEXT NOT NULL DEFAULT '',
    doc_no TEXT NOT NULL DEFAULT '',
    doc_date TEXT,
    is_archived BOOLEAN NOT NULL DEFAULT FALSE,
    archived_at TIMESTAMPTZ,
    archived_by TEXT,
    legal_hold BOOLEAN NOT NULL DEFAULT FALSE,
    hold_reason TEXT,
    hold_by TEXT,
    hold_at TIMESTAMPTZ,
    created_at TIMESTAMPTZ NOT NULL DEFAULT CURRENT_TIMESTAMP,
    updated_at TIMESTAMPTZ,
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
    created_at TIMESTAMPTZ NOT NULL DEFAULT CURRENT_TIMESTAMP
);
CREATE INDEX IF NOT EXISTS ix_doc_archive_events_subject
    ON doc_archive_events(company_id, subject_table, subject_key, created_at);

INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('SYS.ARCHIVE.VIEW','Document Archive - View','SYSTEM','ARCHIVE','VIEW','Document Archive - View','Document Archive - View','View archived documents, retention eligibility and legal holds (migration 170)',362,false) ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;
INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('SYS.ARCHIVE.MANAGE','Document Archive - Manage','SYSTEM','ARCHIVE','MANAGE','Document Archive - Manage','Document Archive - Manage','Archive and unarchive documents and run the retention archive sweep (migration 170)',363,true) ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;
INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('SYS.ARCHIVE.LEGAL_HOLD','Document Archive - Legal Hold','SYSTEM','ARCHIVE','LEGAL_HOLD','Document Archive - Legal Hold','Document Archive - Legal Hold','Place and release legal holds that block permanent deletion (migration 170)',364,true) ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;

INSERT INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code = 'ROLE_ADMINISTRATOR' AND r.is_active = true AND p.is_active = true
  AND p.permission_code IN ('SYS.ARCHIVE.VIEW', 'SYS.ARCHIVE.MANAGE', 'SYS.ARCHIVE.LEGAL_HOLD')
ON CONFLICT DO NOTHING;
INSERT INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code = 'ROLE_USER' AND r.is_active = true AND p.is_active = true
  AND p.permission_code IN ('SYS.ARCHIVE.VIEW')
ON CONFLICT DO NOTHING;
INSERT INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code = 'ROLE_VIEWER' AND r.is_active = true AND p.is_active = true
  AND p.permission_code IN ('SYS.ARCHIVE.VIEW')
ON CONFLICT DO NOTHING;
