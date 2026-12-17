-- 190 - POS terminal definition: returns/exchange invoice
-- bindings + protection screen options (SQLite).
-- Owner video of the POS definition window (2026-12-17), legible
-- fields only: sales / returns / exchange invoices, touch /
-- protection screen. Sales binding exists (124); returns and
-- exchange bindings and the protection options were missing.
-- return_doc_kind: 'SRT' (sales return, the only return kind the
-- posting engine issues). exchange_doc_kind: 'POS' or 'SAL' for
-- the exchange's new sale leg. protection_enabled defaults on;
-- protection_auto_lock_minutes 0 = manual only.
-- @if-column-missing pos_terminals.return_doc_kind
ALTER TABLE pos_terminals ADD COLUMN return_doc_kind TEXT;
-- @if-column-missing pos_terminals.exchange_doc_kind
ALTER TABLE pos_terminals ADD COLUMN exchange_doc_kind TEXT;
-- @if-column-missing pos_terminals.protection_enabled
ALTER TABLE pos_terminals ADD COLUMN protection_enabled INTEGER NOT NULL DEFAULT 1;
-- @if-column-missing pos_terminals.protection_auto_lock_minutes
ALTER TABLE pos_terminals ADD COLUMN protection_auto_lock_minutes INTEGER NOT NULL DEFAULT 0;
