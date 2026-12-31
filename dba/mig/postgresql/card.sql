-- @shoutech-migration 017_catalogs.sql AA1F904A33BA1B1D0A38A9D60873B769C1A44A9FD6C0EFFEF0EA6D337A0654C3 FEE2BB75A2F360E104FDE7BD9E44652E9E1C16D1249040D80C5F179676CF69A2 FEE2BB75A2F360E104FDE7BD9E44652E9E1C16D1249040D80C5F179676CF69A2 FEE2BB75A2F360E104FDE7BD9E44652E9E1C16D1249040D80C5F179676CF69A2
-- PostgreSQL counterpart of sqlite/014_core_runtime_schema.sql.
-- These lookup tables are DBA-owned and must not be bootstrapped by Data.cs.
CREATE TABLE IF NOT EXISTS item_classes (
    class_id TEXT PRIMARY KEY,
    company_id UUID NOT NULL,
    parent_class_id TEXT,
    class_code TEXT NOT NULL,
    class_name_ar TEXT NOT NULL,
    class_name_en TEXT,
    class_level INTEGER NOT NULL DEFAULT 1,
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
    UNIQUE(company_id, class_code),
    FOREIGN KEY(company_id) REFERENCES companies(company_id),
    FOREIGN KEY(parent_class_id) REFERENCES item_classes(class_id)
);

