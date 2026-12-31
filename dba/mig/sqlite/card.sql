-- @shoutech-migration 014_core_runtime_schema.sql EA4F6DB6A85D2B28E4B275DB393ABC4DA4B9EB9F1277E0BC23A49277F747EF95 1EC643D5E7EE3CBAEAAD4D78A73C91CE232612D48709C2D6FE52052F043986CF 1EC643D5E7EE3CBAEAAD4D78A73C91CE232612D48709C2D6FE52052F043986CF 1EC643D5E7EE3CBAEAAD4D78A73C91CE232612D48709C2D6FE52052F043986CF
-- These two lookup tables were historically created by Data.cs and were absent
-- from the ordered SQLite migration chain. They are now DBA-owned.
CREATE TABLE IF NOT EXISTS item_classes (
    class_id TEXT NOT NULL PRIMARY KEY,
    company_id TEXT NOT NULL,
    parent_class_id TEXT,
    class_code TEXT NOT NULL,
    class_name_ar TEXT NOT NULL,
    class_name_en TEXT,
    class_level INTEGER NOT NULL DEFAULT 1,
    icon_path TEXT,
    image_path TEXT,
    is_active INTEGER NOT NULL DEFAULT 1,
    is_deleted INTEGER NOT NULL DEFAULT 0,
    deleted_at TEXT,
    deleted_by TEXT,
    created_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    created_by TEXT,
    modified_at TEXT,
    modified_by TEXT,
    UNIQUE(company_id, class_code),
    FOREIGN KEY(company_id) REFERENCES companies(company_id),
    FOREIGN KEY(parent_class_id) REFERENCES item_classes(class_id)
);

