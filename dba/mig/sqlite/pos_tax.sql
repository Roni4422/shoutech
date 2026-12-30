-- @shoutech-migration 037_operations.sql FA28C22CF653ED287C07B418C5B67B312869B81CAFF775CD608ACBFD448C7ED1 4DB182253386AC69E1670AC05EAF9DB1EC14EB7567F57B13E233C74EA9760046 4DB182253386AC69E1670AC05EAF9DB1EC14EB7567F57B13E233C74EA9760046 4DB182253386AC69E1670AC05EAF9DB1EC14EB7567F57B13E233C74EA9760046
-- Migration 037 (SQLite): operations tables (ribbon completion RS-12).
-- pos_cash_closings: one row per POS terminal cash closing (expected vs
-- counted, difference computed by the service, never typed by hand).
-- support_tickets: local ticket register for Support / Suggestion windows;
-- tickets are persisted locally (no mail server is assumed).
-- Runtime services must not create tables.

CREATE TABLE IF NOT EXISTS pos_cash_closings (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    terminal_code TEXT NOT NULL,
    business_date TEXT NOT NULL,
    opened_by TEXT,
    closed_by TEXT,
    opening_amount REAL NOT NULL DEFAULT 0,
    expected_amount REAL NOT NULL DEFAULT 0,
    counted_amount REAL NOT NULL DEFAULT 0,
    difference REAL NOT NULL DEFAULT 0,
    status TEXT NOT NULL DEFAULT 'Closed',
    notes TEXT,
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    updated_by TEXT,
    updated_at TEXT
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
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    updated_by TEXT,
    updated_at TEXT,
    UNIQUE (company_id, ticket_no)
);

CREATE INDEX IF NOT EXISTS ix_support_tickets_company_kind
    ON support_tickets(company_id, kind, status);
-- @shoutech-migration 066_pos_sessions.sql C1991D3C6D0CFAA9728E4CACEFCDDEA1176AD5987C3FF0FF5E0813CEBFD0870A CDCC0AC797710A3E95411440EF11C021A3E2C24FA481AE5C39933D3987722255 CDCC0AC797710A3E95411440EF11C021A3E2C24FA481AE5C39933D3987722255 CDCC0AC797710A3E95411440EF11C021A3E2C24FA481AE5C39933D3987722255
-- ============================================================================
-- 066 - POS full build (SQLite)
--
-- Build POS (see docs/BUILD_POS.md). PosWin / PosCheckoutWin already
-- existed as a barcode cart posting through InvRepo (real GL step 3,
-- party settlement step 4, stored totals step 5, engine valuation
-- steps 6/11, batch/serial capture 054) -- but there was no till
-- around it: no session, no split tender, no hold, no POS return, no
-- receipt, and the day-close (037 pos_cash_closings) counted the wrong
-- documents. This migration creates the session world:
--   pos_sessions        one row per cashier shift on a terminal:
--                       open (opening cash count) -> sales -> close
--                       (counted cash, expected-vs-counted variance)
--   pos_sale_tenders    one row per tender applied to a POS sale or
--                       POS return (Cash / Card / OnAccount); refund
--                       rows carry NEGATIVE amounts so a session's
--                       expected cash is a plain SUM over Cash rows.
--   pos_held_bills(+lines)  parked bills, persisted (not UI state)
--   pos_settings        per-company POS settings; the session-less
--                       quick mode lives here as an EXPLICIT flag
--                       (allow_sessionless, default 0 = sessions are
--                       mandatory) plus terminal/warehouse defaults.
-- sales_documents gains pos_session_id: every POS document (sale or
-- return) posted inside a session carries its session id, so the Z
-- report and the drawer expectation read session data, never a
-- company-wide day guess (the 037 CloseCashWin defect).
--
-- Company is keyed by CODE (TEXT) -- the party/POS world, like 065.
-- Idempotent: the checksum ledger skips a re-run; inside the file
-- every CREATE is IF NOT EXISTS, the ALTER follows the 062/064 plain
-- ADD COLUMN precedent (guarded by the ledger), and permission seeds
-- are INSERT OR IGNORE + UPDATE.
-- ============================================================================

-- ---- Sessions ---------------------------------------------------------------
CREATE TABLE IF NOT EXISTS pos_sessions (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    session_no TEXT NOT NULL,
    terminal_code TEXT NOT NULL,
    cashier TEXT NOT NULL DEFAULT '',
    warehouse_id INTEGER,
    currency_code TEXT NOT NULL DEFAULT 'SAR',
    opening_cash REAL NOT NULL DEFAULT 0,
    status TEXT NOT NULL DEFAULT 'Open'
        CHECK (status IN ('Open','Closed')),
    opened_at TEXT NOT NULL DEFAULT (datetime('now')),
    opened_by TEXT,
    closed_at TEXT,
    closed_by TEXT,
    counted_cash REAL,
    expected_cash REAL,
    variance REAL,
    notes TEXT,
    is_deleted INTEGER NOT NULL DEFAULT 0,
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    updated_by TEXT,
    updated_at TEXT
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_pos_sessions_company_no
    ON pos_sessions(company_id, session_no) WHERE is_deleted = 0;
-- At most ONE open session per terminal per company.
CREATE UNIQUE INDEX IF NOT EXISTS ux_pos_sessions_open_terminal
    ON pos_sessions(company_id, terminal_code)
    WHERE status = 'Open' AND is_deleted = 0;
CREATE INDEX IF NOT EXISTS ix_pos_sessions_company_status
    ON pos_sessions(company_id, status) WHERE is_deleted = 0;

-- ---- Tenders ------------------------------------------------------------------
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
    amount REAL NOT NULL DEFAULT 0,
    tendered_amount REAL,
    change_amount REAL NOT NULL DEFAULT 0,
    card_ref TEXT,
    is_deleted INTEGER NOT NULL DEFAULT 0,
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now'))
);
CREATE INDEX IF NOT EXISTS ix_pos_tenders_session
    ON pos_sale_tenders(company_id, session_id) WHERE is_deleted = 0;
CREATE INDEX IF NOT EXISTS ix_pos_tenders_doc
    ON pos_sale_tenders(company_id, doc_id, doc_kind) WHERE is_deleted = 0;

-- ---- Held (parked) bills --------------------------------------------------------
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
    bill_discount REAL NOT NULL DEFAULT 0,
    notes TEXT,
    status TEXT NOT NULL DEFAULT 'Held'
        CHECK (status IN ('Held','Recalled','Cancelled')),
    is_deleted INTEGER NOT NULL DEFAULT 0,
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    updated_by TEXT,
    updated_at TEXT
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_pos_held_company_no
    ON pos_held_bills(company_id, held_no) WHERE is_deleted = 0;
CREATE INDEX IF NOT EXISTS ix_pos_held_company_status
    ON pos_held_bills(company_id, status) WHERE is_deleted = 0;

CREATE TABLE IF NOT EXISTS pos_held_bill_lines (
    id TEXT PRIMARY KEY,
    held_id TEXT NOT NULL REFERENCES pos_held_bills(id),
    line_no INTEGER NOT NULL,
    item_id INTEGER,
    item_code TEXT,
    description TEXT NOT NULL DEFAULT '',
    unit TEXT,
    qty REAL NOT NULL DEFAULT 0,
    unit_price REAL NOT NULL DEFAULT 0,
    discount_pct REAL NOT NULL DEFAULT 0,
    tax_rate REAL NOT NULL DEFAULT 0,
    warehouse_id INTEGER
);
CREATE INDEX IF NOT EXISTS ix_pos_held_lines_held
    ON pos_held_bill_lines(held_id, line_no);

-- ---- Settings -------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS pos_settings (
    company_id TEXT PRIMARY KEY,
    allow_sessionless INTEGER NOT NULL DEFAULT 0,
    default_terminal_code TEXT,
    default_warehouse_id INTEGER,
    updated_by TEXT,
    updated_at TEXT
);

-- ---- Document -> session link -----------------------------------------------------
ALTER TABLE sales_documents ADD COLUMN pos_session_id TEXT;
CREATE INDEX IF NOT EXISTS ix_sales_documents_pos_session
    ON sales_documents(company_id, pos_session_id) WHERE is_deleted = 0;

-- ---- Permissions (Build POS 066; PermCat.Pos additions) ---------------------------
-- POS.SESSION.OPEN / CLOSE / REOPEN, POS.INVOICE.REFUND, POS.PRICE.OVERRIDE
-- and POS.DISCOUNT.MANAGE already exist (004). New here: the discount
-- OVERRIDE (applying a discount at the till -- sensitive), holding /
-- recalling bills, and the session-less bypass (sensitive: selling
-- outside a session is an audited exception, never an accident).
INSERT OR IGNORE INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('POS.DISCOUNT.OVERRIDE','POS Discount - Override','POS','DISCOUNT','OVERRIDE','POS Discount - Override','POS Discount - Override','Apply line or bill discounts at the till (Build POS 066)',383,1);
UPDATE permissions SET group_code='POS',feature_code='DISCOUNT',operation_code='OVERRIDE',name_ar='POS Discount - Override',name_en='POS Discount - Override',display_order=383,is_sensitive=1 WHERE permission_code='POS.DISCOUNT.OVERRIDE';
INSERT OR IGNORE INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('POS.HOLD.MANAGE','POS Hold - Manage','POS','HOLD','MANAGE','POS Hold - Manage','POS Hold - Manage','Park (hold) and recall POS bills (Build POS 066)',384,0);
UPDATE permissions SET group_code='POS',feature_code='HOLD',operation_code='MANAGE',name_ar='POS Hold - Manage',name_en='POS Hold - Manage',display_order=384,is_sensitive=0 WHERE permission_code='POS.HOLD.MANAGE';
INSERT OR IGNORE INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('POS.SESSION.BYPASS','POS Session - Bypass','POS','SESSION','BYPASS','POS Session - Bypass','POS Session - Bypass','Sell without an open session when the company enables session-less mode (Build POS 066)',385,1);
UPDATE permissions SET group_code='POS',feature_code='SESSION',operation_code='BYPASS',name_ar='POS Session - Bypass',name_en='POS Session - Bypass',display_order=385,is_sensitive=1 WHERE permission_code='POS.SESSION.BYPASS';

