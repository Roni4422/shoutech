-- 165 - Customer advances as an independent liability (SQLite).
-- A receipt voucher flagged as a customer advance (voucher_party_links
-- is_advance = 1, party_kind 'C', doc_kind 'RCV', no PO) posts
-- Dr cash/bank / Cr Customer Advances (2206) instead of the receivable
-- control; its party_ledger entry carries doc_kind 'ADV' (credit).
-- PayRecWin allocation consumes it against sales invoices with a
-- clearing journal (Dr 2206 / Cr receivable control), exactly like the
-- supplier-advance mirror (migration 110). The unapplied remainder can
-- be refunded: Dr 2206 / Cr cash/bank, recorded in
-- customer_advance_refunds inside the refund transaction. A refund row
-- is 'Posted' until its journal is reversed, which flips it to
-- 'Reversed' in the same reversal transaction and restores the
-- advance's available balance. Allocated or already-refunded parts can
-- never be refunded (enforced in ReconciliationRepository).
-- PostgreSQL counterpart: postgresql/165_customer_advances.sql.

CREATE TABLE IF NOT EXISTS customer_advance_refunds (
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

CREATE INDEX IF NOT EXISTS ix_customer_advance_refunds_advance
    ON customer_advance_refunds(company_id, advance_ledger_id, status);

CREATE INDEX IF NOT EXISTS ix_customer_advance_refunds_journal
    ON customer_advance_refunds(journal_entry_id);

-- The discount/FX allocation journal (migration 103) is now named on
-- the allocation row so unallocation and voucher reversal can mirror
-- it exactly instead of leaving the discount/FX legs posted.
-- @if-column-missing payment_allocations.allocation_journal_id
ALTER TABLE payment_allocations ADD COLUMN allocation_journal_id TEXT;

-- Customer Advances account (2206) for every existing company that
-- carries the sales group (account 301) but not yet the liability
-- (new companies receive it from the COA templates), under the same
-- parent as Output VAT (2205) in the 22xx current-liability block.
INSERT INTO chart_of_accounts
    (account_id, company_id, account_code, account_name, name_ar, account_type,
     parent_account_id, is_postable, is_active, is_deleted)
SELECT lower(hex(randomblob(4))) || '-' || lower(hex(randomblob(2))) || '-4' ||
       substr(lower(hex(randomblob(2))), 2) || '-a' ||
       substr(lower(hex(randomblob(2))), 2) || '-' || lower(hex(randomblob(6))),
       c.company_id,
       '2206',
       'Customer Advances',
       'Customer Advances',
       'LIABILITY',
       (SELECT p.parent_account_id FROM chart_of_accounts p
         WHERE p.company_id = c.company_id AND p.account_code = '2205'),
       1, 1, 0
FROM companies c
WHERE EXISTS (SELECT 1 FROM chart_of_accounts a
              WHERE a.company_id = c.company_id AND a.account_code = '301')
  AND NOT EXISTS (SELECT 1 FROM chart_of_accounts a
                  WHERE a.company_id = c.company_id AND a.account_code = '2206');

-- Permission: refunding a customer advance pays cash out (sensitive).
INSERT OR IGNORE INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('ACC.PAYREC.REFUND_ADVANCE','Payment Reconciliation - Refund Customer Advance','ACCOUNTING','PAYREC','REFUND_ADVANCE','تسوية المدفوعات - استرداد دفعة زبون مقدمة','Payment Reconciliation - Refund Customer Advance','Refund the unapplied remainder of a customer advance to cash/bank (migration 165)',302,1);
UPDATE permissions SET group_code='ACCOUNTING',feature_code='PAYREC',operation_code='REFUND_ADVANCE',name_ar='تسوية المدفوعات - استرداد دفعة زبون مقدمة',name_en='Payment Reconciliation - Refund Customer Advance',display_order=302,is_sensitive=1 WHERE permission_code='ACC.PAYREC.REFUND_ADVANCE';

INSERT OR IGNORE INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code IN ('ROLE_ADMINISTRATOR', 'ROLE_USER') AND r.is_active = 1 AND p.is_active = 1 AND p.permission_code IN ('ACC.PAYREC.REFUND_ADVANCE');
