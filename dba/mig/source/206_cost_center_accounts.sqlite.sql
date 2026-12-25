-- 206 - Man 2026-12-25: creating a cost center creates and links
-- its expense and revenue accounts in the chart of accounts.
-- The center remains the analytic dimension on journal lines;
-- these columns store the linked postable account codes.

-- @if-column-missing cost_centers.expense_account_code
ALTER TABLE cost_centers ADD COLUMN expense_account_code TEXT;

-- @if-column-missing cost_centers.revenue_account_code
ALTER TABLE cost_centers ADD COLUMN revenue_account_code TEXT;
