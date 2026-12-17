-- 190 - POS terminal definition: returns/exchange invoice
-- bindings + protection screen options (PostgreSQL).
-- Mirror of the SQLite variant; see that file for the design.
-- @if-column-missing pos_terminals.return_doc_kind
ALTER TABLE pos_terminals ADD COLUMN return_doc_kind TEXT;
-- @if-column-missing pos_terminals.exchange_doc_kind
ALTER TABLE pos_terminals ADD COLUMN exchange_doc_kind TEXT;
-- @if-column-missing pos_terminals.protection_enabled
ALTER TABLE pos_terminals ADD COLUMN protection_enabled BOOLEAN NOT NULL DEFAULT TRUE;
-- @if-column-missing pos_terminals.protection_auto_lock_minutes
ALTER TABLE pos_terminals ADD COLUMN protection_auto_lock_minutes INTEGER NOT NULL DEFAULT 0;
