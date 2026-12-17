-- 187 - Material unit usage flag (SQLite).
-- Phenix units-table last column (owner 2026-12-17): each unit row
-- carries Sale, Purchase, Sale+Purchase (Both) or empty. Empty is
-- the legacy default and appears on both sides, so existing cards
-- keep working; Sale units appear only in sales invoices/POS and
-- barcode printing, Purchase units only in purchase invoices.
-- units_json carries the flag for every row (MatUnitRow.Usage);
-- these columns mirror the first five rows for SQL-side filtering
-- (POS product search) and legacy cards without units_json.
-- PostgreSQL counterpart: postgresql/187_material_unit_usage.sql.

-- @if-column-missing materials.unit1_usage
ALTER TABLE materials ADD COLUMN unit1_usage TEXT NOT NULL DEFAULT ''
    CHECK (unit1_usage IN ('', 'Sale', 'Purchase', 'Both'));

-- @if-column-missing materials.unit2_usage
ALTER TABLE materials ADD COLUMN unit2_usage TEXT NOT NULL DEFAULT ''
    CHECK (unit2_usage IN ('', 'Sale', 'Purchase', 'Both'));

-- @if-column-missing materials.unit3_usage
ALTER TABLE materials ADD COLUMN unit3_usage TEXT NOT NULL DEFAULT ''
    CHECK (unit3_usage IN ('', 'Sale', 'Purchase', 'Both'));

-- @if-column-missing materials.unit4_usage
ALTER TABLE materials ADD COLUMN unit4_usage TEXT NOT NULL DEFAULT ''
    CHECK (unit4_usage IN ('', 'Sale', 'Purchase', 'Both'));

-- @if-column-missing materials.unit5_usage
ALTER TABLE materials ADD COLUMN unit5_usage TEXT NOT NULL DEFAULT ''
    CHECK (unit5_usage IN ('', 'Sale', 'Purchase', 'Both'));
