-- 199 - Man 2026-12-24: delete the units-table Usage combo and
-- Customer price columns, including from the database. The
-- usage columns unit1..unit5_usage (migration 187) are dropped,
-- and any Usage / PriceCustomer keys stored inside units_json
-- are removed. Default unit selection now uses the card
-- sales/purchase/default unit fields.
UPDATE items
SET units_json = (
    SELECT COALESCE(jsonb_agg(elem - 'Usage' - 'PriceCustomer'), '[]'::jsonb)::text
    FROM jsonb_array_elements(units_json::jsonb) AS elem
)
WHERE units_json IS NOT NULL
  AND units_json LIKE '[%'
  AND (units_json LIKE '%"Usage"%' OR units_json LIKE '%"PriceCustomer"%');

ALTER TABLE items DROP COLUMN IF EXISTS unit1_usage;
ALTER TABLE items DROP COLUMN IF EXISTS unit2_usage;
ALTER TABLE items DROP COLUMN IF EXISTS unit3_usage;
ALTER TABLE items DROP COLUMN IF EXISTS unit4_usage;
ALTER TABLE items DROP COLUMN IF EXISTS unit5_usage;
