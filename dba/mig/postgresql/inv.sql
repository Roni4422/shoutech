-- @shoutech-migration 007_inventory_indexes.sql 6183D1C75C5FA35D27962243112894DD5D1BFF79E78A436C98AFED42362E97E2 CBF3404BCA9F2FB42F990BE90D3FB82F05DA9FBA1ABD86D14752E0ADDAA1813C CBF3404BCA9F2FB42F990BE90D3FB82F05DA9FBA1ABD86D14752E0ADDAA1813C CBF3404BCA9F2FB42F990BE90D3FB82F05DA9FBA1ABD86D14752E0ADDAA1813C
-- Query-performance indexes for the shared inventory ledger.
-- This migration is additive and preserves all existing business rows.
CREATE INDEX IF NOT EXISTS ix_products_company_name
    ON products(company_id, product_code, product_id);

CREATE INDEX IF NOT EXISTS ix_products_company_class
    ON products(company_id, class_id, is_deleted);

CREATE INDEX IF NOT EXISTS ix_stock_movements_company_product_date
    ON stock_movements(company_id, product_id, movement_date, movement_id);

CREATE INDEX IF NOT EXISTS ix_stock_movements_company_type_date
    ON stock_movements(company_id, movement_type, movement_date);

CREATE INDEX IF NOT EXISTS ix_stock_balances_company_warehouse_active
    ON stock_balances(company_id, warehouse_id, is_deleted, product_id);

-- Standardize inventory quantities to six decimal places for fractional units.
ALTER TABLE stock_balances
    ALTER COLUMN available_qty TYPE numeric(18,6) USING available_qty::numeric(18,6);

ALTER TABLE stock_movements
    ALTER COLUMN quantity TYPE numeric(18,6) USING quantity::numeric(18,6);
-- @shoutech-migration 015_inventory_schema.sql BFAC61B6D144D925E11F54192693CEAF9EC69D42757C97B3897010E368FCDA7D 28B22AC01A6C0DA4DBCBFFB1F96F581753B2697CC4DD164092E7562DED293BEC 28B22AC01A6C0DA4DBCBFFB1F96F581753B2697CC4DD164092E7562DED293BEC 28B22AC01A6C0DA4DBCBFFB1F96F581753B2697CC4DD164092E7562DED293BEC
-- Inventory schema is owned by DBA migrations. Service code must not create tables.
        CREATE TABLE IF NOT EXISTS items (
            item_id BIGSERIAL PRIMARY KEY,
            company_id TEXT NOT NULL DEFAULT '',
            code TEXT NOT NULL,
            name_ar TEXT NOT NULL,
            name_en TEXT NOT NULL DEFAULT '',
            name_print_ar TEXT NOT NULL DEFAULT '',
            name_print_en TEXT NOT NULL DEFAULT '',
            short_name TEXT NOT NULL DEFAULT '',
            search_name TEXT NOT NULL DEFAULT '',
            alt_code TEXT,
            old_code TEXT,
            supplier_code TEXT,
            customer_code TEXT,
            manufacturer_code TEXT,
            hs_code TEXT,
            gtin TEXT,
            sku_external TEXT,
            pos_name TEXT NOT NULL DEFAULT '',
            group_code TEXT,
            class_code TEXT,
            sub_class TEXT,
            brand TEXT,
            model TEXT,
            color TEXT,
            size_spec TEXT,
            grade TEXT,
            class1 TEXT,
            class2 TEXT,
            class3 TEXT,
            class4 TEXT,
            class5 TEXT,
            product_line TEXT,
            abc_class TEXT,
            season TEXT,
            item_type TEXT NOT NULL DEFAULT 'Stock',
            status TEXT NOT NULL DEFAULT 'Active',
            lifecycle_status TEXT NOT NULL DEFAULT 'Active',
            make_or_buy TEXT NOT NULL DEFAULT 'Buy',
            stock_stage TEXT NOT NULL DEFAULT 'Finished',
            is_stocked BOOLEAN NOT NULL DEFAULT TRUE,
            is_purchased BOOLEAN NOT NULL DEFAULT TRUE,
            is_sold BOOLEAN NOT NULL DEFAULT TRUE,
            is_produced BOOLEAN NOT NULL DEFAULT FALSE,
            is_service BOOLEAN NOT NULL DEFAULT FALSE,
            weight_net NUMERIC NOT NULL DEFAULT 0,
            weight_gross NUMERIC NOT NULL DEFAULT 0,
            weight_unit TEXT,
            volume NUMERIC NOT NULL DEFAULT 0,
            volume_unit TEXT,
            length NUMERIC NOT NULL DEFAULT 0,
            width NUMERIC NOT NULL DEFAULT 0,
            height NUMERIC NOT NULL DEFAULT 0,
            dim_unit TEXT,
            area NUMERIC NOT NULL DEFAULT 0,
            area_unit TEXT,
            pack_qty NUMERIC NOT NULL DEFAULT 0,
            units_per_parcel NUMERIC NOT NULL DEFAULT 0,
            origin_country TEXT,
            manufacturer TEXT,
            brand_owner TEXT,
            source TEXT,
            warranty_months INTEGER NOT NULL DEFAULT 0,
            catalogue_ref TEXT,
            web_url TEXT,
            tags TEXT NOT NULL DEFAULT '',
            unit1 TEXT,
            unit1_factor NUMERIC NOT NULL DEFAULT 1,
            unit1_barcode TEXT,
            unit2 TEXT,
            unit2_factor NUMERIC NOT NULL DEFAULT 1,
            unit2_barcode TEXT,
            unit3 TEXT,
            unit3_factor NUMERIC NOT NULL DEFAULT 1,
            unit3_barcode TEXT,
            unit4 TEXT,
            unit4_factor NUMERIC NOT NULL DEFAULT 1,
            unit4_barcode TEXT,
            unit5 TEXT,
            unit5_factor NUMERIC NOT NULL DEFAULT 1,
            unit5_barcode TEXT,
            default_unit TEXT,
            purchase_unit TEXT,
            sales_unit TEXT,
            cost_method TEXT NOT NULL DEFAULT 'WeightedAvg',
            cost NUMERIC NOT NULL DEFAULT 0,
            standard_cost NUMERIC NOT NULL DEFAULT 0,
            last_purchase_cost NUMERIC NOT NULL DEFAULT 0,
            avg_cost NUMERIC NOT NULL DEFAULT 0,
            cost_currency TEXT NOT NULL DEFAULT '',
            overhead_pct NUMERIC NOT NULL DEFAULT 0,
            landed_cost NUMERIC NOT NULL DEFAULT 0,
            last_purchase_date TEXT,
            price_retail NUMERIC NOT NULL DEFAULT 0,
            price_wholesale NUMERIC NOT NULL DEFAULT 0,
            price_special NUMERIC NOT NULL DEFAULT 0,
            price_min NUMERIC NOT NULL DEFAULT 0,
            price_list NUMERIC NOT NULL DEFAULT 0,
            price_export NUMERIC NOT NULL DEFAULT 0,
            price_distributor NUMERIC NOT NULL DEFAULT 0,
            price_online NUMERIC NOT NULL DEFAULT 0,
            price_currency TEXT NOT NULL DEFAULT '',
            margin_target_pct NUMERIC NOT NULL DEFAULT 0,
            discount_max_pct NUMERIC NOT NULL DEFAULT 0,
            allow_invoice_disc BOOLEAN NOT NULL DEFAULT TRUE,
            price_includes_tax BOOLEAN NOT NULL DEFAULT FALSE,
            qty_on_hand NUMERIC NOT NULL DEFAULT 0,
            min_qty NUMERIC NOT NULL DEFAULT 0,
            max_qty NUMERIC NOT NULL DEFAULT 0,
            reorder_qty NUMERIC NOT NULL DEFAULT 0,
            safety_stock NUMERIC NOT NULL DEFAULT 0,
            default_warehouse TEXT,
            shelf_bin TEXT,
            lead_time_days INTEGER NOT NULL DEFAULT 0,
            lot_size NUMERIC NOT NULL DEFAULT 0,
            order_multiple NUMERIC NOT NULL DEFAULT 0,
            economic_order_qty NUMERIC NOT NULL DEFAULT 0,
            replenishment_method TEXT NOT NULL DEFAULT 'Manual',
            has_expiry BOOLEAN NOT NULL DEFAULT FALSE,
            shelf_life_days INTEGER NOT NULL DEFAULT 0,
            alert_before_expiry_days INTEGER NOT NULL DEFAULT 0,
            has_serial BOOLEAN NOT NULL DEFAULT FALSE,
            has_batch BOOLEAN NOT NULL DEFAULT FALSE,
            has_lot BOOLEAN NOT NULL DEFAULT FALSE,
            track_location BOOLEAN NOT NULL DEFAULT FALSE,
            quality_check_required BOOLEAN NOT NULL DEFAULT FALSE,
            is_taxable BOOLEAN NOT NULL DEFAULT FALSE,
            tax_rate NUMERIC NOT NULL DEFAULT 0,
            tax_code TEXT,
            tax_account TEXT,
            tax_type TEXT,
            is_zero_rated BOOLEAN NOT NULL DEFAULT FALSE,
            acc_inventory TEXT,
            acc_sales TEXT,
            acc_sales_return TEXT,
            acc_cogs TEXT,
            acc_purchase TEXT,
            acc_purchase_return TEXT,
            acc_expense TEXT,
            acc_wip TEXT,
            allow_sale BOOLEAN NOT NULL DEFAULT TRUE,
            allow_purchase BOOLEAN NOT NULL DEFAULT TRUE,
            allow_return BOOLEAN NOT NULL DEFAULT TRUE,
            allow_negative BOOLEAN NOT NULL DEFAULT FALSE,
            commission_pct NUMERIC NOT NULL DEFAULT 0,
            bonus_qty NUMERIC NOT NULL DEFAULT 0,
            bonus_item_code TEXT,
            min_sale_qty NUMERIC NOT NULL DEFAULT 0,
            max_sale_qty NUMERIC NOT NULL DEFAULT 0,
            sales_blocked BOOLEAN NOT NULL DEFAULT FALSE,
            image_path TEXT,
            image_path2 TEXT,
            attachment_path TEXT,
            description TEXT NOT NULL DEFAULT '',
            notes TEXT NOT NULL DEFAULT '',
            internal_notes TEXT NOT NULL DEFAULT '',
            spec_sheet TEXT NOT NULL DEFAULT '',
            label_text TEXT NOT NULL DEFAULT '',
            units_json TEXT NOT NULL DEFAULT '[]',
            prices_json TEXT NOT NULL DEFAULT '[]',
            attributes_json TEXT NOT NULL DEFAULT '{}',
            is_deleted BOOLEAN NOT NULL DEFAULT FALSE,
            created_at TIMESTAMPTZ NOT NULL DEFAULT CURRENT_TIMESTAMP,
            updated_at TIMESTAMPTZ,
            created_by TEXT,
            updated_by TEXT,
            UNIQUE(company_id, code)
        );
        CREATE INDEX IF NOT EXISTS ix_items_code ON items(company_id, code);
        CREATE INDEX IF NOT EXISTS ix_items_group ON items(company_id, group_code);
        CREATE TABLE IF NOT EXISTS item_attributes (
            attr_id BIGSERIAL PRIMARY KEY, company_id TEXT NOT NULL DEFAULT '',
            item_id BIGINT NOT NULL, attr_key TEXT NOT NULL, attr_value TEXT NOT NULL DEFAULT '',
            attr_group TEXT NOT NULL DEFAULT '', sort_order INTEGER NOT NULL DEFAULT 0,
            UNIQUE(company_id, item_id, attr_key));
        CREATE TABLE IF NOT EXISTS item_extra_barcodes (
            barcode_id BIGSERIAL PRIMARY KEY, company_id TEXT NOT NULL DEFAULT '',
            item_id BIGINT NOT NULL, barcode TEXT NOT NULL, barcode_type TEXT NOT NULL DEFAULT 'EAN',
            unit_name TEXT, UNIQUE(company_id, barcode));
        CREATE TABLE IF NOT EXISTS item_price_list (
            price_id BIGSERIAL PRIMARY KEY, company_id TEXT NOT NULL DEFAULT '',
            item_id BIGINT NOT NULL, price_level TEXT NOT NULL, price NUMERIC NOT NULL DEFAULT 0,
            currency TEXT NOT NULL DEFAULT '', unit_name TEXT, valid_from TEXT, valid_to TEXT);
        CREATE TABLE IF NOT EXISTS item_suppliers (
            id BIGSERIAL PRIMARY KEY, company_id TEXT NOT NULL DEFAULT '',
            item_id BIGINT NOT NULL, supplier_code TEXT NOT NULL, supplier_item_code TEXT,
            lead_time_days INTEGER NOT NULL DEFAULT 0, min_order_qty NUMERIC NOT NULL DEFAULT 0,
            is_preferred INTEGER NOT NULL DEFAULT 0);
        CREATE TABLE IF NOT EXISTS item_stock_balances (
            stock_balance_id BIGSERIAL PRIMARY KEY,
            company_id TEXT NOT NULL, warehouse_id BIGINT NOT NULL, item_id BIGINT NOT NULL,
            available_qty NUMERIC(18,4) NOT NULL DEFAULT 0, reserved_qty NUMERIC(18,4) NOT NULL DEFAULT 0,
            average_cost NUMERIC(18,6) NOT NULL DEFAULT 0, last_cost NUMERIC(18,6) NOT NULL DEFAULT 0,
            last_updated TIMESTAMPTZ NOT NULL DEFAULT NOW(), is_deleted BOOLEAN NOT NULL DEFAULT FALSE,
            UNIQUE(company_id, warehouse_id, item_id));
        CREATE INDEX IF NOT EXISTS ix_item_stock_balances_wh_mat
            ON item_stock_balances(company_id, warehouse_id, item_id)
            WHERE is_deleted = FALSE;
        CREATE TABLE IF NOT EXISTS item_stock_movements (
            stock_movement_id BIGSERIAL PRIMARY KEY,
            company_id TEXT NOT NULL, warehouse_id BIGINT NOT NULL, item_id BIGINT NOT NULL,
            movement_date TIMESTAMPTZ NOT NULL, movement_type VARCHAR(30) NOT NULL, document_no TEXT NOT NULL,
            qty_in NUMERIC(18,4) NOT NULL DEFAULT 0, qty_out NUMERIC(18,4) NOT NULL DEFAULT 0,
            unit_cost NUMERIC(18,6) NOT NULL DEFAULT 0, note TEXT, is_deleted BOOLEAN NOT NULL DEFAULT FALSE);
        CREATE INDEX IF NOT EXISTS ix_item_stock_movements_wh_mat_date
            ON item_stock_movements(company_id, warehouse_id, item_id, movement_date);
