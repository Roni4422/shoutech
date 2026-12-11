-- 173 - HR end-of-service + final settlement (SQLite).
-- EOS tiers are company DATA in hr_eos_tiers (seeded by the repository
-- default on first settings save; absent rows = the documented common
-- Arab pattern 15 days/year for the first 5 years, then 30 days/year —
-- a configurable default, not legal advice). hr_payroll_settings gains
-- the EOS wage basis and GL accounts so Options/settings is the real
-- consumer. hr_final_settlements snapshots every input and amount;
-- hr_settlement_leave_lines snapshots encashed paid leave so posting
-- consumes balances and reversal restores them exactly.
-- hr_loan_recoveries is rebuilt so a recovery can belong to a final
-- settlement instead of a payroll run (run/payslip become nullable,
-- settlement_id added, status widened with Reversed for audit).
-- Permissions HR.SETTLEMENT.VIEW/EDIT/POST seed like HR.LOAN.*:
-- posting is sensitive and administrator-only until granted wider.

-- @if-column-missing hr_payroll_settings.eos_wage_basis
ALTER TABLE hr_payroll_settings ADD COLUMN eos_wage_basis TEXT NOT NULL DEFAULT 'BaseSalary'
    CHECK (eos_wage_basis IN ('BaseSalary','LastGross'));
-- @if-column-missing hr_payroll_settings.eos_expense_account
ALTER TABLE hr_payroll_settings ADD COLUMN eos_expense_account TEXT NOT NULL DEFAULT '501';
-- @if-column-missing hr_payroll_settings.eos_payable_account
ALTER TABLE hr_payroll_settings ADD COLUMN eos_payable_account TEXT NOT NULL DEFAULT '2204';

CREATE TABLE IF NOT EXISTS hr_eos_tiers (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    line_no INTEGER NOT NULL DEFAULT 0,
    from_years REAL NOT NULL DEFAULT 0 CHECK (from_years >= 0),
    to_years REAL CHECK (to_years IS NULL OR to_years > from_years),
    days_per_year REAL NOT NULL DEFAULT 0 CHECK (days_per_year >= 0 AND days_per_year <= 366)
);
CREATE INDEX IF NOT EXISTS ix_hr_eos_tiers_company
    ON hr_eos_tiers(company_id, line_no);

