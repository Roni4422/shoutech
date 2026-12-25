-- 174 - Persist the currency used by each installment plan.
-- Existing plans inherit their company's configured base currency. When no
-- company currency is configured, the empty value is preserved and collection
-- is blocked until the company/plan currency is explicitly configured.
-- @if-column-missing installments.currency_code
ALTER TABLE installments ADD COLUMN currency_code TEXT NOT NULL DEFAULT '';
UPDATE installments
SET currency_code = COALESCE((
    SELECT NULLIF(UPPER(TRIM(c.currency_code)), '')
    FROM companies c
    WHERE c.company_code = installments.company_id
), '')
WHERE currency_code = '';
