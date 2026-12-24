-- 200 - Man 2026-12-24: customer price model + nine price types.
-- Customer price is recorded from the posted sales invoice / POS
-- sale when the customer buys at a price different from the
-- item/unit sale price; it is never typed into a unit column
-- (deleted in 199) and never maintained by hand.
-- cust_price_hist is the append-only record (customer, item,
-- unit, price, sale price compared with, qty, invoice ref, date);
-- returns/reversals add compensating rows, rows are never edited.
-- The latest recorded price is mirrored into customer_prices by
-- the posting code so the existing resolver keeps offering it.
-- Exactly nine price types remain: sale, purchase, cost,
-- half-wholesale, wholesale, special, distributor, supplier,
-- average (derived). Retail, work, export, online, minimum and
-- approved prices are DELETED everywhere: columns dropped,
-- units_json keys removed, price-list rows and party tiers
-- naming them removed/mapped.

CREATE TABLE IF NOT EXISTS cust_price_hist (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    party_id INTEGER,
    party_code TEXT,
    item_id INTEGER NOT NULL,
    item_code TEXT NOT NULL DEFAULT '',
    unit TEXT NOT NULL DEFAULT '',
    price NUMERIC NOT NULL CHECK (price > 0),
    sale_price NUMERIC NOT NULL DEFAULT 0,
    qty NUMERIC NOT NULL DEFAULT 0,
    doc_kind TEXT NOT NULL,
    doc_id INTEGER NOT NULL,
    doc_no TEXT NOT NULL DEFAULT '',
    doc_date TEXT NOT NULL DEFAULT '',
    line_no INTEGER NOT NULL DEFAULT 0,
    entry_kind TEXT NOT NULL CHECK (entry_kind IN ('Sale', 'Return', 'Reversal')),
    created_by TEXT NOT NULL DEFAULT '',
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    is_deleted INTEGER NOT NULL DEFAULT 0
);

CREATE INDEX IF NOT EXISTS ix_cust_price_hist_item
    ON cust_price_hist(company_id, item_id, doc_date);
CREATE INDEX IF NOT EXISTS ix_cust_price_hist_party_item
    ON cust_price_hist(company_id, party_code, item_code, doc_date);
CREATE UNIQUE INDEX IF NOT EXISTS ux_cust_price_hist_doc_line
    ON cust_price_hist(doc_id, line_no, entry_kind);

-- Deleted price types: stored party tiers map onto Sale
-- (distributor/special/wholesale/half-wholesale stay).
UPDATE parties SET price_tier = 'Sale'
WHERE UPPER(TRIM(COALESCE(price_tier, ''))) IN ('RETAIL', 'EXPORT', 'ONLINE', 'LIST', 'WORK', 'APPROVED', 'MINIMUM', 'MIN');

-- Deleted price-list levels are removed.
DELETE FROM item_price_list
WHERE UPPER(REPLACE(REPLACE(price_level, '-', ''), ' ', ''))
      IN ('RETAIL', 'WORK', 'EXPORT', 'ONLINE', 'MINIMUM', 'MIN', 'APPROVED');

UPDATE items
SET units_json = (
    SELECT json_group_array(json_remove(value,
        '$.PriceRetail', '$.PriceWork', '$.PriceExport',
        '$.PriceOnline', '$.PriceMin', '$.PriceApproved'))
    FROM json_each(items.units_json)
)
WHERE units_json IS NOT NULL
  AND json_valid(units_json)
  AND json_type(units_json) = 'array'
  AND (units_json LIKE '%"PriceRetail"%' OR units_json LIKE '%"PriceWork"%'
       OR units_json LIKE '%"PriceExport"%' OR units_json LIKE '%"PriceOnline"%'
       OR units_json LIKE '%"PriceApproved"%');

-- @if-column-exists items.price_retail
ALTER TABLE items DROP COLUMN price_retail;

-- @if-column-exists items.price_work
ALTER TABLE items DROP COLUMN price_work;

-- @if-column-exists items.price_export
ALTER TABLE items DROP COLUMN price_export;

-- @if-column-exists items.price_online
ALTER TABLE items DROP COLUMN price_online;

-- @if-column-exists items.price_min
ALTER TABLE items DROP COLUMN price_min;

-- @if-column-exists items.price_approved
ALTER TABLE items DROP COLUMN price_approved;