CREATE TABLE IF NOT EXISTS brands (
    brand_id TEXT PRIMARY KEY,
    company_id UUID NOT NULL,
    brand_code TEXT NOT NULL,
    brand_name_ar TEXT NOT NULL,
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
-- @shoutech-migration 018_item_group_items.sql 84CE478FB83F58742A274193A20081D7FAD3976E9A50C59E40F14E6CB2205AE1 1B8C761B3049DD37DBD42C9A2BEA36C6FF52C6CF24DCF731F2C25E91B67C93DB 1B8C761B3049DD37DBD42C9A2BEA36C6FF52C6CF24DCF731F2C25E91B67C93DB 1B8C761B3049DD37DBD42C9A2BEA36C6FF52C6CF24DCF731F2C25E91B67C93DB
-- Item-to-group membership is many-to-many. Group headers remain in item_groups.
CREATE UNIQUE INDEX IF NOT EXISTS ux_item_groups_id_company
    ON item_groups(group_id, company_id);
CREATE UNIQUE INDEX IF NOT EXISTS ux_items_id_company
    ON items(item_id, company_id);
CREATE TABLE IF NOT EXISTS item_group_items (
    company_id TEXT NOT NULL,
    group_id BIGINT NOT NULL,
    item_id BIGINT NOT NULL,
    created_at TIMESTAMPTZ NOT NULL DEFAULT CURRENT_TIMESTAMP,
    created_by TEXT,
    PRIMARY KEY (company_id, group_id, item_id),
    FOREIGN KEY (group_id, company_id)
        REFERENCES item_groups(group_id, company_id)
        ON DELETE CASCADE,
    FOREIGN KEY (item_id, company_id)
        REFERENCES items(item_id, company_id)
        ON DELETE CASCADE
);
CREATE INDEX IF NOT EXISTS ix_item_group_items_item
    ON item_group_items(company_id, item_id);

INSERT INTO item_group_items
    (company_id, group_id, item_id, created_at, created_by)
SELECT m.company_id, g.group_id, m.item_id, CURRENT_TIMESTAMP, m.created_by
FROM items m
INNER JOIN item_groups g
    ON g.company_id = m.company_id
   AND g.group_code = m.group_code
WHERE COALESCE(m.group_code, '') <> ''
  AND COALESCE(m.is_deleted, FALSE) = FALSE
  AND COALESCE(g.is_deleted, 0) = 0
ON CONFLICT (company_id, group_id, item_id) DO NOTHING;
-- @shoutech-migration 031_master_cards.sql 438565BE2E6C7BBAEF9690D9D4D8E6C897E00C283EF629C2C8111C758B14DD28 353A993C09A5A3DE84B5D7901B5A69CC938E32F30454D37EF05B3CB99997EAD9 353A993C09A5A3DE84B5D7901B5A69CC938E32F30454D37EF05B3CB99997EAD9 353A993C09A5A3DE84B5D7901B5A69CC938E32F30454D37EF05B3CB99997EAD9
-- PostgreSQL counterpart of sqlite/031_master_cards.sql (Master Cards module:
-- cost centers + allocations, banks, currencies + rates, parties + groups,
-- sales reps + groups). Runtime services must not create tables.

CREATE TABLE IF NOT EXISTS cost_centers (
    id uuid PRIMARY KEY,
    company_id TEXT NOT NULL,
    code TEXT NOT NULL,
    name_en TEXT NOT NULL,
    name_ar TEXT,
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
    name_ar TEXT,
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
    name_ar TEXT,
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
    name_ar TEXT,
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
    name_ar TEXT,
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
    name_ar TEXT,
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
    name_ar TEXT,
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
-- @shoutech-migration 050_card_manufacturing_persistence.sql 3DAE195E5C2468E80138FD6449EB8A49EB1527CDB71F5DE9997A0028F6A1B3C4 CCABD5B834F5F6630C2A13494866D888072ADA5820B63119AA0D90C8424271EF CCABD5B834F5F6630C2A13494866D888072ADA5820B63119AA0D90C8424271EF CCABD5B834F5F6630C2A13494866D888072ADA5820B63119AA0D90C8424271EF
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
    ON customers(company_id, customer_name_ar);

CREATE TABLE IF NOT EXISTS suppliers (
    supplier_id BIGSERIAL PRIMARY KEY,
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
    ON suppliers(company_id, supplier_name_ar);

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
    currency_name_ar TEXT NOT NULL DEFAULT '',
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
    finished_item_id BIGINT,
    finished_item_code TEXT NOT NULL DEFAULT '',
    finished_item_name TEXT NOT NULL DEFAULT '',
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
    item_id BIGINT,
    item_code TEXT NOT NULL DEFAULT '',
    item_name TEXT NOT NULL DEFAULT '',
    unit_code TEXT NOT NULL DEFAULT '',
    quantity NUMERIC NOT NULL DEFAULT 0,
    unit_cost NUMERIC NOT NULL DEFAULT 0,
    total_cost NUMERIC NOT NULL DEFAULT 0
);
CREATE INDEX IF NOT EXISTS ix_manufacturing_order_lines_order
    ON manufacturing_order_lines(company_id, order_id, line_no);
-- @shoutech-migration 070_item_language_neutral_name.sql A5E3B48E2FBA0D42DC47C1BAE0D7AA60F27F57165E8544794C80458F916E8C09 9EDD18C81D4EE7E376DB9F8BBDAAA1FEB2BCD6FDB8795ADDF8F751075D6B5430 9EDD18C81D4EE7E376DB9F8BBDAAA1FEB2BCD6FDB8795ADDF8F751075D6B5430 9EDD18C81D4EE7E376DB9F8BBDAAA1FEB2BCD6FDB8795ADDF8F751075D6B5430
-- Item names are stored in one language-neutral column (items.name).
-- Fresh databases receive this definition from the inventory base schema.
-- Legacy development databases are intentionally discarded; no compatibility migration is required.
-- @shoutech-migration 095_party_structure.sql 073D28C1CF4508E2789714CC6CD2DBB87909D4D9D4943A50EC219CBF44B08CA0 4ADC04D3F372F23622050296B82A02D7020AE29D9EABA278450225B0462DAFE2 4ADC04D3F372F23622050296B82A02D7020AE29D9EABA278450225B0462DAFE2 4ADC04D3F372F23622050296B82A02D7020AE29D9EABA278450225B0462DAFE2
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
     name_ar, name_en, description, display_order, is_sensitive)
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
    name_ar=EXCLUDED.name_ar,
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
-- @shoutech-migration 129_item_class_language_neutral_name.sql EA6F2A8001AE8A37F8C27816F2506AF419982B6D592014B4C60D739745A8F291 6C703535BD4501EE51799FA568CAC7FD950318917E6B22D09461EDC930FE5A39 6C703535BD4501EE51799FA568CAC7FD950318917E6B22D09461EDC930FE5A39 6C703535BD4501EE51799FA568CAC7FD950318917E6B22D09461EDC930FE5A39
-- Product class names are user-language data, not separate Arabic/English fields.
-- Preserve the existing Arabic value when present; otherwise retain the English value.
ALTER TABLE item_classes RENAME COLUMN class_name_ar TO name;
UPDATE item_classes
SET name = class_name_en
WHERE BTRIM(COALESCE(name, '')) = ''
  AND BTRIM(COALESCE(class_name_en, '')) <> '';
ALTER TABLE item_classes DROP COLUMN class_name_en;
-- @shoutech-migration 143_party_address_structure.sql 9A052ADE609F390C6EC7CC59AC4BA7F8B9B868BA3CC24B2724E65E82784FD986 10506E33409DE5982212785284B3EBBA4AFCE57AEC4450CFB8EB57C8251C04D2 10506E33409DE5982212785284B3EBBA4AFCE57AEC4450CFB8EB57C8251C04D2 10506E33409DE5982212785284B3EBBA4AFCE57AEC4450CFB8EB57C8251C04D2
-- 143 - Structured party address for e-invoicing (PostgreSQL): Saudi
-- standard invoices require the buyer building number (4 digits) and
-- district; party_addresses gains both columns.
ALTER TABLE party_addresses ADD COLUMN IF NOT EXISTS building_no TEXT;
ALTER TABLE party_addresses ADD COLUMN IF NOT EXISTS district TEXT;
-- @shoutech-migration 187_item_unit_usage.sql 9E9766A1C52C027E8501C0D106B6A56387E7607FFFF0FB0F121AA80D62B65F1F 2BA246A6C94890EF5810A641CAB7F54DFADB3A35517297D634F49AB5A841BA8F 2BA246A6C94890EF5810A641CAB7F54DFADB3A35517297D634F49AB5A841BA8F 2BA246A6C94890EF5810A641CAB7F54DFADB3A35517297D634F49AB5A841BA8F
-- 187 - Item unit usage flag (PostgreSQL).
-- See the SQLite companion for the design note.

ALTER TABLE items ADD COLUMN IF NOT EXISTS unit1_usage TEXT NOT NULL DEFAULT ''
    CHECK (unit1_usage IN ('', 'Sale', 'Purchase', 'Both'));

ALTER TABLE items ADD COLUMN IF NOT EXISTS unit2_usage TEXT NOT NULL DEFAULT ''
    CHECK (unit2_usage IN ('', 'Sale', 'Purchase', 'Both'));

ALTER TABLE items ADD COLUMN IF NOT EXISTS unit3_usage TEXT NOT NULL DEFAULT ''
    CHECK (unit3_usage IN ('', 'Sale', 'Purchase', 'Both'));

ALTER TABLE items ADD COLUMN IF NOT EXISTS unit4_usage TEXT NOT NULL DEFAULT ''
    CHECK (unit4_usage IN ('', 'Sale', 'Purchase', 'Both'));

ALTER TABLE items ADD COLUMN IF NOT EXISTS unit5_usage TEXT NOT NULL DEFAULT ''
    CHECK (unit5_usage IN ('', 'Sale', 'Purchase', 'Both'));
-- @shoutech-migration 188_item_price_fields.sql 9527731E12DE7B85DDC5849084CA1604E7CCB57F1F8D4DDE70F578E44AFEFC03 5388BC2B72EFE9D3A4B9E9D3EFD23E4CFB9DB8F62A77E9717EFE0EB34D0379B9 5388BC2B72EFE9D3A4B9E9D3EFD23E4CFB9DB8F62A77E9717EFE0EB34D0379B9 5388BC2B72EFE9D3A4B9E9D3EFD23E4CFB9DB8F62A77E9717EFE0EB34D0379B9
-- 188 - Item cost/work/supplier/approved price fields (PostgreSQL).
-- See the SQLite companion for the design note.

ALTER TABLE items ADD COLUMN IF NOT EXISTS price_cost NUMERIC NOT NULL DEFAULT 0
    CHECK (price_cost >= 0);

ALTER TABLE items ADD COLUMN IF NOT EXISTS price_work NUMERIC NOT NULL DEFAULT 0
    CHECK (price_work >= 0);

ALTER TABLE items ADD COLUMN IF NOT EXISTS price_supplier NUMERIC NOT NULL DEFAULT 0
    CHECK (price_supplier >= 0);

ALTER TABLE items ADD COLUMN IF NOT EXISTS price_approved NUMERIC NOT NULL DEFAULT 0
    CHECK (price_approved >= 0);
-- @shoutech-migration 194_scale_barcode_mode.sql A68A33E3A198735C2D057725CB21DA6A048CB65778A5DF69DD0E90B405F4F5BB 19F351EBEAA1485493685015112D70192D3D1E9A77EEB08417353DACDE0804B7 19F351EBEAA1485493685015112D70192D3D1E9A77EEB08417353DACDE0804B7 19F351EBEAA1485493685015112D70192D3D1E9A77EEB08417353DACDE0804B7
-- 194 - Scale-label barcode mode (weight or price-embedded) and
-- GS1 check-digit validation. Additive; existing templates keep
-- weight mode without check-digit validation.
-- @if-column-missing barcode_templates.mode
ALTER TABLE barcode_templates ADD COLUMN mode TEXT NOT NULL DEFAULT 'Weight';
-- @if-column-missing barcode_templates.check_digit
ALTER TABLE barcode_templates ADD COLUMN check_digit INTEGER NOT NULL DEFAULT 0;
-- @shoutech-migration 199_drop_unit_usage_customer_price.sql 3503067002F60F8282142C3811DC88CDB99136840697BD302F53542121896690 648F69E9E54E69FE6AFEE1B2B109FB3980FAD79D85C08A1FE11071EB402EF709 648F69E9E54E69FE6AFEE1B2B109FB3980FAD79D85C08A1FE11071EB402EF709 648F69E9E54E69FE6AFEE1B2B109FB3980FAD79D85C08A1FE11071EB402EF709
-- 199 - Man 2026-12-24: delete the units-table Usage combo and
-- Customer price columns, including from the database. The
-- usage columns unit1..unit5_usage (migration 187) are dropped,
-- and any Usage / PriceCustomer keys stored inside units_json
-- are removed. Default unit selection now uses the card
-- sales/purchase/default unit fields.
UPDATE items
SET units_json = (
    SELECT COALESCE(jsonb_agg(elem - 'Usage' - 'PriceCustomer'), '[]'::jsonb)::text
    FROM jsonb_array_elements(units_json::jsonb) AS elem
)
WHERE units_json IS NOT NULL
  AND units_json LIKE '[%'
  AND (units_json LIKE '%"Usage"%' OR units_json LIKE '%"PriceCustomer"%');

ALTER TABLE items DROP COLUMN IF EXISTS unit1_usage;
ALTER TABLE items DROP COLUMN IF EXISTS unit2_usage;
ALTER TABLE items DROP COLUMN IF EXISTS unit3_usage;
ALTER TABLE items DROP COLUMN IF EXISTS unit4_usage;
ALTER TABLE items DROP COLUMN IF EXISTS unit5_usage;
-- @shoutech-migration 202_unit_default_use.sql AEFE5471351E47C816996210F5BA1CF37C168F2508C1688887D4CF96C5A1AD7E 84086744E8ACA71336195423A0B59B1F02C1194431034FF7119FA0A0ED0C10BA 84086744E8ACA71336195423A0B59B1F02C1194431034FF7119FA0A0ED0C10BA 84086744E8ACA71336195423A0B59B1F02C1194431034FF7119FA0A0ED0C10BA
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

ALTER TABLE items ADD COLUMN IF NOT EXISTS unit1_default_use TEXT NOT NULL DEFAULT '' CHECK (unit1_default_use IN ('', 'Sale', 'Purchase', 'Both'));
ALTER TABLE items ADD COLUMN IF NOT EXISTS unit2_default_use TEXT NOT NULL DEFAULT '' CHECK (unit2_default_use IN ('', 'Sale', 'Purchase', 'Both'));
ALTER TABLE items ADD COLUMN IF NOT EXISTS unit3_default_use TEXT NOT NULL DEFAULT '' CHECK (unit3_default_use IN ('', 'Sale', 'Purchase', 'Both'));
ALTER TABLE items ADD COLUMN IF NOT EXISTS unit4_default_use TEXT NOT NULL DEFAULT '' CHECK (unit4_default_use IN ('', 'Sale', 'Purchase', 'Both'));
ALTER TABLE items ADD COLUMN IF NOT EXISTS unit5_default_use TEXT NOT NULL DEFAULT '' CHECK (unit5_default_use IN ('', 'Sale', 'Purchase', 'Both'));

-- Backfill the mirror from units_json where a marker was
-- already stored there (e.g. imported before this migration).
UPDATE items
SET unit1_default_use = COALESCE(NULLIF(units_json::jsonb -> 0 ->> 'DefaultUse', ''), ''),
    unit2_default_use = COALESCE(NULLIF(units_json::jsonb -> 1 ->> 'DefaultUse', ''), ''),
    unit3_default_use = COALESCE(NULLIF(units_json::jsonb -> 2 ->> 'DefaultUse', ''), ''),
    unit4_default_use = COALESCE(NULLIF(units_json::jsonb -> 3 ->> 'DefaultUse', ''), ''),
    unit5_default_use = COALESCE(NULLIF(units_json::jsonb -> 4 ->> 'DefaultUse', ''), '')
WHERE units_json IS NOT NULL
  AND units_json LIKE '[%'
  AND units_json LIKE '%"DefaultUse"%'
  AND COALESCE(units_json::jsonb -> 0 ->> 'DefaultUse', '') IN ('', 'Sale', 'Purchase', 'Both')
  AND COALESCE(units_json::jsonb -> 1 ->> 'DefaultUse', '') IN ('', 'Sale', 'Purchase', 'Both')
  AND COALESCE(units_json::jsonb -> 2 ->> 'DefaultUse', '') IN ('', 'Sale', 'Purchase', 'Both')
  AND COALESCE(units_json::jsonb -> 3 ->> 'DefaultUse', '') IN ('', 'Sale', 'Purchase', 'Both')
  AND COALESCE(units_json::jsonb -> 4 ->> 'DefaultUse', '') IN ('', 'Sale', 'Purchase', 'Both');
-- @shoutech-migration 206_cost_center_accounts.sql 6F73662E0891B06E60A31837D40FC8D7CCC7EC8DC6C00ADFE23402891C8B6534 77153E858ACFD914C9E84260D34511AD4A2FF3697270CDBB9447D8B7A03E2459 77153E858ACFD914C9E84260D34511AD4A2FF3697270CDBB9447D8B7A03E2459 77153E858ACFD914C9E84260D34511AD4A2FF3697270CDBB9447D8B7A03E2459
-- 206 - Man 2026-12-25: creating a cost center creates and links
-- its expense and revenue accounts in the chart of accounts.
-- The center remains the analytic dimension on journal lines;
-- these columns store the linked postable account codes.

ALTER TABLE cost_centers ADD COLUMN IF NOT EXISTS expense_account_code TEXT;
ALTER TABLE cost_centers ADD COLUMN IF NOT EXISTS revenue_account_code TEXT;
-- @shoutech-migration 209_branch_cards_accounts.sql 9666E0ECBBC968DD33BC5B9FEFFB9F5B69F074350A9DDA9BF71A019143B6FA9A 75ADA9796F188B385FCCCF8D0F29AA6556DDB2A8771786CC9D3171C9D883BD44 75ADA9796F188B385FCCCF8D0F29AA6556DDB2A8771786CC9D3171C9D883BD44 75ADA9796F188B385FCCCF8D0F29AA6556DDB2A8771786CC9D3171C9D883BD44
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
-- @shoutech-migration 198z_item_legacy_price_archive.sql 807A83ECA1CFFB3B1A4CCDDB8164862D8BC6EE06692BE8712FFB135F830FD670 4FA9BD3027C77C7FAEFBC2DFA6513DD651D7346B3DCCA3FD67B40C2E325EEF92 4FA9BD3027C77C7FAEFBC2DFA6513DD651D7346B3DCCA3FD67B40C2E325EEF92 4FA9BD3027C77C7FAEFBC2DFA6513DD651D7346B3DCCA3FD67B40C2E325EEF92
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
    id BIGINT GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
    company_id TEXT NOT NULL DEFAULT '',
    entity_kind TEXT NOT NULL,
    entity_code TEXT NOT NULL DEFAULT '',
    item_id BIGINT,
    unit TEXT NOT NULL DEFAULT '',
    price_kind TEXT NOT NULL,
    value NUMERIC,
    value_text TEXT,
    source_table TEXT NOT NULL DEFAULT '',
    source_migration TEXT NOT NULL,
    detail TEXT NOT NULL DEFAULT '',
    archived_at TIMESTAMPTZ NOT NULL DEFAULT now()
);

