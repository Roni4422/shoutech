-- 188 - Material cost/work/supplier/approved price fields (PostgreSQL).
-- See the SQLite companion for the design note.

ALTER TABLE materials ADD COLUMN IF NOT EXISTS price_cost NUMERIC NOT NULL DEFAULT 0
    CHECK (price_cost >= 0);

ALTER TABLE materials ADD COLUMN IF NOT EXISTS price_work NUMERIC NOT NULL DEFAULT 0
    CHECK (price_work >= 0);

ALTER TABLE materials ADD COLUMN IF NOT EXISTS price_supplier NUMERIC NOT NULL DEFAULT 0
    CHECK (price_supplier >= 0);

ALTER TABLE materials ADD COLUMN IF NOT EXISTS price_approved NUMERIC NOT NULL DEFAULT 0
    CHECK (price_approved >= 0);
