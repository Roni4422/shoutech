-- @shoutech-migration 065_hr_payroll.sql 4A000F48B1D386ED6652352951964E7D993713C950F337128A50499118C48A6F 854FD8AA61834D64C770020AA5773BCC89B552D6C39CDDC7073B92BDB0D8581F 854FD8AA61834D64C770020AA5773BCC89B552D6C39CDDC7073B92BDB0D8581F 854FD8AA61834D64C770020AA5773BCC89B552D6C39CDDC7073B92BDB0D8581F
-- ============================================================================
-- 065 - HR / Payroll build (PostgreSQL)
--
-- PostgreSQL counterpart of sqlite/065_hr_payroll.sql
-- (Build HR/Payroll, docs/BUILD_HR_DESIGN.md). Differences: uuid ids,
-- NUMERIC money/quantities, BOOLEAN flags, TIMESTAMPTZ audit stamps. Baseline was 0%: the
-- only prior HR traces were an inert appset.json descriptor, a license
-- key, error-catalog promises and four orphan PostgreSQL tables in
-- 003/004 (UUID/company-FK shape, referenced by zero code). This
-- migration creates the real module in the app's own conventions:
-- company keyed by company CODE (TEXT, the parties/CRM world), TEXT
-- Guid ids, soft delete, audit columns. Tables:
--   hr_departments / hr_designations      organisation masters (2.2)
--   hr_employees                          employee card (2.1 CORE set)
--   hr_attendance                         daily records (2.3)
--   hr_leave_types / hr_leave_balances / hr_leave_applications (2.4)
--   hr_salary_components / hr_salary_structures /
--   hr_salary_structure_lines / hr_employee_salary   (2.5 structures)
--   hr_payroll_runs / hr_payslips / hr_payslip_lines (2.5 run + slips)
-- Leave types and salary components are seeded PER COMPANY ON FIRST
-- USE by HrRepository (a migration cannot know future companies; the
-- 057 precedent) -- nothing is seeded here except permissions.
--
-- GL ACCOUNT CODES (canonical templates, cod/app/src/Resources/COA):
--   501 "Salaries and Wages" (postable in every template) -- the
--   default earning/employer expense; 2204 "Salaries and Wages
--   Payable" (every template) -- net pay + default deduction payable;
--   2211 "Payroll Taxes Payable" (most templates) -- a typical
--   social-insurance mapping, used only when a company maps a
--   component to it. The mapping lives on hr_salary_structure_lines.
--
-- Idempotent: the checksum ledger skips a re-run; inside the file
-- every CREATE is IF NOT EXISTS and permission seeds are
-- INSERT ... ON CONFLICT DO UPDATE.
-- ============================================================================