CREATE UNIQUE INDEX IF NOT EXISTS ux_legacy_price_archive_natural
    ON legacy_price_archive(company_id, entity_kind, entity_code, unit,
                            price_kind, source_migration, detail);

INSERT INTO legacy_price_archive (company_id, entity_kind, entity_code, item_id, unit, price_kind,
     value, value_text, source_table, source_migration, detail)
SELECT i.company_id, 'item', i.code, i.item_id,
       COALESCE(NULLIF(u.elem ->> 'UnitName', ''), 'unit' || u.idx),
       'Customer',
       CASE WHEN u.elem ->> 'PriceCustomer' ~ '^-?[0-9]+(\.[0-9]+)?$'
            THEN (u.elem ->> 'PriceCustomer')::numeric END,
       NULL, 'items.units_json', '199_drop_unit_usage_customer_price.sql',
       'unit_index=' || (u.idx - 1) || '|key=PriceCustomer'
FROM items i, jsonb_array_elements(
        CASE WHEN i.units_json IS NOT NULL AND i.units_json LIKE '[%'
             THEN i.units_json::jsonb ELSE '[]'::jsonb END)
        WITH ORDINALITY AS u(elem, idx)
WHERE CASE WHEN u.elem ->> 'PriceCustomer' ~ '^-?[0-9]+(\.[0-9]+)?$'
           THEN (u.elem ->> 'PriceCustomer')::numeric ELSE 0 END <> 0
