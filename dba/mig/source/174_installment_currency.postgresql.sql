-- 174 - Persist the currency used by each installment plan.
-- Existing plans inherit their company's configured base currency. When no
-- company currency is configured, the empty value is preserved and collection
-- is blocked until the company/plan currency is explicitly configured.
-- @if-column-missing installments.currency_code
ALTER TABLE public.installments ADD COLUMN currency_code VARCHAR(3) NOT NULL DEFAULT '';
UPDATE public.installments AS i
SET currency_code = COALESCE((
    SELECT NULLIF(UPPER(BTRIM(c.currency_code)), '')
    FROM public.companies AS c
    WHERE c.company_code = i.company_id
), '')
WHERE i.currency_code = '';
