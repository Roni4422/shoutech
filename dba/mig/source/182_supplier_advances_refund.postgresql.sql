-- 182 - P1 purchase/manufacturing/HR integrity (PostgreSQL).
-- See the SQLite companion for the design note. Dialect differences
-- only: BIGINT ids, TIMESTAMPTZ, IF NOT EXISTS column adds,
-- ON CONFLICT seed upserts.

CREATE TABLE IF NOT EXISTS supplier_advance_refunds (
    refund_id TEXT NOT NULL PRIMARY KEY,
    company_id TEXT NOT NULL,
    party_id BIGINT NOT NULL,
    advance_ledger_id BIGINT NOT NULL,
    amount NUMERIC NOT NULL CHECK (amount > 0),
    currency_code TEXT NOT NULL,
    cash_account_code TEXT NOT NULL,
    journal_entry_id TEXT NOT NULL,
    status TEXT NOT NULL DEFAULT 'Posted' CHECK (status IN ('Posted', 'Reversed')),
    note TEXT,
    refunded_by TEXT NOT NULL,
    created_at TIMESTAMPTZ NOT NULL DEFAULT CURRENT_TIMESTAMP,
    reversed_by TEXT,
    reversed_at TIMESTAMPTZ
);

CREATE INDEX IF NOT EXISTS ix_supplier_advance_refunds_advance
    ON supplier_advance_refunds(company_id, advance_ledger_id, status);

CREATE INDEX IF NOT EXISTS ix_supplier_advance_refunds_journal
    ON supplier_advance_refunds(journal_entry_id);

ALTER TABLE mfg_order_lines ADD COLUMN IF NOT EXISTS credited_amount NUMERIC NOT NULL DEFAULT 0;

ALTER TABLE swa_warranty_claims ADD COLUMN IF NOT EXISTS replacement_serial_no TEXT;

ALTER TABLE swa_warranty_claims ADD COLUMN IF NOT EXISTS replacement_warehouse_id BIGINT;

ALTER TABLE swa_warranty_claims ADD COLUMN IF NOT EXISTS journal_entry_id TEXT;

ALTER TABLE swa_warranty_claims ADD COLUMN IF NOT EXISTS repair_cost NUMERIC NOT NULL DEFAULT 0;

INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('ACC.PAYREC.REFUND_SUPPLIER_ADVANCE','Payment Reconciliation - Refund Supplier Advance','ACCOUNTING','PAYREC','REFUND_SUPPLIER_ADVANCE','تسوية المدفوعات - استرداد دفعة مورد مقدمة','Payment Reconciliation - Refund Supplier Advance','Refund the unapplied remainder of a supplier advance from cash/bank (migration 182)',303,true) ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;

INSERT INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code IN ('ROLE_ADMINISTRATOR', 'ROLE_USER') AND r.is_active = true AND p.is_active = true AND p.permission_code IN ('ACC.PAYREC.REFUND_SUPPLIER_ADVANCE') ON CONFLICT DO NOTHING;