INSERT OR IGNORE INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code = 'ROLE_ADMINISTRATOR' AND r.is_active = 1 AND p.is_active = 1 AND p.permission_code IN ('POS.DISCOUNT.OVERRIDE','POS.HOLD.MANAGE','POS.SESSION.BYPASS');
INSERT OR IGNORE INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code = 'ROLE_USER' AND r.is_active = 1 AND p.is_active = 1 AND p.permission_code IN ('POS.HOLD.MANAGE');
-- @shoutech-migration 067_company_tax_foundation.sql 08E14163A6FC9A5E61A3DA88CAD3D5C05E3CBBF11DBD674C2D6EB0459022F6AF 269B45513FEB073B2AFF58AFABAF736F34AE24E20311249B7A730AF46E7F3E6D 269B45513FEB073B2AFF58AFABAF736F34AE24E20311249B7A730AF46E7F3E6D 269B45513FEB073B2AFF58AFABAF736F34AE24E20311249B7A730AF46E7F3E6D
-- 067 - Company-scoped, opt-in tax foundation (SQLite).
-- No country rates are seeded: a company must explicitly enable taxation
-- and approved, effective-dated rules must be configured before calculation.

CREATE TABLE IF NOT EXISTS company_tax_settings (
    company_code TEXT PRIMARY KEY REFERENCES companies(company_code),
    country_code TEXT NOT NULL,
    tax_enabled INTEGER NOT NULL DEFAULT 0 CHECK (tax_enabled IN (0, 1)),
    tax_scheme TEXT NOT NULL DEFAULT '',
    registration_number TEXT NOT NULL DEFAULT '',
    effective_from TEXT,
    updated_by TEXT,
    updated_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP
);

CREATE TABLE IF NOT EXISTS company_tax_rules (
    tax_rule_id INTEGER PRIMARY KEY AUTOINCREMENT,
    company_code TEXT NOT NULL REFERENCES companies(company_code),
    country_code TEXT NOT NULL,
    tax_code TEXT NOT NULL,
    tax_name TEXT NOT NULL,
    tax_type TEXT NOT NULL,
    tax_treatment TEXT NOT NULL DEFAULT 'Standard',
    rate NUMERIC NOT NULL CHECK (rate >= 0),
    calculation_mode TEXT NOT NULL DEFAULT 'Exclusive'
        CHECK (calculation_mode IN ('Exclusive', 'Inclusive')),
    is_compound INTEGER NOT NULL DEFAULT 0 CHECK (is_compound IN (0, 1)),
    is_recoverable INTEGER NOT NULL DEFAULT 1 CHECK (is_recoverable IN (0, 1)),
    output_account_code TEXT,
    input_account_code TEXT,
    effective_from TEXT NOT NULL,
    effective_to TEXT,
    is_default INTEGER NOT NULL DEFAULT 0 CHECK (is_default IN (0, 1)),
    is_active INTEGER NOT NULL DEFAULT 1 CHECK (is_active IN (0, 1)),
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    UNIQUE (company_code, tax_code, effective_from)
);

CREATE INDEX IF NOT EXISTS ix_company_tax_rules_effective
    ON company_tax_rules(company_code, country_code, is_active, effective_from, effective_to);
CREATE INDEX IF NOT EXISTS ix_company_tax_rules_default
    ON company_tax_rules(company_code, is_default, is_active);
-- @shoutech-migration 068_invoice_line_tax_code.sql 567E3BF86A0DFB56A5458AC59DABB0DA40021079456BF7CF008CBF1D6A73E55C 9B4AD5B67B1ED73BD641CCBE87AA6B1B410FAB06966D9940BFF2659C6D898878 9B4AD5B67B1ED73BD641CCBE87AA6B1B410FAB06966D9940BFF2659C6D898878 9B4AD5B67B1ED73BD641CCBE87AA6B1B410FAB06966D9940BFF2659C6D898878
-- 068 - Persist the selected tax code on each commercial document line.
ALTER TABLE sales_document_lines ADD COLUMN tax_code TEXT NOT NULL DEFAULT '';
ALTER TABLE purchase_document_lines ADD COLUMN tax_code TEXT NOT NULL DEFAULT '';
CREATE INDEX IF NOT EXISTS ix_sales_document_lines_tax_code ON sales_document_lines(tax_code);
CREATE INDEX IF NOT EXISTS ix_purchase_document_lines_tax_code ON purchase_document_lines(tax_code);
-- @shoutech-migration 069_tax_transaction_register.sql C94CCA3C595FD896656EF0657085D0B6D6C1C2850F7B6AAC1E5CC6C62256B976 F535F06DA46D2043B575567B507885E4C8AD1238A04D9F95DA3C4F861F34ADEE F535F06DA46D2043B575567B507885E4C8AD1238A04D9F95DA3C4F861F34ADEE F535F06DA46D2043B575567B507885E4C8AD1238A04D9F95DA3C4F861F34ADEE
-- 069 - Immutable tax transaction register for posted commercial documents.
CREATE TABLE IF NOT EXISTS tax_transactions (
    tax_transaction_id INTEGER PRIMARY KEY AUTOINCREMENT,
    company_code TEXT NOT NULL,
    country_code TEXT NOT NULL,
    source_doc_kind TEXT NOT NULL,
    source_doc_id INTEGER NOT NULL,
    source_doc_no TEXT NOT NULL,
    line_no INTEGER NOT NULL,
    tax_code TEXT NOT NULL,
    tax_type TEXT NOT NULL,
    tax_treatment TEXT NOT NULL,
    tax_rate NUMERIC NOT NULL,
    taxable_amount NUMERIC NOT NULL,
    tax_amount NUMERIC NOT NULL,
    is_recoverable INTEGER NOT NULL CHECK (is_recoverable IN (0, 1)),
    tax_direction TEXT NOT NULL CHECK (tax_direction IN ('OUTPUT', 'INPUT')),
    tax_account_code TEXT NOT NULL DEFAULT '',
    currency_code TEXT NOT NULL,
    exchange_rate NUMERIC NOT NULL,
    base_tax_amount NUMERIC NOT NULL,
    journal_doc_no TEXT NOT NULL DEFAULT '',
    posted_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    created_by TEXT NOT NULL DEFAULT '',
    UNIQUE (company_code, source_doc_kind, source_doc_id, line_no, tax_code)
);
CREATE INDEX IF NOT EXISTS ix_tax_transactions_period
    ON tax_transactions(company_code, country_code, posted_at, tax_direction, tax_code);
CREATE INDEX IF NOT EXISTS ix_tax_transactions_source
    ON tax_transactions(company_code, source_doc_kind, source_doc_id);
-- @shoutech-migration 070_tax_rule_provenance.sql D94F20460BCF184D6CDB564EEB720FE6FF782FF6AE1AABEFCCCDF2D06537DB8E 5322ED43D02718417402A9488BDD33FBFD26649DECB3D463379BB5BA955F8378 5322ED43D02718417402A9488BDD33FBFD26649DECB3D463379BB5BA955F8378 5322ED43D02718417402A9488BDD33FBFD26649DECB3D463379BB5BA955F8378
-- 070 - Tax pack provenance and review status (SQLite).
-- @if-column-missing company_tax_rules.source_url
ALTER TABLE company_tax_rules ADD COLUMN source_url TEXT NOT NULL DEFAULT '';
-- @if-column-missing company_tax_rules.source_reference
ALTER TABLE company_tax_rules ADD COLUMN source_reference TEXT NOT NULL DEFAULT '';
-- @if-column-missing company_tax_rules.verified_on
ALTER TABLE company_tax_rules ADD COLUMN verified_on TEXT;
-- @if-column-missing company_tax_rules.data_status
ALTER TABLE company_tax_rules ADD COLUMN data_status TEXT NOT NULL DEFAULT 'USER_CONFIGURED';

CREATE INDEX IF NOT EXISTS ix_company_tax_rules_status
    ON company_tax_rules(company_code, country_code, data_status, is_active);
-- @shoutech-migration 071_tax_permissions.sql 09B528AC41CFCE6291C92319D4FD18EE0A86A99DE90D7FB42ADF36F6262D190E C719B94388F4FEA92281658940D361644CA2558297C738F483CF7455F9334A9E C719B94388F4FEA92281658940D361644CA2558297C738F483CF7455F9334A9E C719B94388F4FEA92281658940D361644CA2558297C738F483CF7455F9334A9E
-- 071 - Tax configuration and reporting permissions.
INSERT OR IGNORE INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive)
VALUES ('ACC.TAX.VIEW','Tax Configuration - View','ACCOUNTING','TAX','VIEW','Tax configuration access','Tax Configuration - View','View the company tax jurisdiction, rates, and tax accounts.',351,0);
UPDATE permissions SET group_code='ACCOUNTING',feature_code='TAX',operation_code='VIEW',name_en='Tax Configuration - View',display_order=351,is_sensitive=0 WHERE permission_code='ACC.TAX.VIEW';

INSERT OR IGNORE INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive)
VALUES ('ACC.TAX.MANAGE','Tax Configuration - Manage','ACCOUNTING','TAX','MANAGE','Tax configuration management','Tax Configuration - Manage','Create and maintain effective-dated tax rules and account mappings.',352,1);
UPDATE permissions SET group_code='ACCOUNTING',feature_code='TAX',operation_code='MANAGE',name_en='Tax Configuration - Manage',display_order=352,is_sensitive=1 WHERE permission_code='ACC.TAX.MANAGE';

INSERT OR IGNORE INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive)
VALUES ('ACC.TAX.REPORT.VIEW','Tax Reports - View','ACCOUNTING','TAX','REPORT_VIEW','Tax report access','Tax Reports - View','View tax transaction registers and tax period summaries.',353,0);
UPDATE permissions SET group_code='ACCOUNTING',feature_code='TAX',operation_code='REPORT_VIEW',name_en='Tax Reports - View',display_order=353,is_sensitive=0 WHERE permission_code='ACC.TAX.REPORT.VIEW';

INSERT OR IGNORE INTO role_permissions(role_id,permission_id)
SELECT r.role_id,p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code='ROLE_ADMINISTRATOR' AND r.is_active=1 AND p.is_active=1
AND p.permission_code IN ('ACC.TAX.VIEW','ACC.TAX.MANAGE','ACC.TAX.REPORT.VIEW');
INSERT OR IGNORE INTO role_permissions(role_id,permission_id)
SELECT r.role_id,p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code='ROLE_USER' AND r.is_active=1 AND p.is_active=1
AND p.permission_code IN ('ACC.TAX.VIEW','ACC.TAX.REPORT.VIEW');
INSERT OR IGNORE INTO role_permissions(role_id,permission_id)
SELECT r.role_id,p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code='ROLE_VIEWER' AND r.is_active=1 AND p.is_active=1
AND p.permission_code IN ('ACC.TAX.VIEW','ACC.TAX.REPORT.VIEW');
-- @shoutech-migration 072_tax_document_date.sql F6E5933C93A909A1F1398B2F2D09325E98562222C65B0A9C98BD757DDD544CF8 E0B4B551AF6508003E1EC483C1F7CA861C4E2B4D1BDB6790F3C28DB25C01E990 E0B4B551AF6508003E1EC483C1F7CA861C4E2B4D1BDB6790F3C28DB25C01E990 E0B4B551AF6508003E1EC483C1F7CA861C4E2B4D1BDB6790F3C28DB25C01E990
-- 072 - Use the source document date for tax-period reporting.
-- @if-column-missing tax_transactions.document_date
ALTER TABLE tax_transactions ADD COLUMN document_date TEXT;
UPDATE tax_transactions
SET document_date = substr(posted_at, 1, 10)
WHERE document_date IS NULL OR document_date = '';
CREATE INDEX IF NOT EXISTS ix_tax_transactions_document_period
    ON tax_transactions(company_code, country_code, document_date, tax_direction, tax_code);
