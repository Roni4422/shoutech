-- 195 - POS terminal hardware & printing profile (PostgreSQL).
-- Per-terminal receipt width (58/80/custom mm), auto/direct print,
-- drawer-on-cash, barcode printer and customer display. Existing
-- terminals keep historic behaviour: 80mm, auto+direct print on,
-- drawer opens on cash, customer display off.
-- @if-column-missing pos_terminals.receipt_width_mm
ALTER TABLE pos_terminals ADD COLUMN receipt_width_mm INTEGER NOT NULL DEFAULT 80;
-- @if-column-missing pos_terminals.auto_print_receipt
ALTER TABLE pos_terminals ADD COLUMN auto_print_receipt BOOLEAN NOT NULL DEFAULT TRUE;
-- @if-column-missing pos_terminals.direct_print
ALTER TABLE pos_terminals ADD COLUMN direct_print BOOLEAN NOT NULL DEFAULT TRUE;
-- @if-column-missing pos_terminals.open_drawer_on_cash
ALTER TABLE pos_terminals ADD COLUMN open_drawer_on_cash BOOLEAN NOT NULL DEFAULT TRUE;
-- @if-column-missing pos_terminals.barcode_printer_name
ALTER TABLE pos_terminals ADD COLUMN barcode_printer_name TEXT;
-- @if-column-missing pos_terminals.customer_display_enabled
ALTER TABLE pos_terminals ADD COLUMN customer_display_enabled BOOLEAN NOT NULL DEFAULT FALSE;
-- @if-column-missing pos_terminals.customer_display_text
ALTER TABLE pos_terminals ADD COLUMN customer_display_text TEXT;
