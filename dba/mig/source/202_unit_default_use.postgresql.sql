-- 202 - Man 2026-12-24: Phenix basic-unit marker.
-- Supersedes the Usage column deleted by migration 199: the
-- units table gains a marker column after Barcode choosing
-- the basic sale/purchase unit shown first in invoices and
-- POS. Per unit: 'Sale' (بيع), 'Purchase' (شراء) or 'Both'
-- (بيع وشراء); empty (the default) means unmarked and the
-- existing sales/purchase/default-unit fallback applies.
-- Priority/default only, never exclusion. units_json is
-- authoritative for every unit (unlimited); these columns
-- mirror units 1-5 like unitN/unitN_factor/unitN_barcode.

ALTER TABLE items ADD COLUMN IF NOT EXISTS unit1_default_use TEXT NOT NULL DEFAULT '' CHECK (unit1_default_use IN ('', 'Sale', 'Purchase', 'Both'));
ALTER TABLE items ADD COLUMN IF NOT EXISTS unit2_default_use TEXT NOT NULL DEFAULT '' CHECK (unit2_default_use IN ('', 'Sale', 'Purchase', 'Both'));
ALTER TABLE items ADD COLUMN IF NOT EXISTS unit3_default_use TEXT NOT NULL DEFAULT '' CHECK (unit3_default_use IN ('', 'Sale', 'Purchase', 'Both'));
ALTER TABLE items ADD COLUMN IF NOT EXISTS unit4_default_use TEXT NOT NULL DEFAULT '' CHECK (unit4_default_use IN ('', 'Sale', 'Purchase', 'Both'));
ALTER TABLE items ADD COLUMN IF NOT EXISTS unit5_default_use TEXT NOT NULL DEFAULT '' CHECK (unit5_default_use IN ('', 'Sale', 'Purchase', 'Both'));

-- Backfill the mirror from units_json where a marker was
-- already stored there (e.g. imported before this migration).
UPDATE items
SET unit1_default_use = COALESCE(NULLIF(units_json::jsonb -> 0 ->> 'DefaultUse', ''), ''),
    unit2_default_use = COALESCE(NULLIF(units_json::jsonb -> 1 ->> 'DefaultUse', ''), ''),
    unit3_default_use = COALESCE(NULLIF(units_json::jsonb -> 2 ->> 'DefaultUse', ''), ''),
    unit4_default_use = COALESCE(NULLIF(units_json::jsonb -> 3 ->> 'DefaultUse', ''), ''),
    unit5_default_use = COALESCE(NULLIF(units_json::jsonb -> 4 ->> 'DefaultUse', ''), '')
WHERE units_json IS NOT NULL
  AND units_json LIKE '[%'
  AND units_json LIKE '%"DefaultUse"%'
  AND COALESCE(units_json::jsonb -> 0 ->> 'DefaultUse', '') IN ('', 'Sale', 'Purchase', 'Both')
  AND COALESCE(units_json::jsonb -> 1 ->> 'DefaultUse', '') IN ('', 'Sale', 'Purchase', 'Both')
  AND COALESCE(units_json::jsonb -> 2 ->> 'DefaultUse', '') IN ('', 'Sale', 'Purchase', 'Both')
  AND COALESCE(units_json::jsonb -> 3 ->> 'DefaultUse', '') IN ('', 'Sale', 'Purchase', 'Both')
  AND COALESCE(units_json::jsonb -> 4 ->> 'DefaultUse', '') IN ('', 'Sale', 'Purchase', 'Both');
