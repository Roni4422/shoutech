-- 177 - Add persisted installment operation modes and manual independent payments.
-- Existing plans remain legacy-unlinked until an operator verifies their source.
ALTER TABLE public.installments ADD COLUMN mode VARCHAR(24) NOT NULL DEFAULT 'LegacyUnlinked';

CREATE TABLE public.installment_manual_payments (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    installment_id TEXT NOT NULL REFERENCES public.installments(id),
    schedule_id TEXT NOT NULL REFERENCES public.installment_schedule(id),
    amount NUMERIC(20,4) NOT NULL CHECK (amount > 0),
    paid_date TEXT NOT NULL,
    reference_no VARCHAR(160) NULL,
    notes TEXT NULL,
    created_by TEXT NOT NULL,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    is_deleted BOOLEAN NOT NULL DEFAULT FALSE
);

CREATE INDEX ix_installment_manual_payments_schedule
    ON public.installment_manual_payments(company_id, schedule_id, is_deleted);
CREATE INDEX ix_installment_manual_payments_plan
    ON public.installment_manual_payments(company_id, installment_id, paid_date, created_at);
