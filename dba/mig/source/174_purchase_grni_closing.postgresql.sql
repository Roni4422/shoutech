-- 174 - GRNI period-end closing reconciliation, saved/approved (PostgreSQL).
-- See the SQLite companion for the design note. Dialect differences
-- only: BIGSERIAL id, BOOLEAN flag, TIMESTAMPTZ stamps, ON CONFLICT
-- seed upserts. Dates stay ISO text (yyyy-MM-dd) on both providers so
-- the boundary keys compare identically.

CREATE TABLE IF NOT EXISTS grni_closings (
    closing_id BIGSERIAL PRIMARY KEY,
    company_id TEXT NOT NULL,
    period_end TEXT NOT NULL,
    from_date TEXT,
    open_receipt_base NUMERIC(18,4) NOT NULL DEFAULT 0,
    gl_balance_base NUMERIC(18,4) NOT NULL DEFAULT 0,
    difference_base NUMERIC(18,4) NOT NULL DEFAULT 0,
    open_line_count INTEGER NOT NULL DEFAULT 0,
    status TEXT NOT NULL DEFAULT 'Draft'
        CHECK (status IN ('Draft', 'Approved')),
    note TEXT,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT CURRENT_TIMESTAMP,
    updated_by TEXT,
    updated_at TIMESTAMPTZ,
    approved_by TEXT,
    approved_at TIMESTAMPTZ,
    is_deleted BOOLEAN NOT NULL DEFAULT FALSE,
    CHECK (length(period_end) = 10),
    CHECK (from_date IS NULL OR (length(from_date) = 10 AND from_date <= period_end)),
    CHECK (open_line_count >= 0)
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_grni_closings_boundary
    ON grni_closings(company_id, period_end, COALESCE(from_date, ''))
    WHERE is_deleted = FALSE;
CREATE INDEX IF NOT EXISTS ix_grni_closings_company_period
    ON grni_closings(company_id, period_end DESC)
    WHERE is_deleted = FALSE;

INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('PURCH.GRNI.MANAGE','GRNI Closing - Save Draft','PURCHASING','GRNI','MANAGE','GRNI Closing - Save Draft','GRNI Closing - Save Draft','Save a draft GRNI period-end closing reconciliation (migration 174)',410,false) ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;
INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('PURCH.GRNI.APPROVE','GRNI Closing - Approve','PURCHASING','GRNI','APPROVE','GRNI Closing - Approve','GRNI Closing - Approve','Approve (lock) a GRNI period-end closing reconciliation (migration 174)',411,true) ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;

INSERT INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code IN ('ROLE_ADMINISTRATOR', 'ROLE_USER') AND r.is_active = true AND p.is_active = true AND p.permission_code = 'PURCH.GRNI.MANAGE' ON CONFLICT DO NOTHING;
INSERT INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code = 'ROLE_ADMINISTRATOR' AND r.is_active = true AND p.is_active = true AND p.permission_code = 'PURCH.GRNI.APPROVE' ON CONFLICT DO NOTHING;