ALTER TABLE items ADD COLUMN IF NOT EXISTS deleted_at TIMESTAMPTZ;
ALTER TABLE items ADD COLUMN IF NOT EXISTS deleted_by TEXT;
-- @shoutech-migration 016_item_groups_warehouses.sql 6934ACB05CEAEADADC46F3089E2A8A79762375E01B3BA0F74B8CA9B4869A6C15 295A11E4B5AECF3EDE52592BF92FD73B0569E4FE9D98D3067561D60FBDA26FE3 295A11E4B5AECF3EDE52592BF92FD73B0569E4FE9D98D3067561D60FBDA26FE3 295A11E4B5AECF3EDE52592BF92FD73B0569E4FE9D98D3067561D60FBDA26FE3
-- Items groups, card sequences, and warehouses are DBA-owned schema.
CREATE TABLE IF NOT EXISTS item_groups (
    group_id BIGSERIAL PRIMARY KEY,
    company_id TEXT NOT NULL DEFAULT '',
    card_no BIGINT,
    group_code TEXT NOT NULL,
    group_name TEXT NOT NULL DEFAULT '',
    group_name_en TEXT NOT NULL DEFAULT '',
    parent_code BIGINT,
    warehouse TEXT,
    notes TEXT NOT NULL DEFAULT '',
    general_specs TEXT NOT NULL DEFAULT '',
    image_path TEXT,
    is_sales_class INTEGER NOT NULL DEFAULT 0,
    is_deleted INTEGER NOT NULL DEFAULT 0,
    status TEXT NOT NULL DEFAULT 'Active',
    created_by TEXT,
    created_at TEXT,
    updated_by TEXT,
    updated_at TEXT
);
ALTER TABLE item_groups ADD COLUMN IF NOT EXISTS deleted_at TIMESTAMPTZ;
ALTER TABLE item_groups ADD COLUMN IF NOT EXISTS deleted_by TEXT;
ALTER TABLE item_groups ADD COLUMN IF NOT EXISTS card_no BIGINT;
ALTER TABLE item_groups ADD COLUMN IF NOT EXISTS general_specs TEXT NOT NULL DEFAULT '';
ALTER TABLE item_groups ADD COLUMN IF NOT EXISTS image_path TEXT;
ALTER TABLE item_groups ADD COLUMN IF NOT EXISTS parent_code TEXT;
ALTER TABLE item_groups ADD COLUMN IF NOT EXISTS warehouse TEXT;
ALTER TABLE item_groups ADD COLUMN IF NOT EXISTS notes TEXT NOT NULL DEFAULT '';
ALTER TABLE item_groups ADD COLUMN IF NOT EXISTS group_name_en TEXT NOT NULL DEFAULT '';
ALTER TABLE item_groups ADD COLUMN IF NOT EXISTS status TEXT NOT NULL DEFAULT 'Active';
ALTER TABLE item_groups ADD COLUMN IF NOT EXISTS is_sales_class INTEGER NOT NULL DEFAULT 0;
ALTER TABLE item_groups ADD COLUMN IF NOT EXISTS is_deleted INTEGER NOT NULL DEFAULT 0;
ALTER TABLE item_groups ADD COLUMN IF NOT EXISTS created_by TEXT;
ALTER TABLE item_groups ADD COLUMN IF NOT EXISTS created_at TEXT;
ALTER TABLE item_groups ADD COLUMN IF NOT EXISTS updated_by TEXT;
ALTER TABLE item_groups ADD COLUMN IF NOT EXISTS updated_at TEXT;
ALTER TABLE item_groups ADD COLUMN IF NOT EXISTS deleted_at TIMESTAMPTZ;
ALTER TABLE item_groups ADD COLUMN IF NOT EXISTS deleted_by TEXT;
CREATE TABLE IF NOT EXISTS item_group_sequences (
    company_id TEXT PRIMARY KEY,
    last_card_no BIGINT NOT NULL DEFAULT 0
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_item_groups_company_card
    ON item_groups(company_id, card_no);
CREATE TABLE IF NOT EXISTS warehouses (
    warehouse_id BIGSERIAL PRIMARY KEY,
    company_id TEXT NOT NULL DEFAULT '',
    card_no BIGINT NOT NULL DEFAULT 0,
    warehouse_code BIGINT NOT NULL DEFAULT 0,
    warehouse_name_ar TEXT NOT NULL DEFAULT '',
    warehouse_name_en TEXT,
    parent_code BIGINT,
    address_line1 TEXT,
    city TEXT,
    region TEXT,
    country TEXT,
    phone TEXT,
    aisle TEXT,
    rack TEXT,
    shelf TEXT,
    notes TEXT,
    is_default INTEGER NOT NULL DEFAULT 0,
    is_active INTEGER NOT NULL DEFAULT 1,
    is_deleted INTEGER NOT NULL DEFAULT 0,
    created_at TEXT,
    updated_at TEXT
);
ALTER TABLE warehouses ADD COLUMN IF NOT EXISTS deleted_at TIMESTAMPTZ;
ALTER TABLE warehouses ADD COLUMN IF NOT EXISTS deleted_by TEXT;
ALTER TABLE warehouses ADD COLUMN IF NOT EXISTS card_no BIGINT NOT NULL DEFAULT 0;
ALTER TABLE warehouses ADD COLUMN IF NOT EXISTS warehouse_code BIGINT NOT NULL DEFAULT 0;
ALTER TABLE warehouses ADD COLUMN IF NOT EXISTS warehouse_name_ar TEXT NOT NULL DEFAULT '';
ALTER TABLE warehouses ADD COLUMN IF NOT EXISTS warehouse_name_en TEXT;
ALTER TABLE warehouses ADD COLUMN IF NOT EXISTS parent_code BIGINT;
ALTER TABLE warehouses ADD COLUMN IF NOT EXISTS address_line1 TEXT;
ALTER TABLE warehouses ADD COLUMN IF NOT EXISTS city TEXT;
ALTER TABLE warehouses ADD COLUMN IF NOT EXISTS region TEXT;
ALTER TABLE warehouses ADD COLUMN IF NOT EXISTS country TEXT;
ALTER TABLE warehouses ADD COLUMN IF NOT EXISTS phone TEXT;
ALTER TABLE warehouses ADD COLUMN IF NOT EXISTS aisle TEXT;
ALTER TABLE warehouses ADD COLUMN IF NOT EXISTS rack TEXT;
ALTER TABLE warehouses ADD COLUMN IF NOT EXISTS shelf TEXT;
ALTER TABLE warehouses ADD COLUMN IF NOT EXISTS notes TEXT;
ALTER TABLE warehouses ADD COLUMN IF NOT EXISTS is_default INTEGER NOT NULL DEFAULT 0;
ALTER TABLE warehouses ADD COLUMN IF NOT EXISTS is_active INTEGER NOT NULL DEFAULT 1;
ALTER TABLE warehouses ADD COLUMN IF NOT EXISTS is_deleted INTEGER NOT NULL DEFAULT 0;
ALTER TABLE warehouses ADD COLUMN IF NOT EXISTS created_at TEXT;
ALTER TABLE warehouses ADD COLUMN IF NOT EXISTS updated_at TEXT;
ALTER TABLE warehouses ADD COLUMN IF NOT EXISTS deleted_at TIMESTAMPTZ;
ALTER TABLE warehouses ADD COLUMN IF NOT EXISTS deleted_by TEXT;
CREATE UNIQUE INDEX IF NOT EXISTS ux_warehouses_company_cardno
    ON warehouses(company_id, card_no) WHERE card_no > 0 AND is_deleted = 0;
CREATE INDEX IF NOT EXISTS ix_warehouses_company
    ON warehouses(company_id, is_active) WHERE is_deleted = 0;
-- @shoutech-migration 053_valuation_engine.sql AC10F6782E8B431C8C6560C911FCE6398D50FEBF2ADE650AF10E40D85D7FF742 CD7C7C5B645F44FE0B252C3CD2F8820A973B894273913C25C920B38F9265E528 CD7C7C5B645F44FE0B252C3CD2F8820A973B894273913C25C920B38F9265E528 CD7C7C5B645F44FE0B252C3CD2F8820A973B894273913C25C920B38F9265E528
-- ============================================================================
-- 053 - Stock valuation engine (PostgreSQL)
-- PostgreSQL counterpart of sqlite/053_valuation_engine.sql (Fix Phase
-- Step 6, Phase B design section 1). See the SQLite file for the design
-- notes and the numbering note (053 applies cleanly after 059-061).
-- ============================================================================

ALTER TABLE item_stock_movements ADD COLUMN IF NOT EXISTS balance_qty_after NUMERIC;
ALTER TABLE item_stock_movements ADD COLUMN IF NOT EXISTS valuation_rate NUMERIC;
ALTER TABLE item_stock_movements ADD COLUMN IF NOT EXISTS stock_value_after NUMERIC;
ALTER TABLE item_stock_movements ADD COLUMN IF NOT EXISTS cost_amount NUMERIC;
ALTER TABLE item_stock_movements ADD COLUMN IF NOT EXISTS valuation_method TEXT;
ALTER TABLE item_stock_movements ADD COLUMN IF NOT EXISTS repost_batch_id TEXT;

ALTER TABLE item_stock_balances ADD COLUMN IF NOT EXISTS stock_value NUMERIC NOT NULL DEFAULT 0;

CREATE TABLE IF NOT EXISTS stock_cost_layers (
    layer_id BIGSERIAL PRIMARY KEY,
    company_id TEXT NOT NULL,
    warehouse_id INTEGER NOT NULL,
    item_id INTEGER NOT NULL,
    source_movement_id INTEGER,
    layer_date TEXT NOT NULL DEFAULT '',
    qty_in NUMERIC NOT NULL DEFAULT 0,
    qty_remaining NUMERIC NOT NULL DEFAULT 0,
    unit_cost NUMERIC NOT NULL DEFAULT 0,
    is_open BOOLEAN NOT NULL DEFAULT TRUE,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now()
);
CREATE INDEX IF NOT EXISTS ix_stock_cost_layers_queue
    ON stock_cost_layers(company_id, warehouse_id, item_id, is_open, layer_date, layer_id);

CREATE TABLE IF NOT EXISTS stock_revaluation_jobs (
    job_id TEXT NOT NULL PRIMARY KEY,
    company_id TEXT NOT NULL,
    warehouse_id INTEGER,
    item_id INTEGER,
    from_date TEXT NOT NULL,
    reason TEXT,
    status TEXT NOT NULL DEFAULT 'Pending',
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    completed_at TIMESTAMPTZ,
    movements_replayed INTEGER NOT NULL DEFAULT 0,
    value_delta NUMERIC NOT NULL DEFAULT 0,
    error TEXT
);
CREATE INDEX IF NOT EXISTS ix_stock_revaluation_jobs_company
    ON stock_revaluation_jobs(company_id, created_at);

UPDATE item_stock_balances
SET stock_value = available_qty * average_cost
WHERE stock_value = 0 AND average_cost <> 0;

UPDATE item_stock_movements
SET valuation_rate = unit_cost,
    cost_amount = (qty_in - qty_out) * unit_cost,
    valuation_method = 'Legacy'
WHERE valuation_rate IS NULL;

INSERT INTO stock_cost_layers
    (company_id, warehouse_id, item_id, source_movement_id, layer_date,
     qty_in, qty_remaining, unit_cost, is_open)
SELECT b.company_id, b.warehouse_id, b.item_id, NULL,
       COALESCE((SELECT MAX(x.movement_date)::TEXT FROM item_stock_movements x
                  WHERE x.company_id = b.company_id
                    AND x.warehouse_id = b.warehouse_id
                    AND x.item_id = b.item_id
                    AND x.is_deleted = FALSE), CURRENT_DATE::TEXT),
       b.available_qty, b.available_qty, b.average_cost, TRUE
FROM item_stock_balances b
JOIN items m
  ON m.company_id = b.company_id AND m.item_id = b.item_id
WHERE b.is_deleted = FALSE AND b.available_qty > 0
  AND COALESCE(m.cost_method, 'WeightedAvg') IN ('FIFO', 'LIFO')
  AND NOT EXISTS (SELECT 1 FROM stock_cost_layers l
                  WHERE l.company_id = b.company_id
                    AND l.warehouse_id = b.warehouse_id
                    AND l.item_id = b.item_id);

INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('INV.VALUATION.VIEW','Inventory Valuation - View','INVENTORY','VALUATION','VIEW','Inventory Valuation - View','Inventory Valuation - View','View inventory valuation (Phase B 053)',340,false) ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;
INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('INV.VALUATION.RECALC','Inventory Valuation - Recalculate Costs','INVENTORY','VALUATION','RECALC','Inventory Valuation - Recalculate Costs','Inventory Valuation - Recalculate Costs','Run the Recalculate Costs job (Phase B 053)',341,true) ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;

INSERT INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code = 'ROLE_ADMINISTRATOR' AND r.is_active = true AND p.is_active = true AND p.permission_code IN ('INV.VALUATION.VIEW','INV.VALUATION.RECALC') ON CONFLICT DO NOTHING;
INSERT INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code = 'ROLE_USER' AND r.is_active = true AND p.is_active = true AND p.permission_code IN ('INV.VALUATION.VIEW','INV.VALUATION.RECALC') ON CONFLICT DO NOTHING;
INSERT INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code = 'ROLE_VIEWER' AND r.is_active = true AND p.is_active = true AND p.permission_code IN ('INV.VALUATION.VIEW') ON CONFLICT DO NOTHING;
-- @shoutech-migration 054_batch_serial.sql FAC3FBAAE2F5A9DDBDB42E0ECDFB0098D3278E013701D0AADDA4F85621D49039 BECCBAA0085947F9495BC76E8A95C16FF801976F996A934EF0A9E17B87AA9570 BECCBAA0085947F9495BC76E8A95C16FF801976F996A934EF0A9E17B87AA9570 BECCBAA0085947F9495BC76E8A95C16FF801976F996A934EF0A9E17B87AA9570
-- ============================================================================
-- 054 - Batch / serial tracking (PostgreSQL)
-- PostgreSQL counterpart of sqlite/054_batch_serial.sql (Phase B design
-- section 2). See the SQLite file for the design notes, the existing-stock
-- rule (decision B3: no fabricated batches) and the numbering note (054
-- applies cleanly after 059-064).
-- ============================================================================

ALTER TABLE items ADD COLUMN IF NOT EXISTS removal_strategy TEXT NOT NULL DEFAULT 'FIFO';

CREATE TABLE IF NOT EXISTS stock_batches (
    batch_id BIGSERIAL PRIMARY KEY,
    company_id TEXT NOT NULL,
    item_id INTEGER NOT NULL,
    batch_no TEXT NOT NULL,
    supplier_batch_no TEXT,
    mfg_date TEXT,
    expiry_date TEXT,
    source_doc_kind TEXT NOT NULL DEFAULT '',
    source_doc_no TEXT NOT NULL DEFAULT '',
    supplier_party_id INTEGER,
    status TEXT NOT NULL DEFAULT 'Active',
    notes TEXT,
    is_deleted BOOLEAN NOT NULL DEFAULT FALSE,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_at TIMESTAMPTZ,
    created_by TEXT,
    updated_by TEXT,
    UNIQUE(company_id, item_id, batch_no)
);
CREATE INDEX IF NOT EXISTS ix_stock_batches_item
    ON stock_batches(company_id, item_id, is_deleted);
CREATE INDEX IF NOT EXISTS ix_stock_batches_expiry
    ON stock_batches(company_id, expiry_date, status)
    WHERE is_deleted = FALSE;

CREATE TABLE IF NOT EXISTS stock_batch_balances (
    company_id TEXT NOT NULL,
    warehouse_id INTEGER NOT NULL,
    batch_id INTEGER NOT NULL,
    qty_on_hand NUMERIC NOT NULL DEFAULT 0,
    reserved_qty NUMERIC NOT NULL DEFAULT 0,
    last_updated TIMESTAMPTZ NOT NULL DEFAULT now(),
    PRIMARY KEY (company_id, warehouse_id, batch_id)
);
CREATE INDEX IF NOT EXISTS ix_stock_batch_balances_batch
    ON stock_batch_balances(company_id, batch_id);

CREATE TABLE IF NOT EXISTS stock_serials (
    serial_id BIGSERIAL PRIMARY KEY,
    company_id TEXT NOT NULL,
    item_id INTEGER NOT NULL,
    serial_no TEXT NOT NULL,
    batch_id INTEGER,
    status TEXT NOT NULL DEFAULT 'InStock',
    current_warehouse_id INTEGER,
    party_id INTEGER,
    warranty_expiry TEXT,
    source_doc_kind TEXT NOT NULL DEFAULT '',
    source_doc_no TEXT NOT NULL DEFAULT '',
    is_deleted BOOLEAN NOT NULL DEFAULT FALSE,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_at TIMESTAMPTZ,
    created_by TEXT,
    updated_by TEXT,
    UNIQUE(company_id, item_id, serial_no)
);
CREATE INDEX IF NOT EXISTS ix_stock_serials_item_status
    ON stock_serials(company_id, item_id, status, is_deleted);
CREATE INDEX IF NOT EXISTS ix_stock_serials_batch
    ON stock_serials(company_id, batch_id);

CREATE TABLE IF NOT EXISTS stock_movement_allocations (
    allocation_id BIGSERIAL PRIMARY KEY,
    stock_movement_id INTEGER NOT NULL,
    batch_id INTEGER,
    serial_id INTEGER,
    qty NUMERIC NOT NULL DEFAULT 0,
    expiry_date TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now()
);
CREATE INDEX IF NOT EXISTS ix_stock_movement_allocations_movement
    ON stock_movement_allocations(stock_movement_id);
CREATE INDEX IF NOT EXISTS ix_stock_movement_allocations_batch
    ON stock_movement_allocations(batch_id, stock_movement_id);
CREATE INDEX IF NOT EXISTS ix_stock_movement_allocations_serial
    ON stock_movement_allocations(serial_id, stock_movement_id);

INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('INV.BATCH.VIEW','Inventory Batch - View','INVENTORY','BATCH','VIEW','Inventory Batch - View','Inventory Batch - View','View batches, batch balances and batch traceability (Phase B 054)',342,false) ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;
INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('INV.BATCH.MANAGE','Inventory Batch - Manage','INVENTORY','BATCH','MANAGE','Inventory Batch - Manage','Inventory Batch - Manage','Create and maintain batches (Phase B 054)',343,false) ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;
INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('INV.SERIAL.VIEW','Inventory Serial - View','INVENTORY','SERIAL','VIEW','Inventory Serial - View','Inventory Serial - View','View serial numbers and serial traceability (Phase B 054)',344,false) ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;
INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('INV.BATCH.EXPIREDOVERRIDE','Inventory Batch - Issue Expired Batch','INVENTORY','BATCH','EXPIREDOVERRIDE','Inventory Batch - Issue Expired Batch','Inventory Batch - Issue Expired Batch','Issue an expired batch anyway; the override is recorded on the movement allocations (Phase B 054, decision B1)',345,true) ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;

INSERT INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code = 'ROLE_ADMINISTRATOR' AND r.is_active = true AND p.is_active = true AND p.permission_code IN ('INV.BATCH.VIEW','INV.BATCH.MANAGE','INV.SERIAL.VIEW','INV.BATCH.EXPIREDOVERRIDE') ON CONFLICT DO NOTHING;
INSERT INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code = 'ROLE_USER' AND r.is_active = true AND p.is_active = true AND p.permission_code IN ('INV.BATCH.VIEW','INV.BATCH.MANAGE','INV.SERIAL.VIEW') ON CONFLICT DO NOTHING;
INSERT INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code = 'ROLE_VIEWER' AND r.is_active = true AND p.is_active = true AND p.permission_code IN ('INV.BATCH.VIEW','INV.SERIAL.VIEW') ON CONFLICT DO NOTHING;
-- @shoutech-migration 064_document_target_warehouse.sql 005E1E08DDA9F70367B4245D68BBAEFB045E4CB3A4803CB94F761368A9E590D4 CC75FE321BFB2D107B884CC0354E042CE2E7ABD611C639B9BEDD1B0C387A87B2 CC75FE321BFB2D107B884CC0354E042CE2E7ABD611C639B9BEDD1B0C387A87B2 CC75FE321BFB2D107B884CC0354E042CE2E7ABD611C639B9BEDD1B0C387A87B2
-- ============================================================================
-- 064 - Document target warehouse (PostgreSQL)
-- PostgreSQL counterpart of sqlite/064_document_target_warehouse.sql
-- (Fix Phase Step 9). See the SQLite file for the full design notes:
-- sales_documents / purchase_documents gain target_warehouse_id +
-- target_warehouse_name so an InvoiceWin StockTransfer document can
-- persist its destination warehouse for the StkPost.PostTransfer engine.
-- Idempotent: ADD COLUMN IF NOT EXISTS throughout.
-- ============================================================================

ALTER TABLE sales_documents ADD COLUMN IF NOT EXISTS target_warehouse_id INTEGER;
ALTER TABLE sales_documents ADD COLUMN IF NOT EXISTS target_warehouse_name TEXT;
ALTER TABLE purchase_documents ADD COLUMN IF NOT EXISTS target_warehouse_id INTEGER;
ALTER TABLE purchase_documents ADD COLUMN IF NOT EXISTS target_warehouse_name TEXT;
-- @shoutech-migration 076_stock_posting_operations.sql 155844514D2D7836F0B895EE928A037D8B979C214B2269F0CD4F8468FEBF6F87 7C1AE9F1610D8E1E0773AEA289FEDBAB420F0E4F10A5E68CA13C081FA0A18024 7C1AE9F1610D8E1E0773AEA289FEDBAB420F0E4F10A5E68CA13C081FA0A18024 7C1AE9F1610D8E1E0773AEA289FEDBAB420F0E4F10A5E68CA13C081FA0A18024
-- Durable idempotency receipts for dedicated stock posting engines.
-- The receipt is committed in the same transaction as all stock movements.
CREATE TABLE IF NOT EXISTS stock_posting_operations (
    company_id TEXT NOT NULL,
    operation_key TEXT NOT NULL,
    operation_type TEXT NOT NULL,
    document_no TEXT NOT NULL,
    movement_count INTEGER NOT NULL DEFAULT 0 CHECK (movement_count >= 0),
    created_at TIMESTAMPTZ NOT NULL DEFAULT CURRENT_TIMESTAMP,
    PRIMARY KEY (company_id, operation_key)
);

ALTER TABLE sales_documents ADD COLUMN IF NOT EXISTS posting_operation_key TEXT;
ALTER TABLE purchase_documents ADD COLUMN IF NOT EXISTS posting_operation_key TEXT;
-- @shoutech-migration 089_smdl.sql 219DC3214119FE14FEE529E03DD74F9C695FFF56D0CDCDCF28935751959920F3 F3A40BBB46CC01B3015AE8A39FFCF495E4FD5C9A3B5B7E8C67D0F4FE4C73F22B F3A40BBB46CC01B3015AE8A39FFCF495E4FD5C9A3B5B7E8C67D0F4FE4C73F22B F3A40BBB46CC01B3015AE8A39FFCF495E4FD5C9A3B5B7E8C67D0F4FE4C73F22B
-- 089 - Preserve the exact commercial document line on stock movements (PostgreSQL).
-- Landed-cost allocation and traceability must target the receipt line's own cost layer.
ALTER TABLE item_stock_movements
    ADD COLUMN IF NOT EXISTS source_document_line_id BIGINT;
CREATE INDEX IF NOT EXISTS ix_stock_movements_source_line
    ON item_stock_movements(company_id, source_document_line_id);
-- @shoutech-migration 089_sml.sql 33615A14744226077284436BD4EA15F7095E88C68AB91415DD81BC9107A2A66B B65DE708981EE8BCF267AF9ECDCDB2AC951F4E17B1510652FC1626CFE2B07AEC B65DE708981EE8BCF267AF9ECDCDB2AC951F4E17B1510652FC1626CFE2B07AEC B65DE708981EE8BCF267AF9ECDCDB2AC951F4E17B1510652FC1626CFE2B07AEC
-- 089 - Preserve the exact commercial source line on stock movements (PostgreSQL).
-- SQLite counterpart: sqlite/089_sml.sql.
ALTER TABLE item_stock_movements
    ADD COLUMN IF NOT EXISTS source_document_line_id BIGINT;
CREATE INDEX IF NOT EXISTS ix_stock_movements_source_line
    ON item_stock_movements(company_id, source_document_line_id, stock_movement_id);
-- @shoutech-migration 090_osml.sql 244D4223AD7E3C8F24496786244B6F563DB1C2D88DC92BE3E87159DFBCA50DF2 16E08FAB0B965AFC75DB84449F1E7ACB624EA1A98759925DA9E8F35EACF897CD 16E08FAB0B965AFC75DB84449F1E7ACB624EA1A98759925DA9E8F35EACF897CD 16E08FAB0B965AFC75DB84449F1E7ACB624EA1A98759925DA9E8F35EACF897CD
-- 090 - Persist the exact source receipt line on linked return movements (PostgreSQL).
ALTER TABLE item_stock_movements
    ADD COLUMN IF NOT EXISTS original_source_document_line_id BIGINT;
CREATE INDEX IF NOT EXISTS ix_stock_movements_original_line
    ON item_stock_movements(company_id, original_source_document_line_id, stock_movement_id);
-- @shoutech-migration 094_stock_delivered_not_billed.sql DCB3CD5485613805E35697FD7B5516B897CBC8E44FC276D3B38E375BEE5BBDF4 40C7FE0AC581429EFC8358527F3C91F6564417AA62FACE0BC6D90C0A1886584A 40C7FE0AC581429EFC8358527F3C91F6564417AA62FACE0BC6D90C0A1886584A 40C7FE0AC581429EFC8358527F3C91F6564417AA62FACE0BC6D90C0A1886584A
-- ============================================================================
-- 094 - Stock Delivered But Not Billed account (PostgreSQL)
--
-- Sales cycle upgrade B4 (docs/SALES_CYCLE_UPGRADE.md, gap G12): under
-- perpetual inventory a posted delivery note now carries its own GL entry
--   Dr 1215 Stock Delivered But Not Billed / Cr 1203 Merchandise Inventory
-- and a delivery-linked sales invoice releases COGS against 1215
-- (Dr 401 / Cr 1215) instead of crediting inventory a second time. The
-- delivered-but-unbilled position is therefore visible on the balance
-- sheet between delivery and billing.
--
-- CODE CHOICE: the upgrade plan named this account 1204, but 1204 is
-- already "Prepaid Expenses" in every seeded COA template and
-- chart_of_accounts enforces UNIQUE(company_id, account_code) — reusing
-- 1204 would have posted delivery cost into Prepaid Expenses. 1215 is
-- the first free code in the inventory family (1210 Raw Items,
-- 1211 WIP, 1212 Finished Goods, 1213 Spare Parts) and is used instead;
-- GlAccounts.StockDeliveredNotBilled carries the same code.
--
-- This migration adds 1215 to every EXISTING company that already has a
-- chart of accounts and lacks the code (the 058 manufacturing pattern:
-- templates carry the account for new companies, posting code resolves
-- it with TryResolveAccount and falls back to Inventory 1203 on charts
-- that have no postable 1215, so a chart this migration cannot reach
-- never breaks). The parent is the company's own group account '12'
-- (Current Assets) when present. The account id is deterministic
-- (059 pattern: md5 of company + migration + code).
--
-- Idempotent: the checksum ledger skips a re-run; inside the file the
-- INSERT is guarded by NOT EXISTS on (company_id, '1215').
-- ============================================================================

INSERT INTO chart_of_accounts
    (account_id, company_id, account_code, account_name, name_ar, account_type,
     parent_account_id, is_postable, is_active, is_deleted)
SELECT md5(c.company_id::text || ':094:1215')::uuid,
       c.company_id,
       '1215',
       'Stock Delivered But Not Billed',
       'بضاعة مسلّمة غير مفوترة',
       'ASSET',
       (SELECT g.account_id FROM chart_of_accounts g
         WHERE g.company_id = c.company_id AND g.account_code = '12'
         LIMIT 1),
       true, true, false
FROM companies c
WHERE EXISTS (SELECT 1 FROM chart_of_accounts x WHERE x.company_id = c.company_id)
  AND NOT EXISTS (SELECT 1 FROM chart_of_accounts x
                  WHERE x.company_id = c.company_id AND x.account_code = '1215');
-- @shoutech-migration 131_recalc_gl_restatement.sql 25F822829B4FF15D6D3D455844C19257B19BC4B351DEBFECF3E1D1239C383F59 C942E36ED67500C07EEE90FDB592C202B8CA30D9D6A00AF95DE1BF4B5AD346BA C942E36ED67500C07EEE90FDB592C202B8CA30D9D6A00AF95DE1BF4B5AD346BA C942E36ED67500C07EEE90FDB592C202B8CA30D9D6A00AF95DE1BF4B5AD346BA
-- 131 - Recalculate Costs GL restatement (feat/recalc-costs-gl).
-- The recalculation run record gains the range end date and the list
-- of journal entries its approved adjustments posted; the new lines
-- table carries every cost change of a run (per warehouse + item)
-- and the journal entry that restated that item, so each posted
-- adjustment traces back to the exact cost changes that produced it.
CREATE TABLE IF NOT EXISTS stock_revaluation_job_lines (
    job_id           TEXT    NOT NULL,
    company_id       TEXT    NOT NULL,
    warehouse_id     INTEGER NOT NULL,
    item_id      INTEGER NOT NULL,
    qty_on_hand      NUMERIC NOT NULL DEFAULT 0,
    old_avg_cost     NUMERIC NOT NULL DEFAULT 0,
    new_avg_cost     NUMERIC NOT NULL DEFAULT 0,
    old_value        NUMERIC NOT NULL DEFAULT 0,
    new_value        NUMERIC NOT NULL DEFAULT 0,
    value_delta      NUMERIC NOT NULL DEFAULT 0,
    journal_entry_id TEXT    NULL,
    PRIMARY KEY (job_id, warehouse_id, item_id)
);
CREATE INDEX IF NOT EXISTS ix_stock_revaluation_job_lines_job
    ON stock_revaluation_job_lines(job_id);

-- @if-column-missing stock_revaluation_jobs.to_date
ALTER TABLE stock_revaluation_jobs ADD COLUMN to_date TEXT;
-- @if-column-missing stock_revaluation_jobs.gl_entry_ids
ALTER TABLE stock_revaluation_jobs ADD COLUMN gl_entry_ids TEXT;
-- @shoutech-migration 139_stock_reservations.sql AC9839FEF76CB5306E314B1ED6AE5D70B6582248042E21BD333025F5A68B8F17 A5DA18BA4CAD192FA5D3CA8A68D1EDA22E1171B16CB71E49C8AA958791C12FC3 A5DA18BA4CAD192FA5D3CA8A68D1EDA22E1171B16CB71E49C8AA958791C12FC3 A5DA18BA4CAD192FA5D3CA8A68D1EDA22E1171B16CB71E49C8AA958791C12FC3
-- 139 - Stock reservation order flow (PostgreSQL).
-- One reservation row per sales-order line / warehouse / item, plus an
-- append-only event ledger. Quantities are base units. The aggregate hold
-- lives in item_stock_balances.reserved_qty and is maintained in the
-- same transactions as this ledger.
CREATE TABLE IF NOT EXISTS stock_reservations (
    reservation_id TEXT NOT NULL PRIMARY KEY,
    company_id TEXT NOT NULL,
    company_code TEXT NOT NULL,
    sales_order_id BIGINT NOT NULL,
    sales_order_no TEXT NOT NULL DEFAULT '',
    source_line_no INTEGER NOT NULL,
    source_line_id BIGINT,
    warehouse_id BIGINT NOT NULL,
    item_id BIGINT NOT NULL,
    item_code TEXT,
    ordered_qty NUMERIC(18,4) NOT NULL DEFAULT 0 CHECK (ordered_qty >= 0),
    reserved_qty NUMERIC(18,4) NOT NULL DEFAULT 0 CHECK (reserved_qty >= 0),
    consumed_qty NUMERIC(18,4) NOT NULL DEFAULT 0 CHECK (consumed_qty >= 0),
    released_qty NUMERIC(18,4) NOT NULL DEFAULT 0 CHECK (released_qty >= 0),
    status TEXT NOT NULL DEFAULT 'Active'
        CHECK (status IN ('Active', 'PartiallyConsumed', 'Consumed', 'Released')),
    created_by TEXT NOT NULL DEFAULT '',
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_by TEXT NOT NULL DEFAULT '',
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    closed_by TEXT,
    closed_at TIMESTAMPTZ,
    close_reason TEXT,
    UNIQUE (company_id, sales_order_id, source_line_no, warehouse_id, item_id)
);
CREATE INDEX IF NOT EXISTS ix_stock_reservations_order
    ON stock_reservations (company_id, sales_order_id, status);
CREATE INDEX IF NOT EXISTS ix_stock_reservations_balance
    ON stock_reservations (company_code, warehouse_id, item_id, status);

CREATE TABLE IF NOT EXISTS stock_reservation_events (
    event_id TEXT NOT NULL PRIMARY KEY,
    reservation_id TEXT NOT NULL REFERENCES stock_reservations (reservation_id),
    company_id TEXT NOT NULL,
    company_code TEXT NOT NULL,
    event_type TEXT NOT NULL CHECK (event_type IN ('Reserve', 'Consume', 'Release', 'Restore')),
    qty NUMERIC(18,4) NOT NULL DEFAULT 0 CHECK (qty >= 0),
    source_doc_kind TEXT,
    source_doc_id BIGINT,
    source_doc_no TEXT,
    actor TEXT NOT NULL DEFAULT '',
    reason TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);
CREATE INDEX IF NOT EXISTS ix_stock_reservation_events_reservation
    ON stock_reservation_events (reservation_id, created_at);
CREATE INDEX IF NOT EXISTS ix_stock_reservation_events_source
    ON stock_reservation_events (company_id, source_doc_kind, source_doc_id);
-- @shoutech-migration 166_warehouse_bins.sql 764F7608F9897D58139E0AF5C793F170834F24E8F5C2D5B8DB5AC1F7D40805B0 CD4FF19814318066966055FA4392DB727A8839430EDC7EA823484A4ED9435510 CD4FF19814318066966055FA4392DB727A8839430EDC7EA823484A4ED9435510 CD4FF19814318066966055FA4392DB727A8839430EDC7EA823484A4ED9435510
-- 166 - Warehouse bins, putaway rules, goods in transit (PostgreSQL).
-- See the SQLite companion for the design note. Dialect differences
-- only: BIGSERIAL/BIGINT ids, BOOLEAN flags, TIMESTAMPTZ stamps,
-- ON CONFLICT seed upserts.

ALTER TABLE warehouses ADD COLUMN IF NOT EXISTS bin_mandatory BOOLEAN NOT NULL DEFAULT FALSE;

CREATE TABLE IF NOT EXISTS warehouse_bins (
    bin_id BIGSERIAL PRIMARY KEY,
    company_id TEXT NOT NULL DEFAULT '',
    warehouse_id BIGINT NOT NULL,
    bin_code TEXT NOT NULL,
    zone TEXT NOT NULL DEFAULT '',
    aisle TEXT NOT NULL DEFAULT '',
    rack TEXT NOT NULL DEFAULT '',
    shelf TEXT NOT NULL DEFAULT '',
    capacity_qty NUMERIC(18,4) NOT NULL DEFAULT 0,
    is_default BOOLEAN NOT NULL DEFAULT FALSE,
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    is_deleted BOOLEAN NOT NULL DEFAULT FALSE,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT CURRENT_TIMESTAMP,
    updated_by TEXT,
    updated_at TIMESTAMPTZ
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_warehouse_bins_code
    ON warehouse_bins(company_id, warehouse_id, bin_code) WHERE is_deleted = FALSE;
CREATE INDEX IF NOT EXISTS ix_warehouse_bins_wh
    ON warehouse_bins(company_id, warehouse_id, is_active) WHERE is_deleted = FALSE;

CREATE TABLE IF NOT EXISTS bin_stock_balances (
    bin_balance_id BIGSERIAL PRIMARY KEY,
    company_id TEXT NOT NULL DEFAULT '',
    warehouse_id BIGINT NOT NULL,
    bin_id BIGINT NOT NULL,
    item_id BIGINT NOT NULL,
    qty NUMERIC(18,4) NOT NULL DEFAULT 0,
    updated_at TIMESTAMPTZ NOT NULL DEFAULT CURRENT_TIMESTAMP,
    UNIQUE(company_id, bin_id, item_id)
);
CREATE INDEX IF NOT EXISTS ix_bin_stock_balances_mat
    ON bin_stock_balances(company_id, item_id, warehouse_id);

CREATE TABLE IF NOT EXISTS bin_stock_movements (
    bin_movement_id BIGSERIAL PRIMARY KEY,
    company_id TEXT NOT NULL DEFAULT '',
    warehouse_id BIGINT NOT NULL,
    bin_id BIGINT NOT NULL,
    item_id BIGINT NOT NULL,
    movement_date TIMESTAMPTZ NOT NULL DEFAULT CURRENT_TIMESTAMP,
    movement_type TEXT NOT NULL,
    document_no TEXT NOT NULL DEFAULT '',
    qty_in NUMERIC(18,4) NOT NULL DEFAULT 0,
    qty_out NUMERIC(18,4) NOT NULL DEFAULT 0,
    note TEXT,
    created_by TEXT
);
CREATE INDEX IF NOT EXISTS ix_bin_stock_movements_bin_mat
    ON bin_stock_movements(company_id, bin_id, item_id, movement_date);

CREATE TABLE IF NOT EXISTS putaway_rules (
    rule_id BIGSERIAL PRIMARY KEY,
    company_id TEXT NOT NULL DEFAULT '',
    warehouse_id BIGINT NOT NULL,
    bin_id BIGINT NOT NULL,
    item_id BIGINT,
    class_code TEXT,
    group_code TEXT,
    priority INTEGER NOT NULL DEFAULT 100,
    capacity_qty NUMERIC(18,4) NOT NULL DEFAULT 0,
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT CURRENT_TIMESTAMP,
    CHECK (item_id IS NOT NULL OR class_code IS NOT NULL OR group_code IS NOT NULL)
);
CREATE INDEX IF NOT EXISTS ix_putaway_rules_wh
    ON putaway_rules(company_id, warehouse_id, is_active, priority);

CREATE TABLE IF NOT EXISTS stock_in_transit (
    transit_id TEXT NOT NULL PRIMARY KEY,
    company_id TEXT NOT NULL DEFAULT '',
    document_no TEXT NOT NULL DEFAULT '',
    from_warehouse_id BIGINT NOT NULL,
    to_warehouse_id BIGINT NOT NULL,
    from_bin_id BIGINT,
    to_bin_id BIGINT,
    item_id BIGINT NOT NULL,
    qty NUMERIC(18,4) NOT NULL CHECK (qty > 0),
    received_qty NUMERIC(18,4) NOT NULL DEFAULT 0 CHECK (received_qty >= 0),
    unit_cost NUMERIC(18,4) NOT NULL DEFAULT 0,
    status TEXT NOT NULL DEFAULT 'Shipped'
        CHECK (status IN ('Shipped', 'PartiallyReceived', 'Received', 'Cancelled')),
    shipped_by TEXT,
    shipped_at TIMESTAMPTZ NOT NULL DEFAULT CURRENT_TIMESTAMP,
    received_by TEXT,
    received_at TIMESTAMPTZ,
    note TEXT,
    CHECK (received_qty <= qty),
    CHECK (from_warehouse_id <> to_warehouse_id)
);
CREATE INDEX IF NOT EXISTS ix_stock_in_transit_open
    ON stock_in_transit(company_id, status, to_warehouse_id);
CREATE INDEX IF NOT EXISTS ix_stock_in_transit_doc
    ON stock_in_transit(company_id, document_no);

INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('INV.BIN.VIEW','Warehouse Bins - View','INVENTORY','BIN','VIEW','Warehouse Bins - View','Warehouse Bins - View','View warehouse bins, putaway rules and goods in transit (migration 166)',360,false) ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;
INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('INV.BIN.MANAGE','Warehouse Bins - Manage','INVENTORY','BIN','MANAGE','Warehouse Bins - Manage','Warehouse Bins - Manage','Create bins and putaway rules, move bin stock, ship/receive goods in transit (migration 166)',361,false) ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;

INSERT INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code IN ('ROLE_ADMINISTRATOR', 'ROLE_USER') AND r.is_active = true AND p.is_active = true AND p.permission_code IN ('INV.BIN.VIEW', 'INV.BIN.MANAGE') ON CONFLICT DO NOTHING;
-- @shoutech-migration 167_legacy_item_groups.sql DE6FDAC7E140B42B06D5866EF1E58D33B37C8873ED6D431D7D37F1A407AABB06 C989736B86D3F412A83320957C07B395283FD705B9C2552EDE88419F18A557C1 C989736B86D3F412A83320957C07B395283FD705B9C2552EDE88419F18A557C1 C989736B86D3F412A83320957C07B395283FD705B9C2552EDE88419F18A557C1
-- 167 - Legacy items group codes become real groups (PostgreSQL).
INSERT INTO item_groups (company_id, group_code, group_name, group_name_en, status, is_deleted, created_by, created_at)
SELECT DISTINCT m.company_id, TRIM(m.group_code), TRIM(m.group_code), TRIM(m.group_code), 'Active', 0, 'migration-167', CURRENT_TIMESTAMP::text
FROM items m
WHERE COALESCE(TRIM(m.group_code), '') <> ''
  AND COALESCE(m.is_deleted, FALSE) = FALSE
  AND NOT EXISTS (
      SELECT 1 FROM item_groups g
      WHERE g.company_id = m.company_id
        AND g.group_code = TRIM(m.group_code)
        AND COALESCE(g.is_deleted, 0) = 0);
INSERT INTO item_group_items (company_id, group_id, item_id, created_at, created_by)
SELECT m.company_id, g.group_id, m.item_id, CURRENT_TIMESTAMP, 'migration-167'
FROM items m
INNER JOIN item_groups g
    ON g.company_id = m.company_id
   AND g.group_code = TRIM(m.group_code)
WHERE COALESCE(TRIM(m.group_code), '') <> ''
  AND COALESCE(m.is_deleted, FALSE) = FALSE
  AND COALESCE(g.is_deleted, 0) = 0
ON CONFLICT (company_id, group_id, item_id) DO NOTHING;
-- @shoutech-migration 171_bin_fefo_reservation.sql 6D380DC34C576568DF87AC287C2C23EAB27F1B3E11435614B0602CE4ED213227 A89F2188089BAE1D427F458860E2DDD1F9022D9AD887484A07732220806B4BAF A89F2188089BAE1D427F458860E2DDD1F9022D9AD887484A07732220806B4BAF A89F2188089BAE1D427F458860E2DDD1F9022D9AD887484A07732220806B4BAF
-- 171 - Bin FEFO lots and bin-level reservation (PostgreSQL).
-- See the SQLite companion for the design note. Dialect differences
-- only: BIGSERIAL/BIGINT ids, NUMERIC(18,4) quantities, TIMESTAMPTZ
-- stamps, ON CONFLICT seed/backfill handling.

CREATE TABLE IF NOT EXISTS bin_stock_lots (
    bin_lot_id BIGSERIAL PRIMARY KEY,
    company_id TEXT NOT NULL DEFAULT '',
    warehouse_id BIGINT NOT NULL,
    bin_id BIGINT NOT NULL,
    item_id BIGINT NOT NULL,
    batch_no TEXT NOT NULL DEFAULT '',
    expiry_date TEXT,
    qty NUMERIC(18,4) NOT NULL DEFAULT 0 CHECK (qty >= 0),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT CURRENT_TIMESTAMP,
    UNIQUE(company_id, bin_id, item_id, batch_no)
);
CREATE INDEX IF NOT EXISTS ix_bin_stock_lots_fefo
    ON bin_stock_lots(company_id, warehouse_id, item_id, expiry_date, bin_id);

INSERT INTO bin_stock_lots
    (company_id, warehouse_id, bin_id, item_id, batch_no, expiry_date, qty)
SELECT company_id, warehouse_id, bin_id, item_id, '', NULL, qty
FROM bin_stock_balances WHERE qty > 0
ON CONFLICT (company_id, bin_id, item_id, batch_no) DO NOTHING;

CREATE TABLE IF NOT EXISTS bin_reservations (
    bin_reservation_id TEXT NOT NULL PRIMARY KEY,
    company_id TEXT NOT NULL DEFAULT '',
    warehouse_id BIGINT NOT NULL,
    bin_id BIGINT NOT NULL,
    item_id BIGINT NOT NULL,
    batch_no TEXT NOT NULL DEFAULT '',
    expiry_date TEXT,
    owner_kind TEXT NOT NULL,
    owner_id TEXT NOT NULL,
    owner_line_no INTEGER NOT NULL DEFAULT 0,
    document_no TEXT NOT NULL DEFAULT '',
    qty NUMERIC(18,4) NOT NULL DEFAULT 0 CHECK (qty >= 0),
    consumed_qty NUMERIC(18,4) NOT NULL DEFAULT 0 CHECK (consumed_qty >= 0),
    released_qty NUMERIC(18,4) NOT NULL DEFAULT 0 CHECK (released_qty >= 0),
    status TEXT NOT NULL DEFAULT 'Active'
        CHECK (status IN ('Active', 'PartiallyConsumed', 'Consumed', 'Released')),
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT CURRENT_TIMESTAMP,
    updated_by TEXT,
    updated_at TIMESTAMPTZ,
    closed_reason TEXT
);
CREATE INDEX IF NOT EXISTS ix_bin_reservations_owner
    ON bin_reservations(company_id, owner_kind, owner_id, owner_line_no, status);
CREATE INDEX IF NOT EXISTS ix_bin_reservations_bin_mat
    ON bin_reservations(company_id, bin_id, item_id, status);
CREATE INDEX IF NOT EXISTS ix_bin_reservations_wh_mat
    ON bin_reservations(company_id, warehouse_id, item_id, status);
-- @shoutech-migration 192_item_group_kind.sql DF9498A98684D1860127DB5009F59F1BA8E80F5BBBC468F092AC8F308614FE04 066450CDF45D81FCE6050003EB6335727354B1781F9A47982EFE130B8D8FCE9F 066450CDF45D81FCE6050003EB6335727354B1781F9A47982EFE130B8D8FCE9F 066450CDF45D81FCE6050003EB6335727354B1781F9A47982EFE130B8D8FCE9F
-- 192 - Separate class from itemsGroup (see SQLite bundle note).
-- @if-column-missing item_groups.kind
ALTER TABLE item_groups ADD COLUMN kind TEXT NOT NULL DEFAULT 'class';
UPDATE item_groups SET kind = 'itemsGroup'
WHERE kind = 'class'
  AND (
    EXISTS (SELECT 1 FROM group_promotion_rules r
            WHERE r.company_id::text = item_groups.company_id::text
              AND r.group_id::text = item_groups.group_id::text)
    OR (
      EXISTS (SELECT 1 FROM items m
              WHERE m.company_id::text = item_groups.company_id::text
                AND m.group_code::text = item_groups.group_code::text)
      AND NOT EXISTS (SELECT 1 FROM items m
              WHERE m.company_id::text = item_groups.company_id::text
                AND m.class_code::text = item_groups.group_code::text)
      AND NOT EXISTS (SELECT 1 FROM item_groups c
              WHERE c.company_id::text = item_groups.company_id::text
                AND c.parent_code::text = item_groups.group_code::text)
    )
  );
CREATE INDEX IF NOT EXISTS ix_item_groups_company_kind
    ON item_groups(company_id, kind);
-- @shoutech-migration 192_inventory_settlement.sql 80AFABFC102122F862EC9A5DE5E792590254FF8D6DD90F50FDCE37C276A4458D 25110B08F882A851C3D73011B30555D069D4E0BE6F3247F6DF12B43567AE746C 25110B08F882A851C3D73011B30555D069D4E0BE6F3247F6DF12B43567AE746C 25110B08F882A851C3D73011B30555D069D4E0BE6F3247F6DF12B43567AE746C
-- 192 - Inventory settlement (taswiya jardiya): comparison of
-- program (book) count vs actual count; Save issues a stock entry
-- invoice for negative differences (program < actual) and/or a
-- stock exit invoice for positive differences (program > actual).
-- Stock entry/exit are inventory-only: no journal voucher.
-- Settlement header + lines + audit events persist atomically with
-- the generated documents (one transaction in StlSvc).
CREATE TABLE IF NOT EXISTS inventory_settlements (
    settlement_id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    settlement_no TEXT NOT NULL,
    warehouse_id BIGINT NOT NULL,
    warehouse_name TEXT NOT NULL DEFAULT '',
    settle_date DATE NOT NULL,
    date_from DATE,
    date_to DATE,
    cost_center TEXT NOT NULL DEFAULT '',
    reason TEXT NOT NULL DEFAULT '',
    status TEXT NOT NULL DEFAULT 'Posted',
    entry_doc_id BIGINT,
    entry_doc_no TEXT NOT NULL DEFAULT '',
    exit_doc_id BIGINT,
    exit_doc_no TEXT NOT NULL DEFAULT '',
    reversal_of_id TEXT,
    reversed_by_id TEXT,
    created_by TEXT NOT NULL DEFAULT '',
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    reversed_by TEXT NOT NULL DEFAULT '',
    reversed_at TIMESTAMPTZ,
    reversal_reason TEXT NOT NULL DEFAULT '',
    is_deleted BOOLEAN NOT NULL DEFAULT FALSE
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_inventory_settlements_no
    ON inventory_settlements(company_id, settlement_no) WHERE is_deleted = FALSE;
CREATE INDEX IF NOT EXISTS ix_inventory_settlements_company_date
    ON inventory_settlements(company_id, settle_date);
CREATE TABLE IF NOT EXISTS inventory_settlement_lines (
    settlement_id TEXT NOT NULL,
    line_no INTEGER NOT NULL,
    company_id TEXT NOT NULL,
    item_id BIGINT NOT NULL,
    item_code TEXT NOT NULL DEFAULT '',
    item_name TEXT NOT NULL DEFAULT '',
    unit TEXT NOT NULL DEFAULT '',
    unit_factor NUMERIC NOT NULL DEFAULT 1,
    program_qty NUMERIC NOT NULL DEFAULT 0,
    actual_qty NUMERIC NOT NULL DEFAULT 0,
    difference_qty NUMERIC NOT NULL DEFAULT 0,
    doc_kind TEXT NOT NULL DEFAULT '',
    doc_id BIGINT,
    PRIMARY KEY (settlement_id, line_no)
);
CREATE TABLE IF NOT EXISTS inventory_settlement_events (
    event_id TEXT PRIMARY KEY,
    settlement_id TEXT NOT NULL,
    company_id TEXT NOT NULL,
    event_type TEXT NOT NULL,
    actor TEXT NOT NULL DEFAULT '',
    details TEXT NOT NULL DEFAULT '',
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);
CREATE INDEX IF NOT EXISTS ix_inventory_settlement_events_settlement
    ON inventory_settlement_events(settlement_id, created_at);
-- @shoutech-migration 197_nonstock_item_guard.sql AA5C80EFF7D8BC9A89F02FB51E62C456789348F731769943643687FDBE70A59D 795AECFD73FE71138B5F64A6F60671B48764CE44F8815B7D458BADCDBFBADB55 795AECFD73FE71138B5F64A6F60671B48764CE44F8815B7D458BADCDBFBADB55 795AECFD73FE71138B5F64A6F60671B48764CE44F8815B7D458BADCDBFBADB55
-- 195 - Service / NonStock items are never stock (owner rule).
-- Backfill inconsistent triples, then guard the table so no writer
-- (card, import, direct SQL) can persist a Service or NonStock
-- item as stocked again. Sellable/purchasable flags are untouched.
UPDATE items
SET is_service = TRUE, is_stocked = FALSE
WHERE LOWER(COALESCE(item_type, '')) = 'service'
   OR COALESCE(is_service, FALSE) = TRUE;
UPDATE items
SET is_stocked = FALSE
WHERE LOWER(COALESCE(item_type, '')) IN ('nonstock', 'non-stock', 'non_stock');
CREATE OR REPLACE FUNCTION fn_items_nonstock_guard() RETURNS trigger AS $$
BEGIN
    IF COALESCE(NEW.is_stocked, FALSE) = TRUE
       AND (COALESCE(NEW.is_service, FALSE) = TRUE
            OR LOWER(COALESCE(NEW.item_type, '')) IN ('service', 'nonstock', 'non-stock', 'non_stock')) THEN
        NEW.is_stocked := FALSE;
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;
DROP TRIGGER IF EXISTS trg_items_nonstock_guard ON items;
CREATE TRIGGER trg_items_nonstock_guard
BEFORE INSERT OR UPDATE ON items
FOR EACH ROW EXECUTE FUNCTION fn_items_nonstock_guard();
-- @shoutech-migration 205_item_image_blob.sql B372F8E6BC3F88F23EB250464DE2DC0548AB1FD419C46FABFEB3C494E3F0CDC0 BC5DC7E93C6894B37B270D10F24B90E528FCF46661E32119F0744969DE38C2B9 BC5DC7E93C6894B37B270D10F24B90E528FCF46661E32119F0744969DE38C2B9 BC5DC7E93C6894B37B270D10F24B90E528FCF46661E32119F0744969DE38C2B9
-- 205 - Man 2026-12-25: item/class picture stored IN the database
-- as item data (bytea), not only a file path on one device.
ALTER TABLE items ADD COLUMN IF NOT EXISTS image_data BYTEA;
ALTER TABLE items ADD COLUMN IF NOT EXISTS image_mime TEXT;
ALTER TABLE item_groups ADD COLUMN IF NOT EXISTS image_data BYTEA;
ALTER TABLE item_groups ADD COLUMN IF NOT EXISTS image_mime TEXT;
-- @shoutech-migration 207_item_spec_fields.sql 76D5049CBF947FFA5EA839ED5849E72561E5902DA4CA7A2F2AB8C8EDC53E550C 0EECE79F4C5FFFD86005309DD47A4A1C4F04744AEFA539B562F06152C0A15C88 0EECE79F4C5FFFD86005309DD47A4A1C4F04744AEFA539B562F06152C0A15C88 0EECE79F4C5FFFD86005309DD47A4A1C4F04744AEFA539B562F06152C0A15C88
-- 207 - Man 2026-12-25: item specification fields carry unit, value
-- type, required flag and allowed values (specs window bulk edit).
ALTER TABLE item_attributes ADD COLUMN IF NOT EXISTS attr_unit TEXT NOT NULL DEFAULT '';
ALTER TABLE item_attributes ADD COLUMN IF NOT EXISTS attr_type TEXT NOT NULL DEFAULT 'Text';
ALTER TABLE item_attributes ADD COLUMN IF NOT EXISTS is_required BOOLEAN NOT NULL DEFAULT FALSE;
ALTER TABLE item_attributes ADD COLUMN IF NOT EXISTS allowed_values TEXT NOT NULL DEFAULT '';
-- @shoutech-migration 223_serial_normalized_unique.sql A84657D709FAC7C9B283FDD1E146AD1A137CA5CA1243EA0734C40C479AD63A7C A84657D709FAC7C9B283FDD1E146AD1A137CA5CA1243EA0734C40C479AD63A7C A84657D709FAC7C9B283FDD1E146AD1A137CA5CA1243EA0734C40C479AD63A7C A84657D709FAC7C9B283FDD1E146AD1A137CA5CA1243EA0734C40C479AD63A7C
-- 223 - Serial identity is normalized (trim + upper) in lookup; the
-- database must enforce the same identity so concurrent receipts of
-- 'abc' and 'ABC' cannot create two live rows for one physical unit.
-- Existing normalized duplicates fail this migration loudly; nothing
-- is silently deleted.
CREATE UNIQUE INDEX IF NOT EXISTS ux_stock_serials_normalized
    ON stock_serials (company_id, item_id, UPPER(TRIM(serial_no)))
    WHERE is_deleted = FALSE;