ON CONFLICT DO NOTHING;

INSERT INTO legacy_price_archive (company_id, entity_kind, entity_code, item_id, unit, price_kind,
     value, value_text, source_table, source_migration, detail)
SELECT i.company_id, 'item', i.code, i.item_id,
       COALESCE(NULLIF(u.elem ->> 'UnitName', ''), 'unit' || u.idx),
       'Retail',
       CASE WHEN u.elem ->> 'PriceRetail' ~ '^-?[0-9]+(\.[0-9]+)?$'
            THEN (u.elem ->> 'PriceRetail')::numeric END,
       NULL, 'items.units_json', '200_customer_price_history.sql',
       'unit_index=' || (u.idx - 1) || '|key=PriceRetail'
FROM items i, jsonb_array_elements(
        CASE WHEN i.units_json IS NOT NULL AND i.units_json LIKE '[%'
             THEN i.units_json::jsonb ELSE '[]'::jsonb END)
        WITH ORDINALITY AS u(elem, idx)
WHERE CASE WHEN u.elem ->> 'PriceRetail' ~ '^-?[0-9]+(\.[0-9]+)?$'
           THEN (u.elem ->> 'PriceRetail')::numeric ELSE 0 END <> 0
ON CONFLICT DO NOTHING;

INSERT INTO legacy_price_archive (company_id, entity_kind, entity_code, item_id, unit, price_kind,
     value, value_text, source_table, source_migration, detail)
SELECT i.company_id, 'item', i.code, i.item_id,
       COALESCE(NULLIF(u.elem ->> 'UnitName', ''), 'unit' || u.idx),
       'Work',
       CASE WHEN u.elem ->> 'PriceWork' ~ '^-?[0-9]+(\.[0-9]+)?$'
            THEN (u.elem ->> 'PriceWork')::numeric END,
       NULL, 'items.units_json', '200_customer_price_history.sql',
       'unit_index=' || (u.idx - 1) || '|key=PriceWork'
