-- 174 - GRNI period-end closing reconciliation, saved/approved (SQLite).
-- The GRNI report recomputes the open-receipt vs GL 2203 tie-out live;
-- a closing freezes that tie-out for one period-end boundary (optional
-- from-date + period-end) as period-end evidence: Draft while being
-- prepared, Approved once locked by a supervisor. One live closing per
-- company + boundary (partial unique index); approved rows are
-- immutable through GrniClose. Amounts are base currency. Dates are
-- ISO text (yyyy-MM-dd), the purchase_documents convention.
-- PostgreSQL counterpart: postgresql/174_purchase_grni_closing.sql.

CREATE TABLE IF NOT EXISTS grni_closings (
    closing_id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
    company_id TEXT NOT NULL,
    period_end TEXT NOT NULL,
    from_date TEXT,
    open_receipt_base NUMERIC NOT NULL DEFAULT 0,
    gl_balance_base NUMERIC NOT NULL DEFAULT 0,
    difference_base NUMERIC NOT NULL DEFAULT 0,
    open_line_count INTEGER NOT NULL DEFAULT 0,
    status TEXT NOT NULL DEFAULT 'Draft'
        CHECK (status IN ('Draft', 'Approved')),
    note TEXT,
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    updated_by TEXT,
    updated_at TEXT,
    approved_by TEXT,
    approved_at TEXT,
    is_deleted INTEGER NOT NULL DEFAULT 0,
    CHECK (length(period_end) = 10),
    CHECK (from_date IS NULL OR (length(from_date) = 10 AND from_date <= period_end)),
    CHECK (open_line_count >= 0)
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_grni_closings_boundary
    ON grni_closings(company_id, period_end, COALESCE(from_date, ''))
    WHERE is_deleted = 0;
CREATE INDEX IF NOT EXISTS ix_grni_closings_company_period
    ON grni_closings(company_id, period_end DESC)
    WHERE is_deleted = 0;

INSERT OR IGNORE INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('PURCH.GRNI.MANAGE','GRNI Closing - Save Draft','PURCHASING','GRNI','MANAGE','GRNI Closing - Save Draft','GRNI Closing - Save Draft','Save a draft GRNI period-end closing reconciliation (migration 174)',410,0);
UPDATE permissions SET group_code='PURCHASING',feature_code='GRNI',operation_code='MANAGE',name_ar='GRNI Closing - Save Draft',name_en='GRNI Closing - Save Draft',display_order=410,is_sensitive=0 WHERE permission_code='PURCH.GRNI.MANAGE';
INSERT OR IGNORE INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('PURCH.GRNI.APPROVE','GRNI Closing - Approve','PURCHASING','GRNI','APPROVE','GRNI Closing - Approve','GRNI Closing - Approve','Approve (lock) a GRNI period-end closing reconciliation (migration 174)',411,1);
UPDATE permissions SET group_code='PURCHASING',feature_code='GRNI',operation_code='APPROVE',name_ar='GRNI Closing - Approve',name_en='GRNI Closing - Approve',display_order=411,is_sensitive=1 WHERE permission_code='PURCH.GRNI.APPROVE';

INSERT OR IGNORE INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code IN ('ROLE_ADMINISTRATOR', 'ROLE_USER') AND r.is_active = 1 AND p.is_active = 1 AND p.permission_code = 'PURCH.GRNI.MANAGE';
INSERT OR IGNORE INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code = 'ROLE_ADMINISTRATOR' AND r.is_active = 1 AND p.is_active = 1 AND p.permission_code = 'PURCH.GRNI.APPROVE';
