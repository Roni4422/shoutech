-- 201 - Man 2026-12-24: audit line mark colour.
-- The service row-number column (first column of every entry
-- table) carries the auditor's line mark: right-click the row
-- number, pick a colour, the line is tinted and the number cell
-- painted. The stored value is one fixed English key
-- (yellow/green/red/blue/orange/purple) or NULL = unmarked.
-- Marking is audit annotation, not a document edit: it persists
-- on the stored document line itself, posted documents included,
-- and never touches amounts, stock or GL.
-- Wired lines: commercial documents (sales/purchase incl.
-- returns, stock documents, quotations, POS) and journal
-- vouchers. Other tables mark for the session only until their
-- line model carries the column.

-- @if-column-missing sales_document_lines.mark_color
ALTER TABLE sales_document_lines ADD COLUMN mark_color TEXT;

-- @if-column-missing purchase_document_lines.mark_color
ALTER TABLE purchase_document_lines ADD COLUMN mark_color TEXT;

-- @if-column-missing journal_entry_lines.mark_color
ALTER TABLE journal_entry_lines ADD COLUMN mark_color TEXT;
