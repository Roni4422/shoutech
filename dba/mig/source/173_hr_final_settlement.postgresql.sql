-- 173 - HR end-of-service + final settlement (PostgreSQL).
-- See the SQLite companion for the design note. Dialect differences
-- only: uuid ids, NUMERIC money, BOOLEAN flags, TIMESTAMPTZ stamps,
-- ON CONFLICT seed upserts, ALTER-based recovery widening.

ALTER TABLE hr_payroll_settings ADD COLUMN IF NOT EXISTS eos_wage_basis TEXT NOT NULL DEFAULT 'BaseSalary';
ALTER TABLE hr_payroll_settings ADD COLUMN IF NOT EXISTS eos_expense_account TEXT NOT NULL DEFAULT '501';
ALTER TABLE hr_payroll_settings ADD COLUMN IF NOT EXISTS eos_payable_account TEXT NOT NULL DEFAULT '2204';
DO $$ BEGIN
    ALTER TABLE hr_payroll_settings ADD CONSTRAINT hr_payroll_settings_eos_wage_basis_check
        CHECK (eos_wage_basis IN ('BaseSalary','LastGross'));
EXCEPTION WHEN duplicate_object THEN NULL;
END $$;

CREATE TABLE IF NOT EXISTS hr_eos_tiers (
    id uuid PRIMARY KEY,
    company_id TEXT NOT NULL,
    line_no INTEGER NOT NULL DEFAULT 0,
    from_years NUMERIC NOT NULL DEFAULT 0 CHECK (from_years >= 0),
    to_years NUMERIC CHECK (to_years IS NULL OR to_years > from_years),
    days_per_year NUMERIC NOT NULL DEFAULT 0 CHECK (days_per_year >= 0 AND days_per_year <= 366)
);
CREATE INDEX IF NOT EXISTS ix_hr_eos_tiers_company
    ON hr_eos_tiers(company_id, line_no);

CREATE TABLE IF NOT EXISTS hr_final_settlements (
    id uuid PRIMARY KEY,
    company_id TEXT NOT NULL,
    settlement_no TEXT NOT NULL,
    employee_id uuid NOT NULL REFERENCES hr_employees(id),
    hire_date TEXT NOT NULL,
    termination_date TEXT NOT NULL,
    termination_reason TEXT,
    previous_status TEXT NOT NULL DEFAULT 'Active',
    service_years NUMERIC NOT NULL DEFAULT 0,
    monthly_wage NUMERIC NOT NULL DEFAULT 0 CHECK (monthly_wage >= 0),
    wage_basis TEXT NOT NULL DEFAULT 'BaseSalary'
        CHECK (wage_basis IN ('BaseSalary','LastGross')),
    divisor NUMERIC NOT NULL DEFAULT 30 CHECK (divisor > 0),
    eos_factor_percent NUMERIC NOT NULL DEFAULT 100
        CHECK (eos_factor_percent >= 0 AND eos_factor_percent <= 100),
    eos_days NUMERIC NOT NULL DEFAULT 0,
    eos_amount NUMERIC NOT NULL DEFAULT 0,
    leave_days NUMERIC NOT NULL DEFAULT 0,
    leave_amount NUMERIC NOT NULL DEFAULT 0,
    unpaid_salary_days NUMERIC NOT NULL DEFAULT 0,
    unpaid_salary_amount NUMERIC NOT NULL DEFAULT 0,
    other_earnings NUMERIC NOT NULL DEFAULT 0 CHECK (other_earnings >= 0),
    loan_deductions NUMERIC NOT NULL DEFAULT 0,
    other_deductions NUMERIC NOT NULL DEFAULT 0 CHECK (other_deductions >= 0),
    other_deduction_account TEXT,
    net_amount NUMERIC NOT NULL DEFAULT 0,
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
    posted_at TIMESTAMPTZ,
    is_deleted BOOLEAN NOT NULL DEFAULT FALSE,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_by TEXT,
    updated_at TIMESTAMPTZ
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_hr_final_settlements_company_no
    ON hr_final_settlements(company_id, settlement_no) WHERE is_deleted = FALSE;
CREATE UNIQUE INDEX IF NOT EXISTS ux_hr_final_settlements_live_employee
    ON hr_final_settlements(company_id, employee_id)
    WHERE is_deleted = FALSE AND status IN ('Draft','Posted');
CREATE INDEX IF NOT EXISTS ix_hr_final_settlements_company_status
    ON hr_final_settlements(company_id, status, termination_date) WHERE is_deleted = FALSE;

CREATE TABLE IF NOT EXISTS hr_settlement_leave_lines (
    id uuid PRIMARY KEY,
    company_id TEXT NOT NULL,
    settlement_id uuid NOT NULL REFERENCES hr_final_settlements(id),
    leave_type_id uuid NOT NULL REFERENCES hr_leave_types(id),
    leave_type_code TEXT NOT NULL DEFAULT '',
    year INTEGER NOT NULL,
    days NUMERIC NOT NULL CHECK (days > 0),
    amount NUMERIC NOT NULL DEFAULT 0
);
CREATE INDEX IF NOT EXISTS ix_hr_settlement_leave_lines_settlement
    ON hr_settlement_leave_lines(settlement_id);

-- Settlement recoveries carry no run/payslip; Reversed keeps audit.
ALTER TABLE hr_loan_recoveries ADD COLUMN IF NOT EXISTS settlement_id uuid REFERENCES hr_final_settlements(id);
ALTER TABLE hr_loan_recoveries ALTER COLUMN run_id DROP NOT NULL;
ALTER TABLE hr_loan_recoveries ALTER COLUMN payslip_id DROP NOT NULL;
ALTER TABLE hr_loan_recoveries DROP CONSTRAINT IF EXISTS hr_loan_recoveries_status_check;
ALTER TABLE hr_loan_recoveries ADD CONSTRAINT hr_loan_recoveries_status_check
    CHECK (status IN ('Draft','Posted','Reversed'));
CREATE UNIQUE INDEX IF NOT EXISTS ux_hr_loan_recoveries_loan_settlement
    ON hr_loan_recoveries(loan_id, settlement_id) WHERE settlement_id IS NOT NULL;
CREATE INDEX IF NOT EXISTS ix_hr_loan_recoveries_settlement
    ON hr_loan_recoveries(settlement_id, status);

INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('HR.SETTLEMENT.VIEW','HR Final Settlement - View','HR','SETTLEMENT','VIEW','HR Final Settlement - View','HR Final Settlement - View','View end-of-service final settlements (migration 173)',386,false) ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;
INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('HR.SETTLEMENT.EDIT','HR Final Settlement - Edit','HR','SETTLEMENT','EDIT','HR Final Settlement - Edit','HR Final Settlement - Edit','Create draft end-of-service final settlements (migration 173)',387,true) ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;
INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('HR.SETTLEMENT.POST','HR Final Settlement - Post','HR','SETTLEMENT','POST','HR Final Settlement - Post','HR Final Settlement - Post','Post and reverse end-of-service final settlements (migration 173)',388,true) ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;
INSERT INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code = 'ROLE_ADMINISTRATOR' AND r.is_active = TRUE AND p.is_active = TRUE AND p.permission_code IN ('HR.SETTLEMENT.VIEW','HR.SETTLEMENT.EDIT','HR.SETTLEMENT.POST')
ON CONFLICT DO NOTHING;
INSERT INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code IN ('ROLE_USER','ROLE_VIEWER') AND r.is_active = TRUE AND p.is_active = TRUE AND p.permission_code = 'HR.SETTLEMENT.VIEW'
ON CONFLICT DO NOTHING;
