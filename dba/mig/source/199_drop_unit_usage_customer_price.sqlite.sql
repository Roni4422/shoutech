-- 199 - Man 2026-12-24: delete the units-table Usage combo and
-- Customer price columns, including from the database. The
-- usage columns unit1..unit5_usage (migration 187) are dropped,
-- and any Usage / PriceCustomer keys stored inside units_json
-- are removed. Default unit selection now uses the card
-- sales/purchase/default unit fields.
UPDATE items
SET units_json = (
    SELECT json_group_array(json_remove(value, '$.Usage', '$.PriceCustomer'))
    FROM json_each(items.units_json)
)
WHERE units_json IS NOT NULL
  AND json_valid(units_json)
  AND json_type(units_json) = 'array'
  AND (units_json LIKE '%"Usage"%' OR units_json LIKE '%"PriceCustomer"%');

-- @if-column-exists items.unit1_usage
ALTER TABLE items DROP COLUMN unit1_usage;
-- @if-column-exists items.unit2_usage
ALTER TABLE items DROP COLUMN unit2_usage;
-- @if-column-exists items.unit3_usage
ALTER TABLE items DROP COLUMN unit3_usage;
-- @if-column-exists items.unit4_usage
ALTER TABLE items DROP COLUMN unit4_usage;
-- @if-column-exists items.unit5_usage
ALTER TABLE items DROP COLUMN unit5_usage;
