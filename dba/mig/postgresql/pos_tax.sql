-- @shoutech-migration 037_operations.sql E4E30653EF54D84448941B226C3BB1889E01A63D3F0B374BCC986195C09772B9 039F3F990FF4404892A3C6BA033985ABCC53B692F06FDBF654CE4238F93E6B25 039F3F990FF4404892A3C6BA033985ABCC53B692F06FDBF654CE4238F93E6B25 039F3F990FF4404892A3C6BA033985ABCC53B692F06FDBF654CE4238F93E6B25
-- Migration 037 (PostgreSQL): operations tables (ribbon completion RS-12).
-- Counterpart of sqlite/037_operations.sql.

CREATE TABLE IF NOT EXISTS pos_cash_closings (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    terminal_code TEXT NOT NULL,
    business_date TEXT NOT NULL,
    opened_by TEXT,
    closed_by TEXT,
    opening_amount DOUBLE PRECISION NOT NULL DEFAULT 0,
    expected_amount DOUBLE PRECISION NOT NULL DEFAULT 0,
    counted_amount DOUBLE PRECISION NOT NULL DEFAULT 0,
    difference DOUBLE PRECISION NOT NULL DEFAULT 0,
    status TEXT NOT NULL DEFAULT 'Closed',
    notes TEXT,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_by TEXT,
    updated_at TIMESTAMPTZ
);

CREATE INDEX IF NOT EXISTS ix_pos_cash_closings_company_date
    ON pos_cash_closings(company_id, business_date, terminal_code);

CREATE TABLE IF NOT EXISTS support_tickets (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    ticket_no INTEGER NOT NULL,
    kind TEXT NOT NULL CHECK (kind IN ('SUPPORT', 'SUGGESTION')),
    subject TEXT NOT NULL,
    body TEXT NOT NULL,
    contact_email TEXT,
    status TEXT NOT NULL DEFAULT 'Open',
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_by TEXT,
    updated_at TIMESTAMPTZ,
    UNIQUE (company_id, ticket_no)
);

CREATE INDEX IF NOT EXISTS ix_support_tickets_company_kind
    ON support_tickets(company_id, kind, status);
-- @shoutech-migration 066_pos_sessions.sql F3B2E6217D9B165107733BE9D87B857158AD20D6C9C31CAAB762ADD035D8029D BEB400BB2B344A5837BD4DB7A79C0FFB2C0F9F410E521D508135D6B163007AD4 BEB400BB2B344A5837BD4DB7A79C0FFB2C0F9F410E521D508135D6B163007AD4 BEB400BB2B344A5837BD4DB7A79C0FFB2C0F9F410E521D508135D6B163007AD4
-- ============================================================================
-- 066 - POS full build (PostgreSQL)
--
-- PostgreSQL counterpart of sqlite/066_pos_sessions.sql (Build POS,
-- see docs/BUILD_POS.md). Differences: NUMERIC money/quantities,
-- BOOLEAN flags, ADD COLUMN IF NOT EXISTS, ON CONFLICT permission
-- seeds. Tables: pos_sessions (cashier shift lifecycle),
-- pos_sale_tenders (split tenders; refunds negative), pos_held_bills
-- (+ lines), pos_settings (explicit session-less flag, default off);
-- sales_documents gains pos_session_id.
-- ============================================================================