-- @shoutech-migration 073_tax_snapshot_immutability.sql 78D3D53AD34BBA156AABA55C899A6EB3852362068748BC3956698B79E046E9A1 D14D9CDD3EA9AAAA9612C843F50A3B1DE80A1074EB9DFA5E1715A2A43B5BA140 D14D9CDD3EA9AAAA9612C843F50A3B1DE80A1074EB9DFA5E1715A2A43B5BA140 D14D9CDD3EA9AAAA9612C843F50A3B1DE80A1074EB9DFA5E1715A2A43B5BA140
-- 073 - Enforce immutability of posted tax snapshots (SQLite).
CREATE TRIGGER IF NOT EXISTS trg_tax_transactions_no_update
BEFORE UPDATE ON tax_transactions
BEGIN
    SELECT RAISE(ABORT, 'Posted tax snapshots are immutable; create a reversal document.');
END;

CREATE TRIGGER IF NOT EXISTS trg_tax_transactions_no_delete
BEFORE DELETE ON tax_transactions
BEGIN
    SELECT RAISE(ABORT, 'Posted tax snapshots are immutable; create a reversal document.');
END;
-- @shoutech-migration 074_invoice_line_tax_calculation_mode.sql 29CF9ABD515398D969F94E75238D3E0A00800E901E4772A1E9C4EFC418095BAB D3D99694B1D26D9BC93BFC09E35B535FC44D0589D01D06DD653568FD3F5F896E D3D99694B1D26D9BC93BFC09E35B535FC44D0589D01D06DD653568FD3F5F896E D3D99694B1D26D9BC93BFC09E35B535FC44D0589D01D06DD653568FD3F5F896E
-- 074 - Persist per-line inclusive/exclusive tax calculation mode (SQLite).
-- @if-column-missing sales_document_lines.tax_calculation_mode
ALTER TABLE sales_document_lines
    ADD COLUMN tax_calculation_mode TEXT NOT NULL DEFAULT 'Exclusive'
    CHECK (tax_calculation_mode IN ('Exclusive', 'Inclusive'));
-- @if-column-missing purchase_document_lines.tax_calculation_mode
ALTER TABLE purchase_document_lines
    ADD COLUMN tax_calculation_mode TEXT NOT NULL DEFAULT 'Exclusive'
    CHECK (tax_calculation_mode IN ('Exclusive', 'Inclusive'));
-- @shoutech-migration 104_pos_remainder.sql 79261BB4B98E79D9872968D417ABEACEB68CC394FEFFCB1BC6BF1A3824903792 4A46A3D02DE67E404BD22FC841FE4F86442CC1E5EFEA0F49EBA1E6499C04723C 4A46A3D02DE67E404BD22FC841FE4F86442CC1E5EFEA0F49EBA1E6499C04723C 4A46A3D02DE67E404BD22FC841FE4F86442CC1E5EFEA0F49EBA1E6499C04723C
-- ============================================================================
-- 104 - POS remainder (SQLite) — sales cycle W9, owner spec §6 remainder
--
--   * pos_session_expenses: cash paid OUT of the drawer during an open
--     session (amount, reason, optional reference), recorded by a
--     POS.EXPENSE.MANAGE holder. Sessions post NO cash journal at
--     close today (066: CloseSessionAsync computes expected cash from
--     tenders and mirrors the legacy pos_cash_closings register), so a
--     paid-out follows that same reconciliation model — it is a
--     session record that SUBTRACTS from the expected cash in the Z
--     report and at close; no parallel GL posting is invented.
--   * pos_discount_limits: the NUMERIC cashier discount ceiling —
--     max discount % per USER (subject_key = username) or per ROLE
--     (subject_key = role_code). Resolution at the till: the USER row
--     wins, else the highest ROLE row among the cashier's roles, else
--     no numeric cap (the permission gate alone applies, as before).
--     Neither UsrPref (a per-machine UI preference file a cashier can
--     edit) nor the permissions catalog (boolean grants, no numeric
--     metadata) can own an enforced security limit, so the limits live
--     in this POS-owned table next to pos_settings (066).
--   * pos_discount_overrides: audit of a supervisor override — the
--     cashier, the approving supervisor (a POS.DISCOUNT.OVERRIDE
--     holder who authenticated at the till), the limit, the effective
--     and max-line discount %, and the discount amount, per document.
--     spr_price_overrides (099) does NOT fit: it is a per-line /
--     per-rule pricing-guard audit (SAL-7018/7019/7020) whose actor is
--     the poster and which has no approver distinct from the actor;
--     a POS discount override is a document-level, two-person event.
--   * sales_documents.exchange_ref: a POS exchange posts TWO existing
--     documents (an SRT return + a POS sale, each through the verified
--     InvRepo path in its own transaction); both carry the same
--     exchange_ref so the pair is one auditable flow.
--   * Permission POS.EXPENSE.MANAGE (sensitive; administrators by
--     default, grantable per user like the other POS rights).
--
-- Company is keyed by CODE (TEXT) — the party/POS world, like 066.
-- Idempotent: the checksum ledger skips a re-run; inside the file
-- every CREATE is IF NOT EXISTS, the ALTER is guarded by the migrator
-- directive, and permission seeds are INSERT OR IGNORE + UPDATE.
-- ============================================================================

