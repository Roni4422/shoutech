-- Add operational account-role metadata to the canonical chart of accounts.
-- The posting resolver and COA template seeder both depend on these columns.
-- Existing accounts remain valid: empty roles preserve guarded legacy-code fallback.
ALTER TABLE public.chart_of_accounts
    ADD COLUMN IF NOT EXISTS account_role VARCHAR(40) NOT NULL DEFAULT '';
ALTER TABLE public.chart_of_accounts
    ADD COLUMN IF NOT EXISTS system_role VARCHAR(80);
