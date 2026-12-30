-- 176 - Link installment plans to posted customer invoices and track refunded allocations.
-- Existing free-text plans remain unlinked and cannot post new collections until
-- they are reconciled to an approved source document.
ALTER TABLE public.installments ADD COLUMN source_doc_table VARCHAR(16);
ALTER TABLE public.installments ADD COLUMN source_doc_id BIGINT;
ALTER TABLE public.installments ADD COLUMN source_doc_kind VARCHAR(8);
ALTER TABLE public.installments ADD COLUMN source_doc_no VARCHAR(64);

CREATE UNIQUE INDEX IF NOT EXISTS ux_installments_company_source_active
    ON public.installments(company_id, source_doc_table, source_doc_id)
    WHERE source_doc_id IS NOT NULL
      AND source_doc_table IS NOT NULL
      AND status <> 'Cancelled'
      AND is_deleted = FALSE;

ALTER TABLE public.payment_allocations
    ADD COLUMN released_amount NUMERIC(18,4) NOT NULL DEFAULT 0
    CHECK (released_amount >= 0 AND released_amount <= amount);

CREATE TABLE IF NOT EXISTS public.installment_allocation_refunds (
    refund_id UUID PRIMARY KEY,
    company_id VARCHAR(64) NOT NULL,
    schedule_id VARCHAR(64) NOT NULL,
    refund_journal_id UUID NOT NULL,
    original_receipt_journal_id UUID NOT NULL,
    allocation_id UUID NOT NULL,
    payment_ledger_id BIGINT NOT NULL,
    doc_table VARCHAR(16) NOT NULL CHECK (doc_table = 'SALES'),
    doc_id BIGINT NOT NULL,
    document_company_id VARCHAR(36) NOT NULL,
    amount NUMERIC(18,4) NOT NULL CHECK (amount > 0),
    released_by VARCHAR(128) NOT NULL,
    reversal_journal_id UUID,
    created_at TIMESTAMPTZ NOT NULL DEFAULT CURRENT_TIMESTAMP,
    UNIQUE (company_id, refund_journal_id)
);

CREATE INDEX IF NOT EXISTS ix_installment_allocation_refunds_allocation
    ON public.installment_allocation_refunds(company_id, allocation_id);
CREATE INDEX IF NOT EXISTS ix_installment_allocation_refunds_payment
    ON public.installment_allocation_refunds(company_id, payment_ledger_id);
CREATE INDEX IF NOT EXISTS ix_installment_allocation_refunds_document
    ON public.installment_allocation_refunds(company_id, doc_table, doc_id);
