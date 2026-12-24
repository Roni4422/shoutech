-- 201 - Man 2026-12-24: delete the distributor and supplier
-- price types everywhere, including the database. They are
-- replaced by history-derived prices: last sale to customer
-- (latest posted SAL/POS line, party-scoped when known) and
-- last purchase from supplier (latest posted purchase line,
-- party-scoped when known, stored last_purchase_cost fallback).
-- Columns dropped, units_json keys removed, price-list rows
-- deleted, party tiers naming distributor mapped onto Sale.

UPDATE parties SET price_tier = 'Sale'
WHERE UPPER(TRIM(COALESCE(price_tier, ''))) IN ('DISTRIBUTOR', 'SUPPLIER');

DELETE FROM item_price_list
WHERE UPPER(REPLACE(REPLACE(price_level, '-', ''), ' ', ''))
      IN ('DISTRIBUTOR', 'SUPPLIER');

UPDATE items
SET units_json = (
    SELECT json_group_array(json_remove(value,
        '$.PriceDistributor', '$.PriceSupplier'))
    FROM json_each(items.units_json)
)
WHERE units_json IS NOT NULL
  AND json_valid(units_json)
  AND json_type(units_json) = 'array'
  AND (units_json LIKE '%"PriceDistributor"%'
       OR units_json LIKE '%"PriceSupplier"%');

-- @if-column-exists items.price_distributor
ALTER TABLE items DROP COLUMN price_distributor;

-- @if-column-exists items.price_supplier
ALTER TABLE items DROP COLUMN price_supplier;
