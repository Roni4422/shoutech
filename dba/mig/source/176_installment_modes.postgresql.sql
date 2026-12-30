-- 176 - Separate independent installment schedules from invoice-linked schedules.
-- Existing plans remain invoice-linked because their source identity was already required.
-- @if-column-missing installments.mode
ALTER TABLE public.installments ADD COLUMN mode VARCHAR(24) NOT NULL DEFAULT 'InvoiceLinked';

CREATE TABLE IF NOT EXISTS public.installment_manual_payments (
    id UUID PRIMARY KEY,
    company_id UUID NOT NULL,
    installment_id UUID NOT NULL REFERENCES public.installments(id),
    schedule_id UUID NOT NULL REFERENCES public.installment_schedule(id),
    amount NUMERIC(20,4) NOT NULL CHECK (amount > 0),
    paid_date DATE NOT NULL,
    reference_no VARCHAR(160) NULL,
    notes TEXT NULL,
    created_by VARCHAR(120) NOT NULL,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    is_deleted BOOLEAN NOT NULL DEFAULT FALSE
);
CREATE INDEX IF NOT EXISTS ix_installment_manual_payments_schedule
    ON public.installment_manual_payments(company_id, schedule_id, is_deleted);
