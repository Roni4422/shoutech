-- @shoutech-migration 017_catalogs.sql 13BC2677E5C8501677C65FA91440F5E0BCE564C38CF30B7698B6FE97DE463CA8 B25D4A763BC42E2A19B1C476EBDC784CFD6F94CAE123E1A982FA5D55C6491AE8 B25D4A763BC42E2A19B1C476EBDC784CFD6F94CAE123E1A982FA5D55C6491AE8 F7C336FEBB0B9478FBC293E1A9801840E925FB4018C4C33E41FFEAB7EBADA47A
-- PostgreSQL counterpart of sqlite/014_core_runtime_schema.sql.
-- These lookup tables are DBA-owned and must not be bootstrapped by Data.cs.
CREATE TABLE IF NOT EXISTS product_categories (
    category_id TEXT PRIMARY KEY,
    company_id UUID NOT NULL,
    parent_category_id TEXT,
    category_code TEXT NOT NULL,
    category_name TEXT NOT NULL,
    category_name_en TEXT,
    category_level INTEGER NOT NULL DEFAULT 1,
    icon_path TEXT,
    image_path TEXT,
    is_active INTEGER NOT NULL DEFAULT 1,
    is_deleted INTEGER NOT NULL DEFAULT 0,
    deleted_at TIMESTAMPTZ,
    deleted_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT CURRENT_TIMESTAMP,
    created_by TEXT,
    modified_at TIMESTAMPTZ,
    modified_by TEXT,
    UNIQUE(company_id, category_code),
    FOREIGN KEY(company_id) REFERENCES companies(company_id),
    FOREIGN KEY(parent_category_id) REFERENCES product_categories(category_id)
);

CREATE TABLE IF NOT EXISTS brands (
    brand_id TEXT PRIMARY KEY,
    company_id UUID NOT NULL,
    brand_code TEXT NOT NULL,
    brand_name TEXT NOT NULL,
    brand_name_en TEXT,
    logo_path TEXT,
    website TEXT,
    description TEXT,
    is_active INTEGER NOT NULL DEFAULT 1,
    is_deleted INTEGER NOT NULL DEFAULT 0,
    deleted_at TIMESTAMPTZ,
    deleted_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT CURRENT_TIMESTAMP,
    created_by TEXT,
    modified_at TIMESTAMPTZ,
    modified_by TEXT,
    UNIQUE(company_id, brand_code),
    FOREIGN KEY(company_id) REFERENCES companies(company_id)
);
-- @shoutech-migration 018_material_group_items.sql 822F1A213929524CB35914665476DD341BD38A77F00355F9EEAD913CBA96814B 675873BB2D3710DD9B77751C335DFD14469543DE639C8449E0C75BB1C330A3D8 675873BB2D3710DD9B77751C335DFD14469543DE639C8449E0C75BB1C330A3D8 675873BB2D3710DD9B77751C335DFD14469543DE639C8449E0C75BB1C330A3D8
-- Material-to-group membership is many-to-many. Group headers remain in material_groups.
CREATE UNIQUE INDEX IF NOT EXISTS ux_material_groups_id_company
    ON material_groups(group_id, company_id);
CREATE UNIQUE INDEX IF NOT EXISTS ux_materials_id_company
    ON materials(material_id, company_id);
CREATE TABLE IF NOT EXISTS material_group_items (
    company_id TEXT NOT NULL,
    group_id BIGINT NOT NULL,
    material_id BIGINT NOT NULL,
    created_at TIMESTAMPTZ NOT NULL DEFAULT CURRENT_TIMESTAMP,
    created_by TEXT,
    PRIMARY KEY (company_id, group_id, material_id),
    FOREIGN KEY (group_id, company_id)
        REFERENCES material_groups(group_id, company_id)
        ON DELETE CASCADE,
    FOREIGN KEY (material_id, company_id)
        REFERENCES materials(material_id, company_id)
        ON DELETE CASCADE
);
CREATE INDEX IF NOT EXISTS ix_material_group_items_material
    ON material_group_items(company_id, material_id);

INSERT INTO material_group_items
    (company_id, group_id, material_id, created_at, created_by)
SELECT m.company_id, g.group_id, m.material_id, CURRENT_TIMESTAMP, m.created_by
FROM materials m
INNER JOIN material_groups g
    ON g.company_id = m.company_id
   AND g.group_code = m.group_code
WHERE COALESCE(m.group_code, '') <> ''
  AND COALESCE(m.is_deleted, FALSE) = FALSE
  AND COALESCE(g.is_deleted, 0) = 0
ON CONFLICT (company_id, group_id, material_id) DO NOTHING;
-- @shoutech-migration 031_master_cards.sql 438565BE2E6C7BBAEF9690D9D4D8E6C897E00C283EF629C2C8111C758B14DD28 353A993C09A5A3DE84B5D7901B5A69CC938E32F30454D37EF05B3CB99997EAD9 353A993C09A5A3DE84B5D7901B5A69CC938E32F30454D37EF05B3CB99997EAD9 52CEE3E65CBC76B56F2DC580040EA3225A696232411909A1D432AFB255F8D9C0
-- PostgreSQL counterpart of sqlite/031_master_cards.sql (Master Cards module:
-- cost centers + allocations, banks, currencies + rates, parties + groups,
-- sales reps + groups). Runtime services must not create tables.

CREATE TABLE IF NOT EXISTS cost_centers (
    id uuid PRIMARY KEY,
    company_id TEXT NOT NULL,
    code TEXT NOT NULL,
    name_en TEXT NOT NULL,
    name TEXT,
    parent_id uuid REFERENCES cost_centers(id),
    is_group BOOLEAN NOT NULL DEFAULT FALSE,
    level INTEGER NOT NULL DEFAULT 0,
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    notes TEXT,
    is_deleted BOOLEAN NOT NULL DEFAULT FALSE,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_by TEXT,
    updated_at TIMESTAMPTZ
);

CREATE UNIQUE INDEX IF NOT EXISTS ux_cost_centers_company_code
    ON cost_centers(company_id, code) WHERE is_deleted = FALSE;

CREATE INDEX IF NOT EXISTS ix_cost_centers_parent
    ON cost_centers(company_id, parent_id);

