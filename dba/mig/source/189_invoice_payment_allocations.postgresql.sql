-- 189 - Invoice payment-method allocations (PostgreSQL).
-- One row per payment method settling part of a commercial invoice
-- (sales/purchase invoice or return): cash / K-Net / Visa / cheque /
-- bank transfer / CREDIT on-account remainder. A document's rows,
-- when present, settle its grand_total exactly and the collected
-- (non-CREDIT) sum is the header paid_amount. gl_account_code and
-- commission snapshots stamp at posting from payment_methods so a
-- later method edit never rewrites posted settlement legs. Also
-- seeds the global K-Net method the invoice/POS split offers beside
-- cash and Visa (company rows override it by code as usual).

CREATE TABLE IF NOT EXISTS invoice_payment_allocations (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    doc_id BIGINT NOT NULL,
    doc_kind TEXT NOT NULL CHECK (doc_kind IN ('SAL','SRT','PUR','PRT')),
    line_no INTEGER NOT NULL DEFAULT 1,
    method_code TEXT NOT NULL,
    method_kind TEXT NOT NULL DEFAULT '',
    amount NUMERIC NOT NULL CHECK (amount > 0),
    reference TEXT,
    gl_account_code TEXT,
    commission_amount NUMERIC NOT NULL DEFAULT 0 CHECK (commission_amount >= 0),
    commission_account_code TEXT,
    is_deleted BOOLEAN NOT NULL DEFAULT FALSE,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_by TEXT,
    updated_at TIMESTAMPTZ
);
CREATE INDEX IF NOT EXISTS ix_inv_pay_alloc_doc
    ON invoice_payment_allocations(company_id, doc_kind, doc_id) WHERE is_deleted = FALSE;
CREATE INDEX IF NOT EXISTS ix_inv_pay_alloc_method
    ON invoice_payment_allocations(company_id, method_code) WHERE is_deleted = FALSE;

INSERT INTO payment_methods
    (id, company_id, code, name_en, name_ar, kind, is_pos_enabled, pos_sort_order, created_by)
VALUES ('seed-pm-knet', '', 'KNET', 'K-Net', NULL, 'Card', TRUE, 4, 'seed')
ON CONFLICT DO NOTHING;
