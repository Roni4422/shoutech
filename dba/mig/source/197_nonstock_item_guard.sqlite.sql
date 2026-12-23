-- 195 - Service / NonStock items are never stock (owner rule).
-- Backfill inconsistent triples, then guard the table so no writer
-- (card, import, direct SQL) can persist a Service or NonStock
-- item as stocked again. Sellable/purchasable flags are untouched.
UPDATE items
SET is_service = 1, is_stocked = 0
WHERE LOWER(COALESCE(item_type, '')) = 'service'
   OR COALESCE(is_service, 0) = 1;
UPDATE items
SET is_stocked = 0
WHERE LOWER(COALESCE(item_type, '')) IN ('nonstock', 'non-stock', 'non_stock');
CREATE TRIGGER IF NOT EXISTS trg_items_nonstock_guard_insert
BEFORE INSERT ON items
WHEN COALESCE(NEW.is_stocked, 0) = 1
 AND (COALESCE(NEW.is_service, 0) = 1
      OR LOWER(COALESCE(NEW.item_type, '')) IN ('service', 'nonstock', 'non-stock', 'non_stock'))
BEGIN
    SELECT RAISE(ABORT, 'Service/non-stock item cannot be stocked');
END;
CREATE TRIGGER IF NOT EXISTS trg_items_nonstock_guard_update
BEFORE UPDATE ON items
WHEN COALESCE(NEW.is_stocked, 0) = 1
 AND (COALESCE(NEW.is_service, 0) = 1
      OR LOWER(COALESCE(NEW.item_type, '')) IN ('service', 'nonstock', 'non-stock', 'non_stock'))
BEGIN
    SELECT RAISE(ABORT, 'Service/non-stock item cannot be stocked');
END;