-- ---- Session paid-outs -------------------------------------------------------
CREATE TABLE IF NOT EXISTS pos_session_expenses (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    session_id TEXT NOT NULL REFERENCES pos_sessions(id),
    expense_no TEXT NOT NULL,
    amount REAL NOT NULL DEFAULT 0,
    reason TEXT NOT NULL DEFAULT '',
    reference_no TEXT,
    is_deleted INTEGER NOT NULL DEFAULT 0,
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    updated_by TEXT,
    updated_at TEXT
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_pos_session_expenses_company_no
    ON pos_session_expenses(company_id, expense_no) WHERE is_deleted = 0;
CREATE INDEX IF NOT EXISTS ix_pos_session_expenses_session
    ON pos_session_expenses(company_id, session_id) WHERE is_deleted = 0;

-- ---- Numeric cashier discount limits ------------------------------------------
CREATE TABLE IF NOT EXISTS pos_discount_limits (
    company_id TEXT NOT NULL,
    subject_kind TEXT NOT NULL CHECK (subject_kind IN ('USER','ROLE')),
    subject_key TEXT NOT NULL,
    max_discount_pct REAL NOT NULL DEFAULT 0,
    updated_by TEXT,
    updated_at TEXT,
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
    limit_pct REAL NOT NULL DEFAULT 0,
    effective_pct REAL NOT NULL DEFAULT 0,
    max_line_pct REAL NOT NULL DEFAULT 0,
    discount_amount REAL NOT NULL DEFAULT 0,
    created_at TEXT NOT NULL DEFAULT (datetime('now'))
);
CREATE INDEX IF NOT EXISTS ix_pos_discount_overrides_doc
    ON pos_discount_overrides(company_id, doc_kind, doc_no);

-- ---- Exchange link ----------------------------------------------------------------
-- @if-column-missing sales_documents.exchange_ref
ALTER TABLE sales_documents ADD COLUMN exchange_ref TEXT;
CREATE INDEX IF NOT EXISTS ix_sales_documents_exchange_ref
    ON sales_documents(company_id, exchange_ref) WHERE is_deleted = 0;

-- ---- Permission: POS.EXPENSE.MANAGE -------------------------------------------------
INSERT OR IGNORE INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('POS.EXPENSE.MANAGE','POS Expense - Manage','POS','EXPENSE','MANAGE','مصروفات نقاط البيع - إدارة','POS Expense - Manage','Record cash paid out of the drawer during an open POS session (sales cycle W9, migration 104)',401,1);
UPDATE permissions SET group_code='POS',feature_code='EXPENSE',operation_code='MANAGE',name_ar='مصروفات نقاط البيع - إدارة',name_en='POS Expense - Manage',display_order=401,is_sensitive=1 WHERE permission_code='POS.EXPENSE.MANAGE';

INSERT OR IGNORE INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code = 'ROLE_ADMINISTRATOR' AND r.is_active = 1 AND p.is_active = 1 AND p.permission_code IN ('POS.EXPENSE.MANAGE');
-- @shoutech-migration 114_withholding_tax.sql C4C420ACF0E7786D92A1FD8D82F9C90541AA04B46D4D851D7C671D1D0B1A90C4 F7E6E2C35DB17D38006CDE2E52CE83DFAA8C2EEE7B3F72884DF8AFA88A5771C2 F7E6E2C35DB17D38006CDE2E52CE83DFAA8C2EEE7B3F72884DF8AFA88A5771C2 F7E6E2C35DB17D38006CDE2E52CE83DFAA8C2EEE7B3F72884DF8AFA88A5771C2
-- 114 - Withholding tax / TDS (SQLite, W1). Withholding is a first-class
-- class of the EXISTING tax engine (migrations 067-091): a company tax
-- rule may be marked as a withholding rule, carrying its own rate, the
-- withholding PAYABLE (liability) control account it credits, and an
-- optional threshold. No country rates are seeded: every value is
-- configured per company / jurisdiction, exactly like the VAT rules.
-- PostgreSQL counterpart: postgresql/114_withholding_tax.sql.
--
-- Model (ERPNext invoice-time TDS): when a posted supplier invoice
-- carries a withholding rule, the invoice posts AP control 2201 GROSS,
-- then a deduction leg debits 2201 and credits the withholding payable
-- account, so the supplier's party-ledger balance and the document's
-- allocatable open amount are NET (gross - withheld). The withheld
-- amount is registered in tax_transactions with tax_type 'WITHHOLDING'
-- (direction INPUT, line_no 0) so the tax register is the single source
-- for withholding reporting / certificates.
--
-- Withholding base: the invoice base EXCLUDING VAT (document total
-- minus its tax amount on the manual path; the lines subtotal on the
-- chain path) - withholding is charged on the consideration for the
-- supply, never on the VAT the supplier collects for the authority.
-- Threshold modes: 'PerDocument' (the base of this one invoice must
-- reach the threshold) or 'Cumulative' (the supplier's calendar-year
-- withholding bases including this invoice must cross the threshold;
-- withholding then applies only to the excess over the threshold).

-- Withholding class on the existing tax-code model.
-- @if-column-missing company_tax_rules.is_withholding
ALTER TABLE company_tax_rules ADD COLUMN is_withholding INTEGER NOT NULL DEFAULT 0 CHECK (is_withholding IN (0, 1));
-- @if-column-missing company_tax_rules.withholding_account_code
ALTER TABLE company_tax_rules ADD COLUMN withholding_account_code TEXT;
-- @if-column-missing company_tax_rules.withholding_threshold_amount
ALTER TABLE company_tax_rules ADD COLUMN withholding_threshold_amount NUMERIC;
-- @if-column-missing company_tax_rules.withholding_threshold_mode
ALTER TABLE company_tax_rules ADD COLUMN withholding_threshold_mode TEXT NOT NULL DEFAULT 'PerDocument';

CREATE INDEX IF NOT EXISTS ix_company_tax_rules_withholding
    ON company_tax_rules(company_code, is_withholding, is_active);

-- Supplier-level default withholding code (party model default; the
-- invoice-level selection on purchase_documents wins over it, and the
-- company's default withholding rule is the final fallback).
-- @if-column-missing parties.withholding_tax_code
ALTER TABLE parties ADD COLUMN withholding_tax_code TEXT;

-- Persisted withholding outcome on the supplier invoice header: the
-- code/rate/base/amount/account actually applied at posting (0 amount
-- with a code set = evaluated, below threshold). payment allocation
-- settles grand_total - withholding_amount - paid_amount.
-- @if-column-missing purchase_documents.withholding_tax_code
ALTER TABLE purchase_documents ADD COLUMN withholding_tax_code TEXT;
-- @if-column-missing purchase_documents.withholding_rate
ALTER TABLE purchase_documents ADD COLUMN withholding_rate NUMERIC NOT NULL DEFAULT 0;
-- @if-column-missing purchase_documents.withholding_base
ALTER TABLE purchase_documents ADD COLUMN withholding_base NUMERIC NOT NULL DEFAULT 0;
-- @if-column-missing purchase_documents.withholding_amount
ALTER TABLE purchase_documents ADD COLUMN withholding_amount NUMERIC NOT NULL DEFAULT 0;
-- @if-column-missing purchase_documents.withholding_account_code
ALTER TABLE purchase_documents ADD COLUMN withholding_account_code TEXT;

CREATE INDEX IF NOT EXISTS ix_purchase_documents_withholding
    ON purchase_documents(company_id, party_id, doc_date) WHERE withholding_amount > 0;
CREATE INDEX IF NOT EXISTS ix_tax_transactions_withholding
    ON tax_transactions(company_code, tax_type, document_date, source_doc_id);

-- Withholding Tax Payable account (2215), the DEFAULT liability account
-- a withholding rule may point at (the rule's configured account is
-- authoritative; 2215 exists so the mechanism functions out of the box
-- and the payable is separately reportable). Seeded into every existing
-- company that carries AP control (2201), under 2201's parent in the
-- 22xx current-liability block (2201 AP, 2203 GRNI, 2205 Output VAT,
-- 2211 Payroll Taxes; 2215 is free in every template). New companies
-- receive it from the COA templates (cod/app/src/Resources/COA/*.shc).
INSERT INTO chart_of_accounts
    (account_id, company_id, account_code, account_name, name_ar, account_type,
     parent_account_id, is_postable, is_active, is_deleted)
SELECT lower(hex(randomblob(4))) || '-' || lower(hex(randomblob(2))) || '-4' ||
       substr(lower(hex(randomblob(2))), 2) || '-a' ||
       substr(lower(hex(randomblob(2))), 2) || '-' || lower(hex(randomblob(6))),
       c.company_id,
       '2215',
       'Withholding Tax Payable',
       'Withholding Tax Payable',
       'LIABILITY',
       (SELECT p.parent_account_id FROM chart_of_accounts p
         WHERE p.company_id = c.company_id AND p.account_code = '2201'),
       1, 1, 0
FROM companies c
WHERE EXISTS (SELECT 1 FROM chart_of_accounts a
              WHERE a.company_id = c.company_id AND a.account_code = '2201')
  AND NOT EXISTS (SELECT 1 FROM chart_of_accounts a
                  WHERE a.company_id = c.company_id AND a.account_code = '2215');
-- @shoutech-migration 119_pos_terminal_definition.sql 08EBD8857F49CFFD23B84B408C4A81959796292955EC2198765208A1CF8C00AE EEB6CBDF6F822B73CFDB1D0C1C17A198F6EDBBBCB26B4490E4F07E1C1F59128E EEB6CBDF6F822B73CFDB1D0C1C17A198F6EDBBBCB26B4490E4F07E1C1F59128E EEB6CBDF6F822B73CFDB1D0C1C17A198F6EDBBBCB26B4490E4F07E1C1F59128E
-- 119 - POS terminal definition completion (POS family P1,
-- owner workstream 2026-11-24 15:31). pos_terminals (036)
-- carried only code, names, warehouse and the cash account.
-- A real terminal definition (Al-Ameen / Phenix / ERPNext POS
-- profile pattern) also binds the card/bank account, the cash
-- drawer, the receipt printer, the walk-in default customer,
-- the price level the till sells from, and the users permitted
-- to open sessions on the terminal.

-- @if-column-missing pos_terminals.bank_account_code
ALTER TABLE pos_terminals ADD COLUMN bank_account_code TEXT;
-- @if-column-missing pos_terminals.drawer_name
ALTER TABLE pos_terminals ADD COLUMN drawer_name TEXT;
-- @if-column-missing pos_terminals.printer_name
ALTER TABLE pos_terminals ADD COLUMN printer_name TEXT;
-- @if-column-missing pos_terminals.default_customer_code
ALTER TABLE pos_terminals ADD COLUMN default_customer_code TEXT;
-- @if-column-missing pos_terminals.price_level
ALTER TABLE pos_terminals ADD COLUMN price_level TEXT;
-- @if-column-missing pos_terminals.permitted_users
ALTER TABLE pos_terminals ADD COLUMN permitted_users TEXT;
-- @shoutech-migration 124_pos_terminal_p4.sql 3B0F69EB225C8890812A86F34795860CC64898B293F24B343BBE8588A045FE1D 0349F4BC7BD3AFDB3030271587BF398D229E6427EBCF9AC71AE89BA411D9CA88 0349F4BC7BD3AFDB3030271587BF398D229E6427EBCF9AC71AE89BA411D9CA88 0349F4BC7BD3AFDB3030271587BF398D229E6427EBCF9AC71AE89BA411D9CA88
-- 124 - POS terminal definition P4 (docs/POS_FAMILY.md P4): the
-- Phenix-verified bindings ShouTech lacked - the document kinds the
-- point issues, a SEPARATE cashbox-closing account, per-point
-- currency, customer-group scoping, and per-point print designs
-- (names of doc_designs rows, migration 116). Plus the closing
-- account recorded on each day-close register row.

-- @if-column-missing pos_terminals.sales_doc_kind
ALTER TABLE pos_terminals ADD COLUMN sales_doc_kind TEXT;
-- @if-column-missing pos_terminals.closing_account_code
ALTER TABLE pos_terminals ADD COLUMN closing_account_code TEXT;
-- @if-column-missing pos_terminals.currency_code
ALTER TABLE pos_terminals ADD COLUMN currency_code TEXT;
-- @if-column-missing pos_terminals.customer_group_code
ALTER TABLE pos_terminals ADD COLUMN customer_group_code TEXT;
-- @if-column-missing pos_terminals.sale_design_name
ALTER TABLE pos_terminals ADD COLUMN sale_design_name TEXT;
-- @if-column-missing pos_terminals.return_design_name
ALTER TABLE pos_terminals ADD COLUMN return_design_name TEXT;
-- @if-column-missing pos_terminals.gift_design_name
ALTER TABLE pos_terminals ADD COLUMN gift_design_name TEXT;
-- @if-column-missing pos_cash_closings.closing_account_code
ALTER TABLE pos_cash_closings ADD COLUMN closing_account_code TEXT;
-- @shoutech-migration 134_multi_tax_programs.sql 3DE06DB3CB3D5B8B0425D49F1A69F33E40522B98329E5A928104D6F96E05D13A F79707C8B4BA3304CB6A61D7753CF9384CE82763B30BD08C3993749248B6141E F79707C8B4BA3304CB6A61D7753CF9384CE82763B30BD08C3993749248B6141E F79707C8B4BA3304CB6A61D7753CF9384CE82763B30BD08C3993749248B6141E
-- 134 - Multi tax programs (SQLite).
-- A tax program is a named regime (VAT, withholding, excise, other) grouping
-- tax codes with its own basis, compounding order and accounts. Existing
-- single-regime data migrates losslessly: every company's current rules join
-- a DEFAULT program; withholding rules join a WHT program.

CREATE TABLE IF NOT EXISTS tax_programs (
    tax_program_id INTEGER PRIMARY KEY AUTOINCREMENT,
    company_code TEXT NOT NULL REFERENCES companies(company_code),
    program_code TEXT NOT NULL,
    program_name TEXT NOT NULL,
    program_kind TEXT NOT NULL DEFAULT 'VAT'
        CHECK (program_kind IN ('VAT', 'SALES', 'WITHHOLDING', 'EXCISE', 'OTHER')),
    calculation_basis TEXT NOT NULL DEFAULT 'Exclusive'
        CHECK (calculation_basis IN ('Exclusive', 'Inclusive')),
    compounding_order INTEGER NOT NULL DEFAULT 0,
    liability_account_code TEXT,
    recoverable_account_code TEXT,
    effective_from TEXT NOT NULL DEFAULT '2000-01-01',
    is_default INTEGER NOT NULL DEFAULT 0 CHECK (is_default IN (0, 1)),
    is_active INTEGER NOT NULL DEFAULT 1 CHECK (is_active IN (0, 1)),
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    updated_by TEXT,
    updated_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    UNIQUE (company_code, program_code)
);

CREATE INDEX IF NOT EXISTS ix_tax_programs_company
    ON tax_programs(company_code, is_active, compounding_order);

-- @if-column-missing company_tax_rules.program_code
ALTER TABLE company_tax_rules ADD COLUMN program_code TEXT NOT NULL DEFAULT 'DEFAULT';

CREATE INDEX IF NOT EXISTS ix_company_tax_rules_program
    ON company_tax_rules(company_code, program_code, is_active);

-- @if-column-missing tax_transactions.program_code
ALTER TABLE tax_transactions ADD COLUMN program_code TEXT NOT NULL DEFAULT 'DEFAULT';

CREATE INDEX IF NOT EXISTS ix_tax_transactions_program
    ON tax_transactions(company_code, program_code, document_date, tax_direction);

INSERT OR IGNORE INTO tax_programs
    (company_code, program_code, program_name, program_kind, calculation_basis,
     compounding_order, liability_account_code, recoverable_account_code,
     effective_from, is_default, is_active, created_by)
SELECT company_code, 'DEFAULT',
       CASE WHEN COALESCE(tax_scheme, '') = '' THEN 'Default tax program' ELSE tax_scheme END,
       'VAT', 'Exclusive', 0, NULL, NULL,
       COALESCE(effective_from, '2000-01-01'), 1, 1, 'migration-134'
FROM company_tax_settings;

INSERT OR IGNORE INTO tax_programs
    (company_code, program_code, program_name, program_kind, calculation_basis,
     compounding_order, liability_account_code, recoverable_account_code,
     effective_from, is_default, is_active, created_by)
SELECT DISTINCT company_code, 'WHT', 'Withholding tax', 'WITHHOLDING', 'Exclusive',
       90, NULL, NULL, '2000-01-01', 0, 1, 'migration-134'
FROM company_tax_rules
WHERE COALESCE(is_withholding, 0) = 1;

UPDATE company_tax_rules
SET program_code = 'WHT'
WHERE COALESCE(is_withholding, 0) = 1;

UPDATE tax_transactions
SET program_code = COALESCE((
    SELECT r.program_code
    FROM company_tax_rules r
    WHERE r.company_code = tax_transactions.company_code
      AND r.tax_code = tax_transactions.tax_code
    ORDER BY r.effective_from DESC
    LIMIT 1), 'DEFAULT');
-- @shoutech-migration 135_invoice_tax_program.sql 57342606AE3055B0523AE558E6D18CF0CEFC525161331D137102AA21E81B7793 4624B148C7A3163472DD5F2A582A3BAB5E70DF28C012766A9A14C0676C35D376 4624B148C7A3163472DD5F2A582A3BAB5E70DF28C012766A9A14C0676C35D376 4624B148C7A3163472DD5F2A582A3BAB5E70DF28C012766A9A14C0676C35D376
-- 135 - Invoice tax-system selection (SQLite).
-- Tax programs carry their country (Jordan, KSA, ...); documents persist
-- the tax system chosen at the invoice tax field.

-- @if-column-missing tax_programs.country_code
ALTER TABLE tax_programs ADD COLUMN country_code TEXT NOT NULL DEFAULT '';

UPDATE tax_programs
SET country_code = COALESCE((
    SELECT s.country_code FROM company_tax_settings s
    WHERE s.company_code = tax_programs.company_code LIMIT 1), '')
WHERE country_code = '';

-- @if-column-missing sales_documents.tax_program_code
ALTER TABLE sales_documents ADD COLUMN tax_program_code TEXT NOT NULL DEFAULT '';

-- @if-column-missing purchase_documents.tax_program_code
ALTER TABLE purchase_documents ADD COLUMN tax_program_code TEXT NOT NULL DEFAULT '';

UPDATE sales_documents
SET tax_program_code = COALESCE((
    SELECT r.program_code FROM company_tax_rules r
    WHERE r.tax_code = sales_documents.tax_code
    ORDER BY r.effective_from DESC LIMIT 1), 'DEFAULT')
WHERE COALESCE(tax_code, '') <> '';

UPDATE purchase_documents
SET tax_program_code = COALESCE((
    SELECT r.program_code FROM company_tax_rules r
    WHERE r.tax_code = purchase_documents.tax_code
    ORDER BY r.effective_from DESC LIMIT 1), 'DEFAULT')
WHERE COALESCE(tax_code, '') <> '';
-- @shoutech-migration 136_pos_optwin_behaviours.sql ED27BDB2DEB59262D8B001EB5277763A15E73A88F5847D1F4E93853BD636E502 06CD79E2FBE3B6FCBB235160784D65929AA90C63122B28573FA0607F5FB685D2 06CD79E2FBE3B6FCBB235160784D65929AA90C63122B28573FA0607F5FB685D2 06CD79E2FBE3B6FCBB235160784D65929AA90C63122B28573FA0607F5FB685D2
-- 136 - OptWin L4 POS behaviours + L5 loyalty + L7 payment-method tenders (SQLite).
-- pos_settings gains the governed POS behaviours; pos_sale_tenders gains
-- the Points tender type plus payment-method / GL / commission / points
-- snapshots; payment_methods gains commission_cap + shortcut and the
-- CREDIT on-account method; loyalty_entries gains POS document linkage
-- with idempotency per source document + entry kind.

ALTER TABLE pos_settings ADD COLUMN held_bills_limit INTEGER NOT NULL DEFAULT 3 CHECK (held_bills_limit >= 0 AND held_bills_limit <= 1000);
ALTER TABLE pos_settings ADD COLUMN returns_window_days INTEGER NOT NULL DEFAULT 0 CHECK (returns_window_days >= 0 AND returns_window_days <= 3650);
ALTER TABLE pos_settings ADD COLUMN auto_print_receipt INTEGER NOT NULL DEFAULT 1;
ALTER TABLE pos_settings ADD COLUMN receipt_width_mm INTEGER NOT NULL DEFAULT 80 CHECK (receipt_width_mm >= 40 AND receipt_width_mm <= 120);
ALTER TABLE pos_settings ADD COLUMN receipt_margin_right_mm INTEGER NOT NULL DEFAULT 5 CHECK (receipt_margin_right_mm >= 0);
ALTER TABLE pos_settings ADD COLUMN receipt_margin_left_mm INTEGER NOT NULL DEFAULT 5 CHECK (receipt_margin_left_mm >= 0);
ALTER TABLE pos_settings ADD COLUMN receipt_margin_top_mm INTEGER NOT NULL DEFAULT 0 CHECK (receipt_margin_top_mm >= 0);
ALTER TABLE pos_settings ADD COLUMN receipt_header_text TEXT;
ALTER TABLE pos_settings ADD COLUMN receipt_footer_text TEXT;
ALTER TABLE pos_settings ADD COLUMN loyalty_enabled INTEGER NOT NULL DEFAULT 0;
ALTER TABLE pos_settings ADD COLUMN loyalty_earn_pct REAL NOT NULL DEFAULT 0 CHECK (loyalty_earn_pct >= 0 AND loyalty_earn_pct <= 100);
ALTER TABLE pos_settings ADD COLUMN loyalty_redeem_pct REAL NOT NULL DEFAULT 0 CHECK (loyalty_redeem_pct >= 0 AND loyalty_redeem_pct <= 100);
ALTER TABLE pos_settings ADD COLUMN loyalty_min_points REAL NOT NULL DEFAULT 0 CHECK (loyalty_min_points >= 0);

CREATE TABLE pos_sale_tenders_new (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    session_id TEXT REFERENCES pos_sessions(id),
    doc_id INTEGER NOT NULL,
    doc_no TEXT NOT NULL DEFAULT '',
    doc_kind TEXT NOT NULL DEFAULT 'POS'
        CHECK (doc_kind IN ('POS','SRT')),
    tender_type TEXT NOT NULL
        CHECK (tender_type IN ('Cash','Card','OnAccount','Points')),
    amount REAL NOT NULL DEFAULT 0,
    tendered_amount REAL,
    change_amount REAL NOT NULL DEFAULT 0,
    card_ref TEXT,
    payment_method_code TEXT,
    gl_account_code TEXT,
    commission_amount REAL NOT NULL DEFAULT 0,
    points_amount REAL NOT NULL DEFAULT 0,
    is_deleted INTEGER NOT NULL DEFAULT 0,
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now'))
);
INSERT INTO pos_sale_tenders_new
    (id, company_id, session_id, doc_id, doc_no, doc_kind, tender_type,
     amount, tendered_amount, change_amount, card_ref, is_deleted, created_by, created_at)
SELECT id, company_id, session_id, doc_id, doc_no, doc_kind, tender_type,
       amount, tendered_amount, change_amount, card_ref, is_deleted, created_by, created_at
FROM pos_sale_tenders;
DROP TABLE pos_sale_tenders;
ALTER TABLE pos_sale_tenders_new RENAME TO pos_sale_tenders;
CREATE INDEX IF NOT EXISTS ix_pos_tenders_session
    ON pos_sale_tenders(company_id, session_id) WHERE is_deleted = 0;
CREATE INDEX IF NOT EXISTS ix_pos_tenders_doc
    ON pos_sale_tenders(company_id, doc_id, doc_kind) WHERE is_deleted = 0;
CREATE INDEX IF NOT EXISTS ix_pos_tenders_method
    ON pos_sale_tenders(company_id, payment_method_code) WHERE is_deleted = 0;

ALTER TABLE payment_methods ADD COLUMN commission_cap REAL NOT NULL DEFAULT 0 CHECK (commission_cap >= 0);
ALTER TABLE payment_methods ADD COLUMN shortcut TEXT;
INSERT OR IGNORE INTO payment_methods
    (id, company_id, code, name_en, name_ar, kind, gl_account_code, is_pos_enabled, pos_sort_order, shortcut, created_by)
VALUES ('seed-pm-credit', '', 'CREDIT', 'On account', NULL, 'Other', '1201', 1, 8, 'F8', 'seed');
UPDATE payment_methods SET shortcut = 'F6' WHERE company_id = '' AND code = 'CASH' AND (shortcut IS NULL OR shortcut = '');
UPDATE payment_methods SET shortcut = 'F7' WHERE company_id = '' AND code = 'VISA' AND (shortcut IS NULL OR shortcut = '');
UPDATE payment_methods SET shortcut = 'Ctrl+8' WHERE company_id = '' AND code = 'MC' AND (shortcut IS NULL OR shortcut = '');
UPDATE payment_methods SET shortcut = 'Ctrl+9' WHERE company_id = '' AND code = 'MADA' AND (shortcut IS NULL OR shortcut = '');
UPDATE payment_methods SET shortcut = 'Ctrl+0' WHERE company_id = '' AND code = 'AMEX' AND (shortcut IS NULL OR shortcut = '');

ALTER TABLE loyalty_entries ADD COLUMN entry_kind TEXT NOT NULL DEFAULT 'Manual';
ALTER TABLE loyalty_entries ADD COLUMN source_doc_id INTEGER;
ALTER TABLE loyalty_entries ADD COLUMN source_doc_kind TEXT;
CREATE UNIQUE INDEX IF NOT EXISTS ux_loyalty_entries_pos_source
    ON loyalty_entries(company_id, account_id, source_doc_kind, source_doc_id, entry_kind)
    WHERE source_doc_id IS NOT NULL AND entry_kind IN ('PosEarn','PosRedeem','PosEarnReversal','PosRedeemRestore');
CREATE INDEX IF NOT EXISTS ix_loyalty_entries_source_doc
    ON loyalty_entries(company_id, source_doc_id);
-- @shoutech-migration 137_pos_terminal_tasks.sql 60239A556ACD94ED72EC1663253DF7C0D3CB5F7C4EE0C3FD65B39F8A91F46309 B06C775BE88966128437E8513021E70D42A589C5A0E0FCD62E261A78E733C4BC B06C775BE88966128437E8513021E70D42A589C5A0E0FCD62E261A78E733C4BC B06C775BE88966128437E8513021E70D42A589C5A0E0FCD62E261A78E733C4BC
-- 137 - OptWin L6 POS task rail + touch fields per terminal (SQLite).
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
    is_visible INTEGER NOT NULL DEFAULT 1,
    is_deleted INTEGER NOT NULL DEFAULT 0,
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    updated_by TEXT,
    updated_at TEXT
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_pos_terminal_tasks_company_terminal_op
    ON pos_terminal_tasks(company_id, terminal_code, operation_key) WHERE is_deleted = 0;

CREATE TABLE IF NOT EXISTS pos_terminal_touch (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    terminal_code TEXT NOT NULL,
    product_button_width INTEGER NOT NULL DEFAULT 140 CHECK (product_button_width >= 60 AND product_button_width <= 400),
    product_button_height INTEGER NOT NULL DEFAULT 96 CHECK (product_button_height >= 40 AND product_button_height <= 300),
    show_product_images INTEGER NOT NULL DEFAULT 1,
    show_product_stock INTEGER NOT NULL DEFAULT 1,
    is_deleted INTEGER NOT NULL DEFAULT 0,
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    updated_by TEXT,
    updated_at TEXT
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_pos_terminal_touch_company_terminal
    ON pos_terminal_touch(company_id, terminal_code) WHERE is_deleted = 0;
-- @shoutech-migration 138_pos_cash_counts.sql D1422F7C6CB44C9353C9384A70A6BF83DE2D4FBADD40C087478248D80CF5C2C1 7F3120896ED99E13E88905B6EFA910504D6F9694A3FE1859A54129C090CF3060 7F3120896ED99E13E88905B6EFA910504D6F9694A3FE1859A54129C090CF3060 7F3120896ED99E13E88905B6EFA910504D6F9694A3FE1859A54129C090CF3060
-- 138 - POS X/Z denomination counts (SQLite).
-- A Z close by denomination count persists its count rows with the
-- session close; counted cash is the denomination total, never a
-- typed figure. X reports are non-closing snapshots and persist
-- nothing.

CREATE TABLE IF NOT EXISTS pos_session_denominations (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    session_id TEXT NOT NULL REFERENCES pos_sessions(id),
    denomination_value REAL NOT NULL CHECK (denomination_value > 0),
    quantity INTEGER NOT NULL DEFAULT 0 CHECK (quantity >= 0),
    amount REAL NOT NULL DEFAULT 0,
    is_deleted INTEGER NOT NULL DEFAULT 0,
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now'))
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_pos_session_denominations_value
    ON pos_session_denominations(company_id, session_id, denomination_value) WHERE is_deleted = 0;
CREATE INDEX IF NOT EXISTS ix_pos_session_denominations_session
    ON pos_session_denominations(company_id, session_id) WHERE is_deleted = 0;
-- @shoutech-migration 142_gulf_einvoicing.sql 4EB106FF1CF8CC33513BB978AC3A4CB1840ACF2F90BC6E6830B660B26DEFF73A 3FA4C034F60B4E7D7E4FEA82A9B6989DEFA348DEDA7F6BF17D2E74FA12DA1338 3FA4C034F60B4E7D7E4FEA82A9B6989DEFA348DEDA7F6BF17D2E74FA12DA1338 3FA4C034F60B4E7D7E4FEA82A9B6989DEFA348DEDA7F6BF17D2E74FA12DA1338
-- 142 - Gulf e-invoicing (SQLite): per-company e-invoice configuration,
-- the Saudi invoice counter/hash chain, and one stored record per
-- generated/submitted e-invoice with its authority response. Secrets
-- (certificates, CSIDs, keys) are never stored here; cert_ref only names
-- the secure-store entry the runtime resolves.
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
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    updated_by TEXT NOT NULL DEFAULT '',
    updated_at TEXT NOT NULL DEFAULT (datetime('now'))
);

CREATE TABLE IF NOT EXISTS einvoice_chain (
    company_id TEXT NOT NULL PRIMARY KEY,
    last_icv INTEGER NOT NULL DEFAULT 0,
    last_hash TEXT NOT NULL DEFAULT '',
    updated_at TEXT NOT NULL DEFAULT (datetime('now'))
);

CREATE TABLE IF NOT EXISTS einvoice_submissions (
    submission_id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
    company_id TEXT NOT NULL,
    doc_kind TEXT NOT NULL DEFAULT 'SAL',
    doc_id INTEGER NOT NULL,
    doc_no TEXT NOT NULL DEFAULT '',
    country_code TEXT NOT NULL DEFAULT 'SA',
    environment TEXT NOT NULL DEFAULT 'sandbox',
    invoice_uuid TEXT NOT NULL DEFAULT '',
    invoice_hash TEXT NOT NULL DEFAULT '',
    icv INTEGER NOT NULL DEFAULT 0,
    qr_payload TEXT NOT NULL DEFAULT '',
    xml_text TEXT NOT NULL DEFAULT '',
    status TEXT NOT NULL DEFAULT 'generated'
        CHECK (status IN ('generated', 'validated', 'submitted', 'cleared', 'reported', 'rejected', 'failed')),
    http_status INTEGER,
    response_text TEXT NOT NULL DEFAULT '',
    error_code TEXT NOT NULL DEFAULT '',
    created_by TEXT NOT NULL DEFAULT '',
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    submitted_at TEXT
);
CREATE INDEX IF NOT EXISTS ix_einvoice_submissions_doc
    ON einvoice_submissions (company_id, doc_kind, doc_id, submission_id);
CREATE INDEX IF NOT EXISTS ix_einvoice_submissions_status
    ON einvoice_submissions (company_id, status);
-- @shoutech-migration 150_pos_drawer_paid_in.sql 18E73CCBF80076740E1B988D6C87FBE0B154AF51CCDE3624054FB22B86E1BD8A DF0452CA75EDB65A42DAF4C930872F3CB8C44E668770CC9B736ECF7AE10BBC26 DF0452CA75EDB65A42DAF4C930872F3CB8C44E668770CC9B736ECF7AE10BBC26 DF0452CA75EDB65A42DAF4C930872F3CB8C44E668770CC9B736ECF7AE10BBC26
-- 150 - POS drawer paid-ins (SQLite): pos_session_expenses gains
-- movement_kind. Existing rows are paid-outs (OUT, the default);
-- IN rows are cash paid into the drawer during an open session
-- (float top-up) and ADD to expected cash in X/Z and at close,
-- where OUT subtracts. Same reconciliation model as migration
-- 104: a session record, no parallel GL posting.
-- @if-column-missing pos_session_expenses.movement_kind
ALTER TABLE pos_session_expenses
    ADD COLUMN movement_kind TEXT NOT NULL DEFAULT 'OUT'
    CHECK (movement_kind IN ('IN', 'OUT'));
-- @shoutech-migration 155_pos_entry_password.sql 47C4784EAD87C9115AD706FA0C57B155209597AF11B97763EAC738FFA144AC68 7CC17B66DF250C3672E3ED82078464DCDC80D2CB392B6DF5D57C050F28C4D7B8 7CC17B66DF250C3672E3ED82078464DCDC80D2CB392B6DF5D57C050F28C4D7B8 7CC17B66DF250C3672E3ED82078464DCDC80D2CB392B6DF5D57C050F28C4D7B8
-- 155 - POS direct-entry password (SQLite): a defined terminal may
-- carry its own entry password, different from every permitted
-- user's application password. Only the PBKDF2 hash and salt are
-- stored; entering username + this password at login opens that
-- terminal's POS directly, without the main window.
-- @if-column-missing pos_terminals.entry_password_hash
ALTER TABLE pos_terminals ADD COLUMN entry_password_hash TEXT;
-- @if-column-missing pos_terminals.entry_password_salt
ALTER TABLE pos_terminals ADD COLUMN entry_password_salt TEXT;
-- @shoutech-migration 159_pos_idempotency_cart_draft.sql 1056971D56D51801648D76DDE656E2D7A3938D24C936E7479A58506A13DE8AEB F41211BDE30988B2C15D170EFDCBA162EDD2EFEA5C5914107BF637FD50A316A4 F41211BDE30988B2C15D170EFDCBA162EDD2EFEA5C5914107BF637FD50A316A4 F41211BDE30988B2C15D170EFDCBA162EDD2EFEA5C5914107BF637FD50A316A4
-- 159 - POS sale idempotency + cart draft recovery (SQLite).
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
ALTER TABLE sales_documents ADD COLUMN pos_idempotency_key TEXT;
CREATE UNIQUE INDEX IF NOT EXISTS ux_sales_documents_pos_idempotency
    ON sales_documents(company_id, pos_idempotency_key)
    WHERE pos_idempotency_key IS NOT NULL AND is_deleted = 0;

CREATE TABLE IF NOT EXISTS pos_cart_drafts (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    terminal_code TEXT NOT NULL,
    cashier TEXT NOT NULL DEFAULT '',
    idempotency_key TEXT NOT NULL,
    party_id INTEGER,
    party_code TEXT,
    party_name TEXT,
    currency_code TEXT NOT NULL DEFAULT 'SAR',
    bill_discount REAL NOT NULL DEFAULT 0,
    payment_method_code TEXT,
    is_deleted INTEGER NOT NULL DEFAULT 0,
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    updated_by TEXT,
    updated_at TEXT
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_pos_cart_drafts_till
    ON pos_cart_drafts(company_id, terminal_code, cashier) WHERE is_deleted = 0;

CREATE TABLE IF NOT EXISTS pos_cart_draft_lines (
    id TEXT PRIMARY KEY,
    draft_id TEXT NOT NULL REFERENCES pos_cart_drafts(id),
    line_no INTEGER NOT NULL,
    item_id INTEGER,
    item_code TEXT,
    description TEXT NOT NULL DEFAULT '',
    unit TEXT,
    qty REAL NOT NULL DEFAULT 0,
    unit_price REAL NOT NULL DEFAULT 0,
    discount_pct REAL NOT NULL DEFAULT 0,
    tax_rate REAL NOT NULL DEFAULT 0,
    tax_code TEXT,
    tax_calculation_mode TEXT NOT NULL DEFAULT 'Exclusive'
);
CREATE INDEX IF NOT EXISTS ix_pos_cart_draft_lines_draft
    ON pos_cart_draft_lines(draft_id, line_no);
-- @shoutech-migration 180_pos_drawer_gl.sql CA3FC89DB4AB6B6B7AD324658EAD88E9A01F384E165B76FB6D891E89077F684B FFD1A733DB233276455B78B7B37B7598CA02E98C1F12465E47A57B206FBEA191 FFD1A733DB233276455B78B7B37B7598CA02E98C1F12465E47A57B206FBEA191 FFD1A733DB233276455B78B7B37B7598CA02E98C1F12465E47A57B206FBEA191
-- 180 - POS drawer movements post GL (SQLite).
-- A drawer paid-out / paid-in was a Z-report reconciliation record
-- only: cash left or entered the drawer with no journal entry, so
-- the Cash account never reflected till expenses or float top-ups.
-- PosRepository now posts, in the recording transaction:
--   OUT (paid-out): Dr Miscellaneous Expenses (518) / Cr Cash (131)
--   IN  (paid-in):  Dr Cash (131) / Cr POS Drawer Clearing (1217)
-- and stamps the journal document number on the movement row.
-- This migration adds that stamp column and seeds both accounts
-- into existing companies that carry Cash (131) but lack them
-- (new companies receive them from the COA templates).
-- PostgreSQL counterpart: postgresql/180_pos_drawer_gl.sql.

-- @if-column-missing pos_session_expenses.journal_ref
ALTER TABLE pos_session_expenses ADD COLUMN journal_ref TEXT;

INSERT INTO chart_of_accounts
    (account_id, company_id, account_code, account_name, name_ar, account_type,
     parent_account_id, is_postable, is_active, is_deleted)
SELECT lower(hex(randomblob(4))) || '-' || lower(hex(randomblob(2))) || '-4' ||
       substr(lower(hex(randomblob(2))), 2) || '-a' ||
       substr(lower(hex(randomblob(2))), 2) || '-' || lower(hex(randomblob(6))),
       c.company_id,
       '1217',
       'POS Drawer Clearing',
       'حساب تسوية درج نقاط البيع',
       'ASSET',
       (SELECT p.parent_account_id FROM chart_of_accounts p
         WHERE p.company_id = c.company_id AND p.account_code = '1216'),
       1, 1, 0
FROM companies c
WHERE EXISTS (SELECT 1 FROM chart_of_accounts a
              WHERE a.company_id = c.company_id AND a.account_code = '131')
  AND NOT EXISTS (SELECT 1 FROM chart_of_accounts a
                  WHERE a.company_id = c.company_id AND a.account_code = '1217');

INSERT INTO chart_of_accounts
    (account_id, company_id, account_code, account_name, name_ar, account_type,
     parent_account_id, is_postable, is_active, is_deleted)
SELECT lower(hex(randomblob(4))) || '-' || lower(hex(randomblob(2))) || '-4' ||
       substr(lower(hex(randomblob(2))), 2) || '-a' ||
       substr(lower(hex(randomblob(2))), 2) || '-' || lower(hex(randomblob(6))),
       c.company_id,
       '518',
       'Miscellaneous Expenses',
       'مصروفات متنوعة',
       'EXPENSE',
       (SELECT p.parent_account_id FROM chart_of_accounts p
         WHERE p.company_id = c.company_id AND p.account_code = '506'),
       1, 1, 0
FROM companies c
WHERE EXISTS (SELECT 1 FROM chart_of_accounts a
              WHERE a.company_id = c.company_id AND a.account_code = '131')
  AND NOT EXISTS (SELECT 1 FROM chart_of_accounts a
                  WHERE a.company_id = c.company_id AND a.account_code = '518');
-- @shoutech-migration 185_pos_shift_close_gl.sql 1350CC65CA118F34F59C2E9338ACB2BAA4FCF58AA8C174CD4B0A86C5AAD559D6 50DFA9DCB35B99F8F0B4FEB9521F8A5EF6C6AD71702F0C734FE61E8911A03796 50DFA9DCB35B99F8F0B4FEB9521F8A5EF6C6AD71702F0C734FE61E8911A03796 50DFA9DCB35B99F8F0B4FEB9521F8A5EF6C6AD71702F0C734FE61E8911A03796
-- 185 - POS shift close posts GL (SQLite).
-- A shift close was a reconciliation record only: counted cash,
-- expected cash and the over/short variance were stored, but the
-- Cash account never reflected the shortage/overage, and counted
-- cash never transferred to the terminal's cashbox-closing account.
-- PosRepository now posts, in the closing transaction (source PCL):
--   closing account defined: Dr closing counted / Cr Cash expected,
--     shortage Dr Miscellaneous Expenses (518), overage Cr Other
--     Income (306) for the variance;
--   no closing account: only the variance journals against Cash
--     (131) and the counted cash stays as the next float.
-- Reopening a closed session (POS.SESSION.REOPEN) reverses that
-- journal and restores the session in one transaction; the generic
-- journal reversal refuses PCL entries so the two cannot desync.
-- This migration stamps the close journal on the session and on the
-- closings register (with the session link the reversal marks),
-- and seeds Other Income (306) / Miscellaneous Expenses (518) into
-- existing companies that carry Cash (131) but lack them (the
-- simple/profit-centers COA templates gain both for new companies).
-- PostgreSQL counterpart: postgresql/185_pos_shift_close_gl.sql.

-- @if-column-missing pos_sessions.journal_ref
ALTER TABLE pos_sessions ADD COLUMN journal_ref TEXT;

-- @if-column-missing pos_cash_closings.session_id
ALTER TABLE pos_cash_closings ADD COLUMN session_id TEXT;

-- @if-column-missing pos_cash_closings.journal_ref
ALTER TABLE pos_cash_closings ADD COLUMN journal_ref TEXT;

INSERT INTO chart_of_accounts
    (account_id, company_id, account_code, account_name, name_ar, account_type,
     parent_account_id, is_postable, is_active, is_deleted)
SELECT lower(hex(randomblob(4))) || '-' || lower(hex(randomblob(2))) || '-4' ||
       substr(lower(hex(randomblob(2))), 2) || '-a' ||
       substr(lower(hex(randomblob(2))), 2) || '-' || lower(hex(randomblob(6))),
       c.company_id,
       '306',
       'Other Income',
       'إيرادات أخرى',
       'REVENUE',
       (SELECT p.parent_account_id FROM chart_of_accounts p
         WHERE p.company_id = c.company_id AND p.account_code = '301'),
       1, 1, 0
FROM companies c
WHERE EXISTS (SELECT 1 FROM chart_of_accounts a
              WHERE a.company_id = c.company_id AND a.account_code = '131')
  AND NOT EXISTS (SELECT 1 FROM chart_of_accounts a
                  WHERE a.company_id = c.company_id AND a.account_code = '306');

INSERT INTO chart_of_accounts
    (account_id, company_id, account_code, account_name, name_ar, account_type,
     parent_account_id, is_postable, is_active, is_deleted)
SELECT lower(hex(randomblob(4))) || '-' || lower(hex(randomblob(2))) || '-4' ||
       substr(lower(hex(randomblob(2))), 2) || '-a' ||
       substr(lower(hex(randomblob(2))), 2) || '-' || lower(hex(randomblob(6))),
       c.company_id,
       '518',
       'Miscellaneous Expenses',
       'مصروفات متنوعة',
       'EXPENSE',
       (SELECT p.parent_account_id FROM chart_of_accounts p
         WHERE p.company_id = c.company_id AND p.account_code = '506'),
       1, 1, 0
FROM companies c
WHERE EXISTS (SELECT 1 FROM chart_of_accounts a
              WHERE a.company_id = c.company_id AND a.account_code = '131')
  AND NOT EXISTS (SELECT 1 FROM chart_of_accounts a
                  WHERE a.company_id = c.company_id AND a.account_code = '518');
-- @shoutech-migration 188_pos_invoice_correct.sql 456754E700CF6B87D97E7B613DD6187B1A34B98B5A1AF462E5FB2E44071458D0 9B771BD4C592CA761504B4805836EB1C3CC28A5445C1672828EA72BAA8D46082 9B771BD4C592CA761504B4805836EB1C3CC28A5445C1672828EA72BAA8D46082 9B771BD4C592CA761504B4805836EB1C3CC28A5445C1672828EA72BAA8D46082
-- 188 - POS invoice manager correction permission.
-- POS.INVOICE.CORRECT is the manager right over a searched POS
-- invoice: edit an existing POS draft and initiate correction of a
-- posted POS bill (linked return/exchange with a mandatory reason).
-- Sensitive and seeded to ROLE_ADMINISTRATOR only; a manager role
-- is granted it explicitly by the administrator. Ordinary cashiers
-- keep search/view of their own bills, selling and customer returns.
INSERT OR IGNORE INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('POS.INVOICE.CORRECT','Invoice - Correct (Manager)','POS','INVOICE','CORRECT','الفواتير - تصحيح (مدير)','Invoice - Correct (Manager)','Manager correction of a POS invoice: edit a POS draft and correct a posted POS bill by linked return/exchange with a reason (migration 188)',402,1);
UPDATE permissions SET group_code='POS',feature_code='INVOICE',operation_code='CORRECT',name_ar='الفواتير - تصحيح (مدير)',name_en='Invoice - Correct (Manager)',display_order=402,is_sensitive=1 WHERE permission_code='POS.INVOICE.CORRECT';
INSERT OR IGNORE INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code = 'ROLE_ADMINISTRATOR' AND r.is_active = 1 AND p.is_active = 1 AND p.permission_code = 'POS.INVOICE.CORRECT';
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
-- @shoutech-migration 189_pos_split_knet.sql 84FB99157F746E50FC6BB073AE1F3FCF7BD56142C1BF271086D3E2128A698FDB D9946BF3D5F5017EE3BA3E98C64CE96A98A09E8C8584460D6337265C339D9B43 D9946BF3D5F5017EE3BA3E98C64CE96A98A09E8C8584460D6337265C339D9B43 D9946BF3D5F5017EE3BA3E98C64CE96A98A09E8C8584460D6337265C339D9B43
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
-- @if-column-missing payment_methods.commission_fixed
ALTER TABLE payment_methods ADD COLUMN commission_fixed REAL NOT NULL DEFAULT 0 CHECK (commission_fixed >= 0);
INSERT OR IGNORE INTO payment_methods
    (id, company_id, code, name_en, name_ar, kind, is_pos_enabled, pos_sort_order, shortcut, is_active, created_by)
VALUES ('seed-pm-knet', '', 'KNET', 'K-Net', 'كي نت', 'Card', 1, 2, 'Ctrl+6', 1, 'seed');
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
-- @shoutech-migration 189_pos_layout_tenders_drawer.sql DBEB92141FE76688BBF1691BF066C917C05DA65887FCE2BA8C04AD1CC78F5431 BB3A2CE653C7504FFDB12266689521A88137FAC21909AC0419ADD55EC0D2CD91 BB3A2CE653C7504FFDB12266689521A88137FAC21909AC0419ADD55EC0D2CD91 BB3A2CE653C7504FFDB12266689521A88137FAC21909AC0419ADD55EC0D2CD91
-- 189 - POS layout tenders + drawer permission (SQLite).
-- Owner POS screenshot structure (2026-12-17): the till payment
-- cluster offers cash / on account / credit card / K-Net /
-- Visa-Mastercard. CASH, CREDIT, VISA and MC already seed and
-- KNET is seeded once by 189_pos_split_knet; a generic CARD
-- method was missing, so it seeds here as a global POS-enabled
-- card method; a company row with the same code still overrides
-- by code.
-- POS.DRAWER.OPEN: no-sale drawer opening from the till command
-- panel is a sensitive manager right, seeded to
-- ROLE_ADMINISTRATOR only and removed from the SYS_CASHIER
-- template (which sweeps the POS group). The automatic drawer
-- kick after a completed cash sale is not gated by it.
INSERT OR IGNORE INTO payment_methods
    (id, company_id, code, name_en, name_ar, kind, is_pos_enabled, pos_sort_order, created_by)
VALUES ('seed-pm-card', '', 'CARD', 'Credit card', 'بطاقة ائتمان', 'Card', 1, 10, 'seed');
INSERT OR IGNORE INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('POS.DRAWER.OPEN','Drawer - Open (No Sale)','POS','DRAWER','OPEN','الدرج - فتح (بدون بيع)','Drawer - Open (No Sale)','Open the cash drawer from the POS command panel without a sale (migration 189)',403,1);
UPDATE permissions SET group_code='POS',feature_code='DRAWER',operation_code='OPEN',name_ar='الدرج - فتح (بدون بيع)',name_en='Drawer - Open (No Sale)',display_order=403,is_sensitive=1 WHERE permission_code='POS.DRAWER.OPEN';
INSERT OR IGNORE INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code = 'ROLE_ADMINISTRATOR' AND r.is_active = 1 AND p.is_active = 1 AND p.permission_code = 'POS.DRAWER.OPEN';
DELETE FROM permission_template_grants
WHERE template_id IN (SELECT template_id FROM permission_templates WHERE company_id IS NULL AND template_code = 'SYS_CASHIER')
  AND permission_id IN (SELECT permission_id FROM permissions WHERE permission_code = 'POS.DRAWER.OPEN');
-- @shoutech-migration 190_pos_term_return_exchange_protection.sql 8DF14812410587D0A5D87230CD2714551FD1DD0538046B6971C4A64C2FB413BF 8FAD32B9D991B6B1120514DCE0445BD9AB46CB863461F4904D91419C9E448A1B 8FAD32B9D991B6B1120514DCE0445BD9AB46CB863461F4904D91419C9E448A1B 8FAD32B9D991B6B1120514DCE0445BD9AB46CB863461F4904D91419C9E448A1B
-- 190 - POS terminal definition: returns/exchange invoice
-- bindings + protection screen options (SQLite).
-- Owner video of the POS definition window (2026-12-17), legible
-- fields only: sales / returns / exchange invoices, touch /
-- protection screen. Sales binding exists (124); returns and
-- exchange bindings and the protection options were missing.
-- return_doc_kind: 'SRT' (sales return, the only return kind the
-- posting engine issues). exchange_doc_kind: 'POS' or 'SAL' for
-- the exchange's new sale leg. protection_enabled defaults on;
-- protection_auto_lock_minutes 0 = manual only.
-- @if-column-missing pos_terminals.return_doc_kind
ALTER TABLE pos_terminals ADD COLUMN return_doc_kind TEXT;
-- @if-column-missing pos_terminals.exchange_doc_kind
ALTER TABLE pos_terminals ADD COLUMN exchange_doc_kind TEXT;
-- @if-column-missing pos_terminals.protection_enabled
ALTER TABLE pos_terminals ADD COLUMN protection_enabled INTEGER NOT NULL DEFAULT 1;
-- @if-column-missing pos_terminals.protection_auto_lock_minutes
ALTER TABLE pos_terminals ADD COLUMN protection_auto_lock_minutes INTEGER NOT NULL DEFAULT 0;
-- @shoutech-migration 191_pos_term_touch_fields_items.sql 6C3638CD10A286F15AC563D480E03B7C032F94E4F540884EF32ADF53AF6B4C48 F9F9B2AEFDC486D03D0646D2FD0DDF15E31C9C4F6DDC52132E26999B6138314D F9F9B2AEFDC486D03D0646D2FD0DDF15E31C9C4F6DDC52132E26999B6138314D F9F9B2AEFDC486D03D0646D2FD0DDF15E31C9C4F6DDC52132E26999B6138314D
-- 191 - POS terminal definition: touch enable, items groups,
-- POS fields, customized items (SQLite).
-- Owner definition-window video (2026-12-17), legible functions:
-- touch enable, customize items, show items groups,
-- POS-fields button. Touch/field options live on
-- pos_terminal_touch; the customized assortment is one row per
-- item assigned to the point.
-- @if-column-missing pos_terminal_touch.touch_enabled
ALTER TABLE pos_terminal_touch ADD COLUMN touch_enabled INTEGER NOT NULL DEFAULT 1;
-- @if-column-missing pos_terminal_touch.show_item_groups
ALTER TABLE pos_terminal_touch ADD COLUMN show_item_groups INTEGER NOT NULL DEFAULT 0;
-- @if-column-missing pos_terminal_touch.show_customer_field
ALTER TABLE pos_terminal_touch ADD COLUMN show_customer_field INTEGER NOT NULL DEFAULT 1;
-- @if-column-missing pos_terminal_touch.show_rep_field
ALTER TABLE pos_terminal_touch ADD COLUMN show_rep_field INTEGER NOT NULL DEFAULT 1;
-- @if-column-missing pos_terminal_touch.show_discount_field
ALTER TABLE pos_terminal_touch ADD COLUMN show_discount_field INTEGER NOT NULL DEFAULT 1;
CREATE TABLE IF NOT EXISTS pos_terminal_items (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    terminal_code TEXT NOT NULL,
    item_code TEXT NOT NULL,
    sort_order INTEGER NOT NULL DEFAULT 0,
    is_deleted INTEGER NOT NULL DEFAULT 0,
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    updated_by TEXT,
    updated_at TEXT
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_pos_terminal_items
    ON pos_terminal_items(company_id, terminal_code, item_code)
    WHERE is_deleted = 0;
-- @shoutech-migration 195_pos_terminal_hardware_print.sql 87529C5A8709A1A0E2235DF4A68BA4D0C204014D4F981701FA0C813FDEE6353B B0715FFB75B1B7FD92AADB6AE04252BD1AE4E3E8A10891EB4EABD2FCAEDE669A B0715FFB75B1B7FD92AADB6AE04252BD1AE4E3E8A10891EB4EABD2FCAEDE669A B0715FFB75B1B7FD92AADB6AE04252BD1AE4E3E8A10891EB4EABD2FCAEDE669A
-- 195 - POS terminal hardware & printing profile (SQLite).
-- Per-terminal receipt width (58/80/custom mm), auto/direct print,
-- drawer-on-cash, barcode printer and customer display. Existing
-- terminals keep historic behaviour: 80mm, auto+direct print on,
-- drawer opens on cash, customer display off.
-- @if-column-missing pos_terminals.receipt_width_mm
ALTER TABLE pos_terminals ADD COLUMN receipt_width_mm INTEGER NOT NULL DEFAULT 80;
-- @if-column-missing pos_terminals.auto_print_receipt
ALTER TABLE pos_terminals ADD COLUMN auto_print_receipt INTEGER NOT NULL DEFAULT 1;
-- @if-column-missing pos_terminals.direct_print
ALTER TABLE pos_terminals ADD COLUMN direct_print INTEGER NOT NULL DEFAULT 1;
-- @if-column-missing pos_terminals.open_drawer_on_cash
ALTER TABLE pos_terminals ADD COLUMN open_drawer_on_cash INTEGER NOT NULL DEFAULT 1;
-- @if-column-missing pos_terminals.barcode_printer_name
ALTER TABLE pos_terminals ADD COLUMN barcode_printer_name TEXT;
-- @if-column-missing pos_terminals.customer_display_enabled
ALTER TABLE pos_terminals ADD COLUMN customer_display_enabled INTEGER NOT NULL DEFAULT 0;
-- @if-column-missing pos_terminals.customer_display_text
ALTER TABLE pos_terminals ADD COLUMN customer_display_text TEXT;
-- @shoutech-migration 220_pos_activity_audit.sql 319E13DCE7DBA0FD05DEC3B48A7E45578E92D03D53E20062B6294345C027A4E9 1472B9C1B46E94F1A5ABB430152E0534CAEA51A52E255DAEC03D133DC7957A76 1472B9C1B46E94F1A5ABB430152E0534CAEA51A52E255DAEC03D133DC7957A76 1472B9C1B46E94F1A5ABB430152E0534CAEA51A52E255DAEC03D133DC7957A76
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
INSERT OR IGNORE INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('POS.ACTIVITY.VIEW','Activity - View history','POS','ACTIVITY','VIEW','نشاط نقطة البيع - عرض التاريخ','Activity - View history','View the POS activity audit history (migration 220)',668,1);