CREATE TABLE IF NOT EXISTS cost_center_allocations (
    id uuid PRIMARY KEY,
    company_id TEXT NOT NULL,
    main_cost_center_id uuid NOT NULL REFERENCES cost_centers(id),
    valid_from TEXT NOT NULL,
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    is_deleted BOOLEAN NOT NULL DEFAULT FALSE,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_by TEXT,
    updated_at TIMESTAMPTZ
);

CREATE INDEX IF NOT EXISTS ix_cost_center_allocations_main
    ON cost_center_allocations(company_id, main_cost_center_id);

CREATE TABLE IF NOT EXISTS cost_center_allocation_lines (
    id uuid PRIMARY KEY,
    allocation_id uuid NOT NULL REFERENCES cost_center_allocations(id),
    cost_center_id uuid NOT NULL REFERENCES cost_centers(id),
    percentage REAL NOT NULL CHECK (percentage > 0 AND percentage <= 100)
);

CREATE INDEX IF NOT EXISTS ix_cost_center_allocation_lines_allocation
    ON cost_center_allocation_lines(allocation_id);

CREATE TABLE IF NOT EXISTS banks (
    id uuid PRIMARY KEY,
    company_id TEXT NOT NULL,
    code TEXT NOT NULL,
    name_en TEXT NOT NULL,
    name TEXT,
    branch_name TEXT,
    account_no TEXT,
    iban TEXT,
    currency_code TEXT NOT NULL DEFAULT 'SAR',
    gl_account_code TEXT,
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    notes TEXT,
    is_deleted BOOLEAN NOT NULL DEFAULT FALSE,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_by TEXT,
    updated_at TIMESTAMPTZ
);

CREATE UNIQUE INDEX IF NOT EXISTS ux_banks_company_code
    ON banks(company_id, code) WHERE is_deleted = FALSE;

CREATE TABLE IF NOT EXISTS currencies (
    id uuid PRIMARY KEY,
    company_id TEXT NOT NULL,
    code TEXT NOT NULL,
    name_en TEXT NOT NULL,
    name TEXT,
    symbol TEXT,
    fraction_name TEXT,
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    is_deleted BOOLEAN NOT NULL DEFAULT FALSE,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_by TEXT,
    updated_at TIMESTAMPTZ
);

CREATE UNIQUE INDEX IF NOT EXISTS ux_currencies_company_code
    ON currencies(company_id, code) WHERE is_deleted = FALSE;

CREATE TABLE IF NOT EXISTS currency_rates (
    id uuid PRIMARY KEY,
    company_id TEXT NOT NULL,
    currency_code TEXT NOT NULL,
    rate_date TEXT NOT NULL,
    rate REAL NOT NULL CHECK (rate > 0),
    min_rate REAL,
    max_rate REAL,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_by TEXT,
    updated_at TIMESTAMPTZ
);

CREATE INDEX IF NOT EXISTS ix_currency_rates_company_currency_date
    ON currency_rates(company_id, currency_code, rate_date);

CREATE TABLE IF NOT EXISTS party_groups (
    id uuid PRIMARY KEY,
    company_id TEXT NOT NULL,
    kind TEXT NOT NULL CHECK (kind IN ('C','S')),
    code TEXT NOT NULL,
    name_en TEXT NOT NULL,
    name TEXT,
    parent_id uuid REFERENCES party_groups(id),
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    is_deleted BOOLEAN NOT NULL DEFAULT FALSE,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_by TEXT,
    updated_at TIMESTAMPTZ
);

CREATE UNIQUE INDEX IF NOT EXISTS ux_party_groups_company_kind_code
    ON party_groups(company_id, kind, code) WHERE is_deleted = FALSE;

CREATE TABLE IF NOT EXISTS parties (
    id uuid PRIMARY KEY,
    company_id TEXT NOT NULL,
    kind TEXT NOT NULL CHECK (kind IN ('C','S')),
    code TEXT NOT NULL,
    name_en TEXT NOT NULL,
    name TEXT,
    party_group_id uuid REFERENCES party_groups(id),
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
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    notes TEXT,
    is_deleted BOOLEAN NOT NULL DEFAULT FALSE,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_by TEXT,
    updated_at TIMESTAMPTZ
);

CREATE UNIQUE INDEX IF NOT EXISTS ux_parties_company_kind_code
    ON parties(company_id, kind, code) WHERE is_deleted = FALSE;

CREATE INDEX IF NOT EXISTS ix_parties_group
    ON parties(company_id, party_group_id);

CREATE TABLE IF NOT EXISTS sales_rep_groups (
    id uuid PRIMARY KEY,
    company_id TEXT NOT NULL,
    code TEXT NOT NULL,
    name_en TEXT NOT NULL,
    name TEXT,
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    is_deleted BOOLEAN NOT NULL DEFAULT FALSE,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_by TEXT,
    updated_at TIMESTAMPTZ
);

CREATE UNIQUE INDEX IF NOT EXISTS ux_sales_rep_groups_company_code
    ON sales_rep_groups(company_id, code) WHERE is_deleted = FALSE;

CREATE TABLE IF NOT EXISTS sales_reps (
    id uuid PRIMARY KEY,
    company_id TEXT NOT NULL,
    code TEXT NOT NULL,
    name_en TEXT NOT NULL,
    name TEXT,
    phone TEXT,
    commission_pct REAL NOT NULL DEFAULT 0,
    target_amount REAL NOT NULL DEFAULT 0,
    group_id uuid REFERENCES sales_rep_groups(id),
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    is_deleted BOOLEAN NOT NULL DEFAULT FALSE,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_by TEXT,
    updated_at TIMESTAMPTZ
);

CREATE UNIQUE INDEX IF NOT EXISTS ux_sales_reps_company_code
    ON sales_reps(company_id, code) WHERE is_deleted = FALSE;
