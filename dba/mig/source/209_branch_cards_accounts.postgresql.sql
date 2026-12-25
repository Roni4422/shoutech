-- 209 - Man 2026-12-25: branch account movement must know where
-- the branch cards are, which accounts belong to each branch, and
-- what movements happened on a branch. Company branch cards with
-- their linked GL accounts (current/cash/bank/receivable/payable/
-- revenue/expense), warehouse and cost center.
CREATE TABLE IF NOT EXISTS branches (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    code TEXT NOT NULL,
    name_ar TEXT,
    name_en TEXT,
    is_main BOOLEAN NOT NULL DEFAULT false,
    warehouse_code TEXT,
    cost_center_code TEXT,
    current_account_code TEXT,
    cash_account_code TEXT,
    bank_account_code TEXT,
    receivable_account_code TEXT,
    payable_account_code TEXT,
    revenue_account_code TEXT,
    expense_account_code TEXT,
    city TEXT,
    country TEXT,
    address TEXT,
    phone TEXT,
    is_active BOOLEAN NOT NULL DEFAULT true,
    notes TEXT,
    is_deleted BOOLEAN NOT NULL DEFAULT false,
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT (now()),
    updated_by TEXT,
    updated_at TEXT
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_branches_company_code
    ON branches(company_id, code) WHERE is_deleted = false;
CREATE INDEX IF NOT EXISTS ix_branches_company_name
    ON branches(company_id, name_ar, name_en);
