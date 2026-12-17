-- 187 - Material unit usage flag (PostgreSQL).
-- See the SQLite companion for the design note.

ALTER TABLE materials ADD COLUMN IF NOT EXISTS unit1_usage TEXT NOT NULL DEFAULT ''
    CHECK (unit1_usage IN ('', 'Sale', 'Purchase', 'Both'));

ALTER TABLE materials ADD COLUMN IF NOT EXISTS unit2_usage TEXT NOT NULL DEFAULT ''
    CHECK (unit2_usage IN ('', 'Sale', 'Purchase', 'Both'));

ALTER TABLE materials ADD COLUMN IF NOT EXISTS unit3_usage TEXT NOT NULL DEFAULT ''
    CHECK (unit3_usage IN ('', 'Sale', 'Purchase', 'Both'));

ALTER TABLE materials ADD COLUMN IF NOT EXISTS unit4_usage TEXT NOT NULL DEFAULT ''
    CHECK (unit4_usage IN ('', 'Sale', 'Purchase', 'Both'));

ALTER TABLE materials ADD COLUMN IF NOT EXISTS unit5_usage TEXT NOT NULL DEFAULT ''
    CHECK (unit5_usage IN ('', 'Sale', 'Purchase', 'Both'));
