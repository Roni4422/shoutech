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
-- @if-column-missing purchase_documents.return_reason_code
ALTER TABLE purchase_documents ADD COLUMN return_reason_code TEXT;
-- @if-column-missing purchase_documents.return_source_kind
ALTER TABLE purchase_documents ADD COLUMN return_source_kind TEXT;
-- @if-column-missing purchase_documents.no_invoice
ALTER TABLE purchase_documents ADD COLUMN no_invoice INTEGER NOT NULL DEFAULT 0;
-- @if-column-missing purchase_documents.inspection_status
ALTER TABLE purchase_documents ADD COLUMN inspection_status TEXT NOT NULL DEFAULT 'NotRequired';
-- @if-column-missing purchase_documents.approval_status
ALTER TABLE purchase_documents ADD COLUMN approval_status TEXT NOT NULL DEFAULT 'NotRequired';
-- @if-column-missing purchase_document_lines.return_condition
ALTER TABLE purchase_document_lines ADD COLUMN return_condition TEXT NOT NULL DEFAULT 'Good';
-- @if-column-missing purchase_document_lines.return_reason_code
ALTER TABLE purchase_document_lines ADD COLUMN return_reason_code TEXT;