-- ---- Organisation masters ---------------------------------------------------
CREATE TABLE IF NOT EXISTS hr_departments (
    id uuid PRIMARY KEY,
    company_id TEXT NOT NULL,
    code TEXT NOT NULL,
    name_en TEXT NOT NULL DEFAULT '',
    name_ar TEXT NOT NULL DEFAULT '',
    parent_id uuid REFERENCES hr_departments(id),
    manager_employee_id TEXT,
    cost_center TEXT,
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    is_deleted BOOLEAN NOT NULL DEFAULT FALSE,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_by TEXT,
    updated_at TIMESTAMPTZ
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_hr_departments_company_code
    ON hr_departments(company_id, code) WHERE is_deleted = FALSE;
CREATE INDEX IF NOT EXISTS ix_hr_departments_company
    ON hr_departments(company_id, is_active) WHERE is_deleted = FALSE;

CREATE TABLE IF NOT EXISTS hr_designations (
    id uuid PRIMARY KEY,
    company_id TEXT NOT NULL,
    code TEXT NOT NULL,
    name_en TEXT NOT NULL DEFAULT '',
    name_ar TEXT NOT NULL DEFAULT '',
    department_id uuid REFERENCES hr_departments(id),
    description TEXT,
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    is_deleted BOOLEAN NOT NULL DEFAULT FALSE,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_by TEXT,
    updated_at TIMESTAMPTZ
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_hr_designations_company_code
    ON hr_designations(company_id, code) WHERE is_deleted = FALSE;
CREATE INDEX IF NOT EXISTS ix_hr_designations_company
    ON hr_designations(company_id, is_active) WHERE is_deleted = FALSE;

-- ---- Employee card ------------------------------------------------------------
CREATE TABLE IF NOT EXISTS hr_employees (
    id uuid PRIMARY KEY,
    company_id TEXT NOT NULL,
    employee_code TEXT NOT NULL,
    first_name TEXT NOT NULL DEFAULT '',
    middle_name TEXT,
    last_name TEXT,
    name_ar TEXT,
    gender TEXT,
    date_of_birth TEXT,
    national_id TEXT,
    passport_no TEXT,
    social_insurance_no TEXT,
    tax_id TEXT,
    phone TEXT,
    mobile TEXT,
    personal_email TEXT,
    work_email TEXT,
    address_present TEXT,
    address_permanent TEXT,
    emergency_contact_name TEXT,
    emergency_contact_phone TEXT,
    department_id uuid REFERENCES hr_departments(id),
    designation_id uuid REFERENCES hr_designations(id),
    branch TEXT,
    reports_to_id uuid REFERENCES hr_employees(id),
    cost_center TEXT,
    hire_date TEXT NOT NULL,
    employment_type TEXT NOT NULL DEFAULT 'Full-time',
    status TEXT NOT NULL DEFAULT 'Active'
        CHECK (status IN ('Active','Suspended','Terminated')),
    termination_date TEXT,
    termination_reason TEXT,
    salary_mode TEXT NOT NULL DEFAULT 'Bank',
    bank_name TEXT,
    bank_account_no TEXT,
    base_salary NUMERIC NOT NULL DEFAULT 0 CHECK (base_salary >= 0),
    currency_code TEXT NOT NULL DEFAULT 'SAR',
    user_id TEXT,
    notes TEXT,
    is_deleted BOOLEAN NOT NULL DEFAULT FALSE,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_by TEXT,
    updated_at TIMESTAMPTZ
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_hr_employees_company_code
    ON hr_employees(company_id, employee_code) WHERE is_deleted = FALSE;
CREATE INDEX IF NOT EXISTS ix_hr_employees_company_status
    ON hr_employees(company_id, status) WHERE is_deleted = FALSE;
CREATE INDEX IF NOT EXISTS ix_hr_employees_company_dept
    ON hr_employees(company_id, department_id) WHERE is_deleted = FALSE;

-- ---- Attendance -----------------------------------------------------------------
CREATE TABLE IF NOT EXISTS hr_attendance (
    id uuid PRIMARY KEY,
    company_id TEXT NOT NULL,
    employee_id uuid NOT NULL REFERENCES hr_employees(id),
    attendance_date TEXT NOT NULL,
    status TEXT NOT NULL
        CHECK (status IN ('Present','Absent','Late','Leave','HalfDay')),
    in_time TEXT,
    out_time TEXT,
    overtime_hours NUMERIC NOT NULL DEFAULT 0 CHECK (overtime_hours >= 0),
    leave_application_id uuid,
    notes TEXT,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_by TEXT,
    updated_at TIMESTAMPTZ
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_hr_attendance_company_emp_date
    ON hr_attendance(company_id, employee_id, attendance_date);
CREATE INDEX IF NOT EXISTS ix_hr_attendance_company_date
    ON hr_attendance(company_id, attendance_date);

-- ---- Leave -----------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS hr_leave_types (
    id uuid PRIMARY KEY,
    company_id TEXT NOT NULL,
    code TEXT NOT NULL,
    name_en TEXT NOT NULL DEFAULT '',
    name_ar TEXT NOT NULL DEFAULT '',
    annual_days NUMERIC NOT NULL DEFAULT 0 CHECK (annual_days >= 0),
    is_paid BOOLEAN NOT NULL DEFAULT TRUE,
    is_carry_forward BOOLEAN NOT NULL DEFAULT FALSE,
    max_carry_forward NUMERIC NOT NULL DEFAULT 0 CHECK (max_carry_forward >= 0),
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    is_deleted BOOLEAN NOT NULL DEFAULT FALSE,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_by TEXT,
    updated_at TIMESTAMPTZ
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_hr_leave_types_company_code
    ON hr_leave_types(company_id, code) WHERE is_deleted = FALSE;

CREATE TABLE IF NOT EXISTS hr_leave_balances (
    id uuid PRIMARY KEY,
    company_id TEXT NOT NULL,
    employee_id uuid NOT NULL REFERENCES hr_employees(id),
    leave_type_id uuid NOT NULL REFERENCES hr_leave_types(id),
    year INTEGER NOT NULL,
    allocated_days NUMERIC NOT NULL DEFAULT 0 CHECK (allocated_days >= 0),
    used_days NUMERIC NOT NULL DEFAULT 0,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_by TEXT,
    updated_at TIMESTAMPTZ
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_hr_leave_balances_company_emp_type_year
    ON hr_leave_balances(company_id, employee_id, leave_type_id, year);

CREATE TABLE IF NOT EXISTS hr_leave_applications (
    id uuid PRIMARY KEY,
    company_id TEXT NOT NULL,
    employee_id uuid NOT NULL REFERENCES hr_employees(id),
    leave_type_id uuid NOT NULL REFERENCES hr_leave_types(id),
    from_date TEXT NOT NULL,
    to_date TEXT NOT NULL,
    total_days NUMERIC NOT NULL CHECK (total_days > 0),
    half_day BOOLEAN NOT NULL DEFAULT FALSE,
    reason TEXT,
    status TEXT NOT NULL DEFAULT 'Open'
        CHECK (status IN ('Open','Approved','Rejected','Cancelled')),
    decided_by TEXT,
    decided_at TEXT,
    decision_notes TEXT,
    is_deleted BOOLEAN NOT NULL DEFAULT FALSE,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_by TEXT,
    updated_at TIMESTAMPTZ
);
CREATE INDEX IF NOT EXISTS ix_hr_leave_apps_company_emp
    ON hr_leave_applications(company_id, employee_id, status) WHERE is_deleted = FALSE;
CREATE INDEX IF NOT EXISTS ix_hr_leave_apps_company_dates
    ON hr_leave_applications(company_id, from_date, to_date) WHERE is_deleted = FALSE;

-- ---- Salary components / structures / assignments --------------------------------
CREATE TABLE IF NOT EXISTS hr_salary_components (
    id uuid PRIMARY KEY,
    company_id TEXT NOT NULL,
    code TEXT NOT NULL,
    name_en TEXT NOT NULL DEFAULT '',
    name_ar TEXT NOT NULL DEFAULT '',
    kind TEXT NOT NULL CHECK (kind IN ('Earning','Deduction','Employer')),
    default_calc_type TEXT NOT NULL DEFAULT 'Fixed'
        CHECK (default_calc_type IN ('Fixed','PercentOfBase','PercentOfGross')),
    default_amount NUMERIC NOT NULL DEFAULT 0,
    default_percent NUMERIC NOT NULL DEFAULT 0,
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    is_deleted BOOLEAN NOT NULL DEFAULT FALSE,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_by TEXT,
    updated_at TIMESTAMPTZ
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_hr_salary_components_company_code
    ON hr_salary_components(company_id, code) WHERE is_deleted = FALSE;

CREATE TABLE IF NOT EXISTS hr_salary_structures (
    id uuid PRIMARY KEY,
    company_id TEXT NOT NULL,
    code TEXT NOT NULL,
    name_en TEXT NOT NULL DEFAULT '',
    name_ar TEXT NOT NULL DEFAULT '',
    applies_to TEXT NOT NULL DEFAULT 'Employee'
        CHECK (applies_to IN ('Employee','Designation')),
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    is_deleted BOOLEAN NOT NULL DEFAULT FALSE,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_by TEXT,
    updated_at TIMESTAMPTZ
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_hr_salary_structures_company_code
    ON hr_salary_structures(company_id, code) WHERE is_deleted = FALSE;

CREATE TABLE IF NOT EXISTS hr_salary_structure_lines (
    id uuid PRIMARY KEY,
    structure_id uuid NOT NULL REFERENCES hr_salary_structures(id),
    component_id uuid NOT NULL REFERENCES hr_salary_components(id),
    line_no BOOLEAN NOT NULL DEFAULT FALSE,
    calc_type TEXT NOT NULL DEFAULT 'Fixed'
        CHECK (calc_type IN ('Fixed','PercentOfBase','PercentOfGross')),
    amount NUMERIC NOT NULL DEFAULT 0 CHECK (amount >= 0),
    percent NUMERIC NOT NULL DEFAULT 0 CHECK (percent >= 0),
    account_code TEXT,
    is_active BOOLEAN NOT NULL DEFAULT TRUE
);
CREATE INDEX IF NOT EXISTS ix_hr_salary_structure_lines_structure
    ON hr_salary_structure_lines(structure_id, line_no);

CREATE TABLE IF NOT EXISTS hr_employee_salary (
    id uuid PRIMARY KEY,
    company_id TEXT NOT NULL,
    employee_id uuid REFERENCES hr_employees(id),
    designation_id uuid REFERENCES hr_designations(id),
    structure_id uuid NOT NULL REFERENCES hr_salary_structures(id),
    base_salary NUMERIC NOT NULL DEFAULT 0 CHECK (base_salary >= 0),
    currency_code TEXT NOT NULL DEFAULT 'SAR',
    from_date TEXT NOT NULL,
    to_date TEXT,
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_by TEXT,
    updated_at TIMESTAMPTZ,
    CHECK ((employee_id IS NOT NULL AND designation_id IS NULL)
        OR (employee_id IS NULL AND designation_id IS NOT NULL))
);
CREATE INDEX IF NOT EXISTS ix_hr_employee_salary_company_emp
    ON hr_employee_salary(company_id, employee_id, is_active);
CREATE INDEX IF NOT EXISTS ix_hr_employee_salary_company_desig
    ON hr_employee_salary(company_id, designation_id, is_active);

-- ---- Payroll runs / payslips -------------------------------------------------------
CREATE TABLE IF NOT EXISTS hr_payroll_runs (
    id uuid PRIMARY KEY,
    company_id TEXT NOT NULL,
    run_no TEXT NOT NULL,
    period_year INTEGER NOT NULL,
    period_month INTEGER NOT NULL CHECK (period_month BETWEEN 1 AND 12),
    period_from TEXT NOT NULL,
    period_to TEXT NOT NULL,
    status TEXT NOT NULL DEFAULT 'Draft' CHECK (status IN ('Draft','Posted')),
    total_gross NUMERIC NOT NULL DEFAULT 0,
    total_deductions NUMERIC NOT NULL DEFAULT 0,
    total_net NUMERIC NOT NULL DEFAULT 0,
    total_employer NUMERIC NOT NULL DEFAULT 0,
    employee_count BOOLEAN NOT NULL DEFAULT FALSE,
    currency_code TEXT NOT NULL DEFAULT 'SAR',
    journal_entry_id TEXT,
    journal_doc_no TEXT,
    reversed_journal_doc_no TEXT,
    notes TEXT,
    posted_by TEXT,
    posted_at TEXT,
    is_deleted BOOLEAN NOT NULL DEFAULT FALSE,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_by TEXT,
    updated_at TIMESTAMPTZ
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_hr_payroll_runs_company_period
    ON hr_payroll_runs(company_id, period_year, period_month) WHERE is_deleted = FALSE;

CREATE TABLE IF NOT EXISTS hr_payslips (
    id uuid PRIMARY KEY,
    company_id TEXT NOT NULL,
    run_id uuid NOT NULL REFERENCES hr_payroll_runs(id),
    employee_id uuid NOT NULL REFERENCES hr_employees(id),
    employee_code TEXT NOT NULL DEFAULT '',
    employee_name TEXT NOT NULL DEFAULT '',
    department_name TEXT,
    designation_name TEXT,
    base_salary NUMERIC NOT NULL DEFAULT 0,
    period_days NUMERIC NOT NULL DEFAULT 30,
    paid_days NUMERIC NOT NULL DEFAULT 30,
    unpaid_leave_days NUMERIC NOT NULL DEFAULT 0,
    absent_days NUMERIC NOT NULL DEFAULT 0,
    gross_pay NUMERIC NOT NULL DEFAULT 0,
    total_deductions NUMERIC NOT NULL DEFAULT 0,
    net_pay NUMERIC NOT NULL DEFAULT 0,
    employer_cost NUMERIC NOT NULL DEFAULT 0,
    status TEXT NOT NULL DEFAULT 'Draft' CHECK (status IN ('Draft','Final')),
    notes TEXT,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_by TEXT,
    updated_at TIMESTAMPTZ
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_hr_payslips_run_employee
    ON hr_payslips(run_id, employee_id);
CREATE INDEX IF NOT EXISTS ix_hr_payslips_company_emp
    ON hr_payslips(company_id, employee_id);

CREATE TABLE IF NOT EXISTS hr_payslip_lines (
    id uuid PRIMARY KEY,
    payslip_id uuid NOT NULL REFERENCES hr_payslips(id),
    line_no BOOLEAN NOT NULL DEFAULT FALSE,
    component_code TEXT NOT NULL,
    component_name TEXT,
    kind TEXT NOT NULL CHECK (kind IN ('Earning','Deduction','Employer')),
    calc_type TEXT NOT NULL DEFAULT 'Fixed',
    amount NUMERIC NOT NULL DEFAULT 0,
    is_system BOOLEAN NOT NULL DEFAULT FALSE,
    account_code TEXT,
    notes TEXT
);
CREATE INDEX IF NOT EXISTS ix_hr_payslip_lines_payslip
    ON hr_payslip_lines(payslip_id, line_no);

-- ---- Permissions (step-1 pattern; display_order continues at 369) ------------------
INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('HR.EMPLOYEE.VIEW','HR Employee - View','HR','EMPLOYEE','VIEW','HR Employee - View','HR Employee - View','View employees and the employee card (Build HR 065)',369,false) ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;
INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('HR.EMPLOYEE.EDIT','HR Employee - Edit','HR','EMPLOYEE','EDIT','HR Employee - Edit','HR Employee - Edit','Create and edit employees, change status lifecycle (Build HR 065)',370,false) ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;
INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('HR.ORG.VIEW','HR Organisation - View','HR','ORG','VIEW','HR Organisation - View','HR Organisation - View','View departments and designations (Build HR 065)',371,false) ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;
INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('HR.ORG.EDIT','HR Organisation - Edit','HR','ORG','EDIT','HR Organisation - Edit','HR Organisation - Edit','Create and edit departments and designations (Build HR 065)',372,false) ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;
INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('HR.ATTENDANCE.VIEW','HR Attendance - View','HR','ATTENDANCE','VIEW','HR Attendance - View','HR Attendance - View','View attendance records (Build HR 065)',373,false) ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;
INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('HR.ATTENDANCE.EDIT','HR Attendance - Edit','HR','ATTENDANCE','EDIT','HR Attendance - Edit','HR Attendance - Edit','Record and edit daily attendance (Build HR 065)',374,false) ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;
INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('HR.LEAVE.VIEW','HR Leave - View','HR','LEAVE','VIEW','HR Leave - View','HR Leave - View','View leave types, balances and applications (Build HR 065)',375,false) ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;
INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('HR.LEAVE.EDIT','HR Leave - Edit','HR','LEAVE','EDIT','HR Leave - Edit','HR Leave - Edit','Create leave applications, manage types and allocations (Build HR 065)',376,false) ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;
INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('HR.LEAVE.APPROVE','HR Leave - Approve','HR','LEAVE','APPROVE','HR Leave - Approve','HR Leave - Approve','Approve or reject leave applications (Build HR 065)',377,false) ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;
INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('HR.LEAVE.OVERRIDE','HR Leave - Override Balance','HR','LEAVE','OVERRIDE','HR Leave - Override Balance','HR Leave - Override Balance','Approve leave beyond the available balance (negative balance) (Build HR 065)',378,true) ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;
INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('HR.PAYROLL.VIEW','HR Payroll - View','HR','PAYROLL','VIEW','HR Payroll - View','HR Payroll - View','View salary structures, payroll runs and payslips (Build HR 065)',379,false) ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;
INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('HR.PAYROLL.EDIT','HR Payroll - Edit','HR','PAYROLL','EDIT','HR Payroll - Edit','HR Payroll - Edit','Edit salary structures and assignments, generate runs, adjust draft payslips (Build HR 065)',380,false) ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;
INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('HR.PAYROLL.POST','HR Payroll - Post','HR','PAYROLL','POST','HR Payroll - Post','HR Payroll - Post','Post and reverse payroll runs to the general ledger (Build HR 065)',381,true) ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;
INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('HR.REPORT.VIEW','HR Reports - View','HR','REPORT','VIEW','HR Reports - View','HR Reports - View','View HR and payroll reports (Build HR 065)',382,false) ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;

INSERT INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code = 'ROLE_ADMINISTRATOR' AND r.is_active = true AND p.is_active = true AND p.permission_code IN ('HR.EMPLOYEE.VIEW','HR.EMPLOYEE.EDIT','HR.ORG.VIEW','HR.ORG.EDIT','HR.ATTENDANCE.VIEW','HR.ATTENDANCE.EDIT','HR.LEAVE.VIEW','HR.LEAVE.EDIT','HR.LEAVE.APPROVE','HR.LEAVE.OVERRIDE','HR.PAYROLL.VIEW','HR.PAYROLL.EDIT','HR.PAYROLL.POST','HR.REPORT.VIEW') ON CONFLICT DO NOTHING;
INSERT INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code = 'ROLE_USER' AND r.is_active = true AND p.is_active = true AND p.permission_code IN ('HR.EMPLOYEE.VIEW','HR.EMPLOYEE.EDIT','HR.ORG.VIEW','HR.ORG.EDIT','HR.ATTENDANCE.VIEW','HR.ATTENDANCE.EDIT','HR.LEAVE.VIEW','HR.LEAVE.EDIT','HR.LEAVE.APPROVE','HR.PAYROLL.VIEW','HR.PAYROLL.EDIT','HR.REPORT.VIEW') ON CONFLICT DO NOTHING;
INSERT INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code = 'ROLE_VIEWER' AND r.is_active = true AND p.is_active = true AND p.permission_code IN ('HR.EMPLOYEE.VIEW','HR.ORG.VIEW','HR.ATTENDANCE.VIEW','HR.LEAVE.VIEW','HR.PAYROLL.VIEW','HR.REPORT.VIEW') ON CONFLICT DO NOTHING;
-- @shoutech-migration 148_hr_formula.sql F76B4B17D488E9DCDF8951DFBB20A5C97CA799669F6ED16BD644BFC06F9CA5C1 C88FB030F4B348A99B03AB8B0AD71982419678032FC05FAC16429BF29BE51D1A C88FB030F4B348A99B03AB8B0AD71982419678032FC05FAC16429BF29BE51D1A C88FB030F4B348A99B03AB8B0AD71982419678032FC05FAC16429BF29BE51D1A
-- HR formula engine (migration 148): salary components gain bounded
-- formulas and progressive slab tables; the payroll period divisor
-- becomes a governed company setting; payslips snapshot overtime
-- hours; employees gain an IBAN for the generic bank payment file.

ALTER TABLE hr_salary_components DROP CONSTRAINT IF EXISTS hr_salary_components_default_calc_type_check;
ALTER TABLE hr_salary_components ADD CONSTRAINT hr_salary_components_default_calc_type_check
    CHECK (default_calc_type IN ('Fixed','PercentOfBase','PercentOfGross','Formula','Slab'));
ALTER TABLE hr_salary_components ADD COLUMN IF NOT EXISTS default_formula TEXT;
ALTER TABLE hr_salary_components ADD COLUMN IF NOT EXISTS default_slab_table_id uuid;

ALTER TABLE hr_salary_structure_lines DROP CONSTRAINT IF EXISTS hr_salary_structure_lines_calc_type_check;
ALTER TABLE hr_salary_structure_lines ADD CONSTRAINT hr_salary_structure_lines_calc_type_check
    CHECK (calc_type IN ('Fixed','PercentOfBase','PercentOfGross','Formula','Slab'));
ALTER TABLE hr_salary_structure_lines ADD COLUMN IF NOT EXISTS formula TEXT;
ALTER TABLE hr_salary_structure_lines ADD COLUMN IF NOT EXISTS slab_table_id uuid;

CREATE TABLE IF NOT EXISTS hr_tax_slab_tables (
    id uuid PRIMARY KEY,
    company_id TEXT NOT NULL,
    code TEXT NOT NULL,
    name_en TEXT NOT NULL DEFAULT '',
    name_ar TEXT NOT NULL DEFAULT '',
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    is_deleted BOOLEAN NOT NULL DEFAULT FALSE,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_by TEXT,
    updated_at TIMESTAMPTZ
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_hr_tax_slab_tables_company_code
    ON hr_tax_slab_tables(company_id, code) WHERE is_deleted = FALSE;

CREATE TABLE IF NOT EXISTS hr_tax_slab_bands (
    id uuid PRIMARY KEY,
    slab_table_id uuid NOT NULL REFERENCES hr_tax_slab_tables(id),
    line_no INTEGER NOT NULL DEFAULT 0,
    from_amount NUMERIC NOT NULL DEFAULT 0 CHECK (from_amount >= 0),
    to_amount NUMERIC CHECK (to_amount IS NULL OR to_amount > from_amount),
    rate_percent NUMERIC NOT NULL DEFAULT 0 CHECK (rate_percent >= 0 AND rate_percent <= 100)
);
CREATE INDEX IF NOT EXISTS ix_hr_tax_slab_bands_table
    ON hr_tax_slab_bands(slab_table_id, line_no);

CREATE TABLE IF NOT EXISTS hr_payroll_settings (
    company_id TEXT PRIMARY KEY,
    divisor_mode TEXT NOT NULL DEFAULT 'Fixed30'
        CHECK (divisor_mode IN ('Fixed30','CalendarDays','Custom')),
    custom_divisor NUMERIC NOT NULL DEFAULT 30 CHECK (custom_divisor > 0),
    updated_by TEXT,
    updated_at TIMESTAMPTZ
);

ALTER TABLE hr_payroll_runs ADD COLUMN IF NOT EXISTS period_divisor NUMERIC NOT NULL DEFAULT 30;
ALTER TABLE hr_payslips ADD COLUMN IF NOT EXISTS overtime_hours NUMERIC NOT NULL DEFAULT 0;
ALTER TABLE hr_employees ADD COLUMN IF NOT EXISTS bank_iban TEXT;

INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('HR.PAYROLL.BANKFILE','HR Payroll - Bank File','HR','PAYROLL','BANKFILE','HR Payroll - Bank File','HR Payroll - Bank File','Export the bank payment file for a posted payroll run (HR formula 148)',383,true) ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;
INSERT INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code = 'ROLE_ADMINISTRATOR' AND r.is_active = TRUE AND p.is_active = TRUE AND p.permission_code = 'HR.PAYROLL.BANKFILE'
ON CONFLICT DO NOTHING;
-- @shoutech-migration 152_hr_employee_loans.sql 2F5BDB217D27DB6DF5B4F1756D46A10B6091241AE84D7DFC728A5208A2E904EE 8DB48F4A6E757E732B2579A842B40E18037DB934A5BE87CBC3916FD804905B5A 8DB48F4A6E757E732B2579A842B40E18037DB934A5BE87CBC3916FD804905B5A 8DB48F4A6E757E732B2579A842B40E18037DB934A5BE87CBC3916FD804905B5A
-- 152 - Employee loans / advances (stage 7, PostgreSQL): counterpart
-- of the SQLite file. uuid ids, NUMERIC money, BOOLEAN flags,
-- TIMESTAMPTZ audit stamps; same tables, checks and permission seeds.
CREATE TABLE IF NOT EXISTS hr_employee_loans (
    id uuid PRIMARY KEY,
    company_id TEXT NOT NULL,
    loan_no TEXT NOT NULL,
    employee_id uuid NOT NULL REFERENCES hr_employees(id),
    kind TEXT NOT NULL DEFAULT 'Loan' CHECK (kind IN ('Loan','Advance')),
    principal NUMERIC NOT NULL CHECK (principal > 0),
    installment_amount NUMERIC NOT NULL CHECK (installment_amount > 0),
    disbursement_date TEXT NOT NULL,
    first_recovery_date TEXT NOT NULL,
    receivable_account TEXT NOT NULL DEFAULT '1206',
    payment_account TEXT NOT NULL DEFAULT '131',
    currency_code TEXT NOT NULL DEFAULT 'SAR',
    status TEXT NOT NULL DEFAULT 'Active'
        CHECK (status IN ('Active','Settled','Cancelled')),
    journal_entry_id TEXT,
    journal_doc_no TEXT,
    notes TEXT,
    is_deleted BOOLEAN NOT NULL DEFAULT FALSE,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_by TEXT,
    updated_at TIMESTAMPTZ
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_hr_employee_loans_company_no
    ON hr_employee_loans(company_id, loan_no) WHERE is_deleted = FALSE;
CREATE INDEX IF NOT EXISTS ix_hr_employee_loans_company_emp
    ON hr_employee_loans(company_id, employee_id, status) WHERE is_deleted = FALSE;

CREATE TABLE IF NOT EXISTS hr_loan_recoveries (
    id uuid PRIMARY KEY,
    company_id TEXT NOT NULL,
    loan_id uuid NOT NULL REFERENCES hr_employee_loans(id),
    run_id uuid NOT NULL REFERENCES hr_payroll_runs(id),
    payslip_id uuid NOT NULL REFERENCES hr_payslips(id),
    amount NUMERIC NOT NULL CHECK (amount > 0),
    status TEXT NOT NULL DEFAULT 'Draft' CHECK (status IN ('Draft','Posted')),
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_by TEXT,
    updated_at TIMESTAMPTZ
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_hr_loan_recoveries_loan_run
    ON hr_loan_recoveries(loan_id, run_id);
CREATE INDEX IF NOT EXISTS ix_hr_loan_recoveries_company_run
    ON hr_loan_recoveries(company_id, run_id, status);

INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('HR.LOAN.VIEW','HR Loans - View','HR','LOAN','VIEW','HR Loans - View','HR Loans - View','View employee loans and advances (stage 7)',384,false) ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;
INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('HR.LOAN.EDIT','HR Loans - Edit','HR','LOAN','EDIT','HR Loans - Edit','HR Loans - Edit','Disburse and cancel employee loans and advances (stage 7)',385,true) ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;
INSERT INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code = 'ROLE_ADMINISTRATOR' AND r.is_active = TRUE AND p.is_active = TRUE AND p.permission_code IN ('HR.LOAN.VIEW','HR.LOAN.EDIT')
ON CONFLICT DO NOTHING;
INSERT INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code IN ('ROLE_USER','ROLE_VIEWER') AND r.is_active = TRUE AND p.is_active = TRUE AND p.permission_code = 'HR.LOAN.VIEW'
ON CONFLICT DO NOTHING;
-- @shoutech-migration 173_hr_final_settlement.sql 3624FBC7AA1874B41E677C8B6BED44CB5CB2D4F08C38CCBA5D017346CF753BFB 432BC09DC777BA29A1FC38175DF75087962705D566AFDF6587BC7148B665C2D6 432BC09DC777BA29A1FC38175DF75087962705D566AFDF6587BC7148B665C2D6 432BC09DC777BA29A1FC38175DF75087962705D566AFDF6587BC7148B665C2D6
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