CREATE TABLE IF NOT EXISTS hr_final_settlements (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    settlement_no TEXT NOT NULL,
    employee_id TEXT NOT NULL REFERENCES hr_employees(id),
    hire_date TEXT NOT NULL,
    termination_date TEXT NOT NULL,
    termination_reason TEXT,
    previous_status TEXT NOT NULL DEFAULT 'Active',
    service_years REAL NOT NULL DEFAULT 0,
    monthly_wage REAL NOT NULL DEFAULT 0 CHECK (monthly_wage >= 0),
    wage_basis TEXT NOT NULL DEFAULT 'BaseSalary'
        CHECK (wage_basis IN ('BaseSalary','LastGross')),
    divisor REAL NOT NULL DEFAULT 30 CHECK (divisor > 0),
    eos_factor_percent REAL NOT NULL DEFAULT 100
        CHECK (eos_factor_percent >= 0 AND eos_factor_percent <= 100),
    eos_days REAL NOT NULL DEFAULT 0,
    eos_amount REAL NOT NULL DEFAULT 0,
    leave_days REAL NOT NULL DEFAULT 0,
    leave_amount REAL NOT NULL DEFAULT 0,
    unpaid_salary_days REAL NOT NULL DEFAULT 0,
    unpaid_salary_amount REAL NOT NULL DEFAULT 0,
    other_earnings REAL NOT NULL DEFAULT 0 CHECK (other_earnings >= 0),
    loan_deductions REAL NOT NULL DEFAULT 0,
    other_deductions REAL NOT NULL DEFAULT 0 CHECK (other_deductions >= 0),
    other_deduction_account TEXT,
    net_amount REAL NOT NULL DEFAULT 0,
    expense_account TEXT NOT NULL DEFAULT '501',
    payable_account TEXT NOT NULL DEFAULT '2204',
    currency_code TEXT NOT NULL DEFAULT 'SAR',
    status TEXT NOT NULL DEFAULT 'Draft'
        CHECK (status IN ('Draft','Posted','Reversed')),
    journal_entry_id TEXT,
    journal_doc_no TEXT,
    reversed_journal_doc_no TEXT,
    notes TEXT,
    posted_by TEXT,
    posted_at TEXT,
    is_deleted INTEGER NOT NULL DEFAULT 0,
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    updated_by TEXT,
    updated_at TEXT
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_hr_final_settlements_company_no
    ON hr_final_settlements(company_id, settlement_no) WHERE is_deleted = 0;
-- One live settlement per employee: a second EOS payment for the same
-- service is impossible while a Draft/Posted document stands.
CREATE UNIQUE INDEX IF NOT EXISTS ux_hr_final_settlements_live_employee
    ON hr_final_settlements(company_id, employee_id)
    WHERE is_deleted = 0 AND status IN ('Draft','Posted');
CREATE INDEX IF NOT EXISTS ix_hr_final_settlements_company_status
    ON hr_final_settlements(company_id, status, termination_date) WHERE is_deleted = 0;

CREATE TABLE IF NOT EXISTS hr_settlement_leave_lines (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    settlement_id TEXT NOT NULL REFERENCES hr_final_settlements(id),
    leave_type_id TEXT NOT NULL REFERENCES hr_leave_types(id),
    leave_type_code TEXT NOT NULL DEFAULT '',
    year INTEGER NOT NULL,
    days REAL NOT NULL CHECK (days > 0),
    amount REAL NOT NULL DEFAULT 0
);
CREATE INDEX IF NOT EXISTS ix_hr_settlement_leave_lines_settlement
    ON hr_settlement_leave_lines(settlement_id);

-- Rebuild loan recoveries: settlement recoveries carry no run/payslip.
CREATE TABLE hr_loan_recoveries_new (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    loan_id TEXT NOT NULL REFERENCES hr_employee_loans(id),
    run_id TEXT REFERENCES hr_payroll_runs(id),
    payslip_id TEXT REFERENCES hr_payslips(id),
    settlement_id TEXT REFERENCES hr_final_settlements(id),
    amount REAL NOT NULL CHECK (amount > 0),
    status TEXT NOT NULL DEFAULT 'Draft' CHECK (status IN ('Draft','Posted','Reversed')),
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    updated_by TEXT,
    updated_at TEXT,
    CHECK (run_id IS NOT NULL OR settlement_id IS NOT NULL)
);
INSERT INTO hr_loan_recoveries_new (id, company_id, loan_id, run_id, payslip_id, settlement_id, amount, status, created_by, created_at, updated_by, updated_at)
SELECT id, company_id, loan_id, run_id, payslip_id, NULL, amount, status, created_by, created_at, updated_by, updated_at FROM hr_loan_recoveries;
DROP TABLE hr_loan_recoveries;
ALTER TABLE hr_loan_recoveries_new RENAME TO hr_loan_recoveries;
CREATE UNIQUE INDEX IF NOT EXISTS ux_hr_loan_recoveries_loan_run
    ON hr_loan_recoveries(loan_id, run_id) WHERE run_id IS NOT NULL;
CREATE UNIQUE INDEX IF NOT EXISTS ux_hr_loan_recoveries_loan_settlement
    ON hr_loan_recoveries(loan_id, settlement_id) WHERE settlement_id IS NOT NULL;
CREATE INDEX IF NOT EXISTS ix_hr_loan_recoveries_company_run
    ON hr_loan_recoveries(company_id, run_id, status);
CREATE INDEX IF NOT EXISTS ix_hr_loan_recoveries_settlement
    ON hr_loan_recoveries(settlement_id, status);

INSERT OR IGNORE INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('HR.SETTLEMENT.VIEW','HR Final Settlement - View','HR','SETTLEMENT','VIEW','HR Final Settlement - View','HR Final Settlement - View','View end-of-service final settlements (migration 173)',386,0);
UPDATE permissions SET group_code='HR',feature_code='SETTLEMENT',operation_code='VIEW',name_ar='HR Final Settlement - View',name_en='HR Final Settlement - View',display_order=386,is_sensitive=0 WHERE permission_code='HR.SETTLEMENT.VIEW';
INSERT OR IGNORE INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('HR.SETTLEMENT.EDIT','HR Final Settlement - Edit','HR','SETTLEMENT','EDIT','HR Final Settlement - Edit','HR Final Settlement - Edit','Create draft end-of-service final settlements (migration 173)',387,1);
UPDATE permissions SET group_code='HR',feature_code='SETTLEMENT',operation_code='EDIT',name_ar='HR Final Settlement - Edit',name_en='HR Final Settlement - Edit',display_order=387,is_sensitive=1 WHERE permission_code='HR.SETTLEMENT.EDIT';
INSERT OR IGNORE INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('HR.SETTLEMENT.POST','HR Final Settlement - Post','HR','SETTLEMENT','POST','HR Final Settlement - Post','HR Final Settlement - Post','Post and reverse end-of-service final settlements (migration 173)',388,1);
UPDATE permissions SET group_code='HR',feature_code='SETTLEMENT',operation_code='POST',name_ar='HR Final Settlement - Post',name_en='HR Final Settlement - Post',display_order=388,is_sensitive=1 WHERE permission_code='HR.SETTLEMENT.POST';
INSERT OR IGNORE INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code = 'ROLE_ADMINISTRATOR' AND r.is_active = 1 AND p.is_active = 1 AND p.permission_code IN ('HR.SETTLEMENT.VIEW','HR.SETTLEMENT.EDIT','HR.SETTLEMENT.POST');
INSERT OR IGNORE INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code IN ('ROLE_USER','ROLE_VIEWER') AND r.is_active = 1 AND p.is_active = 1 AND p.permission_code = 'HR.SETTLEMENT.VIEW';