-- @shoutech-migration 050_card_manufacturing_persistence.sql 105230A490772CB84710FFFF842C0FE42CBF3A698ADB718DC6A83D42ECA794F8 175F57661DAF5E17409AE9F4A011A38366F008D83F0B1204CCE5E50305AB106E 175F57661DAF5E17409AE9F4A011A38366F008D83F0B1204CCE5E50305AB106E 061B6DC522616BD1CB39923F21687BEBC06A476A5259F60A1DF528EDC4B27920 68BD3ACA8D76150C3777B6E1B84464F9E19B839C8D5A7BF23769ADAA9497EA80 A7C40C26A514FD51B42AE90C224A12B5720CFE88E0B18620F5935A6E2EFD9318 C83ABD0253978DA204146CA93BB540995C603CA9FEAE58C3D87BC1B16C369EBC E495653A55260778C4D66C1F01BD7DB9B2FF5E9CF417EA9DD7FD3E2E6DCF3AB3 EE11CD79EEDA6A9A1E44EB7D52AEBC8D49FA5D30F79187E5CC2D29DD346971F6 89AABA5DF759F9D8DB97249DD70DA9D5619EC6908823DD5A53A022B81E8F1EA1
-- PostgreSQL counterpart of sqlite/050_card_manufacturing_persistence.sql.
-- Creates the master-data tables the card windows (CstCard, BnkCard,
-- CurCard, RepCard) and the manufacturing order window (MfgWin) write to.
-- customers/suppliers were already referenced by TaxSvc.ResolveParty,
-- RptQuery balances/aging and the export/recycle-bin catalogues but were
-- never created by any migration; this migration closes that schema gap.
-- is_deleted/is_active stay INT so the shared application SQL
-- (is_deleted = 0) works unchanged on both providers, matching the
-- commercial-document tables in 012_commercial_documents.sql.