FROM items i, jsonb_array_elements(
        CASE WHEN i.units_json IS NOT NULL AND i.units_json LIKE '[%'
             THEN i.units_json::jsonb ELSE '[]'::jsonb END)
        WITH ORDINALITY AS u(elem, idx)
WHERE CASE WHEN u.elem ->> 'PriceWork' ~ '^-?[0-9]+(\.[0-9]+)?$'
           THEN (u.elem ->> 'PriceWork')::numeric ELSE 0 END <> 0
ON CONFLICT DO NOTHING;

INSERT INTO legacy_price_archive (company_id, entity_kind, entity_code, item_id, unit, price_kind,
     value, value_text, source_table, source_migration, detail)
SELECT i.company_id, 'item', i.code, i.item_id,
       COALESCE(NULLIF(u.elem ->> 'UnitName', ''), 'unit' || u.idx),
       'Export',
       CASE WHEN u.elem ->> 'PriceExport' ~ '^-?[0-9]+(\.[0-9]+)?$'
            THEN (u.elem ->> 'PriceExport')::numeric END,
       NULL, 'items.units_json', '200_customer_price_history.sql',
       'unit_index=' || (u.idx - 1) || '|key=PriceExport'
FROM items i, jsonb_array_elements(
        CASE WHEN i.units_json IS NOT NULL AND i.units_json LIKE '[%'
             THEN i.units_json::jsonb ELSE '[]'::jsonb END)
        WITH ORDINALITY AS u(elem, idx)
WHERE CASE WHEN u.elem ->> 'PriceExport' ~ '^-?[0-9]+(\.[0-9]+)?$'
           THEN (u.elem ->> 'PriceExport')::numeric ELSE 0 END <> 0
ON CONFLICT DO NOTHING;

INSERT INTO legacy_price_archive (company_id, entity_kind, entity_code, item_id, unit, price_kind,
     value, value_text, source_table, source_migration, detail)
SELECT i.company_id, 'item', i.code, i.item_id,
       COALESCE(NULLIF(u.elem ->> 'UnitName', ''), 'unit' || u.idx),
       'Online',
       CASE WHEN u.elem ->> 'PriceOnline' ~ '^-?[0-9]+(\.[0-9]+)?$'
            THEN (u.elem ->> 'PriceOnline')::numeric END,
       NULL, 'items.units_json', '200_customer_price_history.sql',
       'unit_index=' || (u.idx - 1) || '|key=PriceOnline'
FROM items i, jsonb_array_elements(
        CASE WHEN i.units_json IS NOT NULL AND i.units_json LIKE '[%'
             THEN i.units_json::jsonb ELSE '[]'::jsonb END)
        WITH ORDINALITY AS u(elem, idx)
WHERE CASE WHEN u.elem ->> 'PriceOnline' ~ '^-?[0-9]+(\.[0-9]+)?$'
           THEN (u.elem ->> 'PriceOnline')::numeric ELSE 0 END <> 0
ON CONFLICT DO NOTHING;

INSERT INTO legacy_price_archive (company_id, entity_kind, entity_code, item_id, unit, price_kind,
     value, value_text, source_table, source_migration, detail)
SELECT i.company_id, 'item', i.code, i.item_id,
       COALESCE(NULLIF(u.elem ->> 'UnitName', ''), 'unit' || u.idx),
       'Minimum',
       CASE WHEN u.elem ->> 'PriceMin' ~ '^-?[0-9]+(\.[0-9]+)?$'
            THEN (u.elem ->> 'PriceMin')::numeric END,
       NULL, 'items.units_json', '200_customer_price_history.sql',
       'unit_index=' || (u.idx - 1) || '|key=PriceMin'
FROM items i, jsonb_array_elements(
        CASE WHEN i.units_json IS NOT NULL AND i.units_json LIKE '[%'
             THEN i.units_json::jsonb ELSE '[]'::jsonb END)
        WITH ORDINALITY AS u(elem, idx)
WHERE CASE WHEN u.elem ->> 'PriceMin' ~ '^-?[0-9]+(\.[0-9]+)?$'
           THEN (u.elem ->> 'PriceMin')::numeric ELSE 0 END <> 0
ON CONFLICT DO NOTHING;

INSERT INTO legacy_price_archive (company_id, entity_kind, entity_code, item_id, unit, price_kind,
     value, value_text, source_table, source_migration, detail)
SELECT i.company_id, 'item', i.code, i.item_id,
       COALESCE(NULLIF(u.elem ->> 'UnitName', ''), 'unit' || u.idx),
       'Approved',
       CASE WHEN u.elem ->> 'PriceApproved' ~ '^-?[0-9]+(\.[0-9]+)?$'
            THEN (u.elem ->> 'PriceApproved')::numeric END,
       NULL, 'items.units_json', '200_customer_price_history.sql',
       'unit_index=' || (u.idx - 1) || '|key=PriceApproved'
FROM items i, jsonb_array_elements(
        CASE WHEN i.units_json IS NOT NULL AND i.units_json LIKE '[%'
             THEN i.units_json::jsonb ELSE '[]'::jsonb END)
        WITH ORDINALITY AS u(elem, idx)
WHERE CASE WHEN u.elem ->> 'PriceApproved' ~ '^-?[0-9]+(\.[0-9]+)?$'
           THEN (u.elem ->> 'PriceApproved')::numeric ELSE 0 END <> 0
ON CONFLICT DO NOTHING;

INSERT INTO legacy_price_archive (company_id, entity_kind, entity_code, item_id, unit, price_kind,
     value, value_text, source_table, source_migration, detail)
SELECT i.company_id, 'item', i.code, i.item_id,
       COALESCE(NULLIF(u.elem ->> 'UnitName', ''), 'unit' || u.idx),
       'Distributor',
       CASE WHEN u.elem ->> 'PriceDistributor' ~ '^-?[0-9]+(\.[0-9]+)?$'
            THEN (u.elem ->> 'PriceDistributor')::numeric END,
       NULL, 'items.units_json', '203_last_sale_purchase_prices.sql',
       'unit_index=' || (u.idx - 1) || '|key=PriceDistributor'
