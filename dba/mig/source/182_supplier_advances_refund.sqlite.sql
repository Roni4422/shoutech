-- 182 - P1 purchase/manufacturing/HR integrity (SQLite).
-- Supplier advances (migration 110) gain the refund path customer
-- advances received in 165: the unapplied remainder of a PO advance
-- can be paid back by the supplier (Dr cash/bank / Cr Advances to
-- Suppliers 1216), recorded in supplier_advance_refunds inside the
-- refund transaction. A refund row is 'Posted' until its journal is
-- reversed, which flips it to 'Reversed' in the same reversal
-- transaction and restores the advance's available balance.
-- Allocated or already-refunded parts can never be refunded
-- (enforced in ReconciliationRepository); a PO with an unapplied
-- advance can no longer be cancelled (PUR-1021).
-- Also: mfg_order_lines.credited_amount tracks the by-product cost
-- share already credited per line across partial finishes, so the
-- share cannot repeat; swa_warranty_claims gains the replacement
-- serial / warehouse / journal columns a Replace approval executes
-- against stock and GL.
-- PostgreSQL counterpart: postgresql/182_supplier_advances_refund.sql.

CREATE TABLE IF NOT EXISTS supplier_advance_refunds (
    refund_id TEXT NOT NULL PRIMARY KEY,
    company_id TEXT NOT NULL,
    party_id INTEGER NOT NULL,
    advance_ledger_id INTEGER NOT NULL,
    amount NUMERIC NOT NULL CHECK (amount > 0),
    currency_code TEXT NOT NULL,
    cash_account_code TEXT NOT NULL,
    journal_entry_id TEXT NOT NULL,
    status TEXT NOT NULL DEFAULT 'Posted' CHECK (status IN ('Posted', 'Reversed')),
    note TEXT,
    refunded_by TEXT NOT NULL,
    created_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    reversed_by TEXT,
    reversed_at TEXT
);

CREATE INDEX IF NOT EXISTS ix_supplier_advance_refunds_advance
    ON supplier_advance_refunds(company_id, advance_ledger_id, status);

CREATE INDEX IF NOT EXISTS ix_supplier_advance_refunds_journal
    ON supplier_advance_refunds(journal_entry_id);

-- @if-column-missing mfg_order_lines.credited_amount
ALTER TABLE mfg_order_lines ADD COLUMN credited_amount NUMERIC NOT NULL DEFAULT 0;

-- @if-column-missing swa_warranty_claims.replacement_serial_no
ALTER TABLE swa_warranty_claims ADD COLUMN replacement_serial_no TEXT;

-- @if-column-missing swa_warranty_claims.replacement_warehouse_id
ALTER TABLE swa_warranty_claims ADD COLUMN replacement_warehouse_id INTEGER;

-- @if-column-missing swa_warranty_claims.journal_entry_id
ALTER TABLE swa_warranty_claims ADD COLUMN journal_entry_id TEXT;

-- @if-column-missing swa_warranty_claims.repair_cost
ALTER TABLE swa_warranty_claims ADD COLUMN repair_cost NUMERIC NOT NULL DEFAULT 0;

-- Permission: refunding a supplier advance receives cash back
-- against a PO commitment (sensitive, like the customer mirror).
INSERT OR IGNORE INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('ACC.PAYREC.REFUND_SUPPLIER_ADVANCE','Payment Reconciliation - Refund Supplier Advance','ACCOUNTING','PAYREC','REFUND_SUPPLIER_ADVANCE','تسوية المدفوعات - استرداد دفعة مورد مقدمة','Payment Reconciliation - Refund Supplier Advance','Refund the unapplied remainder of a supplier advance from cash/bank (migration 182)',303,1);
UPDATE permissions SET group_code='ACCOUNTING',feature_code='PAYREC',operation_code='REFUND_SUPPLIER_ADVANCE',name_ar='تسوية المدفوعات - استرداد دفعة مورد مقدمة',name_en='Payment Reconciliation - Refund Supplier Advance',display_order=303,is_sensitive=1 WHERE permission_code='ACC.PAYREC.REFUND_SUPPLIER_ADVANCE';

INSERT OR IGNORE INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code IN ('ROLE_ADMINISTRATOR', 'ROLE_USER') AND r.is_active = 1 AND p.is_active = 1 AND p.permission_code IN ('ACC.PAYREC.REFUND_SUPPLIER_ADVANCE');
