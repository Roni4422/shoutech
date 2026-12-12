-- @shoutech-migration 014_core_runtime_schema.sql A4BE0B7B333937844F96825EC6F0BAEC8DBC74640750D5253817A2941BF76999 D1383791B8AE8C59521F56E9454E1657066C53AECAFE506C70A995CBE85C2110 D1383791B8AE8C59521F56E9454E1657066C53AECAFE506C70A995CBE85C2110 D1383791B8AE8C59521F56E9454E1657066C53AECAFE506C70A995CBE85C2110
-- These two lookup tables were historically created by Data.cs and were absent
-- from the ordered SQLite migration chain. They are now DBA-owned.
CREATE TABLE IF NOT EXISTS product_categories (
    category_id TEXT NOT NULL PRIMARY KEY,
    company_id TEXT NOT NULL,
    parent_category_id TEXT,
    category_code TEXT NOT NULL,
    category_name_ar TEXT NOT NULL,
    category_name_en TEXT,
    category_level INTEGER NOT NULL DEFAULT 1,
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
    UNIQUE(company_id, category_code),
    FOREIGN KEY(company_id) REFERENCES companies(company_id),
    FOREIGN KEY(parent_category_id) REFERENCES product_categories(category_id)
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
-- @shoutech-migration 018_material_group_items.sql 6D161B281AC0E662375C3AC9170EB74F3730462A36D392B3C38C0489801FC97A A7DD9CCBCB7FB48D5BA4186EBBDCF4D0ACB7ED0E4EA341E7EB0DE4704F07ED8E A7DD9CCBCB7FB48D5BA4186EBBDCF4D0ACB7ED0E4EA341E7EB0DE4704F07ED8E A7DD9CCBCB7FB48D5BA4186EBBDCF4D0ACB7ED0E4EA341E7EB0DE4704F07ED8E
-- Material-to-group membership is many-to-many. Group headers remain in material_groups.
CREATE TABLE IF NOT EXISTS material_group_items (
    company_id TEXT NOT NULL,
    group_id INTEGER NOT NULL,
    material_id INTEGER NOT NULL,
    created_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    created_by TEXT,
    PRIMARY KEY (company_id, group_id, material_id),
    FOREIGN KEY (group_id, company_id)
        REFERENCES material_groups(group_id, company_id)
        ON DELETE CASCADE,
    FOREIGN KEY (material_id, company_id)
        REFERENCES materials(material_id, company_id)
        ON DELETE CASCADE
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_material_groups_id_company
    ON material_groups(group_id, company_id);
CREATE UNIQUE INDEX IF NOT EXISTS ux_materials_id_company
    ON materials(material_id, company_id);
CREATE INDEX IF NOT EXISTS ix_material_group_items_material
    ON material_group_items(company_id, material_id);

INSERT OR IGNORE INTO material_group_items
    (company_id, group_id, material_id, created_at, created_by)
SELECT m.company_id, g.group_id, m.material_id, CURRENT_TIMESTAMP, m.created_by
FROM materials m
INNER JOIN material_groups g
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
-- @shoutech-migration 050_card_manufacturing_persistence.sql B1BD92ACD90420A3C84DFBAB0383AD8E0C4A43FC6D43AB697AB5548451F7B424 E2763868A84F988504AFDEE0BA14A471BD00AA9E929A268869E2D816BD49127B E2763868A84F988504AFDEE0BA14A471BD00AA9E929A268869E2D816BD49127B E2763868A84F988504AFDEE0BA14A471BD00AA9E929A268869E2D816BD49127B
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
    finished_material_id INTEGER,
    finished_material_code TEXT NOT NULL DEFAULT '',
    finished_material_name TEXT NOT NULL DEFAULT '',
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
    material_id INTEGER,
    material_code TEXT NOT NULL DEFAULT '',
    material_name TEXT NOT NULL DEFAULT '',
    unit_code TEXT NOT NULL DEFAULT '',
    quantity NUMERIC NOT NULL DEFAULT 0,
    unit_cost NUMERIC NOT NULL DEFAULT 0,
    total_cost NUMERIC NOT NULL DEFAULT 0,
    FOREIGN KEY(order_id) REFERENCES manufacturing_orders(order_id)
);
CREATE INDEX IF NOT EXISTS ix_manufacturing_order_lines_order
    ON manufacturing_order_lines(company_id, order_id, line_no);
-- @shoutech-migration 070_material_language_neutral_name.sql EECC3F40FBD41C6C43AACB26AE25B01F5ABAAD73BA2B462ACCF8A6B098F03561 9BF6E4C0B5307FEE9FC713B68E26E74BEEF5FDD77F6C82BECEE775D53664F579 9BF6E4C0B5307FEE9FC713B68E26E74BEEF5FDD77F6C82BECEE775D53664F579 3CA05677FFD4386A5097FF0166DEEB216A11F35076676A095B14D1B1DA109F6E 88C25E26A7A114EA1F344D364DAF804D7636715D93502AFFB174497EB7B88B06 EF0BC6BDD2BE34C1F886366CF545E0ED2FEB6788E18A1868A639C50CBAE4FFC6 EF52AE12ECB6FDBD600A45F692B1A663EAB46709FAE2FA44CAE5639CBEB8FE37 9BF6E4C0B5307FEE9FC713B68E26E74BEEF5FDD77F6C82BECEE775D53664F579
-- Material names are stored in one language-neutral column (materials.name).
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
-- @shoutech-migration 127_material_name_is_language_neutral.sql EECC3F40FBD41C6C43AACB26AE25B01F5ABAAD73BA2B462ACCF8A6B098F03561 9BF6E4C0B5307FEE9FC713B68E26E74BEEF5FDD77F6C82BECEE775D53664F579 9BF6E4C0B5307FEE9FC713B68E26E74BEEF5FDD77F6C82BECEE775D53664F579 4AB13F7F7008A56EB6464C9BF280B630E9EAD8DA3A21C6632B40BD3365AC26D6 7269E2EC731D34D5EDB63D676945038D795F39FC253B858C825CD1ECB3A23ED6 9BF6E4C0B5307FEE9FC713B68E26E74BEEF5FDD77F6C82BECEE775D53664F579
-- Material names are stored in one language-neutral column (materials.name).
-- Fresh databases receive this definition from the inventory base schema.
-- Legacy development databases are intentionally discarded; no compatibility migration is required.
-- @shoutech-migration 129_product_category_language_neutral_name.sql ED99B57B9D5E20A4AC439667A543109B3A0227C223D6059FDD30DC7177BCEC75 53FA2AC37CD8A4EA68F69F4C623EBA59B782DE0B1050EDD2FECF13ADBDB418A4 53FA2AC37CD8A4EA68F69F4C623EBA59B782DE0B1050EDD2FECF13ADBDB418A4 38F4BD654A2D3D193E02BCDA5949821574793D1BB0764A186EF012BADEF8858F 3CC70968CFDEB6F2BCF93A4550C0200225A53A96B0269AFCE4D74B6F96D79613 3CC70968CFDEB6F2BCF93A4550C0200225A53A96B0269AFCE4D74B6F96D79613 53FA2AC37CD8A4EA68F69F4C623EBA59B782DE0B1050EDD2FECF13ADBDB418A4
-- Product category names are user-language data, not separate Arabic/English fields.
-- Preserve the existing Arabic value when present; otherwise retain the English value.
ALTER TABLE product_categories RENAME COLUMN category_name_ar TO name;
UPDATE product_categories
SET name = category_name_en
WHERE TRIM(COALESCE(name, '')) = ''
  AND TRIM(COALESCE(category_name_en, '')) <> '';
-- The recycle-bin audit triggers snapshot every column, so they still
-- reference category_name_en; drop them before the column drop.
-- RecycleBinSvc recreates them against the neutral schema.
DROP TRIGGER IF EXISTS trg_audit_soft_delete_product_categories;
DROP TRIGGER IF EXISTS trg_audit_hard_delete_product_categories;
ALTER TABLE product_categories DROP COLUMN category_name_en;
-- @shoutech-migration 143_party_address_structure.sql B17E78806733D993F49D9B18BB66F4691333A1B28F6E568E0C02FFADB83720DD 26520B10DD6D64A65D688A0D917E8FD51EC52FB72BCBF6EC8F57EBB2B7604847 26520B10DD6D64A65D688A0D917E8FD51EC52FB72BCBF6EC8F57EBB2B7604847 26520B10DD6D64A65D688A0D917E8FD51EC52FB72BCBF6EC8F57EBB2B7604847
-- 143 - Structured party address for e-invoicing (SQLite): Saudi
-- standard invoices require the buyer building number (4 digits) and
-- district; party_addresses gains both columns.
ALTER TABLE party_addresses ADD COLUMN building_no TEXT;
ALTER TABLE party_addresses ADD COLUMN district TEXT;
-- @shoutech-migration 160_material_class_names.sql C6012C5799C83E2F5FD9D9BF2C7876455093CA963E4B4C4B707DAE10C40C8990 9C0C8237EA1EB2282811D2B20D71DB4642B9C30CBF03A1B4FEF41784CC9D5CEB 9C0C8237EA1EB2282811D2B20D71DB4642B9C30CBF03A1B4FEF41784CC9D5CEB 9C0C8237EA1EB2282811D2B20D71DB4642B9C30CBF03A1B4FEF41784CC9D5CEB
-- Rename inventory concepts to the approved compact identifiers.
-- Development schema reset is accepted; these renames establish the canonical schema.
ALTER TABLE materials RENAME TO cls;
ALTER TABLE material_attributes RENAME TO cls_attributes;
ALTER TABLE material_extra_barcodes RENAME TO cls_extra_barcodes;
ALTER TABLE material_price_list RENAME TO cls_price_list;
ALTER TABLE material_suppliers RENAME TO cls_suppliers;
ALTER TABLE material_stock_balances RENAME TO cls_stock_balances;
ALTER TABLE material_stock_movements RENAME TO cls_stock_movements;
ALTER TABLE material_groups RENAME TO itm_grp;
ALTER TABLE material_group_sequences RENAME TO itm_grp_sequences;
ALTER TABLE material_group_items RENAME TO itm_grp_cls;
ALTER TABLE group_promotion_rules RENAME TO itm_grp_promo_rule;
ALTER TABLE product_categories RENAME TO cls_cat;

ALTER TABLE cls RENAME COLUMN material_id TO cls_id;
ALTER TABLE cls RENAME COLUMN group_code TO itm_grp_code;
ALTER TABLE cls_attributes RENAME COLUMN material_id TO cls_id;
ALTER TABLE cls_extra_barcodes RENAME COLUMN material_id TO cls_id;
ALTER TABLE cls_price_list RENAME COLUMN material_id TO cls_id;
ALTER TABLE cls_suppliers RENAME COLUMN material_id TO cls_id;
ALTER TABLE cls_stock_balances RENAME COLUMN material_id TO cls_id;
ALTER TABLE cls_stock_movements RENAME COLUMN material_id TO cls_id;

ALTER TABLE itm_grp RENAME COLUMN group_id TO itm_grp_id;
ALTER TABLE itm_grp RENAME COLUMN group_code TO itm_grp_code;
ALTER TABLE itm_grp_cls RENAME COLUMN group_id TO itm_grp_id;
ALTER TABLE itm_grp_cls RENAME COLUMN material_id TO cls_id;
ALTER TABLE itm_grp_promo_rule RENAME COLUMN group_id TO itm_grp_id;
ALTER TABLE itm_grp_promo_rule RENAME COLUMN gift_material_code TO gift_cls_code;
ALTER TABLE cls_cat RENAME COLUMN category_id TO cls_cat_id;
ALTER TABLE cls_cat RENAME COLUMN parent_category_id TO parent_cls_cat_id;
ALTER TABLE itm_grp DROP COLUMN parent_code;
ALTER TABLE customer_prices RENAME COLUMN material_code TO cls_code;

ALTER TABLE stock_cost_layers RENAME COLUMN material_id TO cls_id;
ALTER TABLE stock_revaluation_jobs RENAME COLUMN material_id TO cls_id;
ALTER TABLE stock_batches RENAME COLUMN material_id TO cls_id;
ALTER TABLE stock_serials RENAME COLUMN material_id TO cls_id;
ALTER TABLE stock_revaluation_job_lines RENAME COLUMN material_id TO cls_id;
ALTER TABLE stock_reservations RENAME COLUMN material_id TO cls_id;
ALTER TABLE quality_inspections RENAME COLUMN material_id TO cls_id;
ALTER TABLE quality_alerts RENAME COLUMN material_id TO cls_id;
ALTER TABLE pos_held_bill_lines RENAME COLUMN material_id TO cls_id;
ALTER TABLE pos_cart_draft_lines RENAME COLUMN material_id TO cls_id;
ALTER TABLE purchase_receipt_invoice_matches RENAME COLUMN material_id TO cls_id;
ALTER TABLE purchase_return_line_allocations RENAME COLUMN material_id TO cls_id;
ALTER TABLE purchase_receipt_return_line_allocations RENAME COLUMN material_id TO cls_id;
ALTER TABLE purchase_landed_cost_allocations RENAME COLUMN material_id TO cls_id;
ALTER TABLE purchase_landed_cost_stock_adjustments RENAME COLUMN material_id TO cls_id;
ALTER TABLE crm_opportunity_items RENAME COLUMN material_id TO cls_id;
ALTER TABLE sales_picking_lines RENAME COLUMN material_id TO cls_id;
ALTER TABLE sco_commission_policies RENAME COLUMN material_id TO cls_id;
ALTER TABLE spr_price_overrides RENAME COLUMN material_id TO cls_id;
ALTER TABLE sct_contract_lines RENAME COLUMN material_id TO cls_id;
ALTER TABLE swa_warranties RENAME COLUMN material_id TO cls_id;
ALTER TABLE sales_document_lines RENAME COLUMN material_id TO cls_id;
ALTER TABLE purchase_document_lines RENAME COLUMN material_id TO cls_id;
ALTER TABLE manufacturing_orders RENAME COLUMN finished_material_id TO finished_cls_id;
ALTER TABLE manufacturing_orders RENAME COLUMN finished_material_code TO finished_cls_code;
ALTER TABLE manufacturing_orders RENAME COLUMN finished_material_name TO finished_cls_name;
ALTER TABLE manufacturing_order_lines RENAME COLUMN material_id TO cls_id;

ALTER TABLE stock_reservations RENAME COLUMN material_code TO cls_code;
ALTER TABLE mfg_boms RENAME COLUMN material_code TO cls_code;
ALTER TABLE mfg_boms RENAME COLUMN material_name TO cls_name;
ALTER TABLE mfg_planned_orders RENAME COLUMN material_code TO cls_code;
ALTER TABLE mfg_planned_orders RENAME COLUMN material_name TO cls_name;
ALTER TABLE mfg_purchase_suggestions RENAME COLUMN material_code TO cls_code;
ALTER TABLE mfg_purchase_suggestions RENAME COLUMN material_name TO cls_name;
ALTER TABLE pos_held_bill_lines RENAME COLUMN material_code TO cls_code;
ALTER TABLE pos_cart_draft_lines RENAME COLUMN material_code TO cls_code;
ALTER TABLE crm_opportunity_items RENAME COLUMN material_code TO cls_code;
ALTER TABLE sales_picking_lines RENAME COLUMN material_code TO cls_code;
ALTER TABLE sco_commission_policies RENAME COLUMN material_group_code TO itm_grp_code;
ALTER TABLE spr_price_overrides RENAME COLUMN material_code TO cls_code;
ALTER TABLE sct_contract_lines RENAME COLUMN material_code TO cls_code;
ALTER TABLE swa_warranties RENAME COLUMN material_code TO cls_code;
ALTER TABLE sales_document_lines RENAME COLUMN material_code TO cls_code;
ALTER TABLE purchase_document_lines RENAME COLUMN material_code TO cls_code;
ALTER TABLE manufacturing_order_lines RENAME COLUMN material_code TO cls_code;
ALTER TABLE manufacturing_order_lines RENAME COLUMN material_name TO cls_name;

DROP INDEX IF EXISTS ux_material_groups_id_company;
CREATE UNIQUE INDEX ux_itm_grp_id_company ON itm_grp(itm_grp_id, company_id);
DROP INDEX IF EXISTS ux_materials_id_company;
CREATE UNIQUE INDEX ux_cls_id_company ON cls(cls_id, company_id);
DROP INDEX IF EXISTS ix_material_group_items_material;
CREATE INDEX ix_itm_grp_cls_cls ON itm_grp_cls(company_id, cls_id);
DROP INDEX IF EXISTS ix_materials_code;
CREATE INDEX ix_cls_code ON cls(company_id, code);
DROP INDEX IF EXISTS ix_materials_group;
CREATE INDEX ix_cls_itm_grp ON cls(company_id, itm_grp_code);
DROP INDEX IF EXISTS ix_material_stock_balances_wh_mat;
CREATE INDEX ix_cls_stock_balances_wh_cls ON cls_stock_balances(company_id, warehouse_id, cls_id) WHERE is_deleted = 0;
DROP INDEX IF EXISTS ix_material_stock_movements_wh_mat_date;
CREATE INDEX ix_cls_stock_movements_wh_cls_date ON cls_stock_movements(company_id, warehouse_id, cls_id, movement_date);
DROP INDEX IF EXISTS ux_material_groups_company_card;
CREATE UNIQUE INDEX ux_itm_grp_company_card ON itm_grp(company_id, card_no);
DROP INDEX IF EXISTS ix_stock_batches_material;
CREATE INDEX ix_stock_batches_cls ON stock_batches(company_id, cls_id, is_deleted);
DROP INDEX IF EXISTS ix_stock_serials_material_status;
CREATE INDEX ix_stock_serials_cls_status ON stock_serials(company_id, cls_id, status, is_deleted);
DROP INDEX IF EXISTS ix_sct_lines_material;
CREATE INDEX ix_sct_lines_cls ON sct_contract_lines(company_id, cls_id) WHERE is_deleted = 0;
DROP INDEX IF EXISTS ix_group_promotion_rules_match;
CREATE INDEX ix_itm_grp_promo_rule_match ON itm_grp_promo_rule(company_id, itm_grp_id, is_active, is_deleted, priority, valid_from, valid_to);
DROP INDEX IF EXISTS ix_group_promotion_rules_customer;
CREATE INDEX ix_itm_grp_promo_rule_customer ON itm_grp_promo_rule(company_id, customer_code, is_active, is_deleted);
DROP INDEX IF EXISTS ix_quality_inspections_material;
CREATE INDEX ix_quality_inspections_cls ON quality_inspections(company_id, cls_id, status) WHERE is_deleted = 0;
DROP INDEX IF EXISTS ux_mfg_boms_company_material_version;
CREATE UNIQUE INDEX ux_mfg_boms_company_cls_version ON mfg_boms(company_id, cls_code, version) WHERE is_deleted = 0;
DROP INDEX IF EXISTS ix_mfg_boms_company_material;
CREATE INDEX ix_mfg_boms_company_cls ON mfg_boms(company_id, cls_code, is_active, is_default) WHERE is_deleted = 0;
DROP INDEX IF EXISTS ix_lc_stock_adj_material;
CREATE INDEX ix_lc_stock_adj_cls ON purchase_landed_cost_stock_adjustments(company_id, cls_id, warehouse_id, created_at);
DROP INDEX IF EXISTS ux_customer_prices_company_party_material;
CREATE UNIQUE INDEX ux_customer_prices_company_party_cls ON customer_prices(company_id, party_code, cls_code) WHERE is_deleted = 0;
-- @shoutech-migration 161_inventory_schema_compatibility.sql 436580716D829ED27C71B22D68CB9C96EE87A271EDACEF67AB087C3BA6969B9F 73880BDCA3E4130646E6D1584A7FF95F297C0EB05A13A394113FA38BC9D7D597 73880BDCA3E4130646E6D1584A7FF95F297C0EB05A13A394113FA38BC9D7D597 73880BDCA3E4130646E6D1584A7FF95F297C0EB05A13A394113FA38BC9D7D597
-- Restore the legacy inventory identifiers until all application SQL is migrated.
-- This forward-only compatibility step preserves existing rows and keeps older builds operational.
ALTER TABLE itm_grp ADD COLUMN parent_code TEXT;
ALTER TABLE cls RENAME COLUMN cls_id TO material_id;
ALTER TABLE cls RENAME COLUMN itm_grp_code TO group_code;
ALTER TABLE cls_attributes RENAME COLUMN cls_id TO material_id;
ALTER TABLE cls_extra_barcodes RENAME COLUMN cls_id TO material_id;
ALTER TABLE cls_price_list RENAME COLUMN cls_id TO material_id;
ALTER TABLE cls_suppliers RENAME COLUMN cls_id TO material_id;
ALTER TABLE cls_stock_balances RENAME COLUMN cls_id TO material_id;
ALTER TABLE cls_stock_movements RENAME COLUMN cls_id TO material_id;
ALTER TABLE itm_grp RENAME COLUMN itm_grp_id TO group_id;
ALTER TABLE itm_grp RENAME COLUMN itm_grp_code TO group_code;
ALTER TABLE itm_grp_cls RENAME COLUMN itm_grp_id TO group_id;
ALTER TABLE itm_grp_cls RENAME COLUMN cls_id TO material_id;
ALTER TABLE itm_grp_promo_rule RENAME COLUMN itm_grp_id TO group_id;
ALTER TABLE itm_grp_promo_rule RENAME COLUMN gift_cls_code TO gift_material_code;
ALTER TABLE cls_cat RENAME COLUMN cls_cat_id TO category_id;
ALTER TABLE cls_cat RENAME COLUMN parent_cls_cat_id TO parent_category_id;
ALTER TABLE customer_prices RENAME COLUMN cls_code TO material_code;
ALTER TABLE stock_cost_layers RENAME COLUMN cls_id TO material_id;
ALTER TABLE stock_revaluation_jobs RENAME COLUMN cls_id TO material_id;
ALTER TABLE stock_batches RENAME COLUMN cls_id TO material_id;
ALTER TABLE stock_serials RENAME COLUMN cls_id TO material_id;
ALTER TABLE stock_revaluation_job_lines RENAME COLUMN cls_id TO material_id;
ALTER TABLE stock_reservations RENAME COLUMN cls_id TO material_id;
ALTER TABLE stock_reservations RENAME COLUMN cls_code TO material_code;
ALTER TABLE quality_inspections RENAME COLUMN cls_id TO material_id;
ALTER TABLE quality_alerts RENAME COLUMN cls_id TO material_id;
ALTER TABLE pos_held_bill_lines RENAME COLUMN cls_id TO material_id;
ALTER TABLE pos_held_bill_lines RENAME COLUMN cls_code TO material_code;
ALTER TABLE pos_cart_draft_lines RENAME COLUMN cls_id TO material_id;
ALTER TABLE pos_cart_draft_lines RENAME COLUMN cls_code TO material_code;
ALTER TABLE purchase_receipt_invoice_matches RENAME COLUMN cls_id TO material_id;
ALTER TABLE purchase_return_line_allocations RENAME COLUMN cls_id TO material_id;
ALTER TABLE purchase_receipt_return_line_allocations RENAME COLUMN cls_id TO material_id;
ALTER TABLE purchase_landed_cost_allocations RENAME COLUMN cls_id TO material_id;
ALTER TABLE purchase_landed_cost_stock_adjustments RENAME COLUMN cls_id TO material_id;
ALTER TABLE crm_opportunity_items RENAME COLUMN cls_id TO material_id;
ALTER TABLE crm_opportunity_items RENAME COLUMN cls_code TO material_code;
ALTER TABLE sales_picking_lines RENAME COLUMN cls_id TO material_id;
ALTER TABLE sales_picking_lines RENAME COLUMN cls_code TO material_code;
ALTER TABLE sco_commission_policies RENAME COLUMN cls_id TO material_id;
ALTER TABLE sco_commission_policies RENAME COLUMN itm_grp_code TO material_group_code;
ALTER TABLE spr_price_overrides RENAME COLUMN cls_id TO material_id;
ALTER TABLE spr_price_overrides RENAME COLUMN cls_code TO material_code;
ALTER TABLE sct_contract_lines RENAME COLUMN cls_id TO material_id;
ALTER TABLE sct_contract_lines RENAME COLUMN cls_code TO material_code;
ALTER TABLE swa_warranties RENAME COLUMN cls_id TO material_id;
ALTER TABLE swa_warranties RENAME COLUMN cls_code TO material_code;
ALTER TABLE sales_document_lines RENAME COLUMN cls_id TO material_id;
ALTER TABLE sales_document_lines RENAME COLUMN cls_code TO material_code;
ALTER TABLE purchase_document_lines RENAME COLUMN cls_id TO material_id;
ALTER TABLE purchase_document_lines RENAME COLUMN cls_code TO material_code;
ALTER TABLE manufacturing_orders RENAME COLUMN finished_cls_id TO finished_material_id;
ALTER TABLE manufacturing_orders RENAME COLUMN finished_cls_code TO finished_material_code;
ALTER TABLE manufacturing_orders RENAME COLUMN finished_cls_name TO finished_material_name;
ALTER TABLE manufacturing_order_lines RENAME COLUMN cls_id TO material_id;
ALTER TABLE manufacturing_order_lines RENAME COLUMN cls_code TO material_code;
ALTER TABLE manufacturing_order_lines RENAME COLUMN cls_name TO material_name;
ALTER TABLE mfg_boms RENAME COLUMN cls_code TO material_code;
ALTER TABLE mfg_boms RENAME COLUMN cls_name TO material_name;
ALTER TABLE mfg_planned_orders RENAME COLUMN cls_code TO material_code;
ALTER TABLE mfg_planned_orders RENAME COLUMN cls_name TO material_name;
ALTER TABLE mfg_purchase_suggestions RENAME COLUMN cls_code TO material_code;
ALTER TABLE mfg_purchase_suggestions RENAME COLUMN cls_name TO material_name;
ALTER TABLE cls RENAME TO materials;
ALTER TABLE cls_attributes RENAME TO material_attributes;
ALTER TABLE cls_extra_barcodes RENAME TO material_extra_barcodes;
ALTER TABLE cls_price_list RENAME TO material_price_list;
ALTER TABLE cls_suppliers RENAME TO material_suppliers;
ALTER TABLE cls_stock_balances RENAME TO material_stock_balances;
ALTER TABLE cls_stock_movements RENAME TO material_stock_movements;
ALTER TABLE itm_grp RENAME TO material_groups;
ALTER TABLE itm_grp_sequences RENAME TO material_group_sequences;
ALTER TABLE itm_grp_cls RENAME TO material_group_items;
ALTER TABLE itm_grp_promo_rule RENAME TO group_promotion_rules;
ALTER TABLE cls_cat RENAME TO product_categories;
