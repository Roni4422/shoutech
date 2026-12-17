-- Add operational account-role metadata to the canonical chart of accounts.
-- The posting resolver and COA template seeder both depend on these columns.
-- Existing accounts remain valid: empty roles preserve guarded legacy-code fallback.
-- @if-column-missing chart_of_accounts.account_role
ALTER TABLE chart_of_accounts ADD COLUMN account_role TEXT NOT NULL DEFAULT '';
-- @if-column-missing chart_of_accounts.system_role
ALTER TABLE chart_of_accounts ADD COLUMN system_role TEXT;