CREATE TABLE IF NOT EXISTS customers (
    customer_id BIGSERIAL PRIMARY KEY,
    company_id TEXT NOT NULL,
    customer_code TEXT NOT NULL,
    customer_name TEXT NOT NULL,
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
    is_active INT NOT NULL DEFAULT 1,
    is_deleted INT NOT NULL DEFAULT 0,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_by TEXT,
    updated_at TIMESTAMPTZ,
    deleted_at TIMESTAMPTZ,
    deleted_by TEXT
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_customers_company_code
    ON customers(company_id, customer_code) WHERE is_deleted = 0;
CREATE INDEX IF NOT EXISTS ix_customers_company_name
    ON customers(company_id, customer_name);

CREATE TABLE IF NOT EXISTS suppliers (
    supplier_id BIGSERIAL PRIMARY KEY,
    company_id TEXT NOT NULL,
    supplier_code TEXT NOT NULL,
    supplier_name TEXT NOT NULL,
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
    is_active INT NOT NULL DEFAULT 1,
    is_deleted INT NOT NULL DEFAULT 0,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_by TEXT,
    updated_at TIMESTAMPTZ,
    deleted_at TIMESTAMPTZ,
    deleted_by TEXT
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_suppliers_company_code
    ON suppliers(company_id, supplier_code) WHERE is_deleted = 0;
CREATE INDEX IF NOT EXISTS ix_suppliers_company_name
    ON suppliers(company_id, supplier_name);

CREATE TABLE IF NOT EXISTS bank_accounts (
    bank_id BIGSERIAL PRIMARY KEY,
    company_id TEXT NOT NULL,
    bank_code TEXT NOT NULL,
    bank_name TEXT NOT NULL,
    branch TEXT NOT NULL DEFAULT '',
    account_no TEXT NOT NULL DEFAULT '',
    iban TEXT NOT NULL DEFAULT '',
    currency_code TEXT NOT NULL DEFAULT 'SAR',
    gl_account_code TEXT NOT NULL DEFAULT '',
    is_active INT NOT NULL DEFAULT 1,
    is_deleted INT NOT NULL DEFAULT 0,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_by TEXT,
    updated_at TIMESTAMPTZ,
    deleted_at TIMESTAMPTZ,
    deleted_by TEXT
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_bank_accounts_company_code
    ON bank_accounts(company_id, bank_code) WHERE is_deleted = 0;

CREATE TABLE IF NOT EXISTS currencies (
    currency_id BIGSERIAL PRIMARY KEY,
    company_id TEXT NOT NULL,
    currency_code TEXT NOT NULL,
    currency_name TEXT NOT NULL DEFAULT '',
    currency_name_en TEXT NOT NULL DEFAULT '',
    symbol TEXT NOT NULL DEFAULT '',
    fraction_name TEXT NOT NULL DEFAULT '',
    exchange_rate NUMERIC NOT NULL DEFAULT 1,
    min_rate NUMERIC NOT NULL DEFAULT 0,
    max_rate NUMERIC NOT NULL DEFAULT 0,
    is_active INT NOT NULL DEFAULT 1,
    is_deleted INT NOT NULL DEFAULT 0,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_by TEXT,
    updated_at TIMESTAMPTZ,
    deleted_at TIMESTAMPTZ,
    deleted_by TEXT
);
-- Migration 031 owns the canonical currencies table (code/is_deleted).
-- Migration 050 must not index the legacy column names from its retired
-- duplicate table definition.
CREATE UNIQUE INDEX IF NOT EXISTS ux_currencies_company_code
    ON currencies(company_id, code)
    WHERE is_deleted = FALSE;

CREATE TABLE IF NOT EXISTS currency_rates (
    rate_id BIGSERIAL PRIMARY KEY,
    company_id TEXT NOT NULL,
    currency_code TEXT NOT NULL,
    rate_date TEXT NOT NULL,
    rate NUMERIC NOT NULL DEFAULT 0,
    buy_rate NUMERIC NOT NULL DEFAULT 0,
    sell_rate NUMERIC NOT NULL DEFAULT 0,
    notes TEXT NOT NULL DEFAULT '',
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now()
);
CREATE INDEX IF NOT EXISTS ix_currency_rates_lookup
    ON currency_rates(company_id, currency_code, rate_date);

CREATE TABLE IF NOT EXISTS sales_reps (
    rep_id BIGSERIAL PRIMARY KEY,
    company_id TEXT NOT NULL,
    rep_code TEXT NOT NULL,
    rep_name TEXT NOT NULL,
    phone TEXT NOT NULL DEFAULT '',
    commission_percent NUMERIC NOT NULL DEFAULT 0,
    monthly_target NUMERIC NOT NULL DEFAULT 0,
    is_active INT NOT NULL DEFAULT 1,
    is_deleted INT NOT NULL DEFAULT 0,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_by TEXT,
    updated_at TIMESTAMPTZ,
    deleted_at TIMESTAMPTZ,
    deleted_by TEXT
);
-- Migration 031 owns the canonical sales_reps table (code/is_deleted BOOLEAN).
CREATE UNIQUE INDEX IF NOT EXISTS ux_sales_reps_company_code
    ON sales_reps(company_id, code) WHERE is_deleted = FALSE;

CREATE TABLE IF NOT EXISTS sales_rep_targets (
    target_id BIGSERIAL PRIMARY KEY,
    company_id TEXT NOT NULL,
    rep_id BIGINT NOT NULL,
    period TEXT NOT NULL,
    target_amount NUMERIC NOT NULL DEFAULT 0,
    actual_sales NUMERIC NOT NULL DEFAULT 0,
    commission_earned NUMERIC NOT NULL DEFAULT 0,
    status TEXT NOT NULL DEFAULT '',
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_by TEXT,
    updated_at TIMESTAMPTZ,
    UNIQUE(company_id, rep_id, period)
);
CREATE INDEX IF NOT EXISTS ix_sales_rep_targets_rep
    ON sales_rep_targets(company_id, rep_id, period);

CREATE TABLE IF NOT EXISTS manufacturing_orders (
    order_id BIGSERIAL PRIMARY KEY,
    company_id TEXT NOT NULL,
    order_no TEXT NOT NULL,
    order_date TEXT NOT NULL,
    finished_material_id BIGINT,
    finished_material_code TEXT NOT NULL DEFAULT '',
    finished_material_name TEXT NOT NULL DEFAULT '',
    quantity NUMERIC NOT NULL DEFAULT 0 CHECK (quantity >= 0),
    unit_code TEXT NOT NULL DEFAULT '',
    warehouse_id BIGINT,
    warehouse_code TEXT NOT NULL DEFAULT '',
    overhead_cost NUMERIC NOT NULL DEFAULT 0,
    total_cost NUMERIC NOT NULL DEFAULT 0,
    unit_cost NUMERIC NOT NULL DEFAULT 0,
    status TEXT NOT NULL DEFAULT 'Draft' CHECK (status IN ('Draft','Posted','Cancelled')),
    is_deleted INT NOT NULL DEFAULT 0,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_by TEXT,
    updated_at TIMESTAMPTZ,
    deleted_at TIMESTAMPTZ,
    deleted_by TEXT
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_manufacturing_orders_company_no
    ON manufacturing_orders(company_id, order_no) WHERE is_deleted = 0;

CREATE TABLE IF NOT EXISTS manufacturing_order_lines (
    line_id BIGSERIAL PRIMARY KEY,
    company_id TEXT NOT NULL,
    order_id BIGINT NOT NULL REFERENCES manufacturing_orders(order_id),
    line_no INTEGER NOT NULL,
    material_id BIGINT,
    material_code TEXT NOT NULL DEFAULT '',
    material_name TEXT NOT NULL DEFAULT '',
    unit_code TEXT NOT NULL DEFAULT '',
    quantity NUMERIC NOT NULL DEFAULT 0,
    unit_cost NUMERIC NOT NULL DEFAULT 0,
    total_cost NUMERIC NOT NULL DEFAULT 0
);
CREATE INDEX IF NOT EXISTS ix_manufacturing_order_lines_order
    ON manufacturing_order_lines(company_id, order_id, line_no);
-- @shoutech-migration 070_material_language_neutral_name.sql EECC3F40FBD41C6C43AACB26AE25B01F5ABAAD73BA2B462ACCF8A6B098F03561 9BF6E4C0B5307FEE9FC713B68E26E74BEEF5FDD77F6C82BECEE775D53664F579 9BF6E4C0B5307FEE9FC713B68E26E74BEEF5FDD77F6C82BECEE775D53664F579 3E7C66495FBAADED80A996215DF2FA1A4A59AFB6957DBD034CAC723D2EC28148 B6D50AA45BBC8297C0B2046927A5CEA42FF44857A7F71B3F2B1F001014A2744F 9BF6E4C0B5307FEE9FC713B68E26E74BEEF5FDD77F6C82BECEE775D53664F579
-- Material names are stored in one language-neutral column (materials.name).
-- Fresh databases receive this definition from the inventory base schema.
-- Legacy development databases are intentionally discarded; no compatibility migration is required.
-- @shoutech-migration 095_party_structure.sql 073D28C1CF4508E2789714CC6CD2DBB87909D4D9D4943A50EC219CBF44B08CA0 4ADC04D3F372F23622050296B82A02D7020AE29D9EABA278450225B0462DAFE2 4ADC04D3F372F23622050296B82A02D7020AE29D9EABA278450225B0462DAFE2 C8AB0852CC7F6A835453D78C676E6F53A7C9A5123E2B27401D39789A32BAF4B2 DF8363467946E2680DE0446AD578CEBDDD3BBF01AD62D14524B7B38FA36C1932 7DE918B4DE7BF95CF91ABDA619E967F1B67B48AD8E304A158168D37BD0A47A1C
-- ============================================================================
-- 095 - Customer management completion (PostgreSQL)
-- Mirror of sqlite/095_party_structure.sql: party contacts/addresses/
-- branches, party header additions (default currency, risk class,
-- blacklist, opening-balance marker), sales_documents.due_date, the
-- credit_overrides audit table, and the SALES.CREDIT.OVERRIDE seed.
-- Idempotent: CREATE TABLE IF NOT EXISTS, ADD COLUMN IF NOT EXISTS,
-- permission upsert ON CONFLICT.
-- ============================================================================

CREATE TABLE IF NOT EXISTS party_contacts (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    party_id UUID NOT NULL REFERENCES parties(id),
    name TEXT NOT NULL,
    role TEXT,
    phone TEXT,
    mobile TEXT,
    email TEXT,
    is_primary BOOLEAN NOT NULL DEFAULT false,
    is_active BOOLEAN NOT NULL DEFAULT true,
    notes TEXT,
    is_deleted BOOLEAN NOT NULL DEFAULT false,
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT (now()::text),
    updated_by TEXT,
    updated_at TEXT
);

CREATE INDEX IF NOT EXISTS ix_party_contacts_party
    ON party_contacts(company_id, party_id) WHERE is_deleted = false;

CREATE TABLE IF NOT EXISTS party_addresses (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    party_id UUID NOT NULL REFERENCES parties(id),
    kind TEXT NOT NULL DEFAULT 'Delivery' CHECK (kind IN ('Delivery','Billing','Other')),
    city TEXT,
    country TEXT,
    postal_code TEXT,
    address TEXT,
    is_default BOOLEAN NOT NULL DEFAULT false,
    is_active BOOLEAN NOT NULL DEFAULT true,
    notes TEXT,
    is_deleted BOOLEAN NOT NULL DEFAULT false,
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT (now()::text),
    updated_by TEXT,
    updated_at TEXT
);

CREATE INDEX IF NOT EXISTS ix_party_addresses_party
    ON party_addresses(company_id, party_id) WHERE is_deleted = false;

CREATE TABLE IF NOT EXISTS party_branches (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    party_id UUID NOT NULL REFERENCES parties(id),
    name TEXT NOT NULL,
    address TEXT,
    phone TEXT,
    is_active BOOLEAN NOT NULL DEFAULT true,
    notes TEXT,
    is_deleted BOOLEAN NOT NULL DEFAULT false,
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT (now()::text),
    updated_by TEXT,
    updated_at TEXT
);

CREATE INDEX IF NOT EXISTS ix_party_branches_party
    ON party_branches(company_id, party_id) WHERE is_deleted = false;

CREATE TABLE IF NOT EXISTS credit_overrides (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    party_kind TEXT NOT NULL,
    party_id BIGINT NOT NULL,
    doc_kind TEXT,
    doc_no TEXT,
    current_balance NUMERIC NOT NULL DEFAULT 0,
    document_amount NUMERIC NOT NULL DEFAULT 0,
    credit_limit NUMERIC NOT NULL DEFAULT 0,
    actor TEXT NOT NULL,
    created_at TEXT NOT NULL DEFAULT (now()::text)
);

CREATE INDEX IF NOT EXISTS ix_credit_overrides_party
    ON credit_overrides(company_id, party_kind, party_id);

ALTER TABLE parties ADD COLUMN IF NOT EXISTS default_currency TEXT;
ALTER TABLE parties ADD COLUMN IF NOT EXISTS risk_class TEXT;
ALTER TABLE parties ADD COLUMN IF NOT EXISTS is_blacklisted BOOLEAN NOT NULL DEFAULT false;
ALTER TABLE parties ADD COLUMN IF NOT EXISTS blacklist_reason TEXT;
ALTER TABLE parties ADD COLUMN IF NOT EXISTS blacklisted_at TEXT;
ALTER TABLE parties ADD COLUMN IF NOT EXISTS blacklisted_by TEXT;
ALTER TABLE parties ADD COLUMN IF NOT EXISTS opening_balance_amount NUMERIC;
ALTER TABLE parties ADD COLUMN IF NOT EXISTS opening_balance_date TEXT;
ALTER TABLE parties ADD COLUMN IF NOT EXISTS opening_journal_id TEXT;

ALTER TABLE sales_documents ADD COLUMN IF NOT EXISTS due_date TEXT;

INSERT INTO permissions
    (permission_code, permission_name, group_code, feature_code, operation_code,
     name, name_en, description, display_order, is_sensitive)
VALUES
    ('SALES.CREDIT.OVERRIDE', 'Sales - Override Credit Limit',
     'SALES', 'CREDIT', 'OVERRIDE',
     'المبيعات - تجاوز حد الائتمان',
     'Sales - Override Credit Limit',
     'Post a sales document past the party credit limit; every override is audited', 344, true)
ON CONFLICT(permission_code) DO UPDATE SET
    permission_name=EXCLUDED.permission_name,
    group_code=EXCLUDED.group_code,
    feature_code=EXCLUDED.feature_code,
    operation_code=EXCLUDED.operation_code,
    name=EXCLUDED.name,
    name_en=EXCLUDED.name_en,
    description=EXCLUDED.description,
    display_order=EXCLUDED.display_order,
    is_sensitive=EXCLUDED.is_sensitive,
    is_active=true;

INSERT INTO role_permissions(role_id, permission_id)
SELECT r.role_id, p.permission_id
FROM roles r CROSS JOIN permissions p
WHERE r.role_code='ROLE_ADMINISTRATOR' AND r.is_active=true AND p.is_active=true
  AND p.permission_code='SALES.CREDIT.OVERRIDE'
ON CONFLICT DO NOTHING;
-- @shoutech-migration 117_label_designs.sql C1F84E97278CFCD61840F02EDEC2DF78C63EBB0A3D1605C0FA81A958FFF8444D 972EE05EB7B4F588A1F7A105FF158575E9D44635E2331582301305C512435992 972EE05EB7B4F588A1F7A105FF158575E9D44635E2331582301305C512435992 972EE05EB7B4F588A1F7A105FF158575E9D44635E2331582301305C512435992
-- 117 - Barcode Designer store (services phase B4).
-- See the SQLite companion for the design note. Flag columns are
-- INTEGER (0/1): the app filters IsDeleted = 0 / IsDefault = 1 on
-- both providers.

CREATE TABLE IF NOT EXISTS label_designs (
    DesignID INTEGER GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
    CompanyID TEXT NOT NULL,
    DesignName TEXT NOT NULL,
    IsDefault INTEGER NOT NULL DEFAULT 0,
    PayloadJson TEXT NOT NULL,
    IsDeleted INTEGER NOT NULL DEFAULT 0,
    CreatedBy TEXT,
    UpdatedBy TEXT,
    CreatedAt TIMESTAMP NOT NULL DEFAULT NOW(),
    UpdatedAt TIMESTAMP,
    DeletedAt TIMESTAMP,
    DeletedBy TEXT
);

CREATE INDEX IF NOT EXISTS ix_label_designs_company
    ON label_designs(CompanyID, IsDeleted);
-- @shoutech-migration 121_uom_names.sql 066A42679221382580CA7F07C21A1E26718EC056E2448A70A6DFBE36890DE518 FCAD883B8896CDEC4793EFA2F9BF1232131312F699B93FAC488BEE1533FAF981 FCAD883B8896CDEC4793EFA2F9BF1232131312F699B93FAC488BEE1533FAF981 87C39F23CC8BDD42EA0A8DA5E2524A098AD5F39827C7E05EC1F91FF05928EE88
-- 121 - Unit-of-measure names (R4 study outcome). units_of_measure
-- carried only uom_code since migration 001; every benchmark names
-- its units, and the definition editor should too. Additive:
-- all existing consumers key on uom_code and are untouched.

-- @if-column-missing units_of_measure.name_en
ALTER TABLE units_of_measure ADD COLUMN name_en TEXT;
-- @if-column-missing units_of_measure.name
ALTER TABLE units_of_measure ADD COLUMN name TEXT;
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
-- @shoutech-migration 127_material_name_is_language_neutral.sql EECC3F40FBD41C6C43AACB26AE25B01F5ABAAD73BA2B462ACCF8A6B098F03561 9BF6E4C0B5307FEE9FC713B68E26E74BEEF5FDD77F6C82BECEE775D53664F579 9BF6E4C0B5307FEE9FC713B68E26E74BEEF5FDD77F6C82BECEE775D53664F579 34AEF2D5941572C8234F9B27FD839BA05CE484E2468FBB09D72AAE52EDF9B54B 4840FEA1E90208BA0DA62F9CE9940AF0A75D28839031568B38CEA0420EC28288 9BF6E4C0B5307FEE9FC713B68E26E74BEEF5FDD77F6C82BECEE775D53664F579
-- Material names are stored in one language-neutral column (materials.name).
-- Fresh databases receive this definition from the inventory base schema.
-- Legacy development databases are intentionally discarded; no compatibility migration is required.
-- @shoutech-migration 129_product_category_language_neutral_name.sql DB3EB79A55C4975C101DFD98533D706B557BF8B8FF5349D3CC7846D6DDAF33BE 08A138E8FA20175B14DC46A3E36494363F3C2605A5AB5B694E650329A2F31609 08A138E8FA20175B14DC46A3E36494363F3C2605A5AB5B694E650329A2F31609 B248679EFA7C758634801D072441A8C21E6C0AD2335A057EEEA96669FB5E825A
-- Product category names are user-language data, not separate Arabic/English fields.
-- Preserve the existing Arabic value when present; otherwise retain the English value.
ALTER TABLE product_categories RENAME COLUMN category_name TO name;
UPDATE product_categories
SET name = category_name_en
WHERE BTRIM(COALESCE(name, '')) = ''
  AND BTRIM(COALESCE(category_name_en, '')) <> '';
ALTER TABLE product_categories DROP COLUMN category_name_en;
-- @shoutech-migration 143_party_address_structure.sql 9A052ADE609F390C6EC7CC59AC4BA7F8B9B868BA3CC24B2724E65E82784FD986 10506E33409DE5982212785284B3EBBA4AFCE57AEC4450CFB8EB57C8251C04D2 10506E33409DE5982212785284B3EBBA4AFCE57AEC4450CFB8EB57C8251C04D2 10506E33409DE5982212785284B3EBBA4AFCE57AEC4450CFB8EB57C8251C04D2
-- 143 - Structured party address for e-invoicing (PostgreSQL): Saudi
-- standard invoices require the buyer building number (4 digits) and
-- district; party_addresses gains both columns.
ALTER TABLE party_addresses ADD COLUMN IF NOT EXISTS building_no TEXT;
ALTER TABLE party_addresses ADD COLUMN IF NOT EXISTS district TEXT;
-- @shoutech-migration 160_material_class_names.sql 4661B61429D4140BF8B3FEB04D1A304F2B8DE8A09CF80506C06FBB0DC56CE313 8F24877B1C65BA286613270CE7F11A9C39878949792E7911A6A808A0EBCBBCFD AB76BA6F89CF886D3715EA163CA427075BE9225AD058567612DB10DC0720271F D5B253915B5C4FF1AE6795F2E52B5430B2D865C781BEEE470566303472D591BB A0F87EEF35075915DA3245EACECA49F990125DFFA492D517EE8CD755D46966B4 B875CDAA6B72A31335071F26B0E1E9604514B8D19EEF51AF993700DA24F538F6 CCEF7478488657F10F0B80EA66E1BBDE85AD0E1D543CEEBFDE08337F7A151C1F 5308C0C7B25EF9D842F442F4539757016C5C3056765688C0D79AE938D19B605F 5308C0C7B25EF9D842F442F4539757016C5C3056765688C0D79AE938D19B605F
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
DO $migration$
BEGIN
    IF to_regclass('group_promotion_rules') IS NOT NULL THEN
        IF to_regclass('itm_grp_promo_rule') IS NULL THEN
            ALTER TABLE group_promotion_rules RENAME TO itm_grp_promo_rule;
        ELSE
            INSERT INTO itm_grp_promo_rule
                (id, company_id, itm_grp_id, title, offer_type, discount_pct, min_qty,
                 gift_cls_code, gift_qty, customer_code, valid_from, valid_to, priority,
                 is_active, is_deleted, created_by, created_at, updated_by, updated_at)
            SELECT id, company_id, group_id, title, offer_type, discount_pct, min_qty,
                   gift_material_code, gift_qty, customer_code,
                   normalized.normalized_from,
                   CASE WHEN normalized.normalized_to > normalized.normalized_from
                        THEN normalized.normalized_to ELSE '9999-12-31T23:59:59' END,
                   priority, is_active, is_deleted, created_by, created_at, updated_by, updated_at
            FROM (
                SELECT legacy.*,
                       CASE
                           WHEN valid_from ~ '^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}'
                               THEN left(valid_from, 19)
                           WHEN valid_from ~ '^[0-9]{4}-[0-9]{2}-[0-9]{2}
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
DO $migration$
BEGIN
    IF EXISTS (SELECT 1 FROM information_schema.columns WHERE table_schema = current_schema() AND table_name = 'itm_grp_promo_rule' AND column_name = 'group_id') THEN
        ALTER TABLE itm_grp_promo_rule RENAME COLUMN group_id TO itm_grp_id;
    END IF;
    IF EXISTS (SELECT 1 FROM information_schema.columns WHERE table_schema = current_schema() AND table_name = 'itm_grp_promo_rule' AND column_name = 'gift_material_code') THEN
        ALTER TABLE itm_grp_promo_rule RENAME COLUMN gift_material_code TO gift_cls_code;
    END IF;
END
$migration$;
ALTER TABLE cls_cat RENAME COLUMN category_id TO cls_cat_id;
ALTER TABLE cls_cat RENAME COLUMN parent_category_id TO parent_cls_cat_id;
ALTER TABLE itm_grp DROP COLUMN IF EXISTS parent_code;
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

DO $migration$
BEGIN
    IF to_regclass('ux_material_groups_id_company') IS NOT NULL AND to_regclass('ux_itm_grp_id_company') IS NULL THEN
        ALTER INDEX ux_material_groups_id_company RENAME TO ux_itm_grp_id_company;
    END IF;
    IF to_regclass('ux_materials_id_company') IS NOT NULL AND to_regclass('ux_cls_id_company') IS NULL THEN
        ALTER INDEX ux_materials_id_company RENAME TO ux_cls_id_company;
    END IF;
END
$migration$;
DROP INDEX IF EXISTS ix_material_group_items_material;
CREATE INDEX IF NOT EXISTS ix_itm_grp_cls_cls ON itm_grp_cls(company_id, cls_id);
DROP INDEX IF EXISTS ix_materials_code;
CREATE INDEX IF NOT EXISTS ix_cls_code ON cls(company_id, code);
DROP INDEX IF EXISTS ix_materials_group;
CREATE INDEX IF NOT EXISTS ix_cls_itm_grp ON cls(company_id, itm_grp_code);
DROP INDEX IF EXISTS ix_material_stock_balances_wh_mat;
CREATE INDEX IF NOT EXISTS ix_cls_stock_balances_wh_cls ON cls_stock_balances(company_id, warehouse_id, cls_id) WHERE is_deleted = FALSE;
DROP INDEX IF EXISTS ix_material_stock_movements_wh_mat_date;
CREATE INDEX IF NOT EXISTS ix_cls_stock_movements_wh_cls_date ON cls_stock_movements(company_id, warehouse_id, cls_id, movement_date);
DROP INDEX IF EXISTS ux_material_groups_company_card;
CREATE UNIQUE INDEX IF NOT EXISTS ux_itm_grp_company_card ON itm_grp(company_id, card_no);
DROP INDEX IF EXISTS ix_stock_batches_material;
CREATE INDEX IF NOT EXISTS ix_stock_batches_cls ON stock_batches(company_id, cls_id, is_deleted);
DROP INDEX IF EXISTS ix_stock_serials_material_status;
CREATE INDEX IF NOT EXISTS ix_stock_serials_cls_status ON stock_serials(company_id, cls_id, status, is_deleted);
DROP INDEX IF EXISTS ix_sct_lines_material;
CREATE INDEX IF NOT EXISTS ix_sct_lines_cls ON sct_contract_lines(company_id, cls_id) WHERE is_deleted = FALSE;
DROP INDEX IF EXISTS ix_group_promotion_rules_match;
CREATE INDEX IF NOT EXISTS ix_itm_grp_promo_rule_match ON itm_grp_promo_rule(company_id, itm_grp_id, is_active, is_deleted, priority, valid_from, valid_to);
DROP INDEX IF EXISTS ix_group_promotion_rules_customer;
CREATE INDEX IF NOT EXISTS ix_itm_grp_promo_rule_customer ON itm_grp_promo_rule(company_id, customer_code, is_active, is_deleted);
DROP INDEX IF EXISTS ix_quality_inspections_material;
CREATE INDEX IF NOT EXISTS ix_quality_inspections_cls ON quality_inspections(company_id, cls_id, status) WHERE is_deleted = FALSE;
DROP INDEX IF EXISTS ux_mfg_boms_company_material_version;
CREATE UNIQUE INDEX IF NOT EXISTS ux_mfg_boms_company_cls_version ON mfg_boms(company_id, cls_code, version) WHERE is_deleted = FALSE;
DROP INDEX IF EXISTS ix_mfg_boms_company_material;
CREATE INDEX IF NOT EXISTS ix_mfg_boms_company_cls ON mfg_boms(company_id, cls_code, is_active, is_default) WHERE is_deleted = FALSE;
DROP INDEX IF EXISTS ix_lc_stock_adj_material;
CREATE INDEX IF NOT EXISTS ix_lc_stock_adj_cls ON purchase_landed_cost_stock_adjustments(company_id, cls_id, warehouse_id, created_at);
DROP INDEX IF EXISTS ux_customer_prices_company_party_material;
CREATE UNIQUE INDEX IF NOT EXISTS ux_customer_prices_company_party_cls ON customer_prices(company_id, party_code, cls_code) WHERE is_deleted = FALSE;

                               THEN valid_from || 'T00:00:00'
                           ELSE '0001-01-01T00:00:00'
                       END AS normalized_from,
                       CASE
                           WHEN valid_to ~ '^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}'
                               THEN left(valid_to, 19)
                           WHEN valid_to ~ '^[0-9]{4}-[0-9]{2}-[0-9]{2}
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
ALTER TABLE itm_grp DROP COLUMN IF EXISTS parent_code;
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

ALTER INDEX IF EXISTS ux_material_groups_id_company RENAME TO ux_itm_grp_id_company;
ALTER INDEX IF EXISTS ux_materials_id_company RENAME TO ux_cls_id_company;
DROP INDEX IF EXISTS ix_material_group_items_material;
CREATE INDEX IF NOT EXISTS ix_itm_grp_cls_cls ON itm_grp_cls(company_id, cls_id);
DROP INDEX IF EXISTS ix_materials_code;
CREATE INDEX IF NOT EXISTS ix_cls_code ON cls(company_id, code);
DROP INDEX IF EXISTS ix_materials_group;
CREATE INDEX IF NOT EXISTS ix_cls_itm_grp ON cls(company_id, itm_grp_code);
DROP INDEX IF EXISTS ix_material_stock_balances_wh_mat;
CREATE INDEX IF NOT EXISTS ix_cls_stock_balances_wh_cls ON cls_stock_balances(company_id, warehouse_id, cls_id) WHERE is_deleted = FALSE;
DROP INDEX IF EXISTS ix_material_stock_movements_wh_mat_date;
CREATE INDEX IF NOT EXISTS ix_cls_stock_movements_wh_cls_date ON cls_stock_movements(company_id, warehouse_id, cls_id, movement_date);
DROP INDEX IF EXISTS ux_material_groups_company_card;
CREATE UNIQUE INDEX IF NOT EXISTS ux_itm_grp_company_card ON itm_grp(company_id, card_no);
DROP INDEX IF EXISTS ix_stock_batches_material;
CREATE INDEX IF NOT EXISTS ix_stock_batches_cls ON stock_batches(company_id, cls_id, is_deleted);
DROP INDEX IF EXISTS ix_stock_serials_material_status;
CREATE INDEX IF NOT EXISTS ix_stock_serials_cls_status ON stock_serials(company_id, cls_id, status, is_deleted);
DROP INDEX IF EXISTS ix_sct_lines_material;
CREATE INDEX IF NOT EXISTS ix_sct_lines_cls ON sct_contract_lines(company_id, cls_id) WHERE is_deleted = FALSE;
DROP INDEX IF EXISTS ix_group_promotion_rules_match;
CREATE INDEX IF NOT EXISTS ix_itm_grp_promo_rule_match ON itm_grp_promo_rule(company_id, itm_grp_id, is_active, is_deleted, priority, valid_from, valid_to);
DROP INDEX IF EXISTS ix_group_promotion_rules_customer;
CREATE INDEX IF NOT EXISTS ix_itm_grp_promo_rule_customer ON itm_grp_promo_rule(company_id, customer_code, is_active, is_deleted);
DROP INDEX IF EXISTS ix_quality_inspections_material;
CREATE INDEX IF NOT EXISTS ix_quality_inspections_cls ON quality_inspections(company_id, cls_id, status) WHERE is_deleted = FALSE;
DROP INDEX IF EXISTS ux_mfg_boms_company_material_version;
CREATE UNIQUE INDEX IF NOT EXISTS ux_mfg_boms_company_cls_version ON mfg_boms(company_id, cls_code, version) WHERE is_deleted = FALSE;
DROP INDEX IF EXISTS ix_mfg_boms_company_material;
CREATE INDEX IF NOT EXISTS ix_mfg_boms_company_cls ON mfg_boms(company_id, cls_code, is_active, is_default) WHERE is_deleted = FALSE;
DROP INDEX IF EXISTS ix_lc_stock_adj_material;
CREATE INDEX IF NOT EXISTS ix_lc_stock_adj_cls ON purchase_landed_cost_stock_adjustments(company_id, cls_id, warehouse_id, created_at);
DROP INDEX IF EXISTS ux_customer_prices_company_party_material;
CREATE UNIQUE INDEX IF NOT EXISTS ux_customer_prices_company_party_cls ON customer_prices(company_id, party_code, cls_code) WHERE is_deleted = FALSE;

                               THEN valid_to || 'T23:59:59'
                           ELSE '9999-12-31T23:59:59'
                       END AS normalized_to
                FROM group_promotion_rules legacy
            ) normalized
            ON CONFLICT (id) DO NOTHING;
            DROP TABLE group_promotion_rules;
        END IF;
    END IF;
END
$migration$;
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
ALTER TABLE itm_grp DROP COLUMN IF EXISTS parent_code;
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

ALTER INDEX IF EXISTS ux_material_groups_id_company RENAME TO ux_itm_grp_id_company;
ALTER INDEX IF EXISTS ux_materials_id_company RENAME TO ux_cls_id_company;
DROP INDEX IF EXISTS ix_material_group_items_material;
CREATE INDEX IF NOT EXISTS ix_itm_grp_cls_cls ON itm_grp_cls(company_id, cls_id);
DROP INDEX IF EXISTS ix_materials_code;
CREATE INDEX IF NOT EXISTS ix_cls_code ON cls(company_id, code);
DROP INDEX IF EXISTS ix_materials_group;
CREATE INDEX IF NOT EXISTS ix_cls_itm_grp ON cls(company_id, itm_grp_code);
DROP INDEX IF EXISTS ix_material_stock_balances_wh_mat;
CREATE INDEX IF NOT EXISTS ix_cls_stock_balances_wh_cls ON cls_stock_balances(company_id, warehouse_id, cls_id) WHERE is_deleted = FALSE;
DROP INDEX IF EXISTS ix_material_stock_movements_wh_mat_date;
CREATE INDEX IF NOT EXISTS ix_cls_stock_movements_wh_cls_date ON cls_stock_movements(company_id, warehouse_id, cls_id, movement_date);
DROP INDEX IF EXISTS ux_material_groups_company_card;
CREATE UNIQUE INDEX IF NOT EXISTS ux_itm_grp_company_card ON itm_grp(company_id, card_no);
DROP INDEX IF EXISTS ix_stock_batches_material;
CREATE INDEX IF NOT EXISTS ix_stock_batches_cls ON stock_batches(company_id, cls_id, is_deleted);
DROP INDEX IF EXISTS ix_stock_serials_material_status;
CREATE INDEX IF NOT EXISTS ix_stock_serials_cls_status ON stock_serials(company_id, cls_id, status, is_deleted);
DROP INDEX IF EXISTS ix_sct_lines_material;
CREATE INDEX IF NOT EXISTS ix_sct_lines_cls ON sct_contract_lines(company_id, cls_id) WHERE is_deleted = FALSE;
DROP INDEX IF EXISTS ix_group_promotion_rules_match;
CREATE INDEX IF NOT EXISTS ix_itm_grp_promo_rule_match ON itm_grp_promo_rule(company_id, itm_grp_id, is_active, is_deleted, priority, valid_from, valid_to);
DROP INDEX IF EXISTS ix_group_promotion_rules_customer;
CREATE INDEX IF NOT EXISTS ix_itm_grp_promo_rule_customer ON itm_grp_promo_rule(company_id, customer_code, is_active, is_deleted);
DROP INDEX IF EXISTS ix_quality_inspections_material;
CREATE INDEX IF NOT EXISTS ix_quality_inspections_cls ON quality_inspections(company_id, cls_id, status) WHERE is_deleted = FALSE;
DROP INDEX IF EXISTS ux_mfg_boms_company_material_version;
CREATE UNIQUE INDEX IF NOT EXISTS ux_mfg_boms_company_cls_version ON mfg_boms(company_id, cls_code, version) WHERE is_deleted = FALSE;
DROP INDEX IF EXISTS ix_mfg_boms_company_material;
CREATE INDEX IF NOT EXISTS ix_mfg_boms_company_cls ON mfg_boms(company_id, cls_code, is_active, is_default) WHERE is_deleted = FALSE;
DROP INDEX IF EXISTS ix_lc_stock_adj_material;
CREATE INDEX IF NOT EXISTS ix_lc_stock_adj_cls ON purchase_landed_cost_stock_adjustments(company_id, cls_id, warehouse_id, created_at);
DROP INDEX IF EXISTS ux_customer_prices_company_party_material;
CREATE UNIQUE INDEX IF NOT EXISTS ux_customer_prices_company_party_cls ON customer_prices(company_id, party_code, cls_code) WHERE is_deleted = FALSE;
