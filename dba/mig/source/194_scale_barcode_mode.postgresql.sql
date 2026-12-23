-- 194 - Scale-label barcode mode (weight or price-embedded) and
-- GS1 check-digit validation. Additive; existing templates keep
-- weight mode without check-digit validation.
-- @if-column-missing barcode_templates.mode
ALTER TABLE barcode_templates ADD COLUMN mode TEXT NOT NULL DEFAULT 'Weight';
-- @if-column-missing barcode_templates.check_digit
ALTER TABLE barcode_templates ADD COLUMN check_digit INTEGER NOT NULL DEFAULT 0;
