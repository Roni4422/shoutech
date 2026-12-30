-- 176 - Link installment plans to posted customer invoices and track refunded allocations.
-- Existing free-text plans remain unlinked and cannot post new collections until
-- they are reconciled to an approved source document.
ALTER TABLE installments ADD COLUMN source_doc_table TEXT;
ALTER TABLE installments ADD COLUMN source_doc_id INTEGER;
ALTER TABLE installments ADD COLUMN source_doc_kind TEXT;
ALTER TABLE installments ADD COLUMN source_doc_no TEXT;

CREATE UNIQUE INDEX IF NOT EXISTS ux_installments_company_source_active
    ON installments(company_id, source_doc_table, source_doc_id)
    WHERE source_doc_id IS NOT NULL
      AND source_doc_table IS NOT NULL
      AND status <> 'Cancelled'
      AND is_deleted = 0;

ALTER TABLE payment_allocations
    ADD COLUMN released_amount NUMERIC NOT NULL DEFAULT 0
    CHECK (released_amount >= 0 AND released_amount <= amount);

CREATE TABLE IF NOT EXISTS installment_allocation_refunds (
    refund_id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    schedule_id TEXT NOT NULL,
    refund_journal_id TEXT NOT NULL,
    original_receipt_journal_id TEXT NOT NULL,
    allocation_id TEXT NOT NULL,
    payment_ledger_id INTEGER NOT NULL,
    doc_table TEXT NOT NULL CHECK (doc_table = 'SALES'),
    doc_id INTEGER NOT NULL,
    document_company_id TEXT NOT NULL,
    amount NUMERIC NOT NULL CHECK (amount > 0),
    released_by TEXT NOT NULL,
    reversal_journal_id TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    UNIQUE (company_id, refund_journal_id)
);

CREATE INDEX IF NOT EXISTS ix_installment_allocation_refunds_allocation
    ON installment_allocation_refunds(company_id, allocation_id);
CREATE INDEX IF NOT EXISTS ix_installment_allocation_refunds_payment
    ON installment_allocation_refunds(company_id, payment_ledger_id);
CREATE INDEX IF NOT EXISTS ix_installment_allocation_refunds_document
    ON installment_allocation_refunds(company_id, doc_table, doc_id);