FROM items i, jsonb_array_elements(
        CASE WHEN i.units_json IS NOT NULL AND i.units_json LIKE '[%'
             THEN i.units_json::jsonb ELSE '[]'::jsonb END)
        WITH ORDINALITY AS u(elem, idx)
WHERE CASE WHEN u.elem ->> 'PriceDistributor' ~ '^-?[0-9]+(\.[0-9]+)?$'
           THEN (u.elem ->> 'PriceDistributor')::numeric ELSE 0 END <> 0
ON CONFLICT DO NOTHING;

INSERT INTO legacy_price_archive (company_id, entity_kind, entity_code, item_id, unit, price_kind,
     value, value_text, source_table, source_migration, detail)
SELECT i.company_id, 'item', i.code, i.item_id,
       COALESCE(NULLIF(u.elem ->> 'UnitName', ''), 'unit' || u.idx),
       'Supplier',
       CASE WHEN u.elem ->> 'PriceSupplier' ~ '^-?[0-9]+(\.[0-9]+)?$'
            THEN (u.elem ->> 'PriceSupplier')::numeric END,
       NULL, 'items.units_json', '203_last_sale_purchase_prices.sql',
       'unit_index=' || (u.idx - 1) || '|key=PriceSupplier'
FROM items i, jsonb_array_elements(
        CASE WHEN i.units_json IS NOT NULL AND i.units_json LIKE '[%'
             THEN i.units_json::jsonb ELSE '[]'::jsonb END)
        WITH ORDINALITY AS u(elem, idx)
WHERE CASE WHEN u.elem ->> 'PriceSupplier' ~ '^-?[0-9]+(\.[0-9]+)?$'
           THEN (u.elem ->> 'PriceSupplier')::numeric ELSE 0 END <> 0
ON CONFLICT DO NOTHING;

INSERT INTO legacy_price_archive (company_id, entity_kind, entity_code, item_id, unit, price_kind,
     value, value_text, source_table, source_migration, detail)
SELECT i.company_id, 'item', i.code, i.item_id,
       COALESCE(NULLIF(u.elem ->> 'UnitName', ''), 'unit' || u.idx),
       'Usage', NULL, u.elem ->> 'Usage',
       'items.units_json', '199_drop_unit_usage_customer_price.sql',
       'unit_index=' || (u.idx - 1) || '|key=Usage'
FROM items i, jsonb_array_elements(
        CASE WHEN i.units_json IS NOT NULL AND i.units_json LIKE '[%'
             THEN i.units_json::jsonb ELSE '[]'::jsonb END)
        WITH ORDINALITY AS u(elem, idx)
WHERE TRIM(COALESCE(u.elem ->> 'Usage', '')) <> ''
ON CONFLICT DO NOTHING;

DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM information_schema.columns
               WHERE table_name = 'items' AND column_name = 'price_retail') THEN
        EXECUTE 'INSERT INTO legacy_price_archive (company_id, entity_kind, entity_code, item_id, unit, price_kind, value, value_text, source_table, source_migration, detail) SELECT company_id, ''item'', code, item_id, COALESCE(NULLIF(unit1, ''''), ''unit1''), ''Retail'', price_retail, NULL, ''items'', ''200_customer_price_history.sql'', ''column=price_retail'' FROM items WHERE price_retail IS NOT NULL AND price_retail <> 0 ON CONFLICT DO NOTHING';
    END IF;
END $$;

DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM information_schema.columns
               WHERE table_name = 'items' AND column_name = 'price_work') THEN
        EXECUTE 'INSERT INTO legacy_price_archive (company_id, entity_kind, entity_code, item_id, unit, price_kind, value, value_text, source_table, source_migration, detail) SELECT company_id, ''item'', code, item_id, COALESCE(NULLIF(unit1, ''''), ''unit1''), ''Work'', price_work, NULL, ''items'', ''200_customer_price_history.sql'', ''column=price_work'' FROM items WHERE price_work IS NOT NULL AND price_work <> 0 ON CONFLICT DO NOTHING';
    END IF;
END $$;

DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM information_schema.columns
               WHERE table_name = 'items' AND column_name = 'price_export') THEN
        EXECUTE 'INSERT INTO legacy_price_archive (company_id, entity_kind, entity_code, item_id, unit, price_kind, value, value_text, source_table, source_migration, detail) SELECT company_id, ''item'', code, item_id, COALESCE(NULLIF(unit1, ''''), ''unit1''), ''Export'', price_export, NULL, ''items'', ''200_customer_price_history.sql'', ''column=price_export'' FROM items WHERE price_export IS NOT NULL AND price_export <> 0 ON CONFLICT DO NOTHING';
    END IF;
END $$;

DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM information_schema.columns
               WHERE table_name = 'items' AND column_name = 'price_online') THEN
        EXECUTE 'INSERT INTO legacy_price_archive (company_id, entity_kind, entity_code, item_id, unit, price_kind, value, value_text, source_table, source_migration, detail) SELECT company_id, ''item'', code, item_id, COALESCE(NULLIF(unit1, ''''), ''unit1''), ''Online'', price_online, NULL, ''items'', ''200_customer_price_history.sql'', ''column=price_online'' FROM items WHERE price_online IS NOT NULL AND price_online <> 0 ON CONFLICT DO NOTHING';
    END IF;
END $$;

DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM information_schema.columns
               WHERE table_name = 'items' AND column_name = 'price_min') THEN
        EXECUTE 'INSERT INTO legacy_price_archive (company_id, entity_kind, entity_code, item_id, unit, price_kind, value, value_text, source_table, source_migration, detail) SELECT company_id, ''item'', code, item_id, COALESCE(NULLIF(unit1, ''''), ''unit1''), ''Minimum'', price_min, NULL, ''items'', ''200_customer_price_history.sql'', ''column=price_min'' FROM items WHERE price_min IS NOT NULL AND price_min <> 0 ON CONFLICT DO NOTHING';
    END IF;
END $$;

DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM information_schema.columns
               WHERE table_name = 'items' AND column_name = 'price_approved') THEN
        EXECUTE 'INSERT INTO legacy_price_archive (company_id, entity_kind, entity_code, item_id, unit, price_kind, value, value_text, source_table, source_migration, detail) SELECT company_id, ''item'', code, item_id, COALESCE(NULLIF(unit1, ''''), ''unit1''), ''Approved'', price_approved, NULL, ''items'', ''200_customer_price_history.sql'', ''column=price_approved'' FROM items WHERE price_approved IS NOT NULL AND price_approved <> 0 ON CONFLICT DO NOTHING';
    END IF;
