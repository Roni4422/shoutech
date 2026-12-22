-- 193 - Purchase-return condition/reason columns.
-- InvRepo already persists the W6 return workflow fields for
-- purchase documents behind ColumnExists guards, but only the
-- sales tables received the columns (migration 100), so a
-- purchase return silently dropped its header reason/source,
-- no-invoice flag, inspection/approval state and the per-line
-- condition/reason. Mirror the sales columns on the purchase
-- tables with the same names, types and defaults so both return
-- kinds persist identically. Additive only; existing rows take
-- the defaults ('Good' condition, 'NotRequired' workflow).
ALTER TABLE purchase_documents ADD COLUMN IF NOT EXISTS return_reason_code TEXT;
ALTER TABLE purchase_documents ADD COLUMN IF NOT EXISTS return_source_kind TEXT;
ALTER TABLE purchase_documents ADD COLUMN IF NOT EXISTS no_invoice BOOLEAN NOT NULL DEFAULT FALSE;
ALTER TABLE purchase_documents ADD COLUMN IF NOT EXISTS inspection_status TEXT NOT NULL DEFAULT 'NotRequired';
ALTER TABLE purchase_documents ADD COLUMN IF NOT EXISTS approval_status TEXT NOT NULL DEFAULT 'NotRequired';
ALTER TABLE purchase_document_lines ADD COLUMN IF NOT EXISTS return_condition TEXT NOT NULL DEFAULT 'Good';
ALTER TABLE purchase_document_lines ADD COLUMN IF NOT EXISTS return_reason_code TEXT;
