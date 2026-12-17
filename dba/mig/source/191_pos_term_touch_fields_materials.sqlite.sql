-- 191 - POS terminal definition: touch enable, material groups,
-- POS fields, customized materials (SQLite).
-- Owner definition-window video (2026-12-17), legible functions:
-- touch enable, customize materials, show material groups,
-- POS-fields button. Touch/field options live on
-- pos_terminal_touch; the customized assortment is one row per
-- material assigned to the point.
-- @if-column-missing pos_terminal_touch.touch_enabled
ALTER TABLE pos_terminal_touch ADD COLUMN touch_enabled INTEGER NOT NULL DEFAULT 1;
-- @if-column-missing pos_terminal_touch.show_material_groups
ALTER TABLE pos_terminal_touch ADD COLUMN show_material_groups INTEGER NOT NULL DEFAULT 0;
-- @if-column-missing pos_terminal_touch.show_customer_field
ALTER TABLE pos_terminal_touch ADD COLUMN show_customer_field INTEGER NOT NULL DEFAULT 1;
-- @if-column-missing pos_terminal_touch.show_rep_field
ALTER TABLE pos_terminal_touch ADD COLUMN show_rep_field INTEGER NOT NULL DEFAULT 1;
-- @if-column-missing pos_terminal_touch.show_discount_field
ALTER TABLE pos_terminal_touch ADD COLUMN show_discount_field INTEGER NOT NULL DEFAULT 1;
CREATE TABLE IF NOT EXISTS pos_terminal_materials (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    terminal_code TEXT NOT NULL,
    material_code TEXT NOT NULL,
    sort_order INTEGER NOT NULL DEFAULT 0,
    is_deleted INTEGER NOT NULL DEFAULT 0,
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    updated_by TEXT,
    updated_at TEXT
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_pos_terminal_materials
    ON pos_terminal_materials(company_id, terminal_code, material_code)
    WHERE is_deleted = 0;