CREATE TABLE IF NOT EXISTS brands (
    brand_id TEXT NOT NULL PRIMARY KEY,
    company_id TEXT NOT NULL,
    brand_code TEXT NOT NULL,
    brand_name_ar TEXT NOT NULL,
    brand_name_en TEXT,
    logo_path TEXT,
    website TEXT,
    description TEXT,
    is_active INTEGER NOT NULL DEFAULT 1,
    is_deleted INTEGER NOT NULL DEFAULT 0,
    deleted_at TEXT,
    deleted_by TEXT,
    created_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    created_by TEXT,
    modified_at TEXT,
    modified_by TEXT,
    UNIQUE(company_id, brand_code),
    FOREIGN KEY(company_id) REFERENCES companies(company_id)
);
-- @shoutech-migration 018_item_group_items.sql F4E84F5BDF4BFCA6B28FC270290D75A511ED86CB1097608352592362DDF54FB5 182B20F72E33CA674E42FF2B79E11D04599C036D65F5FECD8E9D63FD1D6BB334 182B20F72E33CA674E42FF2B79E11D04599C036D65F5FECD8E9D63FD1D6BB334 182B20F72E33CA674E42FF2B79E11D04599C036D65F5FECD8E9D63FD1D6BB334
-- Item-to-group membership is many-to-many. Group headers remain in item_groups.
CREATE TABLE IF NOT EXISTS item_group_items (
    company_id TEXT NOT NULL,
    group_id INTEGER NOT NULL,
    item_id INTEGER NOT NULL,
    created_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    created_by TEXT,
    PRIMARY KEY (company_id, group_id, item_id),
    FOREIGN KEY (group_id, company_id)
        REFERENCES item_groups(group_id, company_id)
        ON DELETE CASCADE,
    FOREIGN KEY (item_id, company_id)
        REFERENCES items(item_id, company_id)
        ON DELETE CASCADE
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_item_groups_id_company
    ON item_groups(group_id, company_id);
CREATE UNIQUE INDEX IF NOT EXISTS ux_items_id_company
    ON items(item_id, company_id);
CREATE INDEX IF NOT EXISTS ix_item_group_items_item
    ON item_group_items(company_id, item_id);

INSERT OR IGNORE INTO item_group_items
    (company_id, group_id, item_id, created_at, created_by)
SELECT m.company_id, g.group_id, m.item_id, CURRENT_TIMESTAMP, m.created_by
FROM items m
INNER JOIN item_groups g
    ON g.company_id = m.company_id
   AND g.group_code = m.group_code
WHERE COALESCE(m.group_code, '') <> ''
  AND COALESCE(m.is_deleted, 0) = 0
  AND COALESCE(g.is_deleted, 0) = 0;
-- @shoutech-migration 031_master_cards.sql 1A76052B2D408EE83EE44BA4F87A44DF6F34E1067B4AFB956CEE504CD484ACD8 80AD178CB142636E1AEF0DD7CDFAE9CEAA6E284BF3828F3A82C923732B07D7AC 80AD178CB142636E1AEF0DD7CDFAE9CEAA6E284BF3828F3A82C923732B07D7AC 80AD178CB142636E1AEF0DD7CDFAE9CEAA6E284BF3828F3A82C923732B07D7AC
-- Owns the Master Cards module (ribbon completion chunk B): cost centers and
-- their allocations, banks, currencies and dated exchange rates, parties
-- (customers/suppliers) and their groups, sales reps and their groups.
-- Transaction lines keep referencing cost centers and accounts by code (the
-- codebase-wide convention); codes are unique per company among live rows.
-- Runtime services must not create tables.

CREATE TABLE IF NOT EXISTS cost_centers (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    code TEXT NOT NULL,
    name_en TEXT NOT NULL,
    name_ar TEXT,
    parent_id TEXT REFERENCES cost_centers(id),
    is_group INTEGER NOT NULL DEFAULT 0,
    level INTEGER NOT NULL DEFAULT 0,
    is_active INTEGER NOT NULL DEFAULT 1,
    notes TEXT,
    is_deleted INTEGER NOT NULL DEFAULT 0,
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    updated_by TEXT,
    updated_at TEXT
);

CREATE UNIQUE INDEX IF NOT EXISTS ux_cost_centers_company_code
    ON cost_centers(company_id, code) WHERE is_deleted = 0;

CREATE INDEX IF NOT EXISTS ix_cost_centers_parent
    ON cost_centers(company_id, parent_id);

CREATE TABLE IF NOT EXISTS cost_center_allocations (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    main_cost_center_id TEXT NOT NULL REFERENCES cost_centers(id),
    valid_from TEXT NOT NULL,
    is_active INTEGER NOT NULL DEFAULT 1,
    is_deleted INTEGER NOT NULL DEFAULT 0,
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    updated_by TEXT,
    updated_at TEXT
);

CREATE INDEX IF NOT EXISTS ix_cost_center_allocations_main
    ON cost_center_allocations(company_id, main_cost_center_id);

CREATE TABLE IF NOT EXISTS cost_center_allocation_lines (
    id TEXT PRIMARY KEY,
    allocation_id TEXT NOT NULL REFERENCES cost_center_allocations(id),
    cost_center_id TEXT NOT NULL REFERENCES cost_centers(id),
    percentage REAL NOT NULL CHECK (percentage > 0 AND percentage <= 100)
);

CREATE INDEX IF NOT EXISTS ix_cost_center_allocation_lines_allocation
    ON cost_center_allocation_lines(allocation_id);

CREATE TABLE IF NOT EXISTS banks (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    code TEXT NOT NULL,
    name_en TEXT NOT NULL,
    name_ar TEXT,
    branch_name TEXT,
    account_no TEXT,
    iban TEXT,
    currency_code TEXT NOT NULL DEFAULT 'SAR',
    gl_account_code TEXT,
    is_active INTEGER NOT NULL DEFAULT 1,
    notes TEXT,
    is_deleted INTEGER NOT NULL DEFAULT 0,
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    updated_by TEXT,
    updated_at TEXT
);

CREATE UNIQUE INDEX IF NOT EXISTS ux_banks_company_code
    ON banks(company_id, code) WHERE is_deleted = 0;

CREATE TABLE IF NOT EXISTS currencies (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    code TEXT NOT NULL,
    name_en TEXT NOT NULL,
    name_ar TEXT,
    symbol TEXT,
    fraction_name TEXT,
    is_active INTEGER NOT NULL DEFAULT 1,
    is_deleted INTEGER NOT NULL DEFAULT 0,
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    updated_by TEXT,
    updated_at TEXT
);

CREATE UNIQUE INDEX IF NOT EXISTS ux_currencies_company_code
    ON currencies(company_id, code) WHERE is_deleted = 0;

CREATE TABLE IF NOT EXISTS currency_rates (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    currency_code TEXT NOT NULL,
    rate_date TEXT NOT NULL,
    rate REAL NOT NULL CHECK (rate > 0),
    min_rate REAL,
    max_rate REAL,
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    updated_by TEXT,
    updated_at TEXT
);

CREATE INDEX IF NOT EXISTS ix_currency_rates_company_currency_date
    ON currency_rates(company_id, currency_code, rate_date);

CREATE TABLE IF NOT EXISTS party_groups (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    kind TEXT NOT NULL CHECK (kind IN ('C','S')),
    code TEXT NOT NULL,
    name_en TEXT NOT NULL,
    name_ar TEXT,
    parent_id TEXT REFERENCES party_groups(id),
    is_active INTEGER NOT NULL DEFAULT 1,
    is_deleted INTEGER NOT NULL DEFAULT 0,
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    updated_by TEXT,
    updated_at TEXT
);

CREATE UNIQUE INDEX IF NOT EXISTS ux_party_groups_company_kind_code
    ON party_groups(company_id, kind, code) WHERE is_deleted = 0;

CREATE TABLE IF NOT EXISTS parties (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    kind TEXT NOT NULL CHECK (kind IN ('C','S')),
    code TEXT NOT NULL,
    name_en TEXT NOT NULL,
    name_ar TEXT,
    party_group_id TEXT REFERENCES party_groups(id),
    tax_no TEXT,
    commercial_reg_no TEXT,
    credit_limit REAL NOT NULL DEFAULT 0,
    credit_days INTEGER NOT NULL DEFAULT 30,
    price_tier TEXT,
    gl_account_code TEXT,
    phone TEXT,
    mobile TEXT,
    email TEXT,
    address TEXT,
    is_active INTEGER NOT NULL DEFAULT 1,
    notes TEXT,
    is_deleted INTEGER NOT NULL DEFAULT 0,
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    updated_by TEXT,
    updated_at TEXT
);

CREATE UNIQUE INDEX IF NOT EXISTS ux_parties_company_kind_code
    ON parties(company_id, kind, code) WHERE is_deleted = 0;

CREATE INDEX IF NOT EXISTS ix_parties_group
    ON parties(company_id, party_group_id);

CREATE TABLE IF NOT EXISTS sales_reps (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    code TEXT NOT NULL,
    name_en TEXT NOT NULL,
    name_ar TEXT,
    phone TEXT,
    commission_pct REAL NOT NULL DEFAULT 0,
    target_amount REAL NOT NULL DEFAULT 0,
    group_id TEXT REFERENCES sales_rep_groups(id),
    is_active INTEGER NOT NULL DEFAULT 1,
    is_deleted INTEGER NOT NULL DEFAULT 0,
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    updated_by TEXT,
    updated_at TEXT
);

CREATE UNIQUE INDEX IF NOT EXISTS ux_sales_reps_company_code
    ON sales_reps(company_id, code) WHERE is_deleted = 0;

CREATE TABLE IF NOT EXISTS sales_rep_groups (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    code TEXT NOT NULL,
    name_en TEXT NOT NULL,
    name_ar TEXT,
    is_active INTEGER NOT NULL DEFAULT 1,
    is_deleted INTEGER NOT NULL DEFAULT 0,
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    updated_by TEXT,
    updated_at TEXT
);

CREATE UNIQUE INDEX IF NOT EXISTS ux_sales_rep_groups_company_code
    ON sales_rep_groups(company_id, code) WHERE is_deleted = 0;
-- @shoutech-migration 050_card_manufacturing_persistence.sql 8A42282C53E98C285610050A0BCAE8BCB5FB90308A1BDA43345B354588E71B4F 6E2B2916E3772277BF8C03039AD39526269CB885D01CE1120F83F04F9AF742F9 6E2B2916E3772277BF8C03039AD39526269CB885D01CE1120F83F04F9AF742F9 6E2B2916E3772277BF8C03039AD39526269CB885D01CE1120F83F04F9AF742F9
-- Legacy windows rebuild (persistence completion): creates the master-data
-- tables the card windows (CstCard, BnkCard, CurCard, RepCard) and the
-- manufacturing order window (MfgWin) write to. customers/suppliers were
-- already referenced by TaxSvc.ResolveParty, RptQuery balances/aging and
-- DataExportSvc/RecycleBinSvc catalogues but were never created by any
-- migration; this migration closes that schema gap. Runtime services must
-- not create tables; all DDL lives here and in the PostgreSQL counterpart.

CREATE TABLE IF NOT EXISTS customers (
    customer_id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
    company_id TEXT NOT NULL,
    customer_code TEXT NOT NULL,
    customer_name_ar TEXT NOT NULL,
    customer_name_en TEXT NOT NULL DEFAULT '',
    party_group TEXT NOT NULL DEFAULT '',
    tax_number TEXT NOT NULL DEFAULT '',
    commercial_reg TEXT NOT NULL DEFAULT '',
    credit_limit NUMERIC NOT NULL DEFAULT 0,
    credit_days INTEGER NOT NULL DEFAULT 0,
    price_tier TEXT NOT NULL DEFAULT '',
    gl_account_code TEXT NOT NULL DEFAULT '',
    phone TEXT NOT NULL DEFAULT '',
    mobile TEXT NOT NULL DEFAULT '',
    email TEXT NOT NULL DEFAULT '',
    address TEXT NOT NULL DEFAULT '',
    is_active INTEGER NOT NULL DEFAULT 1,
    is_deleted INTEGER NOT NULL DEFAULT 0,
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    updated_by TEXT,
    updated_at TEXT,
    deleted_at TEXT,
    deleted_by TEXT
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_customers_company_code
    ON customers(company_id, customer_code) WHERE is_deleted = 0;
CREATE INDEX IF NOT EXISTS ix_customers_company_name
    ON customers(company_id, customer_name_ar);

CREATE TABLE IF NOT EXISTS suppliers (
    supplier_id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
    company_id TEXT NOT NULL,
    supplier_code TEXT NOT NULL,
    supplier_name_ar TEXT NOT NULL,
    supplier_name_en TEXT NOT NULL DEFAULT '',
    party_group TEXT NOT NULL DEFAULT '',
    tax_number TEXT NOT NULL DEFAULT '',
    commercial_reg TEXT NOT NULL DEFAULT '',
    credit_limit NUMERIC NOT NULL DEFAULT 0,
    credit_days INTEGER NOT NULL DEFAULT 0,
    price_tier TEXT NOT NULL DEFAULT '',
    gl_account_code TEXT NOT NULL DEFAULT '',
    phone TEXT NOT NULL DEFAULT '',
    mobile TEXT NOT NULL DEFAULT '',
    email TEXT NOT NULL DEFAULT '',
    address TEXT NOT NULL DEFAULT '',
    is_active INTEGER NOT NULL DEFAULT 1,
    is_deleted INTEGER NOT NULL DEFAULT 0,
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    updated_by TEXT,
    updated_at TEXT,
    deleted_at TEXT,
    deleted_by TEXT
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_suppliers_company_code
    ON suppliers(company_id, supplier_code) WHERE is_deleted = 0;
CREATE INDEX IF NOT EXISTS ix_suppliers_company_name
    ON suppliers(company_id, supplier_name_ar);

CREATE TABLE IF NOT EXISTS bank_accounts (
    bank_id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
    company_id TEXT NOT NULL,
    bank_code TEXT NOT NULL,
    bank_name TEXT NOT NULL,
    branch TEXT NOT NULL DEFAULT '',
    account_no TEXT NOT NULL DEFAULT '',
    iban TEXT NOT NULL DEFAULT '',
    currency_code TEXT NOT NULL DEFAULT 'SAR',
    gl_account_code TEXT NOT NULL DEFAULT '',
    is_active INTEGER NOT NULL DEFAULT 1,
    is_deleted INTEGER NOT NULL DEFAULT 0,
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    updated_by TEXT,
    updated_at TEXT,
    deleted_at TEXT,
    deleted_by TEXT
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_bank_accounts_company_code
    ON bank_accounts(company_id, bank_code) WHERE is_deleted = 0;

CREATE TABLE IF NOT EXISTS currencies (
    currency_id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
    company_id TEXT NOT NULL,
    currency_code TEXT NOT NULL,
    currency_name_ar TEXT NOT NULL DEFAULT '',
    currency_name_en TEXT NOT NULL DEFAULT '',
    symbol TEXT NOT NULL DEFAULT '',
    fraction_name TEXT NOT NULL DEFAULT '',
    exchange_rate NUMERIC NOT NULL DEFAULT 1,
    min_rate NUMERIC NOT NULL DEFAULT 0,
    max_rate NUMERIC NOT NULL DEFAULT 0,
    is_active INTEGER NOT NULL DEFAULT 1,
    is_deleted INTEGER NOT NULL DEFAULT 0,
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    updated_by TEXT,
    updated_at TEXT,
    deleted_at TEXT,
    deleted_by TEXT
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_currencies_company_code
    ON currencies(company_id, currency_code) WHERE is_deleted = 0;

CREATE TABLE IF NOT EXISTS currency_rates (
    rate_id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
    company_id TEXT NOT NULL,
    currency_code TEXT NOT NULL,
    rate_date TEXT NOT NULL,
    rate NUMERIC NOT NULL DEFAULT 0,
    buy_rate NUMERIC NOT NULL DEFAULT 0,
    sell_rate NUMERIC NOT NULL DEFAULT 0,
    notes TEXT NOT NULL DEFAULT '',
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now'))
);
CREATE INDEX IF NOT EXISTS ix_currency_rates_lookup
    ON currency_rates(company_id, currency_code, rate_date);

CREATE TABLE IF NOT EXISTS sales_reps (
    rep_id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
    company_id TEXT NOT NULL,
    rep_code TEXT NOT NULL,
    rep_name TEXT NOT NULL,
    phone TEXT NOT NULL DEFAULT '',
    commission_percent NUMERIC NOT NULL DEFAULT 0,
    monthly_target NUMERIC NOT NULL DEFAULT 0,
    is_active INTEGER NOT NULL DEFAULT 1,
    is_deleted INTEGER NOT NULL DEFAULT 0,
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    updated_by TEXT,
    updated_at TEXT,
    deleted_at TEXT,
    deleted_by TEXT
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_sales_reps_company_code
    ON sales_reps(company_id, rep_code) WHERE is_deleted = 0;

CREATE TABLE IF NOT EXISTS sales_rep_targets (
    target_id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
    company_id TEXT NOT NULL,
    rep_id INTEGER NOT NULL,
    period TEXT NOT NULL,
    target_amount NUMERIC NOT NULL DEFAULT 0,
    actual_sales NUMERIC NOT NULL DEFAULT 0,
    commission_earned NUMERIC NOT NULL DEFAULT 0,
    status TEXT NOT NULL DEFAULT '',
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    updated_by TEXT,
    updated_at TEXT,
    UNIQUE(company_id, rep_id, period)
);
CREATE INDEX IF NOT EXISTS ix_sales_rep_targets_rep
    ON sales_rep_targets(company_id, rep_id, period);

CREATE TABLE IF NOT EXISTS manufacturing_orders (
    order_id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
    company_id TEXT NOT NULL,
    order_no TEXT NOT NULL,
    order_date TEXT NOT NULL,
    finished_item_id INTEGER,
    finished_item_code TEXT NOT NULL DEFAULT '',
    finished_item_name TEXT NOT NULL DEFAULT '',
    quantity NUMERIC NOT NULL DEFAULT 0 CHECK (quantity >= 0),
    unit_code TEXT NOT NULL DEFAULT '',
    warehouse_id INTEGER,
    warehouse_code TEXT NOT NULL DEFAULT '',
    overhead_cost NUMERIC NOT NULL DEFAULT 0,
    total_cost NUMERIC NOT NULL DEFAULT 0,
    unit_cost NUMERIC NOT NULL DEFAULT 0,
    status TEXT NOT NULL DEFAULT 'Draft' CHECK (status IN ('Draft','Posted','Cancelled')),
    is_deleted INTEGER NOT NULL DEFAULT 0,
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    updated_by TEXT,
    updated_at TEXT,
    deleted_at TEXT,
    deleted_by TEXT
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_manufacturing_orders_company_no
    ON manufacturing_orders(company_id, order_no) WHERE is_deleted = 0;

CREATE TABLE IF NOT EXISTS manufacturing_order_lines (
    line_id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
    company_id TEXT NOT NULL,
    order_id INTEGER NOT NULL,
    line_no INTEGER NOT NULL,
    item_id INTEGER,
    item_code TEXT NOT NULL DEFAULT '',
    item_name TEXT NOT NULL DEFAULT '',
    unit_code TEXT NOT NULL DEFAULT '',
    quantity NUMERIC NOT NULL DEFAULT 0,
    unit_cost NUMERIC NOT NULL DEFAULT 0,
    total_cost NUMERIC NOT NULL DEFAULT 0,
    FOREIGN KEY(order_id) REFERENCES manufacturing_orders(order_id)
);
CREATE INDEX IF NOT EXISTS ix_manufacturing_order_lines_order
    ON manufacturing_order_lines(company_id, order_id, line_no);
-- @shoutech-migration 070_item_language_neutral_name.sql A5E3B48E2FBA0D42DC47C1BAE0D7AA60F27F57165E8544794C80458F916E8C09 9EDD18C81D4EE7E376DB9F8BBDAAA1FEB2BCD6FDB8795ADDF8F751075D6B5430 9EDD18C81D4EE7E376DB9F8BBDAAA1FEB2BCD6FDB8795ADDF8F751075D6B5430 9EDD18C81D4EE7E376DB9F8BBDAAA1FEB2BCD6FDB8795ADDF8F751075D6B5430
-- Item names are stored in one language-neutral column (items.name).
-- Fresh databases receive this definition from the inventory base schema.
-- Legacy development databases are intentionally discarded; no compatibility migration is required.
-- @shoutech-migration 095_party_structure.sql 8E67182E9707C7E7F5EE31A49BC5C7C153A9868517C7F363164AFB549B185FFB 885FBDDD3C2D0D6B323149F69A621E294E8C9C69F9537BE20730C45CFC84BA38 885FBDDD3C2D0D6B323149F69A621E294E8C9C69F9537BE20730C45CFC84BA38 885FBDDD3C2D0D6B323149F69A621E294E8C9C69F9537BE20730C45CFC84BA38
-- ============================================================================
-- 095 - Customer management completion (SQLite)
--
-- Sales cycle Phase 01 (W1, docs/SALES_CYCLE_UPGRADE.md Part II):
--   * party_contacts / party_addresses / party_branches: the multi-row
--     party structure §1 requires (the card's single phone/email/address
--     fields stay as the PRIMARY contact/address summary and are kept in
--     sync by MasterCardRepository).
--   * parties header additions: default_currency, risk_class, blacklist
--     (flag + reason + at/by), and the opening-balance marker
--     (amount + date + journal ref; one opening entry per party).
--   * sales_documents.due_date: doc_date + party credit_days for SAL
--     invoices; PartyAging uses it as its primary aging basis.
--   * credit_overrides: the audit row PartyCreditGuard writes when a
--     SALES.CREDIT.OVERRIDE holder authorizes posting past the limit.
--   * SALES.CREDIT.OVERRIDE permission seed (083 pattern; administrators
--     only by default).
--
-- Idempotent: CREATE TABLE IF NOT EXISTS, column adds guarded by the
-- migrator directives, permission seed INSERT OR IGNORE + UPDATE.
-- ============================================================================

CREATE TABLE IF NOT EXISTS party_contacts (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    party_id TEXT NOT NULL REFERENCES parties(id),
    name TEXT NOT NULL,
    role TEXT,
    phone TEXT,
    mobile TEXT,
    email TEXT,
    is_primary INTEGER NOT NULL DEFAULT 0,
    is_active INTEGER NOT NULL DEFAULT 1,
    notes TEXT,
    is_deleted INTEGER NOT NULL DEFAULT 0,
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    updated_by TEXT,
    updated_at TEXT
);

CREATE INDEX IF NOT EXISTS ix_party_contacts_party
    ON party_contacts(company_id, party_id) WHERE is_deleted = 0;

CREATE TABLE IF NOT EXISTS party_addresses (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    party_id TEXT NOT NULL REFERENCES parties(id),
    kind TEXT NOT NULL DEFAULT 'Delivery' CHECK (kind IN ('Delivery','Billing','Other')),
    city TEXT,
    country TEXT,
    postal_code TEXT,
    address TEXT,
    is_default INTEGER NOT NULL DEFAULT 0,
    is_active INTEGER NOT NULL DEFAULT 1,
    notes TEXT,
    is_deleted INTEGER NOT NULL DEFAULT 0,
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    updated_by TEXT,
    updated_at TEXT
);

CREATE INDEX IF NOT EXISTS ix_party_addresses_party
    ON party_addresses(company_id, party_id) WHERE is_deleted = 0;

CREATE TABLE IF NOT EXISTS party_branches (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    party_id TEXT NOT NULL REFERENCES parties(id),
    name TEXT NOT NULL,
    address TEXT,
    phone TEXT,
    is_active INTEGER NOT NULL DEFAULT 1,
    notes TEXT,
    is_deleted INTEGER NOT NULL DEFAULT 0,
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    updated_by TEXT,
    updated_at TEXT
);

CREATE INDEX IF NOT EXISTS ix_party_branches_party
    ON party_branches(company_id, party_id) WHERE is_deleted = 0;

CREATE TABLE IF NOT EXISTS credit_overrides (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    party_kind TEXT NOT NULL,
    party_id INTEGER NOT NULL,
    doc_kind TEXT,
    doc_no TEXT,
    current_balance REAL NOT NULL DEFAULT 0,
    document_amount REAL NOT NULL DEFAULT 0,
    credit_limit REAL NOT NULL DEFAULT 0,
    actor TEXT NOT NULL,
    created_at TEXT NOT NULL DEFAULT (datetime('now'))
);

CREATE INDEX IF NOT EXISTS ix_credit_overrides_party
    ON credit_overrides(company_id, party_kind, party_id);

-- ---- Party header additions -------------------------------------------------
-- @if-column-missing parties.default_currency
ALTER TABLE parties ADD COLUMN default_currency TEXT;
-- @if-column-missing parties.risk_class
ALTER TABLE parties ADD COLUMN risk_class TEXT;
-- @if-column-missing parties.is_blacklisted
ALTER TABLE parties ADD COLUMN is_blacklisted INTEGER NOT NULL DEFAULT 0;
-- @if-column-missing parties.blacklist_reason
ALTER TABLE parties ADD COLUMN blacklist_reason TEXT;
-- @if-column-missing parties.blacklisted_at
ALTER TABLE parties ADD COLUMN blacklisted_at TEXT;
-- @if-column-missing parties.blacklisted_by
ALTER TABLE parties ADD COLUMN blacklisted_by TEXT;
-- @if-column-missing parties.opening_balance_amount
ALTER TABLE parties ADD COLUMN opening_balance_amount REAL;
-- @if-column-missing parties.opening_balance_date
ALTER TABLE parties ADD COLUMN opening_balance_date TEXT;
-- @if-column-missing parties.opening_journal_id
ALTER TABLE parties ADD COLUMN opening_journal_id TEXT;

-- ---- Sales document due dates ------------------------------------------------
-- @if-column-missing sales_documents.due_date
ALTER TABLE sales_documents ADD COLUMN due_date TEXT;

-- ---- SALES.CREDIT.OVERRIDE permission (083 pattern) ---------------------------
INSERT OR IGNORE INTO permissions
    (permission_code, permission_name, group_code, feature_code, operation_code,
     name_ar, name_en, description, display_order, is_sensitive)
VALUES
    ('SALES.CREDIT.OVERRIDE', 'Sales - Override Credit Limit',
     'SALES', 'CREDIT', 'OVERRIDE',
     'المبيعات - تجاوز حد الائتمان',
     'Sales - Override Credit Limit',
     'Post a sales document past the party credit limit; every override is audited', 344, 1);

UPDATE permissions
SET group_code='SALES', feature_code='CREDIT', operation_code='OVERRIDE',
    name_ar='المبيعات - تجاوز حد الائتمان',
    name_en='Sales - Override Credit Limit',
    description='Post a sales document past the party credit limit; every override is audited',
    display_order=344, is_sensitive=1, is_active=1
WHERE permission_code='SALES.CREDIT.OVERRIDE';

INSERT OR IGNORE INTO role_permissions(role_id, permission_id)
SELECT r.role_id, p.permission_id
FROM roles r CROSS JOIN permissions p
WHERE r.role_code='ROLE_ADMINISTRATOR' AND r.is_active=1 AND p.is_active=1
  AND p.permission_code='SALES.CREDIT.OVERRIDE';
-- @shoutech-migration 117_label_designs.sql E43998CC0B5300AD4B17E59B8EA2386C127AD7AC9C1A26FD0FFC7FFCF93680AA 4C68B51F4FF31F08BD208DC554DDB8B0515277020FD1AD27EFE71ECF3D605D96 4C68B51F4FF31F08BD208DC554DDB8B0515277020FD1AD27EFE71ECF3D605D96 4C68B51F4FF31F08BD208DC554DDB8B0515277020FD1AD27EFE71ECF3D605D96
-- 117 - Barcode Designer store (services phase B4).
-- label_designs holds named barcode-label designs per company
-- (JSON payload, LabelDesign): label size, symbology (Code 128 /
-- Code 39), module/bar sizes, fonts, colors, visible elements.
-- IsDefault marks the design the label print paths use. The
-- designer's local working file (barcode-design.cfg) remains as
-- the fallback when no DB design exists.

CREATE TABLE IF NOT EXISTS label_designs (
    DesignID INTEGER PRIMARY KEY AUTOINCREMENT,
    CompanyID TEXT NOT NULL,
    DesignName TEXT NOT NULL,
    IsDefault INTEGER NOT NULL DEFAULT 0,
    PayloadJson TEXT NOT NULL,
    IsDeleted INTEGER NOT NULL DEFAULT 0,
    CreatedBy TEXT,
    UpdatedBy TEXT,
    CreatedAt TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    UpdatedAt TEXT,
    DeletedAt TEXT,
    DeletedBy TEXT
);

CREATE INDEX IF NOT EXISTS ix_label_designs_company
    ON label_designs(CompanyID, IsDeleted);
-- @shoutech-migration 121_uom_names.sql 066A42679221382580CA7F07C21A1E26718EC056E2448A70A6DFBE36890DE518 FCAD883B8896CDEC4793EFA2F9BF1232131312F699B93FAC488BEE1533FAF981 FCAD883B8896CDEC4793EFA2F9BF1232131312F699B93FAC488BEE1533FAF981 FCAD883B8896CDEC4793EFA2F9BF1232131312F699B93FAC488BEE1533FAF981
-- 121 - Unit-of-measure names (R4 study outcome). units_of_measure
-- carried only uom_code since migration 001; every benchmark names
-- its units, and the definition editor should too. Additive:
-- all existing consumers key on uom_code and are untouched.

-- @if-column-missing units_of_measure.name_en
ALTER TABLE units_of_measure ADD COLUMN name_en TEXT;
-- @if-column-missing units_of_measure.name_ar
ALTER TABLE units_of_measure ADD COLUMN name_ar TEXT;
-- @shoutech-migration 126_barcode_template.sql 1D1A1BFC42E3DBFC67DA192AD0BF9F67427F3ACD37D336A6D39CF2614A35F6CD 52324C01ED0F416F3990D11CE1828D3192EF8FA73809647116A8107B6D08FFEB 52324C01ED0F416F3990D11CE1828D3192EF8FA73809647116A8107B6D08FFEB 52324C01ED0F416F3990D11CE1828D3192EF8FA73809647116A8107B6D08FFEB
-- 126 - Composite barcode template (docs/OPTWIN_SECTIONS.md §3.4,
-- Landing 3). One row per company: the active scale-label template
-- (prefix + fixed segment positions) the scan paths split incoming
-- codes with. No row (or is_active = 0) = no composite parsing.
CREATE TABLE IF NOT EXISTS barcode_templates (
    company_id      TEXT    NOT NULL PRIMARY KEY,
    prefix          TEXT    NOT NULL,
    total_length    INTEGER NOT NULL,
    code_start      INTEGER NOT NULL,
    code_length     INTEGER NOT NULL,
    wint_start      INTEGER NOT NULL,
    wint_length     INTEGER NOT NULL,
    wfrac_start     INTEGER NOT NULL,
    wfrac_length    INTEGER NOT NULL,
    is_active       INTEGER NOT NULL DEFAULT 1,
    updated_by      TEXT    NULL,
    updated_at      TEXT    NULL
);
-- @shoutech-migration 127_item_name_is_language_neutral.sql A5E3B48E2FBA0D42DC47C1BAE0D7AA60F27F57165E8544794C80458F916E8C09 9EDD18C81D4EE7E376DB9F8BBDAAA1FEB2BCD6FDB8795ADDF8F751075D6B5430 9EDD18C81D4EE7E376DB9F8BBDAAA1FEB2BCD6FDB8795ADDF8F751075D6B5430 9EDD18C81D4EE7E376DB9F8BBDAAA1FEB2BCD6FDB8795ADDF8F751075D6B5430
-- Item names are stored in one language-neutral column (items.name).
-- Fresh databases receive this definition from the inventory base schema.
-- Legacy development databases are intentionally discarded; no compatibility migration is required.
-- @shoutech-migration 129_item_class_language_neutral_name.sql 264C76955753176B7BEA856BDC0EEC86C7314E98A063731BF156FF7155A6597D AB5DAA3DC14181646276C2B3461DDC594E630B3528E1A8757050C7CE308DD520 AB5DAA3DC14181646276C2B3461DDC594E630B3528E1A8757050C7CE308DD520 AB5DAA3DC14181646276C2B3461DDC594E630B3528E1A8757050C7CE308DD520
-- Product class names are user-language data, not separate Arabic/English fields.
-- Preserve the existing Arabic value when present; otherwise retain the English value.
ALTER TABLE item_classes RENAME COLUMN class_name_ar TO name;
UPDATE item_classes
SET name = class_name_en
WHERE TRIM(COALESCE(name, '')) = ''
  AND TRIM(COALESCE(class_name_en, '')) <> '';
-- The recycle-bin audit triggers snapshot every column, so they still
-- reference class_name_en; drop them before the column drop.
-- RecycleBinSvc recreates them against the neutral schema.
DROP TRIGGER IF EXISTS trg_audit_soft_delete_item_classes;
DROP TRIGGER IF EXISTS trg_audit_hard_delete_item_classes;
ALTER TABLE item_classes DROP COLUMN class_name_en;
-- @shoutech-migration 143_party_address_structure.sql B17E78806733D993F49D9B18BB66F4691333A1B28F6E568E0C02FFADB83720DD 26520B10DD6D64A65D688A0D917E8FD51EC52FB72BCBF6EC8F57EBB2B7604847 26520B10DD6D64A65D688A0D917E8FD51EC52FB72BCBF6EC8F57EBB2B7604847 26520B10DD6D64A65D688A0D917E8FD51EC52FB72BCBF6EC8F57EBB2B7604847
-- 143 - Structured party address for e-invoicing (SQLite): Saudi
-- standard invoices require the buyer building number (4 digits) and
-- district; party_addresses gains both columns.
ALTER TABLE party_addresses ADD COLUMN building_no TEXT;
ALTER TABLE party_addresses ADD COLUMN district TEXT;
-- @shoutech-migration 187_item_unit_usage.sql 3FD9829625ED231CD7C6C733CE78C922C4FCEC7872BE40431810F47747FD33CB 4B6C18EE2B3785850C6AD9613CCB4C89B004DD8F2CFC6D6809901766697C6067 4B6C18EE2B3785850C6AD9613CCB4C89B004DD8F2CFC6D6809901766697C6067 4B6C18EE2B3785850C6AD9613CCB4C89B004DD8F2CFC6D6809901766697C6067
-- 187 - Item unit usage flag (SQLite).
-- Phenix units-table last column (owner 2026-12-17): each unit row
-- carries Sale, Purchase, Sale+Purchase (Both) or empty. Empty is
-- the legacy default and appears on both sides, so existing cards
-- keep working; Sale units appear only in sales invoices/POS and
-- barcode printing, Purchase units only in purchase invoices.
-- units_json carries the flag for every row (MatUnitRow.Usage);
-- these columns mirror the first five rows for SQL-side filtering
-- (POS product search) and legacy cards without units_json.
-- PostgreSQL counterpart: postgresql/187_item_unit_usage.sql.

-- @if-column-missing items.unit1_usage
ALTER TABLE items ADD COLUMN unit1_usage TEXT NOT NULL DEFAULT ''
    CHECK (unit1_usage IN ('', 'Sale', 'Purchase', 'Both'));

-- @if-column-missing items.unit2_usage
ALTER TABLE items ADD COLUMN unit2_usage TEXT NOT NULL DEFAULT ''
    CHECK (unit2_usage IN ('', 'Sale', 'Purchase', 'Both'));

-- @if-column-missing items.unit3_usage
ALTER TABLE items ADD COLUMN unit3_usage TEXT NOT NULL DEFAULT ''
    CHECK (unit3_usage IN ('', 'Sale', 'Purchase', 'Both'));

-- @if-column-missing items.unit4_usage
ALTER TABLE items ADD COLUMN unit4_usage TEXT NOT NULL DEFAULT ''
    CHECK (unit4_usage IN ('', 'Sale', 'Purchase', 'Both'));

-- @if-column-missing items.unit5_usage
ALTER TABLE items ADD COLUMN unit5_usage TEXT NOT NULL DEFAULT ''
    CHECK (unit5_usage IN ('', 'Sale', 'Purchase', 'Both'));
-- @shoutech-migration 188_item_price_fields.sql 962A1EBEAE92CE776B69A0CB21BC664F8D2267C61EDB2CB05B5CAFAABC181B11 CAE76A495E5D7001170B669F828BCB862DB5F1B83452AFBA3C343456208F09C2 CAE76A495E5D7001170B669F828BCB862DB5F1B83452AFBA3C343456208F09C2 CAE76A495E5D7001170B669F828BCB862DB5F1B83452AFBA3C343456208F09C2
-- 188 - Item cost/work/supplier/approved price fields (SQLite).
-- The invoice price dropdown (owner 2026-12-17) offers sale, purchase,
-- cost, work, last purchase, supplier and approved prices, but only
-- sale/purchase had real stored fields: cost was mapped to
-- avg_cost/standard_cost, work to standard_cost, supplier to a
-- supplier price-list row or last purchase, and approved to any valid
-- price-list row. These columns give each kind its own persisted
-- card value (mirroring unit 1 of the item card's units grid,
-- like price_list/price_retail; other units carry theirs in
-- units_json). Zero means "not set": the resolver then falls back to
-- the previous mapping, so existing cards keep their behaviour.
-- PostgreSQL counterpart: postgresql/188_item_price_fields.sql.

-- @if-column-missing items.price_cost
ALTER TABLE items ADD COLUMN price_cost NUMERIC NOT NULL DEFAULT 0
    CHECK (price_cost >= 0);

-- @if-column-missing items.price_work
ALTER TABLE items ADD COLUMN price_work NUMERIC NOT NULL DEFAULT 0
    CHECK (price_work >= 0);

-- @if-column-missing items.price_supplier
ALTER TABLE items ADD COLUMN price_supplier NUMERIC NOT NULL DEFAULT 0
    CHECK (price_supplier >= 0);

-- @if-column-missing items.price_approved
ALTER TABLE items ADD COLUMN price_approved NUMERIC NOT NULL DEFAULT 0
    CHECK (price_approved >= 0);
-- @shoutech-migration 194_scale_barcode_mode.sql A68A33E3A198735C2D057725CB21DA6A048CB65778A5DF69DD0E90B405F4F5BB 19F351EBEAA1485493685015112D70192D3D1E9A77EEB08417353DACDE0804B7 19F351EBEAA1485493685015112D70192D3D1E9A77EEB08417353DACDE0804B7 19F351EBEAA1485493685015112D70192D3D1E9A77EEB08417353DACDE0804B7
-- 194 - Scale-label barcode mode (weight or price-embedded) and
-- GS1 check-digit validation. Additive; existing templates keep
-- weight mode without check-digit validation.
-- @if-column-missing barcode_templates.mode
ALTER TABLE barcode_templates ADD COLUMN mode TEXT NOT NULL DEFAULT 'Weight';
-- @if-column-missing barcode_templates.check_digit
ALTER TABLE barcode_templates ADD COLUMN check_digit INTEGER NOT NULL DEFAULT 0;
-- @shoutech-migration 199_drop_unit_usage_customer_price.sql A8C79116D79948EE19A5096197DB764BA4156473FF11E8EC1980FD049A2E2E49 9DC328A09905EA564079929A983B93A8BEC36B5C0DB8FF0831B62368271FF82C 9DC328A09905EA564079929A983B93A8BEC36B5C0DB8FF0831B62368271FF82C 9DC328A09905EA564079929A983B93A8BEC36B5C0DB8FF0831B62368271FF82C
-- 199 - Man 2026-12-24: delete the units-table Usage combo and
-- Customer price columns, including from the database. The
-- usage columns unit1..unit5_usage (migration 187) are dropped,
-- and any Usage / PriceCustomer keys stored inside units_json
-- are removed. Default unit selection now uses the card
-- sales/purchase/default unit fields.
UPDATE items
SET units_json = (
    SELECT json_group_array(json_remove(value, '$.Usage', '$.PriceCustomer'))
    FROM json_each(items.units_json)
)
WHERE units_json IS NOT NULL
  AND json_valid(units_json)
  AND json_type(units_json) = 'array'
  AND (units_json LIKE '%"Usage"%' OR units_json LIKE '%"PriceCustomer"%');

-- @if-column-exists items.unit1_usage
ALTER TABLE items DROP COLUMN unit1_usage;
-- @if-column-exists items.unit2_usage
ALTER TABLE items DROP COLUMN unit2_usage;
-- @if-column-exists items.unit3_usage
ALTER TABLE items DROP COLUMN unit3_usage;
-- @if-column-exists items.unit4_usage
ALTER TABLE items DROP COLUMN unit4_usage;
-- @if-column-exists items.unit5_usage
ALTER TABLE items DROP COLUMN unit5_usage;
-- @shoutech-migration 202_unit_default_use.sql F688FC9787D420A63F683B21860C9D50029FEB536E84EA76D2AB5583EB5AC050 810D526C4386856CF6919E19ABBD54FC905AE1B946EC261BEBD5A2D969FB9B9E 810D526C4386856CF6919E19ABBD54FC905AE1B946EC261BEBD5A2D969FB9B9E 810D526C4386856CF6919E19ABBD54FC905AE1B946EC261BEBD5A2D969FB9B9E
-- 202 - Man 2026-12-24: Phenix basic-unit marker.
-- Supersedes the Usage column deleted by migration 199: the
-- units table gains a marker column after Barcode choosing
-- the basic sale/purchase unit shown first in invoices and
-- POS. Per unit: 'Sale' (بيع), 'Purchase' (شراء) or 'Both'
-- (بيع وشراء); empty (the default) means unmarked and the
-- existing sales/purchase/default-unit fallback applies.
-- Priority/default only, never exclusion. units_json is
-- authoritative for every unit (unlimited); these columns
-- mirror units 1-5 like unitN/unitN_factor/unitN_barcode.

-- @if-column-missing items.unit1_default_use
ALTER TABLE items ADD COLUMN unit1_default_use TEXT NOT NULL DEFAULT '' CHECK (unit1_default_use IN ('', 'Sale', 'Purchase', 'Both'));

-- @if-column-missing items.unit2_default_use
ALTER TABLE items ADD COLUMN unit2_default_use TEXT NOT NULL DEFAULT '' CHECK (unit2_default_use IN ('', 'Sale', 'Purchase', 'Both'));

-- @if-column-missing items.unit3_default_use
ALTER TABLE items ADD COLUMN unit3_default_use TEXT NOT NULL DEFAULT '' CHECK (unit3_default_use IN ('', 'Sale', 'Purchase', 'Both'));

-- @if-column-missing items.unit4_default_use
ALTER TABLE items ADD COLUMN unit4_default_use TEXT NOT NULL DEFAULT '' CHECK (unit4_default_use IN ('', 'Sale', 'Purchase', 'Both'));

-- @if-column-missing items.unit5_default_use
ALTER TABLE items ADD COLUMN unit5_default_use TEXT NOT NULL DEFAULT '' CHECK (unit5_default_use IN ('', 'Sale', 'Purchase', 'Both'));

-- Backfill the mirror from units_json where a marker was
-- already stored there (e.g. imported before this migration).
UPDATE items
SET unit1_default_use = COALESCE(NULLIF(json_extract(units_json, '$[0].DefaultUse'), ''), ''),
    unit2_default_use = COALESCE(NULLIF(json_extract(units_json, '$[1].DefaultUse'), ''), ''),
    unit3_default_use = COALESCE(NULLIF(json_extract(units_json, '$[2].DefaultUse'), ''), ''),
    unit4_default_use = COALESCE(NULLIF(json_extract(units_json, '$[3].DefaultUse'), ''), ''),
    unit5_default_use = COALESCE(NULLIF(json_extract(units_json, '$[4].DefaultUse'), ''), '')
WHERE units_json IS NOT NULL
  AND json_valid(units_json)
  AND json_type(units_json) = 'array'
  AND units_json LIKE '%"DefaultUse"%'
  AND COALESCE(json_extract(units_json, '$[0].DefaultUse'), '') IN ('', 'Sale', 'Purchase', 'Both')
  AND COALESCE(json_extract(units_json, '$[1].DefaultUse'), '') IN ('', 'Sale', 'Purchase', 'Both')
  AND COALESCE(json_extract(units_json, '$[2].DefaultUse'), '') IN ('', 'Sale', 'Purchase', 'Both')
  AND COALESCE(json_extract(units_json, '$[3].DefaultUse'), '') IN ('', 'Sale', 'Purchase', 'Both')
  AND COALESCE(json_extract(units_json, '$[4].DefaultUse'), '') IN ('', 'Sale', 'Purchase', 'Both');
-- @shoutech-migration 206_cost_center_accounts.sql 4DD96916129FE84D98C6F806B5428E37A7F6AF8AAA261EC6DF64438397323373 C3EAAEE8DA06D580409F0877C3C5E51A2F484BBCDE434C9CCE438EACA506DD7D C3EAAEE8DA06D580409F0877C3C5E51A2F484BBCDE434C9CCE438EACA506DD7D C3EAAEE8DA06D580409F0877C3C5E51A2F484BBCDE434C9CCE438EACA506DD7D
-- 206 - Man 2026-12-25: creating a cost center creates and links
-- its expense and revenue accounts in the chart of accounts.
-- The center remains the analytic dimension on journal lines;
-- these columns store the linked postable account codes.

-- @if-column-missing cost_centers.expense_account_code
ALTER TABLE cost_centers ADD COLUMN expense_account_code TEXT;

-- @if-column-missing cost_centers.revenue_account_code
ALTER TABLE cost_centers ADD COLUMN revenue_account_code TEXT;
-- @shoutech-migration 209_branch_cards_accounts.sql 7B20DB885F446EB0D1980EEA23AAD5893DBCA7D08BAACA6994EFEBAF9480B7AA 61ED35DCB546CFD4F0C7D49B8587AC486ADA9A7C87276F06C6DF7FC0E2E82AC9 61ED35DCB546CFD4F0C7D49B8587AC486ADA9A7C87276F06C6DF7FC0E2E82AC9 61ED35DCB546CFD4F0C7D49B8587AC486ADA9A7C87276F06C6DF7FC0E2E82AC9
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
    is_main INTEGER NOT NULL DEFAULT 0,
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
    is_active INTEGER NOT NULL DEFAULT 1,
    notes TEXT,
    is_deleted INTEGER NOT NULL DEFAULT 0,
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    updated_by TEXT,
    updated_at TEXT
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_branches_company_code
    ON branches(company_id, code) WHERE is_deleted = 0;
CREATE INDEX IF NOT EXISTS ix_branches_company_name
    ON branches(company_id, name_ar, name_en);
-- @shoutech-migration 198z_item_legacy_price_archive.sql 82F656BA0B7DE22AE4705241347842A8443767F65DEB551207D2DBB0FECC0B10 465143753BE67A62C08CC98433946C0C82EFDB05FA2742379A432990737B14CD 465143753BE67A62C08CC98433946C0C82EFDB05FA2742379A432990737B14CD 465143753BE67A62C08CC98433946C0C82EFDB05FA2742379A432990737B14CD
-- 198z - Legacy price archive (Man 2026-12-24 price deletions,
-- data-safety review 2026-12-25). Migrations 199/200/203 delete
-- the Usage and Customer-price unit fields and the Retail, Work,
-- Export, Online, Minimum, Approved, Distributor and Supplier
-- price types program-wide, including from the database. Applied
-- migrations are immutable, so this segment is named to sort
-- after 198 and before 199: on any database that has not yet
-- applied 199 it runs first and archives every non-empty deleted
-- value (item columns, units_json keys, deleted item_price_list
-- rows, remapped party price tiers) into legacy_price_archive
-- before 199/200/203 drop or rewrite them. Every insert is
-- column-guarded, so a database that already applied part of
-- 199/200/203 archives whatever still exists and skips the rest;
-- a fresh database archives nothing. The natural-key unique
-- index plus ON CONFLICT DO NOTHING makes a re-run a no-op.
-- Zero item-column/unit prices mean "not set" and are not
-- archived; deleted price-list rows are archived whole.

CREATE TABLE IF NOT EXISTS legacy_price_archive (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    company_id TEXT NOT NULL DEFAULT '',
    entity_kind TEXT NOT NULL,
    entity_code TEXT NOT NULL DEFAULT '',
    item_id INTEGER,
    unit TEXT NOT NULL DEFAULT '',
    price_kind TEXT NOT NULL,
    value NUMERIC,
    value_text TEXT,
    source_table TEXT NOT NULL DEFAULT '',
    source_migration TEXT NOT NULL,
    detail TEXT NOT NULL DEFAULT '',
    archived_at TEXT NOT NULL DEFAULT (datetime('now'))
);

CREATE UNIQUE INDEX IF NOT EXISTS ux_legacy_price_archive_natural
    ON legacy_price_archive(company_id, entity_kind, entity_code, unit,
                            price_kind, source_migration, detail);

INSERT INTO legacy_price_archive (company_id, entity_kind, entity_code, item_id, unit, price_kind,
     value, value_text, source_table, source_migration, detail)
SELECT i.company_id, 'item', i.code, i.item_id,
       COALESCE(NULLIF(json_extract(u.value, '$.UnitName'), ''),
                'unit' || (u.key + 1)),
       'Customer', CAST(json_extract(u.value, '$.PriceCustomer') AS NUMERIC), NULL,
       'items.units_json', '199_drop_unit_usage_customer_price.sql',
       'unit_index=' || u.key || '|key=PriceCustomer'
FROM items i, json_each(CASE WHEN i.units_json IS NOT NULL
        AND json_valid(i.units_json) AND json_type(i.units_json) = 'array'
        THEN i.units_json ELSE '[]' END) u
WHERE json_extract(u.value, '$.PriceCustomer') IS NOT NULL
  AND CAST(json_extract(u.value, '$.PriceCustomer') AS NUMERIC) <> 0
ON CONFLICT DO NOTHING;

INSERT INTO legacy_price_archive (company_id, entity_kind, entity_code, item_id, unit, price_kind,
     value, value_text, source_table, source_migration, detail)
SELECT i.company_id, 'item', i.code, i.item_id,
       COALESCE(NULLIF(json_extract(u.value, '$.UnitName'), ''),
                'unit' || (u.key + 1)),
       'Retail', CAST(json_extract(u.value, '$.PriceRetail') AS NUMERIC), NULL,
       'items.units_json', '200_customer_price_history.sql',
       'unit_index=' || u.key || '|key=PriceRetail'
FROM items i, json_each(CASE WHEN i.units_json IS NOT NULL
        AND json_valid(i.units_json) AND json_type(i.units_json) = 'array'
        THEN i.units_json ELSE '[]' END) u
WHERE json_extract(u.value, '$.PriceRetail') IS NOT NULL
  AND CAST(json_extract(u.value, '$.PriceRetail') AS NUMERIC) <> 0
ON CONFLICT DO NOTHING;

INSERT INTO legacy_price_archive (company_id, entity_kind, entity_code, item_id, unit, price_kind,
     value, value_text, source_table, source_migration, detail)
SELECT i.company_id, 'item', i.code, i.item_id,
       COALESCE(NULLIF(json_extract(u.value, '$.UnitName'), ''),
                'unit' || (u.key + 1)),
       'Work', CAST(json_extract(u.value, '$.PriceWork') AS NUMERIC), NULL,
       'items.units_json', '200_customer_price_history.sql',
       'unit_index=' || u.key || '|key=PriceWork'
FROM items i, json_each(CASE WHEN i.units_json IS NOT NULL
        AND json_valid(i.units_json) AND json_type(i.units_json) = 'array'
        THEN i.units_json ELSE '[]' END) u
WHERE json_extract(u.value, '$.PriceWork') IS NOT NULL
  AND CAST(json_extract(u.value, '$.PriceWork') AS NUMERIC) <> 0
ON CONFLICT DO NOTHING;

INSERT INTO legacy_price_archive (company_id, entity_kind, entity_code, item_id, unit, price_kind,
     value, value_text, source_table, source_migration, detail)
SELECT i.company_id, 'item', i.code, i.item_id,
       COALESCE(NULLIF(json_extract(u.value, '$.UnitName'), ''),
                'unit' || (u.key + 1)),
       'Export', CAST(json_extract(u.value, '$.PriceExport') AS NUMERIC), NULL,
       'items.units_json', '200_customer_price_history.sql',
       'unit_index=' || u.key || '|key=PriceExport'
FROM items i, json_each(CASE WHEN i.units_json IS NOT NULL
        AND json_valid(i.units_json) AND json_type(i.units_json) = 'array'
        THEN i.units_json ELSE '[]' END) u
WHERE json_extract(u.value, '$.PriceExport') IS NOT NULL
  AND CAST(json_extract(u.value, '$.PriceExport') AS NUMERIC) <> 0
ON CONFLICT DO NOTHING;

INSERT INTO legacy_price_archive (company_id, entity_kind, entity_code, item_id, unit, price_kind,
     value, value_text, source_table, source_migration, detail)
SELECT i.company_id, 'item', i.code, i.item_id,
       COALESCE(NULLIF(json_extract(u.value, '$.UnitName'), ''),
                'unit' || (u.key + 1)),
       'Online', CAST(json_extract(u.value, '$.PriceOnline') AS NUMERIC), NULL,
       'items.units_json', '200_customer_price_history.sql',
       'unit_index=' || u.key || '|key=PriceOnline'
FROM items i, json_each(CASE WHEN i.units_json IS NOT NULL
        AND json_valid(i.units_json) AND json_type(i.units_json) = 'array'
        THEN i.units_json ELSE '[]' END) u
WHERE json_extract(u.value, '$.PriceOnline') IS NOT NULL
  AND CAST(json_extract(u.value, '$.PriceOnline') AS NUMERIC) <> 0
ON CONFLICT DO NOTHING;

INSERT INTO legacy_price_archive (company_id, entity_kind, entity_code, item_id, unit, price_kind,
     value, value_text, source_table, source_migration, detail)
SELECT i.company_id, 'item', i.code, i.item_id,
       COALESCE(NULLIF(json_extract(u.value, '$.UnitName'), ''),
                'unit' || (u.key + 1)),
       'Minimum', CAST(json_extract(u.value, '$.PriceMin') AS NUMERIC), NULL,
       'items.units_json', '200_customer_price_history.sql',
       'unit_index=' || u.key || '|key=PriceMin'
FROM items i, json_each(CASE WHEN i.units_json IS NOT NULL
        AND json_valid(i.units_json) AND json_type(i.units_json) = 'array'
        THEN i.units_json ELSE '[]' END) u
WHERE json_extract(u.value, '$.PriceMin') IS NOT NULL
  AND CAST(json_extract(u.value, '$.PriceMin') AS NUMERIC) <> 0
ON CONFLICT DO NOTHING;

INSERT INTO legacy_price_archive (company_id, entity_kind, entity_code, item_id, unit, price_kind,
     value, value_text, source_table, source_migration, detail)
SELECT i.company_id, 'item', i.code, i.item_id,
       COALESCE(NULLIF(json_extract(u.value, '$.UnitName'), ''),
                'unit' || (u.key + 1)),
       'Approved', CAST(json_extract(u.value, '$.PriceApproved') AS NUMERIC), NULL,
       'items.units_json', '200_customer_price_history.sql',
       'unit_index=' || u.key || '|key=PriceApproved'
FROM items i, json_each(CASE WHEN i.units_json IS NOT NULL
        AND json_valid(i.units_json) AND json_type(i.units_json) = 'array'
        THEN i.units_json ELSE '[]' END) u
WHERE json_extract(u.value, '$.PriceApproved') IS NOT NULL
  AND CAST(json_extract(u.value, '$.PriceApproved') AS NUMERIC) <> 0
ON CONFLICT DO NOTHING;

INSERT INTO legacy_price_archive (company_id, entity_kind, entity_code, item_id, unit, price_kind,
     value, value_text, source_table, source_migration, detail)
SELECT i.company_id, 'item', i.code, i.item_id,
       COALESCE(NULLIF(json_extract(u.value, '$.UnitName'), ''),
                'unit' || (u.key + 1)),
       'Distributor', CAST(json_extract(u.value, '$.PriceDistributor') AS NUMERIC), NULL,
       'items.units_json', '203_last_sale_purchase_prices.sql',
       'unit_index=' || u.key || '|key=PriceDistributor'
FROM items i, json_each(CASE WHEN i.units_json IS NOT NULL
        AND json_valid(i.units_json) AND json_type(i.units_json) = 'array'
        THEN i.units_json ELSE '[]' END) u
WHERE json_extract(u.value, '$.PriceDistributor') IS NOT NULL
  AND CAST(json_extract(u.value, '$.PriceDistributor') AS NUMERIC) <> 0
ON CONFLICT DO NOTHING;

INSERT INTO legacy_price_archive (company_id, entity_kind, entity_code, item_id, unit, price_kind,
     value, value_text, source_table, source_migration, detail)
SELECT i.company_id, 'item', i.code, i.item_id,
       COALESCE(NULLIF(json_extract(u.value, '$.UnitName'), ''),
                'unit' || (u.key + 1)),
       'Supplier', CAST(json_extract(u.value, '$.PriceSupplier') AS NUMERIC), NULL,
       'items.units_json', '203_last_sale_purchase_prices.sql',
       'unit_index=' || u.key || '|key=PriceSupplier'
FROM items i, json_each(CASE WHEN i.units_json IS NOT NULL
        AND json_valid(i.units_json) AND json_type(i.units_json) = 'array'
        THEN i.units_json ELSE '[]' END) u
WHERE json_extract(u.value, '$.PriceSupplier') IS NOT NULL
  AND CAST(json_extract(u.value, '$.PriceSupplier') AS NUMERIC) <> 0
ON CONFLICT DO NOTHING;

INSERT INTO legacy_price_archive (company_id, entity_kind, entity_code, item_id, unit, price_kind,
     value, value_text, source_table, source_migration, detail)
SELECT i.company_id, 'item', i.code, i.item_id,
       COALESCE(NULLIF(json_extract(u.value, '$.UnitName'), ''),
                'unit' || (u.key + 1)),
       'Usage', NULL, CAST(json_extract(u.value, '$.Usage') AS TEXT),
       'items.units_json', '199_drop_unit_usage_customer_price.sql',
       'unit_index=' || u.key || '|key=Usage'
FROM items i, json_each(CASE WHEN i.units_json IS NOT NULL
        AND json_valid(i.units_json) AND json_type(i.units_json) = 'array'
        THEN i.units_json ELSE '[]' END) u
WHERE TRIM(COALESCE(CAST(json_extract(u.value, '$.Usage') AS TEXT), '')) <> ''
ON CONFLICT DO NOTHING;

-- @if-column-exists items.price_retail
INSERT INTO legacy_price_archive (company_id, entity_kind, entity_code, item_id, unit, price_kind,
     value, value_text, source_table, source_migration, detail)
SELECT company_id, 'item', code, item_id,
       COALESCE(NULLIF(unit1, ''), 'unit1'), 'Retail', price_retail, NULL,
       'items', '200_customer_price_history.sql', 'column=price_retail'
FROM items
WHERE price_retail IS NOT NULL AND price_retail <> 0
ON CONFLICT DO NOTHING;

-- @if-column-exists items.price_work
INSERT INTO legacy_price_archive (company_id, entity_kind, entity_code, item_id, unit, price_kind,
     value, value_text, source_table, source_migration, detail)
SELECT company_id, 'item', code, item_id,
       COALESCE(NULLIF(unit1, ''), 'unit1'), 'Work', price_work, NULL,
       'items', '200_customer_price_history.sql', 'column=price_work'
FROM items
WHERE price_work IS NOT NULL AND price_work <> 0
ON CONFLICT DO NOTHING;

-- @if-column-exists items.price_export
INSERT INTO legacy_price_archive (company_id, entity_kind, entity_code, item_id, unit, price_kind,
     value, value_text, source_table, source_migration, detail)
SELECT company_id, 'item', code, item_id,
       COALESCE(NULLIF(unit1, ''), 'unit1'), 'Export', price_export, NULL,
       'items', '200_customer_price_history.sql', 'column=price_export'
FROM items
WHERE price_export IS NOT NULL AND price_export <> 0
ON CONFLICT DO NOTHING;

-- @if-column-exists items.price_online
INSERT INTO legacy_price_archive (company_id, entity_kind, entity_code, item_id, unit, price_kind,
     value, value_text, source_table, source_migration, detail)
SELECT company_id, 'item', code, item_id,
       COALESCE(NULLIF(unit1, ''), 'unit1'), 'Online', price_online, NULL,
       'items', '200_customer_price_history.sql', 'column=price_online'
FROM items
WHERE price_online IS NOT NULL AND price_online <> 0
ON CONFLICT DO NOTHING;

-- @if-column-exists items.price_min
INSERT INTO legacy_price_archive (company_id, entity_kind, entity_code, item_id, unit, price_kind,
     value, value_text, source_table, source_migration, detail)
SELECT company_id, 'item', code, item_id,
       COALESCE(NULLIF(unit1, ''), 'unit1'), 'Minimum', price_min, NULL,
       'items', '200_customer_price_history.sql', 'column=price_min'
FROM items
WHERE price_min IS NOT NULL AND price_min <> 0
ON CONFLICT DO NOTHING;

-- @if-column-exists items.price_approved
INSERT INTO legacy_price_archive (company_id, entity_kind, entity_code, item_id, unit, price_kind,
     value, value_text, source_table, source_migration, detail)
SELECT company_id, 'item', code, item_id,
       COALESCE(NULLIF(unit1, ''), 'unit1'), 'Approved', price_approved, NULL,
       'items', '200_customer_price_history.sql', 'column=price_approved'
FROM items
WHERE price_approved IS NOT NULL AND price_approved <> 0
ON CONFLICT DO NOTHING;

-- @if-column-exists items.price_distributor
INSERT INTO legacy_price_archive (company_id, entity_kind, entity_code, item_id, unit, price_kind,
     value, value_text, source_table, source_migration, detail)
SELECT company_id, 'item', code, item_id,
       COALESCE(NULLIF(unit1, ''), 'unit1'), 'Distributor', price_distributor, NULL,
       'items', '203_last_sale_purchase_prices.sql', 'column=price_distributor'
FROM items
WHERE price_distributor IS NOT NULL AND price_distributor <> 0
ON CONFLICT DO NOTHING;

-- @if-column-exists items.price_supplier
INSERT INTO legacy_price_archive (company_id, entity_kind, entity_code, item_id, unit, price_kind,
     value, value_text, source_table, source_migration, detail)
SELECT company_id, 'item', code, item_id,
       COALESCE(NULLIF(unit1, ''), 'unit1'), 'Supplier', price_supplier, NULL,
       'items', '203_last_sale_purchase_prices.sql', 'column=price_supplier'
FROM items
WHERE price_supplier IS NOT NULL AND price_supplier <> 0
ON CONFLICT DO NOTHING;

-- @if-column-exists items.unit1_usage
INSERT INTO legacy_price_archive (company_id, entity_kind, entity_code, item_id, unit, price_kind,
     value, value_text, source_table, source_migration, detail)
SELECT company_id, 'item', code, item_id,
       COALESCE(NULLIF(unit1, ''), 'unit1'), 'Usage', NULL,
       unit1_usage, 'items',
       '199_drop_unit_usage_customer_price.sql', 'column=unit1_usage'
FROM items
WHERE TRIM(COALESCE(unit1_usage, '')) <> ''
ON CONFLICT DO NOTHING;

-- @if-column-exists items.unit2_usage
INSERT INTO legacy_price_archive (company_id, entity_kind, entity_code, item_id, unit, price_kind,
     value, value_text, source_table, source_migration, detail)
SELECT company_id, 'item', code, item_id,
       COALESCE(NULLIF(unit2, ''), 'unit2'), 'Usage', NULL,
       unit2_usage, 'items',
       '199_drop_unit_usage_customer_price.sql', 'column=unit2_usage'
FROM items
WHERE TRIM(COALESCE(unit2_usage, '')) <> ''
ON CONFLICT DO NOTHING;

-- @if-column-exists items.unit3_usage
INSERT INTO legacy_price_archive (company_id, entity_kind, entity_code, item_id, unit, price_kind,
     value, value_text, source_table, source_migration, detail)
SELECT company_id, 'item', code, item_id,
       COALESCE(NULLIF(unit3, ''), 'unit3'), 'Usage', NULL,
       unit3_usage, 'items',
       '199_drop_unit_usage_customer_price.sql', 'column=unit3_usage'
FROM items
WHERE TRIM(COALESCE(unit3_usage, '')) <> ''
ON CONFLICT DO NOTHING;

-- @if-column-exists items.unit4_usage
INSERT INTO legacy_price_archive (company_id, entity_kind, entity_code, item_id, unit, price_kind,
     value, value_text, source_table, source_migration, detail)
SELECT company_id, 'item', code, item_id,
       COALESCE(NULLIF(unit4, ''), 'unit4'), 'Usage', NULL,
       unit4_usage, 'items',
       '199_drop_unit_usage_customer_price.sql', 'column=unit4_usage'
FROM items
WHERE TRIM(COALESCE(unit4_usage, '')) <> ''
ON CONFLICT DO NOTHING;

-- @if-column-exists items.unit5_usage
INSERT INTO legacy_price_archive (company_id, entity_kind, entity_code, item_id, unit, price_kind,
     value, value_text, source_table, source_migration, detail)
SELECT company_id, 'item', code, item_id,
       COALESCE(NULLIF(unit5, ''), 'unit5'), 'Usage', NULL,
       unit5_usage, 'items',
       '199_drop_unit_usage_customer_price.sql', 'column=unit5_usage'
FROM items
WHERE TRIM(COALESCE(unit5_usage, '')) <> ''
ON CONFLICT DO NOTHING;

INSERT INTO legacy_price_archive (company_id, entity_kind, entity_code, item_id, unit, price_kind,
     value, value_text, source_table, source_migration, detail)
SELECT company_id, 'party', code, NULL, '', 'PriceTier', NULL,
       price_tier, 'parties', '200_customer_price_history.sql',
       'kind=' || kind || '|party_id=' || id
FROM parties
WHERE UPPER(TRIM(COALESCE(price_tier, ''))) IN ('RETAIL', 'EXPORT', 'ONLINE', 'LIST', 'WORK', 'APPROVED', 'MINIMUM', 'MIN')
ON CONFLICT DO NOTHING;

INSERT INTO legacy_price_archive (company_id, entity_kind, entity_code, item_id, unit, price_kind,
     value, value_text, source_table, source_migration, detail)
SELECT p.company_id, 'item_price_list', COALESCE(i.code, ''), p.item_id,
       COALESCE(p.unit_name, ''), p.price_level, p.price, NULL,
       'item_price_list', '200_customer_price_history.sql',
       'price_id=' || p.price_id || '|currency=' || COALESCE(p.currency, '')
           || '|valid_from=' || COALESCE(p.valid_from, '')
           || '|valid_to=' || COALESCE(p.valid_to, '')
FROM item_price_list p
LEFT JOIN items i ON i.item_id = p.item_id
WHERE UPPER(REPLACE(REPLACE(p.price_level, '-', ''), ' ', '')) IN ('RETAIL', 'WORK', 'EXPORT', 'ONLINE', 'MINIMUM', 'MIN', 'APPROVED')
ON CONFLICT DO NOTHING;

INSERT INTO legacy_price_archive (company_id, entity_kind, entity_code, item_id, unit, price_kind,
     value, value_text, source_table, source_migration, detail)
SELECT company_id, 'party', code, NULL, '', 'PriceTier', NULL,
       price_tier, 'parties', '203_last_sale_purchase_prices.sql',
       'kind=' || kind || '|party_id=' || id
FROM parties
WHERE UPPER(TRIM(COALESCE(price_tier, ''))) IN ('DISTRIBUTOR', 'SUPPLIER')
ON CONFLICT DO NOTHING;

INSERT INTO legacy_price_archive (company_id, entity_kind, entity_code, item_id, unit, price_kind,
     value, value_text, source_table, source_migration, detail)
SELECT p.company_id, 'item_price_list', COALESCE(i.code, ''), p.item_id,
       COALESCE(p.unit_name, ''), p.price_level, p.price, NULL,
       'item_price_list', '203_last_sale_purchase_prices.sql',
       'price_id=' || p.price_id || '|currency=' || COALESCE(p.currency, '')
           || '|valid_from=' || COALESCE(p.valid_from, '')
           || '|valid_to=' || COALESCE(p.valid_to, '')
FROM item_price_list p
LEFT JOIN items i ON i.item_id = p.item_id
WHERE UPPER(REPLACE(REPLACE(p.price_level, '-', ''), ' ', '')) IN ('DISTRIBUTOR', 'SUPPLIER')
ON CONFLICT DO NOTHING;
-- @shoutech-migration 224_phenix_p1_cards.sql 8233DDD8C35E01564AB9610FF65318F5BCD03A05F8D442EF64154EDFFC74EF3E A2A057A8A70D8096460D224BE73BC19EC4149FA8B1C695E13EFA1B06E3743669 A2A057A8A70D8096460D224BE73BC19EC4149FA8B1C695E13EFA1B06E3743669 A2A057A8A70D8096460D224BE73BC19EC4149FA8B1C695E13EFA1B06E3743669
-- 224 - Phenix P1 cards (2026-12-31): representative card fields +
-- invoice sales_rep_id FK (name snapshot kept), asset class card with
-- depreciation/account defaults, asset transfer log, asset branch/
-- cost-centre/custodian link, bulk-reprice batch + lines for atomic
-- apply/rollback audit. Additive only; existing rows keep defaults.
-- @if-column-missing sales_reps.gl_account_code
ALTER TABLE sales_reps ADD COLUMN gl_account_code TEXT;
-- @if-column-missing sales_reps.address
ALTER TABLE sales_reps ADD COLUMN address TEXT;
-- @if-column-missing sales_reps.email
ALTER TABLE sales_reps ADD COLUMN email TEXT;
-- @if-column-missing sales_reps.mobile
ALTER TABLE sales_reps ADD COLUMN mobile TEXT;
-- @if-column-missing sales_reps.commission_type
ALTER TABLE sales_reps ADD COLUMN commission_type TEXT NOT NULL DEFAULT 'Percent';
-- @if-column-missing sales_reps.branch_code
ALTER TABLE sales_reps ADD COLUMN branch_code TEXT;
-- @if-column-missing sales_reps.barcode
ALTER TABLE sales_reps ADD COLUMN barcode TEXT;
-- @if-column-missing sales_reps.currency_code
ALTER TABLE sales_reps ADD COLUMN currency_code TEXT;
-- @if-column-missing sales_reps.credit_limit
ALTER TABLE sales_reps ADD COLUMN credit_limit NUMERIC NOT NULL DEFAULT 0;
-- @if-column-missing sales_reps.linked_user_id
ALTER TABLE sales_reps ADD COLUMN linked_user_id TEXT;
-- @if-column-missing sales_reps.supervisor_id
ALTER TABLE sales_reps ADD COLUMN supervisor_id TEXT;
-- @if-column-missing sales_reps.cost_center_code
ALTER TABLE sales_reps ADD COLUMN cost_center_code TEXT;
-- @if-column-missing sales_documents.sales_rep_id
ALTER TABLE sales_documents ADD COLUMN sales_rep_id TEXT;
-- @if-column-missing purchase_documents.sales_rep_id
ALTER TABLE purchase_documents ADD COLUMN sales_rep_id TEXT;
-- @if-column-missing fixed_assets.asset_class_id
ALTER TABLE fixed_assets ADD COLUMN asset_class_id TEXT;
-- @if-column-missing fixed_assets.branch_code
ALTER TABLE fixed_assets ADD COLUMN branch_code TEXT;
-- @if-column-missing fixed_assets.cost_center_code
ALTER TABLE fixed_assets ADD COLUMN cost_center_code TEXT;
-- @if-column-missing fixed_assets.custodian
ALTER TABLE fixed_assets ADD COLUMN custodian TEXT;
CREATE INDEX IF NOT EXISTS ix_sales_documents_sales_rep ON sales_documents(company_id, sales_rep_id);
CREATE INDEX IF NOT EXISTS ix_purchase_documents_sales_rep ON purchase_documents(company_id, sales_rep_id);
CREATE INDEX IF NOT EXISTS ix_sales_reps_supervisor ON sales_reps(company_id, supervisor_id);
-- Backfill the FK from the free-text snapshot where it matches a rep
-- code or name in the same company; unmatched text stays snapshot-only.
UPDATE sales_documents SET sales_rep_id = (SELECT r.id FROM sales_reps r WHERE r.company_id = sales_documents.company_id AND r.is_deleted = 0 AND (r.code = sales_documents.sales_rep_name OR r.name_en = sales_documents.sales_rep_name OR r.name_ar = sales_documents.sales_rep_name) LIMIT 1) WHERE sales_rep_id IS NULL AND sales_rep_name IS NOT NULL AND sales_rep_name <> '';
UPDATE purchase_documents SET sales_rep_id = (SELECT r.id FROM sales_reps r WHERE r.company_id = purchase_documents.company_id AND r.is_deleted = 0 AND (r.code = purchase_documents.sales_rep_name OR r.name_en = purchase_documents.sales_rep_name OR r.name_ar = purchase_documents.sales_rep_name) LIMIT 1) WHERE sales_rep_id IS NULL AND sales_rep_name IS NOT NULL AND sales_rep_name <> '';
CREATE TABLE IF NOT EXISTS asset_classes (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    code TEXT NOT NULL,
    name_en TEXT NOT NULL,
    name_ar TEXT,
    depreciation_method TEXT NOT NULL DEFAULT 'StraightLine' CHECK (depreciation_method IN ('StraightLine','DecliningBalance')),
    useful_life_years INTEGER NOT NULL DEFAULT 5 CHECK (useful_life_years > 0),
    salvage_pct NUMERIC NOT NULL DEFAULT 0 CHECK (salvage_pct >= 0 AND salvage_pct <= 100),
    asset_account_code TEXT,
    accumulated_account_code TEXT,
    expense_account_code TEXT,
    is_active INTEGER NOT NULL DEFAULT 1,
    is_deleted INTEGER NOT NULL DEFAULT 0,
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    updated_by TEXT,
    updated_at TEXT
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_asset_classes_company_code ON asset_classes(company_id, code) WHERE is_deleted = 0;
CREATE TABLE IF NOT EXISTS asset_transfers (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    asset_id TEXT NOT NULL,
    transfer_date TEXT NOT NULL,
    from_location TEXT, to_location TEXT,
    from_branch_code TEXT, to_branch_code TEXT,
    from_cost_center_code TEXT, to_cost_center_code TEXT,
    from_custodian TEXT, to_custodian TEXT,
    notes TEXT,
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now'))
);
CREATE INDEX IF NOT EXISTS ix_asset_transfers_asset ON asset_transfers(company_id, asset_id, transfer_date);
CREATE TABLE IF NOT EXISTS reprice_batches (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    mode TEXT NOT NULL,
    value NUMERIC NOT NULL,
    round_step NUMERIC NOT NULL DEFAULT 0,
    price_field TEXT NOT NULL,
    scope TEXT NOT NULL DEFAULT '',
    status TEXT NOT NULL DEFAULT 'Applied' CHECK (status IN ('Applied','RolledBack')),
    applied_by TEXT NOT NULL,
    applied_at TEXT NOT NULL DEFAULT (datetime('now')),
    rolled_back_by TEXT,
    rolled_back_at TEXT
);
CREATE TABLE IF NOT EXISTS reprice_batch_lines (
    id TEXT PRIMARY KEY,
    batch_id TEXT NOT NULL,
    company_id TEXT NOT NULL,
    item_id INTEGER NOT NULL,
    item_code TEXT NOT NULL,
    price_field TEXT NOT NULL,
    old_price NUMERIC NOT NULL,
    new_price NUMERIC NOT NULL
);
CREATE INDEX IF NOT EXISTS ix_reprice_batch_lines_batch ON reprice_batch_lines(company_id, batch_id);
