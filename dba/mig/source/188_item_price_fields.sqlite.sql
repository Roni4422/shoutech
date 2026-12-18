-- 188 - Item cost/work/supplier/approved price fields (SQLite).
-- The invoice price dropdown (owner 2026-12-17) offers sale, purchase,
-- cost, work, last purchase, supplier and approved prices, but only
-- sale/purchase had real stored fields: cost was mapped to
-- avg_cost/standard_cost, work to standard_cost, supplier to a
-- supplier price-list row or last purchase, and approved to any valid
-- price-list row. These columns give each kind its own persisted
-- card value (mirroring unit 1 of the item card's units grid,
-- like price_list/price_retail; other units carry theirs in
-- units_json). Zero means "not set": the resolver then falls back to
-- the previous mapping, so existing cards keep their behaviour.
-- PostgreSQL counterpart: postgresql/188_item_price_fields.sql.

-- @if-column-missing items.price_cost
ALTER TABLE items ADD COLUMN price_cost NUMERIC NOT NULL DEFAULT 0
    CHECK (price_cost >= 0);

-- @if-column-missing items.price_work
ALTER TABLE items ADD COLUMN price_work NUMERIC NOT NULL DEFAULT 0
    CHECK (price_work >= 0);

-- @if-column-missing items.price_supplier
ALTER TABLE items ADD COLUMN price_supplier NUMERIC NOT NULL DEFAULT 0
    CHECK (price_supplier >= 0);

-- @if-column-missing items.price_approved
ALTER TABLE items ADD COLUMN price_approved NUMERIC NOT NULL DEFAULT 0
    CHECK (price_approved >= 0);
