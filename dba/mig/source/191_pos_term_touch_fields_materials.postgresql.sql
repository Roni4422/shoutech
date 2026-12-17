-- 191 - POS terminal definition: touch enable, material groups,
-- POS fields, customized materials (PostgreSQL).
-- Mirror of the SQLite variant; see that file for the design.
-- @if-column-missing pos_terminal_touch.touch_enabled
ALTER TABLE pos_terminal_touch ADD COLUMN touch_enabled BOOLEAN NOT NULL DEFAULT TRUE;
-- @if-column-missing pos_terminal_touch.show_material_groups
ALTER TABLE pos_terminal_touch ADD COLUMN show_material_groups BOOLEAN NOT NULL DEFAULT FALSE;
-- @if-column-missing pos_terminal_touch.show_customer_field
ALTER TABLE pos_terminal_touch ADD COLUMN show_customer_field BOOLEAN NOT NULL DEFAULT TRUE;
-- @if-column-missing pos_terminal_touch.show_rep_field
ALTER TABLE pos_terminal_touch ADD COLUMN show_rep_field BOOLEAN NOT NULL DEFAULT TRUE;
-- @if-column-missing pos_terminal_touch.show_discount_field
ALTER TABLE pos_terminal_touch ADD COLUMN show_discount_field BOOLEAN NOT NULL DEFAULT TRUE;
CREATE TABLE IF NOT EXISTS pos_terminal_materials (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    terminal_code TEXT NOT NULL,
    material_code TEXT NOT NULL,
    sort_order INTEGER NOT NULL DEFAULT 0,
    is_deleted BOOLEAN NOT NULL DEFAULT FALSE,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_by TEXT,
    updated_at TIMESTAMPTZ
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_pos_terminal_materials
    ON pos_terminal_materials(company_id, terminal_code, material_code)
    WHERE is_deleted = FALSE;
