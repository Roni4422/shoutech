-- 165 - Customer advances as an independent liability (PostgreSQL).
-- See the SQLite companion for the design note. Dialect differences
-- only: BOOLEAN flags, ON CONFLICT seed upserts, deterministic md5
-- account id (migration-059 pattern).

CREATE TABLE IF NOT EXISTS customer_advance_refunds (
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

CREATE INDEX IF NOT EXISTS ix_customer_advance_refunds_advance
    ON customer_advance_refunds(company_id, advance_ledger_id, status);

CREATE INDEX IF NOT EXISTS ix_customer_advance_refunds_journal
    ON customer_advance_refunds(journal_entry_id);

ALTER TABLE payment_allocations ADD COLUMN IF NOT EXISTS allocation_journal_id TEXT;

INSERT INTO chart_of_accounts
    (account_id, company_id, account_code, account_name, name_ar, account_type,
     parent_account_id, is_postable, is_active, is_deleted)
SELECT md5(c.company_id::text || ':165:' || '2206')::uuid,
       c.company_id,
       '2206',
       'Customer Advances',
       'Customer Advances',
       'LIABILITY',
       (SELECT p.parent_account_id FROM chart_of_accounts p
         WHERE p.company_id = c.company_id AND p.account_code = '2205'),
       TRUE, TRUE, FALSE
FROM companies c
WHERE EXISTS (SELECT 1 FROM chart_of_accounts a
              WHERE a.company_id = c.company_id AND a.account_code = '301')
ON CONFLICT (company_id, account_code) DO NOTHING;

INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('ACC.PAYREC.REFUND_ADVANCE','Payment Reconciliation - Refund Customer Advance','ACCOUNTING','PAYREC','REFUND_ADVANCE','تسوية المدفوعات - استرداد دفعة زبون مقدمة','Payment Reconciliation - Refund Customer Advance','Refund the unapplied remainder of a customer advance to cash/bank (migration 165)',302,true) ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;

INSERT INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code IN ('ROLE_ADMINISTRATOR', 'ROLE_USER') AND r.is_active = true AND p.is_active = true AND p.permission_code IN ('ACC.PAYREC.REFUND_ADVANCE') ON CONFLICT DO NOTHING;
