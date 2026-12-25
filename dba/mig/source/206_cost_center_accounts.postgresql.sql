-- 206 - Man 2026-12-25: creating a cost center creates and links
-- its expense and revenue accounts in the chart of accounts.
-- The center remains the analytic dimension on journal lines;
-- these columns store the linked postable account codes.

ALTER TABLE cost_centers ADD COLUMN IF NOT EXISTS expense_account_code TEXT;
ALTER TABLE cost_centers ADD COLUMN IF NOT EXISTS revenue_account_code TEXT;