CREATE TABLE IF NOT EXISTS pos_sessions (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    session_no TEXT NOT NULL,
    terminal_code TEXT NOT NULL,
    cashier TEXT NOT NULL DEFAULT '',
    warehouse_id INTEGER,
    currency_code TEXT NOT NULL DEFAULT 'SAR',
    opening_cash NUMERIC NOT NULL DEFAULT 0,
    status TEXT NOT NULL DEFAULT 'Open'
        CHECK (status IN ('Open','Closed')),
    opened_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    opened_by TEXT,
    closed_at TIMESTAMPTZ,
    closed_by TEXT,
    counted_cash NUMERIC,
    expected_cash NUMERIC,
    variance NUMERIC,
    notes TEXT,
    is_deleted BOOLEAN NOT NULL DEFAULT FALSE,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_by TEXT,
    updated_at TIMESTAMPTZ
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_pos_sessions_company_no
    ON pos_sessions(company_id, session_no) WHERE is_deleted = FALSE;
CREATE UNIQUE INDEX IF NOT EXISTS ux_pos_sessions_open_terminal
    ON pos_sessions(company_id, terminal_code)
    WHERE status = 'Open' AND is_deleted = FALSE;
CREATE INDEX IF NOT EXISTS ix_pos_sessions_company_status
    ON pos_sessions(company_id, status) WHERE is_deleted = FALSE;

CREATE TABLE IF NOT EXISTS pos_sale_tenders (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    session_id TEXT REFERENCES pos_sessions(id),
    doc_id INTEGER NOT NULL,
    doc_no TEXT NOT NULL DEFAULT '',
    doc_kind TEXT NOT NULL DEFAULT 'POS'
        CHECK (doc_kind IN ('POS','SRT')),
    tender_type TEXT NOT NULL
        CHECK (tender_type IN ('Cash','Card','OnAccount')),
    amount NUMERIC NOT NULL DEFAULT 0,
    tendered_amount NUMERIC,
    change_amount NUMERIC NOT NULL DEFAULT 0,
    card_ref TEXT,
    is_deleted BOOLEAN NOT NULL DEFAULT FALSE,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now()
);
CREATE INDEX IF NOT EXISTS ix_pos_tenders_session
    ON pos_sale_tenders(company_id, session_id) WHERE is_deleted = FALSE;
CREATE INDEX IF NOT EXISTS ix_pos_tenders_doc
    ON pos_sale_tenders(company_id, doc_id, doc_kind) WHERE is_deleted = FALSE;

CREATE TABLE IF NOT EXISTS pos_held_bills (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    session_id TEXT REFERENCES pos_sessions(id),
    held_no TEXT NOT NULL,
    cashier TEXT NOT NULL DEFAULT '',
    party_id INTEGER,
    party_code TEXT,
    party_name TEXT,
    currency_code TEXT NOT NULL DEFAULT 'SAR',
    bill_discount NUMERIC NOT NULL DEFAULT 0,
    notes TEXT,
    status TEXT NOT NULL DEFAULT 'Held'
        CHECK (status IN ('Held','Recalled','Cancelled')),
    is_deleted BOOLEAN NOT NULL DEFAULT FALSE,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_by TEXT,
    updated_at TIMESTAMPTZ
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_pos_held_company_no
    ON pos_held_bills(company_id, held_no) WHERE is_deleted = FALSE;
CREATE INDEX IF NOT EXISTS ix_pos_held_company_status
    ON pos_held_bills(company_id, status) WHERE is_deleted = FALSE;

CREATE TABLE IF NOT EXISTS pos_held_bill_lines (
    id TEXT PRIMARY KEY,
    held_id TEXT NOT NULL REFERENCES pos_held_bills(id),
    line_no INTEGER NOT NULL,
    item_id INTEGER,
    item_code TEXT,
    description TEXT NOT NULL DEFAULT '',
    unit TEXT,
    qty NUMERIC NOT NULL DEFAULT 0,
    unit_price NUMERIC NOT NULL DEFAULT 0,
    discount_pct NUMERIC NOT NULL DEFAULT 0,
    tax_rate NUMERIC NOT NULL DEFAULT 0,
    warehouse_id INTEGER
);
CREATE INDEX IF NOT EXISTS ix_pos_held_lines_held
    ON pos_held_bill_lines(held_id, line_no);

CREATE TABLE IF NOT EXISTS pos_settings (
    company_id TEXT PRIMARY KEY,
    allow_sessionless BOOLEAN NOT NULL DEFAULT FALSE,
    default_terminal_code TEXT,
    default_warehouse_id INTEGER,
    updated_by TEXT,
    updated_at TIMESTAMPTZ
);

ALTER TABLE sales_documents ADD COLUMN IF NOT EXISTS pos_session_id TEXT;
-- sales_documents.is_deleted is retained as a legacy integer flag in the
-- canonical commercial-document schema; cast through text for compatibility.
CREATE INDEX IF NOT EXISTS ix_sales_documents_pos_session
    ON sales_documents(company_id, pos_session_id)
    WHERE is_deleted::text IN ('0', 'false');

INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('POS.DISCOUNT.OVERRIDE','POS Discount - Override','POS','DISCOUNT','OVERRIDE','POS Discount - Override','POS Discount - Override','Apply line or bill discounts at the till (Build POS 066)',383,true) ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;
INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('POS.HOLD.MANAGE','POS Hold - Manage','POS','HOLD','MANAGE','POS Hold - Manage','POS Hold - Manage','Park (hold) and recall POS bills (Build POS 066)',384,false) ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;
INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('POS.SESSION.BYPASS','POS Session - Bypass','POS','SESSION','BYPASS','POS Session - Bypass','POS Session - Bypass','Sell without an open session when the company enables session-less mode (Build POS 066)',385,true) ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;

INSERT INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code = 'ROLE_ADMINISTRATOR' AND r.is_active = true AND p.is_active = true AND p.permission_code IN ('POS.DISCOUNT.OVERRIDE','POS.HOLD.MANAGE','POS.SESSION.BYPASS') ON CONFLICT DO NOTHING;
INSERT INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code = 'ROLE_USER' AND r.is_active = true AND p.is_active = true AND p.permission_code IN ('POS.HOLD.MANAGE') ON CONFLICT DO NOTHING;
-- @shoutech-migration 067_company_tax_foundation.sql 2907155AD76A753C16105507E74C013A96B845F4D2143F5556ABBF77ABAF89E1 5F48FF534DC2497E9A8E3D22471FCDF0A8D86BD8708926D5DB0B292A3588E9E0 5F48FF534DC2497E9A8E3D22471FCDF0A8D86BD8708926D5DB0B292A3588E9E0 5F48FF534DC2497E9A8E3D22471FCDF0A8D86BD8708926D5DB0B292A3588E9E0
-- 067 - Company-scoped, opt-in tax foundation (PostgreSQL).
-- No country rates are seeded: a company must explicitly enable taxation
-- and approved, effective-dated rules must be configured before calculation.

CREATE TABLE IF NOT EXISTS company_tax_settings (
    company_code varchar(50) PRIMARY KEY REFERENCES companies(company_code),
    country_code char(2) NOT NULL,
    tax_enabled boolean NOT NULL DEFAULT false,
    tax_scheme varchar(80) NOT NULL DEFAULT '',
    registration_number varchar(120) NOT NULL DEFAULT '',
    effective_from date,
    updated_by varchar(100),
    updated_at timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE IF NOT EXISTS company_tax_rules (
    tax_rule_id bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
    company_code varchar(50) NOT NULL REFERENCES companies(company_code),
    country_code char(2) NOT NULL,
    tax_code varchar(50) NOT NULL,
    tax_name varchar(200) NOT NULL,
    tax_type varchar(40) NOT NULL,
    tax_treatment varchar(40) NOT NULL DEFAULT 'Standard',
    rate numeric(12, 6) NOT NULL CHECK (rate >= 0),
    calculation_mode varchar(16) NOT NULL DEFAULT 'Exclusive'
        CHECK (calculation_mode IN ('Exclusive', 'Inclusive')),
    is_compound boolean NOT NULL DEFAULT false,
    is_recoverable boolean NOT NULL DEFAULT true,
    output_account_code varchar(50),
    input_account_code varchar(50),
    effective_from date NOT NULL,
    effective_to date,
    is_default boolean NOT NULL DEFAULT false,
    is_active boolean NOT NULL DEFAULT true,
    created_by varchar(100),
    created_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (company_code, tax_code, effective_from)
);

CREATE INDEX IF NOT EXISTS ix_company_tax_rules_effective
    ON company_tax_rules(company_code, country_code, is_active, effective_from, effective_to);
CREATE INDEX IF NOT EXISTS ix_company_tax_rules_default
    ON company_tax_rules(company_code, is_default, is_active);
-- @shoutech-migration 068_invoice_line_tax_code.sql 654F594F77557459805AAF1BF01D0D06E2BE7F764EC89B0F1F9C195FE24513E5 1237E121ED4BFECB64718CC575F93A0A6583EFE6771B429C8993F2D8BEF42F98 1237E121ED4BFECB64718CC575F93A0A6583EFE6771B429C8993F2D8BEF42F98 1237E121ED4BFECB64718CC575F93A0A6583EFE6771B429C8993F2D8BEF42F98
-- 068 - Persist the selected tax code on each commercial document line.
ALTER TABLE sales_document_lines ADD COLUMN IF NOT EXISTS tax_code varchar(50) NOT NULL DEFAULT '';
ALTER TABLE purchase_document_lines ADD COLUMN IF NOT EXISTS tax_code varchar(50) NOT NULL DEFAULT '';
CREATE INDEX IF NOT EXISTS ix_sales_document_lines_tax_code ON sales_document_lines(tax_code);
CREATE INDEX IF NOT EXISTS ix_purchase_document_lines_tax_code ON purchase_document_lines(tax_code);
-- @shoutech-migration 069_tax_transaction_register.sql 795A4E00C19DB5415C8D465DE016B57A7AEB347EAB70642A804F5CAE7B79F973 E5327A32DCEBD640DDEAAECE9A61726C3E644B888EC6005CB789826694FE0113 E5327A32DCEBD640DDEAAECE9A61726C3E644B888EC6005CB789826694FE0113 E5327A32DCEBD640DDEAAECE9A61726C3E644B888EC6005CB789826694FE0113
-- 069 - Immutable tax transaction register for posted commercial documents.
CREATE TABLE IF NOT EXISTS tax_transactions (
    tax_transaction_id bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
    company_code varchar(50) NOT NULL,
    country_code char(2) NOT NULL,
    source_doc_kind varchar(20) NOT NULL,
    source_doc_id bigint NOT NULL,
    source_doc_no varchar(80) NOT NULL,
    line_no integer NOT NULL,
    tax_code varchar(50) NOT NULL,
    tax_type varchar(40) NOT NULL,
    tax_treatment varchar(40) NOT NULL,
    tax_rate numeric(12,6) NOT NULL,
    taxable_amount numeric(20,6) NOT NULL,
    tax_amount numeric(20,6) NOT NULL,
    is_recoverable boolean NOT NULL,
    tax_direction varchar(8) NOT NULL CHECK (tax_direction IN ('OUTPUT', 'INPUT')),
    tax_account_code varchar(50) NOT NULL DEFAULT '',
    currency_code varchar(3) NOT NULL,
    exchange_rate numeric(20,8) NOT NULL,
    base_tax_amount numeric(20,6) NOT NULL,
    journal_doc_no varchar(80) NOT NULL DEFAULT '',
    posted_at timestamptz NOT NULL DEFAULT now(),
    created_by varchar(100) NOT NULL DEFAULT '',
    UNIQUE (company_code, source_doc_kind, source_doc_id, line_no, tax_code)
);
CREATE INDEX IF NOT EXISTS ix_tax_transactions_period
    ON tax_transactions(company_code, country_code, posted_at, tax_direction, tax_code);
CREATE INDEX IF NOT EXISTS ix_tax_transactions_source
    ON tax_transactions(company_code, source_doc_kind, source_doc_id);
-- @shoutech-migration 070_tax_rule_provenance.sql 00C511F9542CFC0BAE6CE9A6768AE223975DB1010A4F7AA04A4146E7E695EB3B 602A55050174A31F0E746CBF37F9FF50E49A5721094EC4076835D65CE3FF3364 602A55050174A31F0E746CBF37F9FF50E49A5721094EC4076835D65CE3FF3364 602A55050174A31F0E746CBF37F9FF50E49A5721094EC4076835D65CE3FF3364
-- 070 - Tax pack provenance and review status (PostgreSQL).
ALTER TABLE company_tax_rules ADD COLUMN IF NOT EXISTS source_url text NOT NULL DEFAULT '';
ALTER TABLE company_tax_rules ADD COLUMN IF NOT EXISTS source_reference text NOT NULL DEFAULT '';
ALTER TABLE company_tax_rules ADD COLUMN IF NOT EXISTS verified_on date;
ALTER TABLE company_tax_rules ADD COLUMN IF NOT EXISTS data_status varchar(40) NOT NULL DEFAULT 'USER_CONFIGURED';

CREATE INDEX IF NOT EXISTS ix_company_tax_rules_status
    ON company_tax_rules(company_code, country_code, data_status, is_active);
-- @shoutech-migration 071_tax_permissions.sql ED79B2135D371BFB5EF793BFB9855229966BCC355527413171BC817CA65FE7E0 32C2BBB56D539E13562CE0B05E954037E55323B330768C080ED2DE9C703459B9 32C2BBB56D539E13562CE0B05E954037E55323B330768C080ED2DE9C703459B9 32C2BBB56D539E13562CE0B05E954037E55323B330768C080ED2DE9C703459B9
-- 071 - Tax configuration and reporting permissions.
INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive)
VALUES ('ACC.TAX.VIEW','Tax Configuration - View','ACCOUNTING','TAX','VIEW','Tax configuration access','Tax Configuration - View','View the company tax jurisdiction, rates, and tax accounts.',351,false)
ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;
INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive)
VALUES ('ACC.TAX.MANAGE','Tax Configuration - Manage','ACCOUNTING','TAX','MANAGE','Tax configuration management','Tax Configuration - Manage','Create and maintain effective-dated tax rules and account mappings.',352,true)
ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;
INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive)
VALUES ('ACC.TAX.REPORT.VIEW','Tax Reports - View','ACCOUNTING','TAX','REPORT_VIEW','Tax report access','Tax Reports - View','View tax transaction registers and tax period summaries.',353,false)
ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;

INSERT INTO role_permissions(role_id,permission_id)
SELECT r.role_id,p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code='ROLE_ADMINISTRATOR' AND r.is_active=true AND p.is_active=true
AND p.permission_code IN ('ACC.TAX.VIEW','ACC.TAX.MANAGE','ACC.TAX.REPORT.VIEW') ON CONFLICT DO NOTHING;
INSERT INTO role_permissions(role_id,permission_id)
SELECT r.role_id,p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code='ROLE_USER' AND r.is_active=true AND p.is_active=true
AND p.permission_code IN ('ACC.TAX.VIEW','ACC.TAX.REPORT.VIEW') ON CONFLICT DO NOTHING;
INSERT INTO role_permissions(role_id,permission_id)
SELECT r.role_id,p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code='ROLE_VIEWER' AND r.is_active=true AND p.is_active=true
AND p.permission_code IN ('ACC.TAX.VIEW','ACC.TAX.REPORT.VIEW') ON CONFLICT DO NOTHING;
-- @shoutech-migration 072_tax_document_date.sql 4A26F39FA4876C52283607E422DB7E5AC407F2505AA2EFA4429BC6431DA89FC4 00601684B5FEA1DC1DF253215D155E3B7CAAFBD3A6F7B1F3EABE7B949D438DF4 00601684B5FEA1DC1DF253215D155E3B7CAAFBD3A6F7B1F3EABE7B949D438DF4 00601684B5FEA1DC1DF253215D155E3B7CAAFBD3A6F7B1F3EABE7B949D438DF4
-- 072 - Use the source document date for tax-period reporting.
ALTER TABLE tax_transactions ADD COLUMN IF NOT EXISTS document_date date;
UPDATE tax_transactions
SET document_date = posted_at::date
WHERE document_date IS NULL;
CREATE INDEX IF NOT EXISTS ix_tax_transactions_document_period
    ON tax_transactions(company_code, country_code, document_date, tax_direction, tax_code);
-- @shoutech-migration 073_tax_snapshot_immutability.sql 3D2422E197C5595F3E3AD542ABAB8DB42904BFD21B748C25F0FC8B0FA1A7C8EA 5ECBDB0420154B5FDCB08245E4414EDE92E436B75033D74C39C9E89E9002B8E4 5ECBDB0420154B5FDCB08245E4414EDE92E436B75033D74C39C9E89E9002B8E4 5ECBDB0420154B5FDCB08245E4414EDE92E436B75033D74C39C9E89E9002B8E4
-- 073 - Enforce immutability of posted tax snapshots (PostgreSQL).
CREATE OR REPLACE FUNCTION prevent_tax_transaction_mutation()
RETURNS trigger
LANGUAGE plpgsql
AS $tax_guard$
BEGIN
    RAISE EXCEPTION 'Posted tax snapshots are immutable; create a reversal document.';
