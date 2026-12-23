-- 195 - Service / NonStock items are never stock (owner rule).
-- Backfill inconsistent triples, then guard the table so no writer
-- (card, import, direct SQL) can persist a Service or NonStock
-- item as stocked again. Sellable/purchasable flags are untouched.
UPDATE items
SET is_service = TRUE, is_stocked = FALSE
WHERE LOWER(COALESCE(item_type, '')) = 'service'
   OR COALESCE(is_service, FALSE) = TRUE;
UPDATE items
SET is_stocked = FALSE
WHERE LOWER(COALESCE(item_type, '')) IN ('nonstock', 'non-stock', 'non_stock');
CREATE OR REPLACE FUNCTION fn_items_nonstock_guard() RETURNS trigger AS $$
BEGIN
    IF COALESCE(NEW.is_stocked, FALSE) = TRUE
       AND (COALESCE(NEW.is_service, FALSE) = TRUE
            OR LOWER(COALESCE(NEW.item_type, '')) IN ('service', 'nonstock', 'non-stock', 'non_stock')) THEN
        RAISE EXCEPTION 'Service/non-stock item cannot be stocked';
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;
DROP TRIGGER IF EXISTS trg_items_nonstock_guard ON items;
CREATE TRIGGER trg_items_nonstock_guard
BEFORE INSERT OR UPDATE ON items
FOR EACH ROW EXECUTE FUNCTION fn_items_nonstock_guard();