END $$;

DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM information_schema.columns
               WHERE table_name = 'items' AND column_name = 'price_distributor') THEN
        EXECUTE 'INSERT INTO legacy_price_archive (company_id, entity_kind, entity_code, item_id, unit, price_kind, value, value_text, source_table, source_migration, detail) SELECT company_id, ''item'', code, item_id, COALESCE(NULLIF(unit1, ''''), ''unit1''), ''Distributor'', price_distributor, NULL, ''items'', ''203_last_sale_purchase_prices.sql'', ''column=price_distributor'' FROM items WHERE price_distributor IS NOT NULL AND price_distributor <> 0 ON CONFLICT DO NOTHING';
    END IF;
END $$;

DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM information_schema.columns
               WHERE table_name = 'items' AND column_name = 'price_supplier') THEN
        EXECUTE 'INSERT INTO legacy_price_archive (company_id, entity_kind, entity_code, item_id, unit, price_kind, value, value_text, source_table, source_migration, detail) SELECT company_id, ''item'', code, item_id, COALESCE(NULLIF(unit1, ''''), ''unit1''), ''Supplier'', price_supplier, NULL, ''items'', ''203_last_sale_purchase_prices.sql'', ''column=price_supplier'' FROM items WHERE price_supplier IS NOT NULL AND price_supplier <> 0 ON CONFLICT DO NOTHING';
    END IF;
END $$;

DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM information_schema.columns
               WHERE table_name = 'items' AND column_name = 'unit1_usage') THEN
        EXECUTE 'INSERT INTO legacy_price_archive (company_id, entity_kind, entity_code, item_id, unit, price_kind, value, value_text, source_table, source_migration, detail) SELECT company_id, ''item'', code, item_id, COALESCE(NULLIF(unit1, ''''), ''unit1''), ''Usage'', NULL, unit1_usage, ''items'', ''199_drop_unit_usage_customer_price.sql'', ''column=unit1_usage'' FROM items WHERE TRIM(COALESCE(unit1_usage, '''')) <> '''' ON CONFLICT DO NOTHING';
    END IF;
END $$;

DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM information_schema.columns
               WHERE table_name = 'items' AND column_name = 'unit2_usage') THEN
        EXECUTE 'INSERT INTO legacy_price_archive (company_id, entity_kind, entity_code, item_id, unit, price_kind, value, value_text, source_table, source_migration, detail) SELECT company_id, ''item'', code, item_id, COALESCE(NULLIF(unit2, ''''), ''unit2''), ''Usage'', NULL, unit2_usage, ''items'', ''199_drop_unit_usage_customer_price.sql'', ''column=unit2_usage'' FROM items WHERE TRIM(COALESCE(unit2_usage, '''')) <> '''' ON CONFLICT DO NOTHING';
    END IF;
END $$;

DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM information_schema.columns
               WHERE table_name = 'items' AND column_name = 'unit3_usage') THEN
        EXECUTE 'INSERT INTO legacy_price_archive (company_id, entity_kind, entity_code, item_id, unit, price_kind, value, value_text, source_table, source_migration, detail) SELECT company_id, ''item'', code, item_id, COALESCE(NULLIF(unit3, ''''), ''unit3''), ''Usage'', NULL, unit3_usage, ''items'', ''199_drop_unit_usage_customer_price.sql'', ''column=unit3_usage'' FROM items WHERE TRIM(COALESCE(unit3_usage, '''')) <> '''' ON CONFLICT DO NOTHING';
    END IF;
END $$;

DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM information_schema.columns
               WHERE table_name = 'items' AND column_name = 'unit4_usage') THEN
        EXECUTE 'INSERT INTO legacy_price_archive (company_id, entity_kind, entity_code, item_id, unit, price_kind, value, value_text, source_table, source_migration, detail) SELECT company_id, ''item'', code, item_id, COALESCE(NULLIF(unit4, ''''), ''unit4''), ''Usage'', NULL, unit4_usage, ''items'', ''199_drop_unit_usage_customer_price.sql'', ''column=unit4_usage'' FROM items WHERE TRIM(COALESCE(unit4_usage, '''')) <> '''' ON CONFLICT DO NOTHING';
    END IF;
END $$;

DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM information_schema.columns
               WHERE table_name = 'items' AND column_name = 'unit5_usage') THEN
        EXECUTE 'INSERT INTO legacy_price_archive (company_id, entity_kind, entity_code, item_id, unit, price_kind, value, value_text, source_table, source_migration, detail) SELECT company_id, ''item'', code, item_id, COALESCE(NULLIF(unit5, ''''), ''unit5''), ''Usage'', NULL, unit5_usage, ''items'', ''199_drop_unit_usage_customer_price.sql'', ''column=unit5_usage'' FROM items WHERE TRIM(COALESCE(unit5_usage, '''')) <> '''' ON CONFLICT DO NOTHING';
    END IF;
END $$;

INSERT INTO legacy_price_archive (company_id, entity_kind, entity_code, item_id, unit, price_kind,
     value, value_text, source_table, source_migration, detail)
SELECT company_id, 'party', code, NULL, '', 'PriceTier', NULL,
       price_tier, 'parties', '200_customer_price_history.sql',
       'kind=' || kind || '|party_id=' || id::text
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
       'kind=' || kind || '|party_id=' || id::text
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
-- @shoutech-migration 224_phenix_p1_cards.sql 98A51241EB5CD924A688EABF6D133580DC96431EDF518506675DFDCA35C862B8 CA410D635CDEF69B7156EB6EE54D4E3B226CE203E36B51EBB7D9272C8A2239C8 CA410D635CDEF69B7156EB6EE54D4E3B226CE203E36B51EBB7D9272C8A2239C8 CA410D635CDEF69B7156EB6EE54D4E3B226CE203E36B51EBB7D9272C8A2239C8
-- 224 - Phenix P1 cards (2026-12-31): representative card fields +
-- invoice sales_rep_id FK (name snapshot kept), asset class card with
-- depreciation/account defaults, asset transfer log, asset branch/
-- cost-centre/custodian link, bulk-reprice batch + lines for atomic
-- apply/rollback audit. Additive only; existing rows keep defaults.
ALTER TABLE sales_reps ADD COLUMN IF NOT EXISTS gl_account_code TEXT;
ALTER TABLE sales_reps ADD COLUMN IF NOT EXISTS address TEXT;
ALTER TABLE sales_reps ADD COLUMN IF NOT EXISTS email TEXT;
ALTER TABLE sales_reps ADD COLUMN IF NOT EXISTS mobile TEXT;
ALTER TABLE sales_reps ADD COLUMN IF NOT EXISTS commission_type TEXT NOT NULL DEFAULT 'Percent';
ALTER TABLE sales_reps ADD COLUMN IF NOT EXISTS branch_code TEXT;
ALTER TABLE sales_reps ADD COLUMN IF NOT EXISTS barcode TEXT;
ALTER TABLE sales_reps ADD COLUMN IF NOT EXISTS currency_code TEXT;
ALTER TABLE sales_reps ADD COLUMN IF NOT EXISTS credit_limit NUMERIC NOT NULL DEFAULT 0;
ALTER TABLE sales_reps ADD COLUMN IF NOT EXISTS linked_user_id TEXT;
ALTER TABLE sales_reps ADD COLUMN IF NOT EXISTS supervisor_id uuid;
ALTER TABLE sales_reps ADD COLUMN IF NOT EXISTS cost_center_code TEXT;
ALTER TABLE sales_documents ADD COLUMN IF NOT EXISTS sales_rep_id uuid;
ALTER TABLE purchase_documents ADD COLUMN IF NOT EXISTS sales_rep_id uuid;
ALTER TABLE fixed_assets ADD COLUMN IF NOT EXISTS asset_class_id uuid;
ALTER TABLE fixed_assets ADD COLUMN IF NOT EXISTS branch_code TEXT;
ALTER TABLE fixed_assets ADD COLUMN IF NOT EXISTS cost_center_code TEXT;
ALTER TABLE fixed_assets ADD COLUMN IF NOT EXISTS custodian TEXT;
CREATE INDEX IF NOT EXISTS ix_sales_documents_sales_rep ON sales_documents(company_id, sales_rep_id);
CREATE INDEX IF NOT EXISTS ix_purchase_documents_sales_rep ON purchase_documents(company_id, sales_rep_id);
CREATE INDEX IF NOT EXISTS ix_sales_reps_supervisor ON sales_reps(company_id, supervisor_id);
-- Backfill the FK from the free-text snapshot where it matches a rep
-- code or name in the same company; unmatched text stays snapshot-only.
UPDATE sales_documents SET sales_rep_id = (SELECT r.id FROM sales_reps r WHERE r.company_id = sales_documents.company_id AND r.is_deleted = FALSE AND (r.code = sales_documents.sales_rep_name OR r.name_en = sales_documents.sales_rep_name OR r.name_ar = sales_documents.sales_rep_name) LIMIT 1) WHERE sales_rep_id IS NULL AND sales_rep_name IS NOT NULL AND sales_rep_name <> '';
UPDATE purchase_documents SET sales_rep_id = (SELECT r.id FROM sales_reps r WHERE r.company_id = purchase_documents.company_id AND r.is_deleted = FALSE AND (r.code = purchase_documents.sales_rep_name OR r.name_en = purchase_documents.sales_rep_name OR r.name_ar = purchase_documents.sales_rep_name) LIMIT 1) WHERE sales_rep_id IS NULL AND sales_rep_name IS NOT NULL AND sales_rep_name <> '';
CREATE TABLE IF NOT EXISTS asset_classes (
    id uuid PRIMARY KEY,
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
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    is_deleted BOOLEAN NOT NULL DEFAULT FALSE,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_by TEXT,
    updated_at TEXT
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_asset_classes_company_code ON asset_classes(company_id, code) WHERE is_deleted = FALSE;
CREATE TABLE IF NOT EXISTS asset_transfers (
    id uuid PRIMARY KEY,
    company_id TEXT NOT NULL,
    asset_id uuid NOT NULL,
    transfer_date TEXT NOT NULL,
    from_location TEXT, to_location TEXT,
    from_branch_code TEXT, to_branch_code TEXT,
    from_cost_center_code TEXT, to_cost_center_code TEXT,
    from_custodian TEXT, to_custodian TEXT,
    notes TEXT,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now()
);
CREATE INDEX IF NOT EXISTS ix_asset_transfers_asset ON asset_transfers(company_id, asset_id, transfer_date);
CREATE TABLE IF NOT EXISTS reprice_batches (
    id uuid PRIMARY KEY,
    company_id TEXT NOT NULL,
    mode TEXT NOT NULL,
    value NUMERIC NOT NULL,
    round_step NUMERIC NOT NULL DEFAULT 0,
    price_field TEXT NOT NULL,
    scope TEXT NOT NULL DEFAULT '',
    status TEXT NOT NULL DEFAULT 'Applied' CHECK (status IN ('Applied','RolledBack')),
    applied_by TEXT NOT NULL,
    applied_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    rolled_back_by TEXT,
    rolled_back_at TEXT
);
CREATE TABLE IF NOT EXISTS reprice_batch_lines (
    id uuid PRIMARY KEY,
    batch_id uuid NOT NULL,
    company_id TEXT NOT NULL,
    item_id BIGINT NOT NULL,
    item_code TEXT NOT NULL,
    price_field TEXT NOT NULL,
    old_price NUMERIC NOT NULL,
    new_price NUMERIC NOT NULL
);
CREATE INDEX IF NOT EXISTS ix_reprice_batch_lines_batch ON reprice_batch_lines(company_id, batch_id);