END;
$tax_guard$;

DROP TRIGGER IF EXISTS trg_tax_transactions_no_update ON tax_transactions;
CREATE TRIGGER trg_tax_transactions_no_update
BEFORE UPDATE ON tax_transactions
FOR EACH ROW EXECUTE FUNCTION prevent_tax_transaction_mutation();

DROP TRIGGER IF EXISTS trg_tax_transactions_no_delete ON tax_transactions;
CREATE TRIGGER trg_tax_transactions_no_delete
BEFORE DELETE ON tax_transactions
FOR EACH ROW EXECUTE FUNCTION prevent_tax_transaction_mutation();
-- @shoutech-migration 074_invoice_line_tax_calculation_mode.sql 532508373AF9A936F5EB984C3C8C671CB991B0780C13A8343A79C326B68367EB AA54A3C5B8E637B8B825484AFF602F40476F339571FA1495A23DC77187FFADC1 AA54A3C5B8E637B8B825484AFF602F40476F339571FA1495A23DC77187FFADC1 AA54A3C5B8E637B8B825484AFF602F40476F339571FA1495A23DC77187FFADC1
-- 074 - Persist per-line inclusive/exclusive tax calculation mode (PostgreSQL).
ALTER TABLE sales_document_lines
    ADD COLUMN IF NOT EXISTS tax_calculation_mode varchar(16) NOT NULL DEFAULT 'Exclusive';
ALTER TABLE purchase_document_lines
    ADD COLUMN IF NOT EXISTS tax_calculation_mode varchar(16) NOT NULL DEFAULT 'Exclusive';

DO $tax_mode$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname='ck_sales_line_tax_calculation_mode') THEN
        ALTER TABLE sales_document_lines
            ADD CONSTRAINT ck_sales_line_tax_calculation_mode
            CHECK (tax_calculation_mode IN ('Exclusive', 'Inclusive'));
    END IF;
    IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname='ck_purchase_line_tax_calculation_mode') THEN
        ALTER TABLE purchase_document_lines
            ADD CONSTRAINT ck_purchase_line_tax_calculation_mode
            CHECK (tax_calculation_mode IN ('Exclusive', 'Inclusive'));
    END IF;
END;
$tax_mode$;
-- @shoutech-migration 104_pos_remainder.sql 2C2501E12803A60617A806D2BC0F4ABA8636E0472C121CE7BD8C410F2D4DE568 B38C76E1B7267F184899F6B9658AEC7A6532729554561595D1BFBBF5241B6B48 B38C76E1B7267F184899F6B9658AEC7A6532729554561595D1BFBBF5241B6B48 B38C76E1B7267F184899F6B9658AEC7A6532729554561595D1BFBBF5241B6B48
-- ============================================================================
-- 104 - POS remainder (PostgreSQL)
--
-- PostgreSQL twin of dba/mig/sqlite/104_pos_remainder.sql — see that
-- file for the full design notes (session paid-outs subtracted from
-- expected cash, numeric per-user/per-role cashier discount limits,
-- the two-person discount-override audit, and the exchange_ref link
-- between an exchange's SRT return and POS sale). Dialect differences
-- only: NUMERIC money/percentages, BOOLEAN flags, TIMESTAMPTZ audit
-- stamps, ADD COLUMN IF NOT EXISTS, ON CONFLICT seed upserts.
-- ============================================================================

-- ---- Session paid-outs -------------------------------------------------------
CREATE TABLE IF NOT EXISTS pos_session_expenses (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    session_id TEXT NOT NULL REFERENCES pos_sessions(id),
    expense_no TEXT NOT NULL,
    amount NUMERIC NOT NULL DEFAULT 0,
    reason TEXT NOT NULL DEFAULT '',
    reference_no TEXT,
    is_deleted BOOLEAN NOT NULL DEFAULT FALSE,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_by TEXT,
    updated_at TIMESTAMPTZ
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_pos_session_expenses_company_no
    ON pos_session_expenses(company_id, expense_no) WHERE is_deleted = FALSE;
CREATE INDEX IF NOT EXISTS ix_pos_session_expenses_session
    ON pos_session_expenses(company_id, session_id) WHERE is_deleted = FALSE;

-- ---- Numeric cashier discount limits ------------------------------------------
CREATE TABLE IF NOT EXISTS pos_discount_limits (
    company_id TEXT NOT NULL,
    subject_kind TEXT NOT NULL CHECK (subject_kind IN ('USER','ROLE')),
    subject_key TEXT NOT NULL,
    max_discount_pct NUMERIC NOT NULL DEFAULT 0,
    updated_by TEXT,
    updated_at TIMESTAMPTZ,
    PRIMARY KEY (company_id, subject_kind, subject_key)
);

-- ---- Discount override audit ----------------------------------------------------
CREATE TABLE IF NOT EXISTS pos_discount_overrides (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    doc_kind TEXT,
    doc_no TEXT,
    doc_id INTEGER,
    cashier TEXT NOT NULL,
    approved_by TEXT NOT NULL,
    limit_pct NUMERIC NOT NULL DEFAULT 0,
    effective_pct NUMERIC NOT NULL DEFAULT 0,
    max_line_pct NUMERIC NOT NULL DEFAULT 0,
    discount_amount NUMERIC NOT NULL DEFAULT 0,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now()
);
CREATE INDEX IF NOT EXISTS ix_pos_discount_overrides_doc
    ON pos_discount_overrides(company_id, doc_kind, doc_no);

-- ---- Exchange link ----------------------------------------------------------------
ALTER TABLE sales_documents ADD COLUMN IF NOT EXISTS exchange_ref TEXT;
CREATE INDEX IF NOT EXISTS ix_sales_documents_exchange_ref
    ON sales_documents(company_id, exchange_ref) WHERE is_deleted = 0;

-- ---- Permission: POS.EXPENSE.MANAGE -------------------------------------------------
INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('POS.EXPENSE.MANAGE','POS Expense - Manage','POS','EXPENSE','MANAGE','مصروفات نقاط البيع - إدارة','POS Expense - Manage','Record cash paid out of the drawer during an open POS session (sales cycle W9, migration 104)',401,true) ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;

INSERT INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code = 'ROLE_ADMINISTRATOR' AND r.is_active = true AND p.is_active = true AND p.permission_code IN ('POS.EXPENSE.MANAGE') ON CONFLICT DO NOTHING;
-- @shoutech-migration 114_withholding_tax.sql 23532CEB9A6E5A30DCA53F9B191B4DDDDF0153CA7047DD9D6A658EDAEE8B77A8 BA40A2A68332FE25DB2AF85F26A44C1054539C536C157093788E862B54B39550 BA40A2A68332FE25DB2AF85F26A44C1054539C536C157093788E862B54B39550 BA40A2A68332FE25DB2AF85F26A44C1054539C536C157093788E862B54B39550
-- 114 - Withholding tax / TDS (PostgreSQL, W1). See the SQLite
-- companion for the design note: withholding as a class of the
-- existing tax engine, deducted at supplier-invoice posting, AP gross
-- with a deduction leg to the withholding payable account, supplier
-- balance and allocation NET, tax_transactions as the only register.

-- @if-column-missing company_tax_rules.is_withholding
ALTER TABLE company_tax_rules ADD COLUMN is_withholding BOOLEAN NOT NULL DEFAULT FALSE;
-- @if-column-missing company_tax_rules.withholding_account_code
ALTER TABLE company_tax_rules ADD COLUMN withholding_account_code VARCHAR(50);
-- @if-column-missing company_tax_rules.withholding_threshold_amount
ALTER TABLE company_tax_rules ADD COLUMN withholding_threshold_amount NUMERIC(20,6);
-- @if-column-missing company_tax_rules.withholding_threshold_mode
ALTER TABLE company_tax_rules ADD COLUMN withholding_threshold_mode VARCHAR(20) NOT NULL DEFAULT 'PerDocument';

CREATE INDEX IF NOT EXISTS ix_company_tax_rules_withholding
    ON company_tax_rules(company_code, is_withholding, is_active);

-- @if-column-missing parties.withholding_tax_code
ALTER TABLE parties ADD COLUMN withholding_tax_code VARCHAR(50);

-- @if-column-missing purchase_documents.withholding_tax_code
ALTER TABLE purchase_documents ADD COLUMN withholding_tax_code VARCHAR(50);
-- @if-column-missing purchase_documents.withholding_rate
ALTER TABLE purchase_documents ADD COLUMN withholding_rate NUMERIC(20,6) NOT NULL DEFAULT 0;
-- @if-column-missing purchase_documents.withholding_base
ALTER TABLE purchase_documents ADD COLUMN withholding_base NUMERIC(20,6) NOT NULL DEFAULT 0;
-- @if-column-missing purchase_documents.withholding_amount
ALTER TABLE purchase_documents ADD COLUMN withholding_amount NUMERIC(20,6) NOT NULL DEFAULT 0;
-- @if-column-missing purchase_documents.withholding_account_code
ALTER TABLE purchase_documents ADD COLUMN withholding_account_code VARCHAR(50);

CREATE INDEX IF NOT EXISTS ix_purchase_documents_withholding
    ON purchase_documents(company_id, party_id, doc_date) WHERE withholding_amount > 0;
CREATE INDEX IF NOT EXISTS ix_tax_transactions_withholding
    ON tax_transactions(company_code, tax_type, document_date, source_doc_id);

-- Withholding Tax Payable (2215): see the SQLite companion.
INSERT INTO chart_of_accounts
    (account_id, company_id, account_code, account_name, name_ar, account_type,
     parent_account_id, is_postable, is_active, is_deleted)
SELECT md5(c.company_id::text || ':114:' || '2215')::uuid,
       c.company_id,
       '2215',
       'Withholding Tax Payable',
       'Withholding Tax Payable',
       'LIABILITY',
       (SELECT p.parent_account_id FROM chart_of_accounts p
         WHERE p.company_id = c.company_id AND p.account_code = '2201'),
       TRUE, TRUE, FALSE
FROM companies c
WHERE EXISTS (SELECT 1 FROM chart_of_accounts a
              WHERE a.company_id = c.company_id AND a.account_code = '2201')
ON CONFLICT (company_id, account_code) DO NOTHING;
-- @shoutech-migration 119_pos_terminal_definition.sql F56147CC4D8E287F19FAEA128B4262F94AA89A939646F4179E714EED556F4767 BB0B0582A4461B16B670925FA75B7E926320E336C381D21EF15B37A8FEBEE087 BB0B0582A4461B16B670925FA75B7E926320E336C381D21EF15B37A8FEBEE087 BB0B0582A4461B16B670925FA75B7E926320E336C381D21EF15B37A8FEBEE087
-- 119 - POS terminal definition completion (POS family P1,
-- owner workstream 2026-11-24 15:31). pos_terminals (036)
-- carried only code, names, warehouse and the cash account.
-- A real terminal definition (Al-Ameen / Phenix / ERPNext POS
-- profile pattern) also binds the card/bank account, the cash
-- drawer, the receipt printer, the walk-in default customer,
-- the price level the till sells from, and the users permitted
-- to open sessions on the terminal.

-- @if-column-missing pos_terminals.bank_account_code
ALTER TABLE pos_terminals ADD COLUMN bank_account_code VARCHAR(50);
-- @if-column-missing pos_terminals.drawer_name
ALTER TABLE pos_terminals ADD COLUMN drawer_name VARCHAR(100);
-- @if-column-missing pos_terminals.printer_name
ALTER TABLE pos_terminals ADD COLUMN printer_name VARCHAR(100);
-- @if-column-missing pos_terminals.default_customer_code
ALTER TABLE pos_terminals ADD COLUMN default_customer_code VARCHAR(50);
-- @if-column-missing pos_terminals.price_level
ALTER TABLE pos_terminals ADD COLUMN price_level VARCHAR(50);
-- @if-column-missing pos_terminals.permitted_users
ALTER TABLE pos_terminals ADD COLUMN permitted_users TEXT;
-- @shoutech-migration 124_pos_terminal_p4.sql 436B97F5A299752ECBD9E57A7BF8130A6CD2BD896707420757DBFF1E025BFE35 5D56319BA0BFD3F34805D24ED575B226C227E78538F2B343625DF5A620B7AC0E 5D56319BA0BFD3F34805D24ED575B226C227E78538F2B343625DF5A620B7AC0E 5D56319BA0BFD3F34805D24ED575B226C227E78538F2B343625DF5A620B7AC0E
-- 124 - POS terminal definition P4 (docs/POS_FAMILY.md P4): the
-- Phenix-verified bindings ShouTech lacked - the document kinds the
-- point issues, a SEPARATE cashbox-closing account, per-point
-- currency, customer-group scoping, and per-point print designs
-- (names of doc_designs rows, migration 116). Plus the closing
-- account recorded on each day-close register row.

-- @if-column-missing pos_terminals.sales_doc_kind
ALTER TABLE pos_terminals ADD COLUMN sales_doc_kind VARCHAR(50);
-- @if-column-missing pos_terminals.closing_account_code
ALTER TABLE pos_terminals ADD COLUMN closing_account_code VARCHAR(50);
-- @if-column-missing pos_terminals.currency_code
ALTER TABLE pos_terminals ADD COLUMN currency_code VARCHAR(10);
-- @if-column-missing pos_terminals.customer_group_code
ALTER TABLE pos_terminals ADD COLUMN customer_group_code VARCHAR(50);
-- @if-column-missing pos_terminals.sale_design_name
ALTER TABLE pos_terminals ADD COLUMN sale_design_name VARCHAR(200);
-- @if-column-missing pos_terminals.return_design_name
ALTER TABLE pos_terminals ADD COLUMN return_design_name VARCHAR(200);
-- @if-column-missing pos_terminals.gift_design_name
ALTER TABLE pos_terminals ADD COLUMN gift_design_name VARCHAR(200);
-- @if-column-missing pos_cash_closings.closing_account_code
ALTER TABLE pos_cash_closings ADD COLUMN closing_account_code VARCHAR(50);
-- @shoutech-migration 134_multi_tax_programs.sql AA1E83D6A49D6B64F5325CBB5AB2B1DE81CEBF5AD48B19A889CEC0A180BA0693 D3C6795196242EEFF3D95A396DA682E12DD1D4879C59F55A0962E4B65E82A22C D3C6795196242EEFF3D95A396DA682E12DD1D4879C59F55A0962E4B65E82A22C D3C6795196242EEFF3D95A396DA682E12DD1D4879C59F55A0962E4B65E82A22C
-- 134 - Multi tax programs (PostgreSQL).
-- A tax program is a named regime (VAT, withholding, excise, other) grouping
-- tax codes with its own basis, compounding order and accounts. Existing
-- single-regime data migrates losslessly: every company's current rules join
-- a DEFAULT program; withholding rules join a WHT program.

CREATE TABLE IF NOT EXISTS tax_programs (
    tax_program_id bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
    company_code varchar(50) NOT NULL REFERENCES companies(company_code),
    program_code varchar(50) NOT NULL,
    program_name varchar(200) NOT NULL,
    program_kind varchar(20) NOT NULL DEFAULT 'VAT'
        CHECK (program_kind IN ('VAT', 'SALES', 'WITHHOLDING', 'EXCISE', 'OTHER')),
    calculation_basis varchar(16) NOT NULL DEFAULT 'Exclusive'
        CHECK (calculation_basis IN ('Exclusive', 'Inclusive')),
    compounding_order integer NOT NULL DEFAULT 0,
    liability_account_code varchar(50),
    recoverable_account_code varchar(50),
    effective_from date NOT NULL DEFAULT DATE '2000-01-01',
    is_default boolean NOT NULL DEFAULT false,
    is_active boolean NOT NULL DEFAULT true,
    created_by varchar(100),
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_by varchar(100),
    updated_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (company_code, program_code)
);

CREATE INDEX IF NOT EXISTS ix_tax_programs_company
    ON tax_programs(company_code, is_active, compounding_order);

-- @if-column-missing company_tax_rules.program_code
ALTER TABLE company_tax_rules ADD COLUMN program_code varchar(50) NOT NULL DEFAULT 'DEFAULT';

CREATE INDEX IF NOT EXISTS ix_company_tax_rules_program
    ON company_tax_rules(company_code, program_code, is_active);

-- @if-column-missing tax_transactions.program_code
ALTER TABLE tax_transactions ADD COLUMN program_code varchar(50) NOT NULL DEFAULT 'DEFAULT';

CREATE INDEX IF NOT EXISTS ix_tax_transactions_program
    ON tax_transactions(company_code, program_code, document_date, tax_direction);

INSERT INTO tax_programs
    (company_code, program_code, program_name, program_kind, calculation_basis,
     compounding_order, liability_account_code, recoverable_account_code,
     effective_from, is_default, is_active, created_by)
SELECT company_code, 'DEFAULT',
       CASE WHEN COALESCE(tax_scheme, '') = '' THEN 'Default tax program' ELSE tax_scheme END,
       'VAT', 'Exclusive', 0, NULL, NULL,
       COALESCE(effective_from, DATE '2000-01-01'), true, true, 'migration-134'
FROM company_tax_settings
ON CONFLICT (company_code, program_code) DO NOTHING;

INSERT INTO tax_programs
    (company_code, program_code, program_name, program_kind, calculation_basis,
     compounding_order, liability_account_code, recoverable_account_code,
     effective_from, is_default, is_active, created_by)
SELECT DISTINCT company_code, 'WHT', 'Withholding tax', 'WITHHOLDING', 'Exclusive',
       90, NULL, NULL, DATE '2000-01-01', false, true, 'migration-134'
FROM company_tax_rules
WHERE COALESCE(is_withholding, false) = true
ON CONFLICT (company_code, program_code) DO NOTHING;

UPDATE company_tax_rules
SET program_code = 'WHT'
WHERE COALESCE(is_withholding, false) = true;

UPDATE tax_transactions t
SET program_code = COALESCE((
    SELECT r.program_code
    FROM company_tax_rules r
    WHERE r.company_code = t.company_code
      AND r.tax_code = t.tax_code
    ORDER BY r.effective_from DESC
    LIMIT 1), 'DEFAULT');
-- @shoutech-migration 135_invoice_tax_program.sql C430002D9197A010C3A682D5E38F8A7AEF0F00B4BF1E8C8F665B5B62DC998EBA B8BD9A48CD1AAF48F0E57BA2C5DE6EAC9489BD6F041478C685E857E7863DD9BB B8BD9A48CD1AAF48F0E57BA2C5DE6EAC9489BD6F041478C685E857E7863DD9BB B8BD9A48CD1AAF48F0E57BA2C5DE6EAC9489BD6F041478C685E857E7863DD9BB
-- 135 - Invoice tax-system selection (PostgreSQL).
-- Tax programs carry their country (Jordan, KSA, ...); documents persist
-- the tax system chosen at the invoice tax field.

-- @if-column-missing tax_programs.country_code
ALTER TABLE tax_programs ADD COLUMN country_code varchar(2) NOT NULL DEFAULT '';

UPDATE tax_programs p
SET country_code = COALESCE((
    SELECT s.country_code FROM company_tax_settings s
    WHERE s.company_code = p.company_code LIMIT 1), '')
WHERE p.country_code = '';

-- @if-column-missing sales_documents.tax_program_code
ALTER TABLE sales_documents ADD COLUMN tax_program_code varchar(50) NOT NULL DEFAULT '';

-- @if-column-missing purchase_documents.tax_program_code
ALTER TABLE purchase_documents ADD COLUMN tax_program_code varchar(50) NOT NULL DEFAULT '';

UPDATE sales_documents d
SET tax_program_code = COALESCE((
    SELECT r.program_code FROM company_tax_rules r
    WHERE r.tax_code = d.tax_code
    ORDER BY r.effective_from DESC LIMIT 1), 'DEFAULT')
WHERE COALESCE(d.tax_code, '') <> '';

UPDATE purchase_documents d
SET tax_program_code = COALESCE((
    SELECT r.program_code FROM company_tax_rules r
    WHERE r.tax_code = d.tax_code
    ORDER BY r.effective_from DESC LIMIT 1), 'DEFAULT')
WHERE COALESCE(d.tax_code, '') <> '';
-- @shoutech-migration 136_pos_optwin_behaviours.sql 7643E903E3FCD699D51A1EF707346661DB055E49A223D836795581512F7E08A6 3674023CBF2975CE0A334E82476C4D56B7F127C66D3D01245B6C746FC794E70E 3674023CBF2975CE0A334E82476C4D56B7F127C66D3D01245B6C746FC794E70E 3674023CBF2975CE0A334E82476C4D56B7F127C66D3D01245B6C746FC794E70E
-- 136 - OptWin L4 POS behaviours + L5 loyalty + L7 payment-method tenders (PostgreSQL).
-- pos_settings gains the governed POS behaviours; pos_sale_tenders gains
-- the Points tender type plus payment-method / GL / commission / points
-- snapshots; payment_methods gains commission_cap + shortcut and the
-- CREDIT on-account method; loyalty_entries gains POS document linkage
-- with idempotency per source document + entry kind.

ALTER TABLE pos_settings ADD COLUMN IF NOT EXISTS held_bills_limit INTEGER NOT NULL DEFAULT 3 CHECK (held_bills_limit >= 0 AND held_bills_limit <= 1000);
ALTER TABLE pos_settings ADD COLUMN IF NOT EXISTS returns_window_days INTEGER NOT NULL DEFAULT 0 CHECK (returns_window_days >= 0 AND returns_window_days <= 3650);
ALTER TABLE pos_settings ADD COLUMN IF NOT EXISTS auto_print_receipt BOOLEAN NOT NULL DEFAULT TRUE;
ALTER TABLE pos_settings ADD COLUMN IF NOT EXISTS receipt_width_mm INTEGER NOT NULL DEFAULT 80 CHECK (receipt_width_mm >= 40 AND receipt_width_mm <= 120);
ALTER TABLE pos_settings ADD COLUMN IF NOT EXISTS receipt_margin_right_mm INTEGER NOT NULL DEFAULT 5 CHECK (receipt_margin_right_mm >= 0);
ALTER TABLE pos_settings ADD COLUMN IF NOT EXISTS receipt_margin_left_mm INTEGER NOT NULL DEFAULT 5 CHECK (receipt_margin_left_mm >= 0);
ALTER TABLE pos_settings ADD COLUMN IF NOT EXISTS receipt_margin_top_mm INTEGER NOT NULL DEFAULT 0 CHECK (receipt_margin_top_mm >= 0);
ALTER TABLE pos_settings ADD COLUMN IF NOT EXISTS receipt_header_text TEXT;
ALTER TABLE pos_settings ADD COLUMN IF NOT EXISTS receipt_footer_text TEXT;
ALTER TABLE pos_settings ADD COLUMN IF NOT EXISTS loyalty_enabled BOOLEAN NOT NULL DEFAULT FALSE;
ALTER TABLE pos_settings ADD COLUMN IF NOT EXISTS loyalty_earn_pct NUMERIC NOT NULL DEFAULT 0 CHECK (loyalty_earn_pct >= 0 AND loyalty_earn_pct <= 100);
ALTER TABLE pos_settings ADD COLUMN IF NOT EXISTS loyalty_redeem_pct NUMERIC NOT NULL DEFAULT 0 CHECK (loyalty_redeem_pct >= 0 AND loyalty_redeem_pct <= 100);
ALTER TABLE pos_settings ADD COLUMN IF NOT EXISTS loyalty_min_points NUMERIC NOT NULL DEFAULT 0 CHECK (loyalty_min_points >= 0);

ALTER TABLE pos_sale_tenders DROP CONSTRAINT IF EXISTS pos_sale_tenders_tender_type_check;
ALTER TABLE pos_sale_tenders ADD CONSTRAINT pos_sale_tenders_tender_type_check
    CHECK (tender_type IN ('Cash','Card','OnAccount','Points'));
ALTER TABLE pos_sale_tenders ADD COLUMN IF NOT EXISTS payment_method_code TEXT;
ALTER TABLE pos_sale_tenders ADD COLUMN IF NOT EXISTS gl_account_code TEXT;
ALTER TABLE pos_sale_tenders ADD COLUMN IF NOT EXISTS commission_amount NUMERIC NOT NULL DEFAULT 0;
ALTER TABLE pos_sale_tenders ADD COLUMN IF NOT EXISTS points_amount NUMERIC NOT NULL DEFAULT 0;
CREATE INDEX IF NOT EXISTS ix_pos_tenders_method
    ON pos_sale_tenders(company_id, payment_method_code) WHERE is_deleted = FALSE;

ALTER TABLE payment_methods ADD COLUMN IF NOT EXISTS commission_cap NUMERIC NOT NULL DEFAULT 0 CHECK (commission_cap >= 0);
ALTER TABLE payment_methods ADD COLUMN IF NOT EXISTS shortcut TEXT;
INSERT INTO payment_methods
    (id, company_id, code, name_en, name_ar, kind, gl_account_code, is_pos_enabled, pos_sort_order, shortcut, created_by)
VALUES ('seed-pm-credit', '', 'CREDIT', 'On account', NULL, 'Other', '1201', TRUE, 8, 'F8', 'seed')
ON CONFLICT (id) DO NOTHING;
UPDATE payment_methods SET shortcut = 'F6' WHERE company_id = '' AND code = 'CASH' AND (shortcut IS NULL OR shortcut = '');
UPDATE payment_methods SET shortcut = 'F7' WHERE company_id = '' AND code = 'VISA' AND (shortcut IS NULL OR shortcut = '');
UPDATE payment_methods SET shortcut = 'Ctrl+8' WHERE company_id = '' AND code = 'MC' AND (shortcut IS NULL OR shortcut = '');
UPDATE payment_methods SET shortcut = 'Ctrl+9' WHERE company_id = '' AND code = 'MADA' AND (shortcut IS NULL OR shortcut = '');
UPDATE payment_methods SET shortcut = 'Ctrl+0' WHERE company_id = '' AND code = 'AMEX' AND (shortcut IS NULL OR shortcut = '');

ALTER TABLE loyalty_entries ADD COLUMN IF NOT EXISTS entry_kind TEXT NOT NULL DEFAULT 'Manual';
ALTER TABLE loyalty_entries ADD COLUMN IF NOT EXISTS source_doc_id INTEGER;
ALTER TABLE loyalty_entries ADD COLUMN IF NOT EXISTS source_doc_kind TEXT;
CREATE UNIQUE INDEX IF NOT EXISTS ux_loyalty_entries_pos_source
    ON loyalty_entries(company_id, account_id, source_doc_kind, source_doc_id, entry_kind)
    WHERE source_doc_id IS NOT NULL AND entry_kind IN ('PosEarn','PosRedeem','PosEarnReversal','PosRedeemRestore');
CREATE INDEX IF NOT EXISTS ix_loyalty_entries_source_doc
    ON loyalty_entries(company_id, source_doc_id);
-- @shoutech-migration 137_pos_terminal_tasks.sql 166FC969B031C2D5629B63741BDAA79F8B47CF3A4DDD29DFD290E031BA326260 D8260C73C40CD33CA2989EA9ABDECA3EF493AB1D5E909E8599E1C6D73F6AB3FB D8260C73C40CD33CA2989EA9ABDECA3EF493AB1D5E909E8599E1C6D73F6AB3FB D8260C73C40CD33CA2989EA9ABDECA3EF493AB1D5E909E8599E1C6D73F6AB3FB
-- 137 - OptWin L6 POS task rail + touch fields per terminal (PostgreSQL).
-- pos_terminal_tasks configures the PosWin rail (operation, shortcut,
-- group, colour, order, visibility); defaults seed on first read and
-- equal the pre-137 rail. pos_terminal_touch carries the product-strip
-- touch settings PosWin consumes.

CREATE TABLE IF NOT EXISTS pos_terminal_tasks (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    terminal_code TEXT NOT NULL,
    operation_key TEXT NOT NULL
        CHECK (operation_key IN ('Products','Session','HoldBill','RecallHeld','PosReturn','ClearSale','Checkout')),
    shortcut TEXT,
    group_key TEXT,
    colour TEXT,
    sort_order INTEGER NOT NULL DEFAULT 0,
    is_visible BOOLEAN NOT NULL DEFAULT TRUE,
    is_deleted BOOLEAN NOT NULL DEFAULT FALSE,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_by TEXT,
    updated_at TIMESTAMPTZ
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_pos_terminal_tasks_company_terminal_op
    ON pos_terminal_tasks(company_id, terminal_code, operation_key) WHERE is_deleted = FALSE;

CREATE TABLE IF NOT EXISTS pos_terminal_touch (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    terminal_code TEXT NOT NULL,
    product_button_width INTEGER NOT NULL DEFAULT 140 CHECK (product_button_width >= 60 AND product_button_width <= 400),
    product_button_height INTEGER NOT NULL DEFAULT 96 CHECK (product_button_height >= 40 AND product_button_height <= 300),
    show_product_images BOOLEAN NOT NULL DEFAULT TRUE,
    show_product_stock BOOLEAN NOT NULL DEFAULT TRUE,
    is_deleted BOOLEAN NOT NULL DEFAULT FALSE,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_by TEXT,
    updated_at TIMESTAMPTZ
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_pos_terminal_touch_company_terminal
    ON pos_terminal_touch(company_id, terminal_code) WHERE is_deleted = FALSE;
-- @shoutech-migration 138_pos_cash_counts.sql 5273DF3BB6428DF8F145AEC610723E95686A0D6FC63EA7B65D494EC824CFF434 211617F23CB121C4B689E1CD58873C5BA640E0FF3C035CDCF26057176AB759A9 211617F23CB121C4B689E1CD58873C5BA640E0FF3C035CDCF26057176AB759A9 211617F23CB121C4B689E1CD58873C5BA640E0FF3C035CDCF26057176AB759A9
-- 138 - POS X/Z denomination counts (PostgreSQL).
-- A Z close by denomination count persists its count rows with the
-- session close; counted cash is the denomination total, never a
-- typed figure. X reports are non-closing snapshots and persist
-- nothing.

CREATE TABLE IF NOT EXISTS pos_session_denominations (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    session_id TEXT NOT NULL REFERENCES pos_sessions(id),
    denomination_value NUMERIC NOT NULL CHECK (denomination_value > 0),
    quantity INTEGER NOT NULL DEFAULT 0 CHECK (quantity >= 0),
    amount NUMERIC NOT NULL DEFAULT 0,
    is_deleted BOOLEAN NOT NULL DEFAULT FALSE,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now()
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_pos_session_denominations_value
    ON pos_session_denominations(company_id, session_id, denomination_value) WHERE is_deleted = FALSE;
CREATE INDEX IF NOT EXISTS ix_pos_session_denominations_session
    ON pos_session_denominations(company_id, session_id) WHERE is_deleted = FALSE;
-- @shoutech-migration 142_gulf_einvoicing.sql 4A305C1CCFF51189806FABF67C92EC1C041A20FC3BB0B9436BBA2ED8434F8E4F 041322A2AA251FBAA30D1614512A71345BE376135A75AC8B7E42D7EC58E94A2D 041322A2AA251FBAA30D1614512A71345BE376135A75AC8B7E42D7EC58E94A2D 041322A2AA251FBAA30D1614512A71345BE376135A75AC8B7E42D7EC58E94A2D
-- 142 - Gulf e-invoicing (PostgreSQL): per-company e-invoice
-- configuration, the Saudi invoice counter/hash chain, and one stored
-- record per generated/submitted e-invoice with its authority response.
-- Secrets (certificates, CSIDs, keys) are never stored here; cert_ref
-- only names the secure-store entry the runtime resolves.
CREATE TABLE IF NOT EXISTS einvoice_config (
    company_id TEXT NOT NULL PRIMARY KEY,
    company_code TEXT NOT NULL DEFAULT '',
    country_code TEXT NOT NULL DEFAULT 'SA' CHECK (country_code IN ('SA', 'AE')),
    vat_number TEXT NOT NULL DEFAULT '',
    legal_name TEXT NOT NULL DEFAULT '',
    street TEXT NOT NULL DEFAULT '',
    building_no TEXT NOT NULL DEFAULT '',
    district TEXT NOT NULL DEFAULT '',
    city TEXT NOT NULL DEFAULT '',
    postal_zone TEXT NOT NULL DEFAULT '',
    environment TEXT NOT NULL DEFAULT 'sandbox'
        CHECK (environment IN ('sandbox', 'simulation', 'production')),
    enabled INTEGER NOT NULL DEFAULT 0,
    csid_status TEXT NOT NULL DEFAULT 'none'
        CHECK (csid_status IN ('none', 'compliance', 'production')),
    cert_ref TEXT NOT NULL DEFAULT '',
    created_by TEXT NOT NULL DEFAULT '',
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_by TEXT NOT NULL DEFAULT '',
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS einvoice_chain (
    company_id TEXT NOT NULL PRIMARY KEY,
    last_icv BIGINT NOT NULL DEFAULT 0,
    last_hash TEXT NOT NULL DEFAULT '',
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS einvoice_submissions (
    submission_id BIGINT GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
    company_id TEXT NOT NULL,
    doc_kind TEXT NOT NULL DEFAULT 'SAL',
    doc_id BIGINT NOT NULL,
    doc_no TEXT NOT NULL DEFAULT '',
    country_code TEXT NOT NULL DEFAULT 'SA',
    environment TEXT NOT NULL DEFAULT 'sandbox',
    invoice_uuid TEXT NOT NULL DEFAULT '',
    invoice_hash TEXT NOT NULL DEFAULT '',
    icv BIGINT NOT NULL DEFAULT 0,
    qr_payload TEXT NOT NULL DEFAULT '',
    xml_text TEXT NOT NULL DEFAULT '',
    status TEXT NOT NULL DEFAULT 'generated'
        CHECK (status IN ('generated', 'validated', 'submitted', 'cleared', 'reported', 'rejected', 'failed')),
    http_status INTEGER,
    response_text TEXT NOT NULL DEFAULT '',
    error_code TEXT NOT NULL DEFAULT '',
    created_by TEXT NOT NULL DEFAULT '',
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    submitted_at TIMESTAMPTZ
);
CREATE INDEX IF NOT EXISTS ix_einvoice_submissions_doc
    ON einvoice_submissions (company_id, doc_kind, doc_id, submission_id);
CREATE INDEX IF NOT EXISTS ix_einvoice_submissions_status
    ON einvoice_submissions (company_id, status);
-- @shoutech-migration 150_pos_drawer_paid_in.sql F2BE1760E358C71FADC6360A62070EDBFCFF01461BD5A61948884FD42AAC62C7 F5C93C2E33DB1B31B424CF9AEBAFB33681168D7ED473A4F15B7FE0A7F0871A92 F5C93C2E33DB1B31B424CF9AEBAFB33681168D7ED473A4F15B7FE0A7F0871A92 F5C93C2E33DB1B31B424CF9AEBAFB33681168D7ED473A4F15B7FE0A7F0871A92
-- 150 - POS drawer paid-ins (PostgreSQL): pos_session_expenses
-- gains movement_kind. Existing rows are paid-outs (OUT, the
-- default); IN rows are cash paid into the drawer during an open
-- session (float top-up) and ADD to expected cash in X/Z and at
-- close, where OUT subtracts. Same reconciliation model as
-- migration 104: a session record, no parallel GL posting.
-- @if-column-missing pos_session_expenses.movement_kind
ALTER TABLE pos_session_expenses
    ADD COLUMN movement_kind TEXT NOT NULL DEFAULT 'OUT'
    CHECK (movement_kind IN ('IN', 'OUT'));
-- @shoutech-migration 155_pos_entry_password.sql 2116A4D1739C807D5AE35239A17CC69166BB2E8AD36DB1ADD341488185779B95 9672E5CA87CCF4A8DA22BC4E3ACAB93DC794B28526652DB6ED669F149692C743 9672E5CA87CCF4A8DA22BC4E3ACAB93DC794B28526652DB6ED669F149692C743 9672E5CA87CCF4A8DA22BC4E3ACAB93DC794B28526652DB6ED669F149692C743
-- 155 - POS direct-entry password (PostgreSQL): a defined terminal
-- may carry its own entry password, different from every permitted
-- user's application password. Only the PBKDF2 hash and salt are
-- stored; entering username + this password at login opens that
-- terminal's POS directly, without the main window.
-- @if-column-missing pos_terminals.entry_password_hash
ALTER TABLE pos_terminals ADD COLUMN entry_password_hash TEXT;
-- @if-column-missing pos_terminals.entry_password_salt
ALTER TABLE pos_terminals ADD COLUMN entry_password_salt TEXT;
-- @shoutech-migration 159_pos_idempotency_cart_draft.sql 92AFCB7599A481794ADEF3DC69BCFE1670E341FC76F183083454982AC33DB991 B72E50FD13BE6D270AF814846763346DFCD1FE728EF0728C4A62A7DE12550651 B72E50FD13BE6D270AF814846763346DFCD1FE728EF0728C4A62A7DE12550651 B72E50FD13BE6D270AF814846763346DFCD1FE728EF0728C4A62A7DE12550651
-- 159 - POS sale idempotency + cart draft recovery (PostgreSQL).
-- sales_documents.pos_idempotency_key: one checkout attempt carries
-- one client-generated key for its whole life (cart draft -> draft
-- document -> posted sale). The partial unique index makes a retry
-- of the same attempt resolve to the SAME document instead of
-- posting a second sale; NULL keys (every non-POS document and all
-- pre-159 rows) never collide.
-- pos_cart_drafts(+lines): the till's unfinished cart, persisted
-- per company/terminal/cashier so a crash, power cut or window
-- close restores the sale in progress on reopen. Distinct from
-- pos_held_bills (a deliberate park): exactly one live draft per
-- till+cashier, overwritten as the cart changes, deleted when the
-- sale posts, is held, or is cleared.
-- @if-column-missing sales_documents.pos_idempotency_key
ALTER TABLE sales_documents ADD COLUMN IF NOT EXISTS pos_idempotency_key TEXT;
-- sales_documents.is_deleted is a legacy integer flag in the
-- canonical commercial-document schema; cast through text.
CREATE UNIQUE INDEX IF NOT EXISTS ux_sales_documents_pos_idempotency
    ON sales_documents(company_id, pos_idempotency_key)
    WHERE pos_idempotency_key IS NOT NULL AND is_deleted::text IN ('0', 'false');

CREATE TABLE IF NOT EXISTS pos_cart_drafts (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    terminal_code TEXT NOT NULL,
    cashier TEXT NOT NULL DEFAULT '',
    idempotency_key TEXT NOT NULL,
    party_id BIGINT,
    party_code TEXT,
    party_name TEXT,
    currency_code TEXT NOT NULL DEFAULT 'SAR',
    bill_discount NUMERIC NOT NULL DEFAULT 0,
    payment_method_code TEXT,
    is_deleted BOOLEAN NOT NULL DEFAULT FALSE,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_by TEXT,
    updated_at TIMESTAMPTZ
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_pos_cart_drafts_till
    ON pos_cart_drafts(company_id, terminal_code, cashier) WHERE is_deleted = FALSE;

CREATE TABLE IF NOT EXISTS pos_cart_draft_lines (
    id TEXT PRIMARY KEY,
    draft_id TEXT NOT NULL REFERENCES pos_cart_drafts(id),
    line_no INTEGER NOT NULL,
    item_id BIGINT,
    item_code TEXT,
    description TEXT NOT NULL DEFAULT '',
    unit TEXT,
    qty NUMERIC NOT NULL DEFAULT 0,
    unit_price NUMERIC NOT NULL DEFAULT 0,
    discount_pct NUMERIC NOT NULL DEFAULT 0,
    tax_rate NUMERIC NOT NULL DEFAULT 0,
    tax_code TEXT,
    tax_calculation_mode TEXT NOT NULL DEFAULT 'Exclusive'
);
CREATE INDEX IF NOT EXISTS ix_pos_cart_draft_lines_draft
    ON pos_cart_draft_lines(draft_id, line_no);
-- @shoutech-migration 180_pos_drawer_gl.sql 74E5D7299121C14ACD4876842083AEB494CC403EA0337C447C60833DBD3EDC3C 081C580C704C800580784E1EF86A4AA7517249381A27AA16DB65E46DAE69099A 081C580C704C800580784E1EF86A4AA7517249381A27AA16DB65E46DAE69099A 081C580C704C800580784E1EF86A4AA7517249381A27AA16DB65E46DAE69099A
-- 180 - POS drawer movements post GL (PostgreSQL).
-- See the SQLite companion for the design note. Dialect differences
-- only: BOOLEAN flags, ON CONFLICT seed upserts, deterministic md5
-- account id (migration-059 pattern).

ALTER TABLE pos_session_expenses ADD COLUMN IF NOT EXISTS journal_ref TEXT;

INSERT INTO chart_of_accounts
    (account_id, company_id, account_code, account_name, name_ar, account_type,
     parent_account_id, is_postable, is_active, is_deleted)
SELECT md5(c.company_id::text || ':180:' || '1217')::uuid,
       c.company_id,
       '1217',
       'POS Drawer Clearing',
       'حساب تسوية درج نقاط البيع',
       'ASSET',
       (SELECT p.parent_account_id FROM chart_of_accounts p
         WHERE p.company_id = c.company_id AND p.account_code = '1216'),
       TRUE, TRUE, FALSE
FROM companies c
WHERE EXISTS (SELECT 1 FROM chart_of_accounts a
              WHERE a.company_id = c.company_id AND a.account_code = '131')
ON CONFLICT (company_id, account_code) DO NOTHING;

INSERT INTO chart_of_accounts
    (account_id, company_id, account_code, account_name, name_ar, account_type,
     parent_account_id, is_postable, is_active, is_deleted)
SELECT md5(c.company_id::text || ':180:' || '518')::uuid,
       c.company_id,
       '518',
       'Miscellaneous Expenses',
       'مصروفات متنوعة',
       'EXPENSE',
       (SELECT p.parent_account_id FROM chart_of_accounts p
         WHERE p.company_id = c.company_id AND p.account_code = '506'),
       TRUE, TRUE, FALSE
FROM companies c
WHERE EXISTS (SELECT 1 FROM chart_of_accounts a
              WHERE a.company_id = c.company_id AND a.account_code = '131')
ON CONFLICT (company_id, account_code) DO NOTHING;
-- @shoutech-migration 185_pos_shift_close_gl.sql 3378200173B44794DAE8E6FEBBCA3F5622928B2519997FB63B97CA39A8A251A6 7AEDF08535B1C1208705F283BC73ABC44B9BAB349DA48E39477B335E7A258255 7AEDF08535B1C1208705F283BC73ABC44B9BAB349DA48E39477B335E7A258255 7AEDF08535B1C1208705F283BC73ABC44B9BAB349DA48E39477B335E7A258255
-- 185 - POS shift close posts GL (PostgreSQL).
-- See the SQLite companion for the design note. Dialect differences
-- only: BOOLEAN flags, ON CONFLICT seed upserts, deterministic md5
-- account id (migration-059 pattern).

ALTER TABLE pos_sessions ADD COLUMN IF NOT EXISTS journal_ref TEXT;

ALTER TABLE pos_cash_closings ADD COLUMN IF NOT EXISTS session_id TEXT;

ALTER TABLE pos_cash_closings ADD COLUMN IF NOT EXISTS journal_ref TEXT;

INSERT INTO chart_of_accounts
    (account_id, company_id, account_code, account_name, name_ar, account_type,
     parent_account_id, is_postable, is_active, is_deleted)
SELECT md5(c.company_id::text || ':185:' || '306')::uuid,
       c.company_id,
       '306',
       'Other Income',
       'إيرادات أخرى',
       'REVENUE',
       (SELECT p.parent_account_id FROM chart_of_accounts p
         WHERE p.company_id = c.company_id AND p.account_code = '301'),
       TRUE, TRUE, FALSE
FROM companies c
WHERE EXISTS (SELECT 1 FROM chart_of_accounts a
              WHERE a.company_id = c.company_id AND a.account_code = '131')
ON CONFLICT (company_id, account_code) DO NOTHING;

INSERT INTO chart_of_accounts
    (account_id, company_id, account_code, account_name, name_ar, account_type,
     parent_account_id, is_postable, is_active, is_deleted)
SELECT md5(c.company_id::text || ':185:' || '518')::uuid,
       c.company_id,
       '518',
       'Miscellaneous Expenses',
       'مصروفات متنوعة',
       'EXPENSE',
       (SELECT p.parent_account_id FROM chart_of_accounts p
         WHERE p.company_id = c.company_id AND p.account_code = '506'),
       TRUE, TRUE, FALSE
FROM companies c
WHERE EXISTS (SELECT 1 FROM chart_of_accounts a
              WHERE a.company_id = c.company_id AND a.account_code = '131')
ON CONFLICT (company_id, account_code) DO NOTHING;
-- @shoutech-migration 188_pos_invoice_correct.sql 47860640B73BD64A553B339CFEFEF24951C13C14D6867AB369516EBA2235BADC F8989DD13A87F82F795C9F376355C0F29C238DB7F45354E97F533665A4F40094 F8989DD13A87F82F795C9F376355C0F29C238DB7F45354E97F533665A4F40094 F8989DD13A87F82F795C9F376355C0F29C238DB7F45354E97F533665A4F40094
-- 188 - POS invoice manager correction permission.
-- POS.INVOICE.CORRECT is the manager right over a searched POS
-- invoice: edit an existing POS draft and initiate correction of a
-- posted POS bill (linked return/exchange with a mandatory reason).
-- Sensitive and seeded to ROLE_ADMINISTRATOR only; a manager role
-- is granted it explicitly by the administrator. Ordinary cashiers
-- keep search/view of their own bills, selling and customer returns.
INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('POS.INVOICE.CORRECT','Invoice - Correct (Manager)','POS','INVOICE','CORRECT','الفواتير - تصحيح (مدير)','Invoice - Correct (Manager)','Manager correction of a POS invoice: edit a POS draft and correct a posted POS bill by linked return/exchange with a reason (migration 188)',402,true) ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;
INSERT INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code = 'ROLE_ADMINISTRATOR' AND r.is_active = TRUE AND p.is_active = TRUE AND p.permission_code = 'POS.INVOICE.CORRECT'
ON CONFLICT DO NOTHING;
-- The SYS_CASHIER system template (migration 125) swept in the whole
-- POS group and every DOC.POS.* right, including UPDATE/DELETE/
-- ACCOUNT/FIELDS: a cashier built from it could edit or delete a
-- searched POS invoice. Remove the manager-grade rights from the
-- template so newly built cashiers are ordinary users. Existing
-- role grants are left for the administrator to review; the service
-- layer (POS.INVOICE.CORRECT) no longer honours DOC.POS.UPDATE for
-- editing a searched POS invoice either way.
DELETE FROM permission_template_grants
WHERE template_id IN (SELECT template_id FROM permission_templates WHERE company_id IS NULL AND template_code = 'SYS_CASHIER')
  AND permission_id IN (SELECT permission_id FROM permissions WHERE permission_code IN
    ('POS.INVOICE.CORRECT','POS.INVOICE.DELETE','DOC.POS.UPDATE','DOC.POS.DELETE','DOC.POS.ACCOUNT','DOC.POS.FIELDS'));
-- @shoutech-migration 189_pos_split_knet.sql FC421910C63C50BDBFF943D8C55D2ECB0D2AE709C7E8244F31458EEA7E6381F3 8D99FE21EE1DB6F2CC2B320FF122ACB6D5D90BA7043271F80FF5CF1423E1BCC3 8D99FE21EE1DB6F2CC2B320FF122ACB6D5D90BA7043271F80FF5CF1423E1BCC3 8D99FE21EE1DB6F2CC2B320FF122ACB6D5D90BA7043271F80FF5CF1423E1BCC3
-- 189 - Payment-method fixed commission + POS split payment K-Net seed.
-- Integrated from the payment-methods definition slice (fixed +
-- percent commission, Tools -> Payment Methods) and the POS split-
-- payment slice: ONE migration adds commission_fixed and seeds
-- K-Net POS-enabled for the till; historical checksums of both
-- pre-integration variants are accepted in the marker above.
-- The POS payment window allocates one bill across cash / K-Net /
-- Visa / credit; K-Net was missing from the seeded methods, so a
-- Kuwait till could not tender it (or configure its commission rate
-- per method in Options / payment methods). Seeded POS-enabled
-- between Cash and Visa; commission_pct stays 0 until the company
-- sets its acquirer rate. Card commission debits the method's
-- commission account, else the BANK_CHARGES role account (Bank
-- Charges 508, backfilled here by code+type like migration 183) —
-- a selling expense; revenue stays gross. commission_fixed is
-- the fixed amount charged per payment, added to the % part.
ALTER TABLE payment_methods ADD COLUMN IF NOT EXISTS commission_fixed NUMERIC NOT NULL DEFAULT 0 CHECK (commission_fixed >= 0);
INSERT INTO payment_methods
    (id, company_id, code, name_en, name_ar, kind, is_pos_enabled, pos_sort_order, shortcut, is_active, created_by)
VALUES ('seed-pm-knet', '', 'KNET', 'K-Net', 'كي نت', 'Card', TRUE, 2, 'Ctrl+6', TRUE, 'seed')
ON CONFLICT DO NOTHING;
UPDATE payment_methods SET pos_sort_order = 3
WHERE company_id = '' AND code = 'VISA' AND pos_sort_order = 4;
UPDATE chart_of_accounts SET account_role = 'BANK_CHARGES'
WHERE account_role IS NULL AND account_code = '508' AND account_type = 'EXPENSE';
-- F6 is the till Total key (opens/completes split payment) and F7
-- the program item-card key, so the seeded Cash F6 / Visa F7
-- shortcuts move to Ctrl+5 / Ctrl+7 (K-Net Ctrl+6 between them,
-- credit keeps F8); only the exact seeded values move, a company
-- shortcut choice is untouched.
UPDATE payment_methods SET shortcut = 'Ctrl+5'
WHERE company_id = '' AND code = 'CASH' AND shortcut = 'F6';
UPDATE payment_methods SET shortcut = 'Ctrl+7'
WHERE company_id = '' AND code = 'VISA' AND shortcut = 'F7';
-- @shoutech-migration 189_pos_layout_tenders_drawer.sql 437C477A02931177085C28FA12FEF97BDA95D3BBC50616059C0AB17F3AFCBE9A 8797F249CAC13AAC706FDA7D52BDDC0FD8897DA679CEA118AB153D7FCA1ADDB9 8797F249CAC13AAC706FDA7D52BDDC0FD8897DA679CEA118AB153D7FCA1ADDB9 8797F249CAC13AAC706FDA7D52BDDC0FD8897DA679CEA118AB153D7FCA1ADDB9
-- 189 - POS layout tenders + drawer permission (PostgreSQL).
-- Mirror of the SQLite variant; see that file for the design.
INSERT INTO payment_methods
    (id, company_id, code, name_en, name_ar, kind, is_pos_enabled, pos_sort_order, created_by)
VALUES ('seed-pm-card', '', 'CARD', 'Credit card', 'بطاقة ائتمان', 'Card', TRUE, 10, 'seed')
ON CONFLICT (id) DO NOTHING;
INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('POS.DRAWER.OPEN','Drawer - Open (No Sale)','POS','DRAWER','OPEN','الدرج - فتح (بدون بيع)','Drawer - Open (No Sale)','Open the cash drawer from the POS command panel without a sale (migration 189)',403,true) ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;
INSERT INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code = 'ROLE_ADMINISTRATOR' AND r.is_active = TRUE AND p.is_active = TRUE AND p.permission_code = 'POS.DRAWER.OPEN'
ON CONFLICT DO NOTHING;
DELETE FROM permission_template_grants
WHERE template_id IN (SELECT template_id FROM permission_templates WHERE company_id IS NULL AND template_code = 'SYS_CASHIER')
  AND permission_id IN (SELECT permission_id FROM permissions WHERE permission_code = 'POS.DRAWER.OPEN');
-- @shoutech-migration 190_pos_term_return_exchange_protection.sql F3495067502390D60401BA35553D4582088A61F2D8ED86F49203648E22864C43 13E5211413B79FE790DE5137F96B02E9463887CB42A340762275E0595BBCB9AF 13E5211413B79FE790DE5137F96B02E9463887CB42A340762275E0595BBCB9AF 13E5211413B79FE790DE5137F96B02E9463887CB42A340762275E0595BBCB9AF
-- 190 - POS terminal definition: returns/exchange invoice
-- bindings + protection screen options (PostgreSQL).
-- Mirror of the SQLite variant; see that file for the design.
-- @if-column-missing pos_terminals.return_doc_kind
ALTER TABLE pos_terminals ADD COLUMN return_doc_kind TEXT;
-- @if-column-missing pos_terminals.exchange_doc_kind
ALTER TABLE pos_terminals ADD COLUMN exchange_doc_kind TEXT;
-- @if-column-missing pos_terminals.protection_enabled
ALTER TABLE pos_terminals ADD COLUMN protection_enabled BOOLEAN NOT NULL DEFAULT TRUE;
-- @if-column-missing pos_terminals.protection_auto_lock_minutes
ALTER TABLE pos_terminals ADD COLUMN protection_auto_lock_minutes INTEGER NOT NULL DEFAULT 0;
-- @shoutech-migration 191_pos_term_touch_fields_items.sql 6E22292CF25E412BFFA89B2B99D9524EBBBABE4979301658FBCD517C8A22FB0F 2B9B12AECE9097D1FC35457318F6719F7E4E9DD163196085D3E4888AB23D8203 2B9B12AECE9097D1FC35457318F6719F7E4E9DD163196085D3E4888AB23D8203 2B9B12AECE9097D1FC35457318F6719F7E4E9DD163196085D3E4888AB23D8203
-- 191 - POS terminal definition: touch enable, items groups,
-- POS fields, customized items (PostgreSQL).
-- Mirror of the SQLite variant; see that file for the design.
-- @if-column-missing pos_terminal_touch.touch_enabled
ALTER TABLE pos_terminal_touch ADD COLUMN touch_enabled BOOLEAN NOT NULL DEFAULT TRUE;
-- @if-column-missing pos_terminal_touch.show_item_groups
ALTER TABLE pos_terminal_touch ADD COLUMN show_item_groups BOOLEAN NOT NULL DEFAULT FALSE;
-- @if-column-missing pos_terminal_touch.show_customer_field
ALTER TABLE pos_terminal_touch ADD COLUMN show_customer_field BOOLEAN NOT NULL DEFAULT TRUE;
-- @if-column-missing pos_terminal_touch.show_rep_field
ALTER TABLE pos_terminal_touch ADD COLUMN show_rep_field BOOLEAN NOT NULL DEFAULT TRUE;
-- @if-column-missing pos_terminal_touch.show_discount_field
ALTER TABLE pos_terminal_touch ADD COLUMN show_discount_field BOOLEAN NOT NULL DEFAULT TRUE;
CREATE TABLE IF NOT EXISTS pos_terminal_items (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    terminal_code TEXT NOT NULL,
    item_code TEXT NOT NULL,
    sort_order INTEGER NOT NULL DEFAULT 0,
    is_deleted BOOLEAN NOT NULL DEFAULT FALSE,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_by TEXT,
    updated_at TIMESTAMPTZ
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_pos_terminal_items
    ON pos_terminal_items(company_id, terminal_code, item_code)
    WHERE is_deleted = FALSE;
-- @shoutech-migration 195_pos_terminal_hardware_print.sql F247B21ECDE626209CFA47F7029BC3D0FBC56B2CEA4095EBAE2CA08E48F3C7B2 31290C5264AB1A4B843E4D3626EF4D51A6C3F3C7BB3EB6DCD0C2524B45729A17 31290C5264AB1A4B843E4D3626EF4D51A6C3F3C7BB3EB6DCD0C2524B45729A17 31290C5264AB1A4B843E4D3626EF4D51A6C3F3C7BB3EB6DCD0C2524B45729A17
-- 195 - POS terminal hardware & printing profile (PostgreSQL).
-- Per-terminal receipt width (58/80/custom mm), auto/direct print,
-- drawer-on-cash, barcode printer and customer display. Existing
-- terminals keep historic behaviour: 80mm, auto+direct print on,
-- drawer opens on cash, customer display off.
-- @if-column-missing pos_terminals.receipt_width_mm
ALTER TABLE pos_terminals ADD COLUMN receipt_width_mm INTEGER NOT NULL DEFAULT 80;
-- @if-column-missing pos_terminals.auto_print_receipt
ALTER TABLE pos_terminals ADD COLUMN auto_print_receipt BOOLEAN NOT NULL DEFAULT TRUE;
-- @if-column-missing pos_terminals.direct_print
ALTER TABLE pos_terminals ADD COLUMN direct_print BOOLEAN NOT NULL DEFAULT TRUE;
-- @if-column-missing pos_terminals.open_drawer_on_cash
ALTER TABLE pos_terminals ADD COLUMN open_drawer_on_cash BOOLEAN NOT NULL DEFAULT TRUE;
-- @if-column-missing pos_terminals.barcode_printer_name
ALTER TABLE pos_terminals ADD COLUMN barcode_printer_name TEXT;
-- @if-column-missing pos_terminals.customer_display_enabled
ALTER TABLE pos_terminals ADD COLUMN customer_display_enabled BOOLEAN NOT NULL DEFAULT FALSE;
-- @if-column-missing pos_terminals.customer_display_text
ALTER TABLE pos_terminals ADD COLUMN customer_display_text TEXT;
-- @shoutech-migration 220_pos_activity_audit.sql C6A1F89263EB239C28770A53D6C6176097D7A27EB5AC6A76ECD52FD01FE27F87 A4DDA2B828109AED5203E984B47858E3EEB001AF5307803CB453BA76BFDA2C45 A4DDA2B828109AED5203E984B47858E3EEB001AF5307803CB453BA76BFDA2C45 B4A7A138A0290DC32C50AEE07AC4DDEC98F40FF5635449B66E500146460B688A E8ECFBA7E06146C284575797B41713B6FB039962D6A55236ED6E3AE92B922DE5 E8ECFBA7E06146C284575797B41713B6FB039962D6A55236ED6E3AE92B922DE5 A4DDA2B828109AED5203E984B47858E3EEB001AF5307803CB453BA76BFDA2C45
-- 220 - POS activity audit (stage 3, owner 2026-12-30): append-only
-- before/after record of every sensitive till event (line void,
-- price/quantity/unit change, discount change, sale clear, posted
-- sale, session open/close/reopen, drawer movement). Dynamics
-- Commerce registers the same event family in its POS audit log;
-- ShouTech stores before AND after values so a manager can replay
-- exactly what the cashier changed. Rows are never updated or
-- deleted by the application; history reads need POS.ACTIVITY.VIEW.
CREATE TABLE IF NOT EXISTS pos_activity_events (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    session_id TEXT,
    session_no TEXT,
    terminal_code TEXT NOT NULL DEFAULT '',
    user_id TEXT NOT NULL DEFAULT '',
    event_type TEXT NOT NULL,
    cart_key TEXT,
    doc_no TEXT,
    item_code TEXT,
    item_name TEXT,
    before_value TEXT,
    after_value TEXT,
    total_before NUMERIC,
    total_after NUMERIC,
    reason TEXT,
    at_utc TEXT NOT NULL
);
CREATE INDEX IF NOT EXISTS ix_pos_activity_company_at
    ON pos_activity_events(company_id, at_utc);
CREATE INDEX IF NOT EXISTS ix_pos_activity_session
    ON pos_activity_events(company_id, session_id, at_utc);
CREATE INDEX IF NOT EXISTS ix_pos_activity_user_type
    ON pos_activity_events(company_id, user_id, event_type, at_utc);
INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('POS.ACTIVITY.VIEW','Activity - View history','POS','ACTIVITY','VIEW','نشاط نقطة البيع - عرض التاريخ','Activity - View history','View the POS activity audit history (migration 220)',668,true) ON CONFLICT (permission_code) DO NOTHING;
