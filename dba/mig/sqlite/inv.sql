-- @shoutech-migration 005_inventory_indexes.sql 8FC605F15F933944236902057A188926189644C599A342049F7B5F1BF13A317E 015C9496362027E0A48E7F3034AD1E89D701E1A2082EB65077C8E58949695C6D 015C9496362027E0A48E7F3034AD1E89D701E1A2082EB65077C8E58949695C6D 015C9496362027E0A48E7F3034AD1E89D701E1A2082EB65077C8E58949695C6D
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

-- SQLite NUMERIC affinity does not enforce scale, but this documents the canonical precision.
-- Application validation remains responsible for limiting quantities to six decimal places.
-- @shoutech-migration 013_inventory_schema.sql 274D0DF01D751F09EE39C39CD56717E7732790D41C4B56EB0E0323D3E02DF09D 1E383745F5A5047F072646E4D5154794788A6F801F34F3FC4358F60F066D082F 1E383745F5A5047F072646E4D5154794788A6F801F34F3FC4358F60F066D082F 1E383745F5A5047F072646E4D5154794788A6F801F34F3FC4358F60F066D082F
-- Inventory schema is owned by DBA migrations. Service code must not create tables.
        CREATE TABLE IF NOT EXISTS items (
            item_id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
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
            is_stocked INTEGER NOT NULL DEFAULT 1,
            is_purchased INTEGER NOT NULL DEFAULT 1,
            is_sold INTEGER NOT NULL DEFAULT 1,
            is_produced INTEGER NOT NULL DEFAULT 0,
            is_service INTEGER NOT NULL DEFAULT 0,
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
            allow_invoice_disc INTEGER NOT NULL DEFAULT 1,
            price_includes_tax INTEGER NOT NULL DEFAULT 0,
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
            has_expiry INTEGER NOT NULL DEFAULT 0,
            shelf_life_days INTEGER NOT NULL DEFAULT 0,
            alert_before_expiry_days INTEGER NOT NULL DEFAULT 0,
            has_serial INTEGER NOT NULL DEFAULT 0,
            has_batch INTEGER NOT NULL DEFAULT 0,
            has_lot INTEGER NOT NULL DEFAULT 0,
            track_location INTEGER NOT NULL DEFAULT 0,
            quality_check_required INTEGER NOT NULL DEFAULT 0,
            is_taxable INTEGER NOT NULL DEFAULT 0,
            tax_rate NUMERIC NOT NULL DEFAULT 0,
            tax_code TEXT,
            tax_account TEXT,
            tax_type TEXT,
            is_zero_rated INTEGER NOT NULL DEFAULT 0,
            acc_inventory TEXT,
            acc_sales TEXT,
            acc_sales_return TEXT,
            acc_cogs TEXT,
            acc_purchase TEXT,
            acc_purchase_return TEXT,
            acc_expense TEXT,
            acc_wip TEXT,
            allow_sale INTEGER NOT NULL DEFAULT 1,
            allow_purchase INTEGER NOT NULL DEFAULT 1,
            allow_return INTEGER NOT NULL DEFAULT 1,
            allow_negative INTEGER NOT NULL DEFAULT 0,
            commission_pct NUMERIC NOT NULL DEFAULT 0,
            bonus_qty NUMERIC NOT NULL DEFAULT 0,
            bonus_item_code TEXT,
            min_sale_qty NUMERIC NOT NULL DEFAULT 0,
            max_sale_qty NUMERIC NOT NULL DEFAULT 0,
            sales_blocked INTEGER NOT NULL DEFAULT 0,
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
            is_deleted INTEGER NOT NULL DEFAULT 0,
            created_at TEXT NOT NULL DEFAULT (datetime('now')),
            updated_at TEXT,
            created_by TEXT,
            updated_by TEXT,
            UNIQUE(company_id, code)
        );
        CREATE INDEX IF NOT EXISTS ix_items_code ON items(company_id, code);
        CREATE INDEX IF NOT EXISTS ix_items_group ON items(company_id, group_code);
        CREATE TABLE IF NOT EXISTS item_attributes (
            attr_id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, company_id TEXT NOT NULL DEFAULT '',
            item_id INTEGER NOT NULL, attr_key TEXT NOT NULL, attr_value TEXT NOT NULL DEFAULT '',
            attr_group TEXT NOT NULL DEFAULT '', sort_order INTEGER NOT NULL DEFAULT 0,
            UNIQUE(company_id, item_id, attr_key));
        CREATE TABLE IF NOT EXISTS item_extra_barcodes (
            barcode_id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, company_id TEXT NOT NULL DEFAULT '',
            item_id INTEGER NOT NULL, barcode TEXT NOT NULL, barcode_type TEXT NOT NULL DEFAULT 'EAN',
            unit_name TEXT, UNIQUE(company_id, barcode));
        CREATE TABLE IF NOT EXISTS item_price_list (
            price_id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, company_id TEXT NOT NULL DEFAULT '',
            item_id INTEGER NOT NULL, price_level TEXT NOT NULL, price NUMERIC NOT NULL DEFAULT 0,
            currency TEXT NOT NULL DEFAULT '', unit_name TEXT, valid_from TEXT, valid_to TEXT);
        CREATE TABLE IF NOT EXISTS item_suppliers (
            id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, company_id TEXT NOT NULL DEFAULT '',
            item_id INTEGER NOT NULL, supplier_code TEXT NOT NULL, supplier_item_code TEXT,
            lead_time_days INTEGER NOT NULL DEFAULT 0, min_order_qty NUMERIC NOT NULL DEFAULT 0,
            is_preferred INTEGER NOT NULL DEFAULT 0);
        CREATE TABLE IF NOT EXISTS item_stock_balances (
            stock_balance_id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
            company_id TEXT NOT NULL, warehouse_id INTEGER NOT NULL, item_id INTEGER NOT NULL,
            available_qty NUMERIC NOT NULL DEFAULT 0, reserved_qty NUMERIC NOT NULL DEFAULT 0,
            average_cost NUMERIC NOT NULL DEFAULT 0, last_cost NUMERIC NOT NULL DEFAULT 0,
            last_updated TEXT NOT NULL DEFAULT (datetime('now')), is_deleted INTEGER NOT NULL DEFAULT 0,
            UNIQUE(company_id, warehouse_id, item_id));
        CREATE INDEX IF NOT EXISTS ix_item_stock_balances_wh_mat
            ON item_stock_balances(company_id, warehouse_id, item_id)
            WHERE is_deleted = 0;
        CREATE TABLE IF NOT EXISTS item_stock_movements (
            stock_movement_id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
            company_id TEXT NOT NULL, warehouse_id INTEGER NOT NULL, item_id INTEGER NOT NULL,
            movement_date TEXT NOT NULL, movement_type TEXT NOT NULL, document_no TEXT NOT NULL,
            qty_in NUMERIC NOT NULL DEFAULT 0, qty_out NUMERIC NOT NULL DEFAULT 0,
            unit_cost NUMERIC NOT NULL DEFAULT 0, note TEXT, is_deleted INTEGER NOT NULL DEFAULT 0);
        CREATE INDEX IF NOT EXISTS ix_item_stock_movements_wh_mat_date
            ON item_stock_movements(company_id, warehouse_id, item_id, movement_date);
-- @if-column-missing items.deleted_at
ALTER TABLE items ADD COLUMN deleted_at TEXT;
-- @if-column-missing items.deleted_by
ALTER TABLE items ADD COLUMN deleted_by TEXT;
-- @shoutech-migration 016_item_groups_warehouses.sql E912C400832A863A18403F0357977D5BE30A8408BA44ADFCD66975979B8BAB7B 13D69143B8DDCCC9BB7A482AEFEC6106401AB7B73681ED1C6A0ADC9A3C1F4C0B 13D69143B8DDCCC9BB7A482AEFEC6106401AB7B73681ED1C6A0ADC9A3C1F4C0B 13D69143B8DDCCC9BB7A482AEFEC6106401AB7B73681ED1C6A0ADC9A3C1F4C0B
-- Items groups, card sequences, and warehouses are DBA-owned schema.
CREATE TABLE IF NOT EXISTS item_groups (
    group_id INTEGER PRIMARY KEY AUTOINCREMENT,
    company_id TEXT NOT NULL DEFAULT '',
    card_no INTEGER,
    group_code TEXT NOT NULL,
    group_name TEXT NOT NULL DEFAULT '',
    group_name_en TEXT NOT NULL DEFAULT '',
    parent_code TEXT,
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
-- @if-column-missing item_groups.deleted_at
ALTER TABLE item_groups ADD COLUMN deleted_at TEXT;
-- @if-column-missing item_groups.deleted_by
ALTER TABLE item_groups ADD COLUMN deleted_by TEXT;
-- @if-column-missing item_groups.card_no
ALTER TABLE item_groups ADD COLUMN card_no INTEGER;
-- @if-column-missing item_groups.general_specs
ALTER TABLE item_groups ADD COLUMN general_specs TEXT NOT NULL DEFAULT '';
-- @if-column-missing item_groups.image_path
ALTER TABLE item_groups ADD COLUMN image_path TEXT;
-- @if-column-missing item_groups.parent_code
ALTER TABLE item_groups ADD COLUMN parent_code TEXT;
-- @if-column-missing item_groups.warehouse
ALTER TABLE item_groups ADD COLUMN warehouse TEXT;
-- @if-column-missing item_groups.notes
ALTER TABLE item_groups ADD COLUMN notes TEXT NOT NULL DEFAULT '';
-- @if-column-missing item_groups.group_name_en
ALTER TABLE item_groups ADD COLUMN group_name_en TEXT NOT NULL DEFAULT '';
-- @if-column-missing item_groups.status
ALTER TABLE item_groups ADD COLUMN status TEXT NOT NULL DEFAULT 'Active';
-- @if-column-missing item_groups.is_sales_class
ALTER TABLE item_groups ADD COLUMN is_sales_class INTEGER NOT NULL DEFAULT 0;
-- @if-column-missing item_groups.is_deleted
ALTER TABLE item_groups ADD COLUMN is_deleted INTEGER NOT NULL DEFAULT 0;
-- @if-column-missing item_groups.created_by
ALTER TABLE item_groups ADD COLUMN created_by TEXT;
-- @if-column-missing item_groups.created_at
ALTER TABLE item_groups ADD COLUMN created_at TEXT;
-- @if-column-missing item_groups.updated_by
ALTER TABLE item_groups ADD COLUMN updated_by TEXT;
-- @if-column-missing item_groups.updated_at
ALTER TABLE item_groups ADD COLUMN updated_at TEXT;
-- @if-column-missing item_groups.deleted_at
ALTER TABLE item_groups ADD COLUMN deleted_at TEXT;
-- @if-column-missing item_groups.deleted_by
ALTER TABLE item_groups ADD COLUMN deleted_by TEXT;
CREATE TABLE IF NOT EXISTS item_group_sequences (
    company_id TEXT PRIMARY KEY,
    last_card_no INTEGER NOT NULL DEFAULT 0
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_item_groups_company_card
    ON item_groups(company_id, card_no);
CREATE TABLE IF NOT EXISTS warehouses (
    warehouse_id INTEGER PRIMARY KEY AUTOINCREMENT,
    company_id TEXT NOT NULL DEFAULT '',
    card_no INTEGER NOT NULL DEFAULT 0,
    warehouse_code INTEGER NOT NULL DEFAULT 0,
    warehouse_name_ar TEXT NOT NULL DEFAULT '',
    warehouse_name_en TEXT,
    parent_code INTEGER,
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
-- @if-column-missing warehouses.deleted_at
ALTER TABLE warehouses ADD COLUMN deleted_at TEXT;
-- @if-column-missing warehouses.deleted_by
ALTER TABLE warehouses ADD COLUMN deleted_by TEXT;
-- @if-column-missing warehouses.card_no
ALTER TABLE warehouses ADD COLUMN card_no INTEGER NOT NULL DEFAULT 0;
-- @if-column-missing warehouses.warehouse_code
ALTER TABLE warehouses ADD COLUMN warehouse_code INTEGER NOT NULL DEFAULT 0;
-- @if-column-missing warehouses.warehouse_name_ar
ALTER TABLE warehouses ADD COLUMN warehouse_name_ar TEXT NOT NULL DEFAULT '';
-- @if-column-missing warehouses.warehouse_name_en
ALTER TABLE warehouses ADD COLUMN warehouse_name_en TEXT;
-- @if-column-missing warehouses.parent_code
ALTER TABLE warehouses ADD COLUMN parent_code INTEGER;
-- @if-column-missing warehouses.address_line1
ALTER TABLE warehouses ADD COLUMN address_line1 TEXT;
-- @if-column-missing warehouses.city
ALTER TABLE warehouses ADD COLUMN city TEXT;
-- @if-column-missing warehouses.region
ALTER TABLE warehouses ADD COLUMN region TEXT;
-- @if-column-missing warehouses.country
ALTER TABLE warehouses ADD COLUMN country TEXT;
-- @if-column-missing warehouses.phone
ALTER TABLE warehouses ADD COLUMN phone TEXT;
-- @if-column-missing warehouses.aisle
ALTER TABLE warehouses ADD COLUMN aisle TEXT;
-- @if-column-missing warehouses.rack
ALTER TABLE warehouses ADD COLUMN rack TEXT;
-- @if-column-missing warehouses.shelf
ALTER TABLE warehouses ADD COLUMN shelf TEXT;
-- @if-column-missing warehouses.notes
ALTER TABLE warehouses ADD COLUMN notes TEXT;
-- @if-column-missing warehouses.is_default
ALTER TABLE warehouses ADD COLUMN is_default INTEGER NOT NULL DEFAULT 0;
-- @if-column-missing warehouses.is_active
ALTER TABLE warehouses ADD COLUMN is_active INTEGER NOT NULL DEFAULT 1;
-- @if-column-missing warehouses.is_deleted
ALTER TABLE warehouses ADD COLUMN is_deleted INTEGER NOT NULL DEFAULT 0;
-- @if-column-missing warehouses.created_at
ALTER TABLE warehouses ADD COLUMN created_at TEXT;
-- @if-column-missing warehouses.updated_at
ALTER TABLE warehouses ADD COLUMN updated_at TEXT;
-- @if-column-missing warehouses.deleted_at
ALTER TABLE warehouses ADD COLUMN deleted_at TEXT;
-- @if-column-missing warehouses.deleted_by
ALTER TABLE warehouses ADD COLUMN deleted_by TEXT;
CREATE UNIQUE INDEX IF NOT EXISTS ux_warehouses_company_cardno
    ON warehouses(company_id, card_no) WHERE card_no > 0 AND is_deleted = 0;
CREATE INDEX IF NOT EXISTS ix_warehouses_company
    ON warehouses(company_id, is_active) WHERE is_deleted = 0;
-- @shoutech-migration 053_valuation_engine.sql 4E9D575520186616BF7625B0FF1DAEB0D7659F87E96B8EF42D61DB77E10D21BD 3ABCC8DE2ED7F791EADD7F5811C80DB0E2DBF07FA704230CDEE244A84CFAEA4D 3ABCC8DE2ED7F791EADD7F5811C80DB0E2DBF07FA704230CDEE244A84CFAEA4D 3ABCC8DE2ED7F791EADD7F5811C80DB0E2DBF07FA704230CDEE244A84CFAEA4D
-- ============================================================================
-- 053 - Stock valuation engine (SQLite)
--
-- Fix Phase Step 6 / Phase B design section 1 (migration 053): ONE
-- StockValuationEngine owns every stock balance mutation. This migration
-- gives the engine its storage:
--   * item_stock_movements gains the valuation record of every
--     movement: the rate actually applied (valuation_rate), the signed
--     value of the movement (cost_amount: + receipt value, - issue COGS),
--     the balance quantity and stock value AFTER the movement
--     (balance_qty_after / stock_value_after, the ERPNext stock-ledger
--     pattern that makes as-of valuation a lookup instead of a replay),
--     a snapshot of the method used (valuation_method) and the
--     recalculation batch that last rewrote the row (repost_batch_id).
--   * item_stock_balances gains stock_value: the value of the
--     available quantity, maintained by the engine on every movement, so
--     every report reads ONE value in O(1) instead of deriving its own.
--     average_cost remains the display rate (the moving-average rate for
--     WeightedAvg; stock_value / available_qty for the layer methods).
--   * stock_cost_layers: the FIFO/LIFO layer queue per
--     (company, warehouse, item). 054 (batch/serial) extends the
--     movement contract, not this table.
--   * stock_revaluation_jobs: the Recalculate Costs job record
--     (Al-Ameen regenerate-costs / ERPNext repost pattern, made manual
--     and visible per owner decision V2).
--
-- NUMBERING NOTE: 053 was reserved for valuation while the foundations
-- chain shipped 059-061 first. The migrator applies pending migrations
-- in filename order and skips by checksum, so on a database that already
-- ran 059-061 this file is simply the one pending migration; it depends
-- only on 013 (inventory), 002-004 (roles/permissions) objects, never on
-- 059-061 objects, and is written to be safe in that position.
--
-- Idempotent: column adds are guarded by the migrator directives, table
-- and index creation is IF NOT EXISTS, every backfill is self-guarding
-- (only rows the engine has not valued yet), and the checksum ledger
-- skips a re-run.
-- ============================================================================

-- ---- Movement valuation columns -------------------------------------------
-- @if-column-missing item_stock_movements.balance_qty_after
ALTER TABLE item_stock_movements ADD COLUMN balance_qty_after NUMERIC;
-- @if-column-missing item_stock_movements.valuation_rate
ALTER TABLE item_stock_movements ADD COLUMN valuation_rate NUMERIC;
-- @if-column-missing item_stock_movements.stock_value_after
ALTER TABLE item_stock_movements ADD COLUMN stock_value_after NUMERIC;
-- @if-column-missing item_stock_movements.cost_amount
ALTER TABLE item_stock_movements ADD COLUMN cost_amount NUMERIC;
-- @if-column-missing item_stock_movements.valuation_method
ALTER TABLE item_stock_movements ADD COLUMN valuation_method TEXT;
-- @if-column-missing item_stock_movements.repost_batch_id
ALTER TABLE item_stock_movements ADD COLUMN repost_batch_id TEXT;

-- ---- Balance stock value ---------------------------------------------------
-- @if-column-missing item_stock_balances.stock_value
ALTER TABLE item_stock_balances ADD COLUMN stock_value NUMERIC NOT NULL DEFAULT 0;

-- ---- FIFO/LIFO layer queue --------------------------------------------------
CREATE TABLE IF NOT EXISTS stock_cost_layers (
    layer_id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
    company_id TEXT NOT NULL,
    warehouse_id INTEGER NOT NULL,
    item_id INTEGER NOT NULL,
    source_movement_id INTEGER,
    layer_date TEXT NOT NULL DEFAULT '',
    qty_in NUMERIC NOT NULL DEFAULT 0,
    qty_remaining NUMERIC NOT NULL DEFAULT 0,
    unit_cost NUMERIC NOT NULL DEFAULT 0,
    is_open INTEGER NOT NULL DEFAULT 1,
    created_at TEXT NOT NULL DEFAULT (datetime('now'))
);
CREATE INDEX IF NOT EXISTS ix_stock_cost_layers_queue
    ON stock_cost_layers(company_id, warehouse_id, item_id, is_open, layer_date, layer_id);

-- ---- Recalculate Costs job record -------------------------------------------
CREATE TABLE IF NOT EXISTS stock_revaluation_jobs (
    job_id TEXT NOT NULL PRIMARY KEY,
    company_id TEXT NOT NULL,
    warehouse_id INTEGER,
    item_id INTEGER,
    from_date TEXT NOT NULL,
    reason TEXT,
    status TEXT NOT NULL DEFAULT 'Pending',
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    completed_at TEXT,
    movements_replayed INTEGER NOT NULL DEFAULT 0,
    value_delta NUMERIC NOT NULL DEFAULT 0,
    error TEXT
);
CREATE INDEX IF NOT EXISTS ix_stock_revaluation_jobs_company
    ON stock_revaluation_jobs(company_id, created_at);

-- ---- Backfills (self-guarding; engine rows are never rewritten) -------------
-- Balance value from the pre-engine average: the best value the old
-- writers ever maintained. Rows the engine has already valued carry a
-- non-zero stock_value (or a genuinely zero value at zero average) and
-- are untouched on any re-run.
UPDATE item_stock_balances
SET stock_value = available_qty * average_cost
WHERE stock_value = 0 AND average_cost <> 0;

-- Legacy movements: the recorded unit_cost is the only rate history
-- there is (selling price on sales, zero on chain deliveries - the
-- sweep's RC-1). Stamp it as the legacy valuation so report fallbacks
-- have one definition; Recalculate Costs rewrites these rows properly.
UPDATE item_stock_movements
SET valuation_rate = unit_cost,
    cost_amount = (qty_in - qty_out) * unit_cost,
    valuation_method = 'Legacy'
WHERE valuation_rate IS NULL;

-- Opening layer for FIFO/LIFO items that already hold stock: one
-- layer at the balance average, dated at the item's last movement,
-- so the first engine issue has a queue to consume. Items of other
-- methods need no layers. Guarded by NOT EXISTS so a re-run (or a
-- database the engine already serves) never duplicates a layer.
INSERT INTO stock_cost_layers
    (company_id, warehouse_id, item_id, source_movement_id, layer_date,
     qty_in, qty_remaining, unit_cost, is_open)
SELECT b.company_id, b.warehouse_id, b.item_id, NULL,
       COALESCE((SELECT MAX(x.movement_date) FROM item_stock_movements x
                  WHERE x.company_id = b.company_id
                    AND x.warehouse_id = b.warehouse_id
                    AND x.item_id = b.item_id
                    AND x.is_deleted = 0), date('now')),
       b.available_qty, b.available_qty, b.average_cost, 1
FROM item_stock_balances b
JOIN items m
  ON m.company_id = b.company_id AND m.item_id = b.item_id
WHERE b.is_deleted = 0 AND b.available_qty > 0
  AND COALESCE(m.cost_method, 'WeightedAvg') IN ('FIFO', 'LIFO')
  AND NOT EXISTS (SELECT 1 FROM stock_cost_layers l
                  WHERE l.company_id = b.company_id
                    AND l.warehouse_id = b.warehouse_id
                    AND l.item_id = b.item_id);

-- ---- Permissions (028/038 pattern) -------------------------------------------
INSERT OR IGNORE INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('INV.VALUATION.VIEW','Inventory Valuation - View','INVENTORY','VALUATION','VIEW','Inventory Valuation - View','Inventory Valuation - View','View inventory valuation (Phase B 053)',340,0);
UPDATE permissions SET group_code='INVENTORY',feature_code='VALUATION',operation_code='VIEW',name_ar='Inventory Valuation - View',name_en='Inventory Valuation - View',display_order=340,is_sensitive=0 WHERE permission_code='INV.VALUATION.VIEW';
INSERT OR IGNORE INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('INV.VALUATION.RECALC','Inventory Valuation - Recalculate Costs','INVENTORY','VALUATION','RECALC','Inventory Valuation - Recalculate Costs','Inventory Valuation - Recalculate Costs','Run the Recalculate Costs job (Phase B 053)',341,1);
UPDATE permissions SET group_code='INVENTORY',feature_code='VALUATION',operation_code='RECALC',name_ar='Inventory Valuation - Recalculate Costs',name_en='Inventory Valuation - Recalculate Costs',display_order=341,is_sensitive=1 WHERE permission_code='INV.VALUATION.RECALC';

INSERT OR IGNORE INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code = 'ROLE_ADMINISTRATOR' AND r.is_active = 1 AND p.is_active = 1 AND p.permission_code IN ('INV.VALUATION.VIEW','INV.VALUATION.RECALC');
INSERT OR IGNORE INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code = 'ROLE_USER' AND r.is_active = 1 AND p.is_active = 1 AND p.permission_code IN ('INV.VALUATION.VIEW','INV.VALUATION.RECALC');
INSERT OR IGNORE INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code = 'ROLE_VIEWER' AND r.is_active = 1 AND p.is_active = 1 AND p.permission_code IN ('INV.VALUATION.VIEW');
-- @shoutech-migration 054_batch_serial.sql 0DA70E94F529AA4D2E8A281EC8AA4E8340F17F2F7CAA1B3B46F17C69CD8390EE 1371F895AEF7EC90C4E1826B794E530D75A8EBAAE4B92DE617C3B175E4750DDC 1371F895AEF7EC90C4E1826B794E530D75A8EBAAE4B92DE617C3B175E4750DDC 1371F895AEF7EC90C4E1826B794E530D75A8EBAAE4B92DE617C3B175E4750DDC
-- ============================================================================
-- 054 - Batch / serial tracking (SQLite)
--
-- Phase B design section 2 (migration 054): the instance layer behind the
-- item-card tracking flags that have existed since 013 and were honored
-- by nothing (items.has_batch / has_lot / has_serial / has_expiry /
-- shelf_life_days / alert_before_expiry_days). has_batch and has_lot are ONE
-- concept (batch), matching Odoo's unification and ERPNext practice.
--
--   * stock_batches: one row per (company, item, batch_no) - the batch
--     master (ERPNext Batch / Odoo stock.lot pattern): manufacturing and
--     expiry dates, the document that created it, the supplier's own batch
--     number kept alongside the internal one (owner decision B4), status.
--   * stock_batch_balances: on-hand per (company, warehouse, batch) -
--     mirrors item_stock_balances so batch stock reports are O(1);
--     maintained by the same posting code that writes allocations.
--   * stock_serials: one row per physical unit (Phenix-style duplicate
--     prevention enforced by the UNIQUE constraint, not the UI): status
--     lifecycle InStock / Delivered / Returned / Consumed / Scrapped,
--     current warehouse, the party holding it, warranty expiry.
--   * stock_movement_allocations: the Serial-and-Batch-Bundle link
--     (ERPNext pattern): one row per batch (signed qty) or per serial
--     (qty = +/-1) per movement, so every movement is traceable to its
--     batches/serials and every batch/serial to its movements.
--   * items.removal_strategy: FIFO / FEFO picking order (Odoo removal
--     strategy). FEFO auto-applies to has_expiry items at picking time.
--
-- EXISTING STOCK: no batches or serials are fabricated for pre-054
-- balances (owner decision B3): on-hand quantities of tracked items
-- gain batch/serial identity through opening / count documents whose
-- postings write allocations. Items without tracking flags post
-- exactly as before - the pre-054 engine behavior is the regression
-- baseline and this migration changes no existing row's meaning.
--
-- NUMBERING NOTE: like 053, this file sorts before the already-shipped
-- 059-064 files; the migrator applies pending migrations in filename
-- order and skips by checksum. 054 depends only on 013-era objects
-- (items, warehouses) plus roles/permissions (002-004), never on
-- 059-064 objects, so it applies cleanly on a database that already
-- ran them.
--
-- Idempotent: table/index creation is IF NOT EXISTS, the column add is
-- guarded by the migrator directive, permission seeds are INSERT OR
-- IGNORE + UPDATE, and the checksum ledger skips a re-run.
-- ============================================================================

-- ---- Picking strategy on the item card --------------------------------
-- @if-column-missing items.removal_strategy
ALTER TABLE items ADD COLUMN removal_strategy TEXT NOT NULL DEFAULT 'FIFO';

-- ---- Batch master -----------------------------------------------------------
CREATE TABLE IF NOT EXISTS stock_batches (
    batch_id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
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
    is_deleted INTEGER NOT NULL DEFAULT 0,
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    updated_at TEXT,
    created_by TEXT,
    updated_by TEXT,
    UNIQUE(company_id, item_id, batch_no)
);
CREATE INDEX IF NOT EXISTS ix_stock_batches_item
    ON stock_batches(company_id, item_id, is_deleted);
CREATE INDEX IF NOT EXISTS ix_stock_batches_expiry
    ON stock_batches(company_id, expiry_date, status)
    WHERE is_deleted = 0;

-- ---- Batch balances (per warehouse) -----------------------------------------
CREATE TABLE IF NOT EXISTS stock_batch_balances (
    company_id TEXT NOT NULL,
    warehouse_id INTEGER NOT NULL,
    batch_id INTEGER NOT NULL,
    qty_on_hand NUMERIC NOT NULL DEFAULT 0,
    reserved_qty NUMERIC NOT NULL DEFAULT 0,
    last_updated TEXT NOT NULL DEFAULT (datetime('now')),
    PRIMARY KEY (company_id, warehouse_id, batch_id)
);
CREATE INDEX IF NOT EXISTS ix_stock_batch_balances_batch
    ON stock_batch_balances(company_id, batch_id);

-- ---- Serial master ------------------------------------------------------------
CREATE TABLE IF NOT EXISTS stock_serials (
    serial_id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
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
    is_deleted INTEGER NOT NULL DEFAULT 0,
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    updated_at TEXT,
    created_by TEXT,
    updated_by TEXT,
    UNIQUE(company_id, item_id, serial_no)
);
CREATE INDEX IF NOT EXISTS ix_stock_serials_item_status
    ON stock_serials(company_id, item_id, status, is_deleted);
CREATE INDEX IF NOT EXISTS ix_stock_serials_batch
    ON stock_serials(company_id, batch_id);

-- ---- Movement allocations (the bundle link) -----------------------------------
CREATE TABLE IF NOT EXISTS stock_movement_allocations (
    allocation_id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
    stock_movement_id INTEGER NOT NULL,
    batch_id INTEGER,
    serial_id INTEGER,
    qty NUMERIC NOT NULL DEFAULT 0,
    expiry_date TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now'))
);
CREATE INDEX IF NOT EXISTS ix_stock_movement_allocations_movement
    ON stock_movement_allocations(stock_movement_id);
CREATE INDEX IF NOT EXISTS ix_stock_movement_allocations_batch
    ON stock_movement_allocations(batch_id, stock_movement_id);
CREATE INDEX IF NOT EXISTS ix_stock_movement_allocations_serial
    ON stock_movement_allocations(serial_id, stock_movement_id);

-- ---- Permissions (028/038/053 pattern) -----------------------------------------
INSERT OR IGNORE INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('INV.BATCH.VIEW','Inventory Batch - View','INVENTORY','BATCH','VIEW','Inventory Batch - View','Inventory Batch - View','View batches, batch balances and batch traceability (Phase B 054)',342,0);
UPDATE permissions SET group_code='INVENTORY',feature_code='BATCH',operation_code='VIEW',name_ar='Inventory Batch - View',name_en='Inventory Batch - View',display_order=342,is_sensitive=0 WHERE permission_code='INV.BATCH.VIEW';
INSERT OR IGNORE INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('INV.BATCH.MANAGE','Inventory Batch - Manage','INVENTORY','BATCH','MANAGE','Inventory Batch - Manage','Inventory Batch - Manage','Create and maintain batches (Phase B 054)',343,0);
UPDATE permissions SET group_code='INVENTORY',feature_code='BATCH',operation_code='MANAGE',name_ar='Inventory Batch - Manage',name_en='Inventory Batch - Manage',display_order=343,is_sensitive=0 WHERE permission_code='INV.BATCH.MANAGE';
INSERT OR IGNORE INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('INV.SERIAL.VIEW','Inventory Serial - View','INVENTORY','SERIAL','VIEW','Inventory Serial - View','Inventory Serial - View','View serial numbers and serial traceability (Phase B 054)',344,0);
UPDATE permissions SET group_code='INVENTORY',feature_code='SERIAL',operation_code='VIEW',name_ar='Inventory Serial - View',name_en='Inventory Serial - View',display_order=344,is_sensitive=0 WHERE permission_code='INV.SERIAL.VIEW';
INSERT OR IGNORE INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('INV.BATCH.EXPIREDOVERRIDE','Inventory Batch - Issue Expired Batch','INVENTORY','BATCH','EXPIREDOVERRIDE','Inventory Batch - Issue Expired Batch','Inventory Batch - Issue Expired Batch','Issue an expired batch anyway; the override is recorded on the movement allocations (Phase B 054, decision B1)',345,1);
UPDATE permissions SET group_code='INVENTORY',feature_code='BATCH',operation_code='EXPIREDOVERRIDE',name_ar='Inventory Batch - Issue Expired Batch',name_en='Inventory Batch - Issue Expired Batch',display_order=345,is_sensitive=1 WHERE permission_code='INV.BATCH.EXPIREDOVERRIDE';

INSERT OR IGNORE INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code = 'ROLE_ADMINISTRATOR' AND r.is_active = 1 AND p.is_active = 1 AND p.permission_code IN ('INV.BATCH.VIEW','INV.BATCH.MANAGE','INV.SERIAL.VIEW','INV.BATCH.EXPIREDOVERRIDE');
INSERT OR IGNORE INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code = 'ROLE_USER' AND r.is_active = 1 AND p.is_active = 1 AND p.permission_code IN ('INV.BATCH.VIEW','INV.BATCH.MANAGE','INV.SERIAL.VIEW');
INSERT OR IGNORE INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code = 'ROLE_VIEWER' AND r.is_active = 1 AND p.is_active = 1 AND p.permission_code IN ('INV.BATCH.VIEW','INV.SERIAL.VIEW');
-- @shoutech-migration 064_document_target_warehouse.sql 6002D39955FD904523F895E583181F222DDCA012EB209F2CA030F433DEEB33CF DB3812A486BDF81AA208B0AF0D5E0C4C336FB72B83081CFC2B6BAFD49EDD0851 DB3812A486BDF81AA208B0AF0D5E0C4C336FB72B83081CFC2B6BAFD49EDD0851 DB3812A486BDF81AA208B0AF0D5E0C4C336FB72B83081CFC2B6BAFD49EDD0851
-- ============================================================================
-- 064 - Document target warehouse (SQLite)
--
-- Fix Phase Step 9 (sweep invoicing-posting.md I-6, FIX_PHASE_STEP5.md
-- flag F-1): InvoiceWin's StockTransfer mode posts through the dedicated
-- two-sided engine (StkPost.PostTransfer), which needs a DESTINATION
-- warehouse. The document model has carried one for years
-- (InvDoc.TargetWarehouseId) but no column ever existed for it, so the
-- destination could not persist -- a transfer draft saved and reopened
-- lost its destination, violating the standing full-persistence rule.
-- This migration adds the target warehouse id + display name to both
-- commercial document tables so a transfer document round-trips whole.
-- No other document kind uses the columns; they stay NULL there.
--
-- Idempotent: column adds are guarded by the migrator directives; the
-- checksum ledger also skips a re-run.
-- ============================================================================

-- @if-column-missing sales_documents.target_warehouse_id
ALTER TABLE sales_documents ADD COLUMN target_warehouse_id INTEGER;
-- @if-column-missing sales_documents.target_warehouse_name
ALTER TABLE sales_documents ADD COLUMN target_warehouse_name TEXT;
-- @if-column-missing purchase_documents.target_warehouse_id
ALTER TABLE purchase_documents ADD COLUMN target_warehouse_id INTEGER;
-- @if-column-missing purchase_documents.target_warehouse_name
ALTER TABLE purchase_documents ADD COLUMN target_warehouse_name TEXT;
-- @shoutech-migration 076_stock_posting_operations.sql EC12AD07AFEBC96DEFECA940564FA2ED84A2761D59C4A2BC63BF568EC555F676 C3318AB20B2FB7A11DAE7999ABC784BFC122433F0EA5D1EC274BA8AFEADDD32E C3318AB20B2FB7A11DAE7999ABC784BFC122433F0EA5D1EC274BA8AFEADDD32E C3318AB20B2FB7A11DAE7999ABC784BFC122433F0EA5D1EC274BA8AFEADDD32E
-- Durable idempotency receipts for dedicated stock posting engines.
-- The receipt is committed in the same transaction as all stock movements.
CREATE TABLE IF NOT EXISTS stock_posting_operations (
    company_id TEXT NOT NULL,
    operation_key TEXT NOT NULL,
    operation_type TEXT NOT NULL,
    document_no TEXT NOT NULL,
    movement_count INTEGER NOT NULL DEFAULT 0 CHECK (movement_count >= 0),
    created_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    PRIMARY KEY (company_id, operation_key)
);

ALTER TABLE sales_documents ADD COLUMN posting_operation_key TEXT;
ALTER TABLE purchase_documents ADD COLUMN posting_operation_key TEXT;
-- @shoutech-migration 089_smdl.sql D63F2F51F6BD9D2B00D6646641EBAF967B7C96382D8DF00CA91BF3483A21E15A 64EB9C06ED1DD6C43E74AECAB27C04FA8FC4ED8EF6341C01C48F0105D5319A21 64EB9C06ED1DD6C43E74AECAB27C04FA8FC4ED8EF6341C01C48F0105D5319A21 64EB9C06ED1DD6C43E74AECAB27C04FA8FC4ED8EF6341C01C48F0105D5319A21
-- 089 - Preserve the exact commercial document line on stock movements (SQLite).
-- Landed-cost allocation and traceability must target the receipt line's own cost layer.
-- @if-column-missing item_stock_movements.source_document_line_id
ALTER TABLE item_stock_movements ADD COLUMN source_document_line_id INTEGER;
-- @endif
CREATE INDEX IF NOT EXISTS ix_stock_movements_source_line
    ON item_stock_movements(company_id, source_document_line_id);
-- @shoutech-migration 089_sml.sql 4487446A86F98969B5FC6D8A70D30CF1C46F3A651FABD42865AE5C95599DCFCB 5234A55204968D85A5650FE9D6135C675D05A0D3146DA5FF2B920B23A61BC29D 5234A55204968D85A5650FE9D6135C675D05A0D3146DA5FF2B920B23A61BC29D 5234A55204968D85A5650FE9D6135C675D05A0D3146DA5FF2B920B23A61BC29D
-- 089 - Preserve the exact commercial source line on stock movements (SQLite).
-- Required for landed-cost matching, returns, and traceable receipt valuation.
-- @if-column-missing item_stock_movements.source_document_line_id
ALTER TABLE item_stock_movements ADD COLUMN source_document_line_id INTEGER;
CREATE INDEX IF NOT EXISTS ix_stock_movements_source_line
    ON item_stock_movements(company_id, source_document_line_id, stock_movement_id);
-- @shoutech-migration 090_osml.sql 957E90A83081991ACF8BEBBD6DAE4C1EE3378181CB54B33C5AD71108EEF659A1 56F6C08CA602008A0AB061E5F70953DC56E802B01E49968E6FDC73DB3726C6D8 56F6C08CA602008A0AB061E5F70953DC56E802B01E49968E6FDC73DB3726C6D8 56F6C08CA602008A0AB061E5F70953DC56E802B01E49968E6FDC73DB3726C6D8
-- 090 - Persist the exact source receipt line on linked return movements (SQLite).
-- Enables FIFO landed-cost consumption to distinguish returns of this receipt
-- from unrelated supplier returns for the same item.
-- @if-column-missing item_stock_movements.original_source_document_line_id
ALTER TABLE item_stock_movements ADD COLUMN original_source_document_line_id INTEGER;
CREATE INDEX IF NOT EXISTS ix_stock_movements_original_line
    ON item_stock_movements(company_id, original_source_document_line_id, stock_movement_id);
-- @shoutech-migration 094_stock_delivered_not_billed.sql E806FE7B0A06E6129858CD88B77D699EA37ADC20893F5C4B45E4486ED452B371 558E6A77E28E04EB5FFBE4EC48198BFC5E81B0ED37073D33FC52D4A44951740A 558E6A77E28E04EB5FFBE4EC48198BFC5E81B0ED37073D33FC52D4A44951740A 558E6A77E28E04EB5FFBE4EC48198BFC5E81B0ED37073D33FC52D4A44951740A
-- ============================================================================
-- 094 - Stock Delivered But Not Billed account (SQLite)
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
-- (Current Assets) when present.
--
-- Idempotent: the checksum ledger skips a re-run; inside the file the
-- INSERT is guarded by NOT EXISTS on (company_id, '1215').
-- ============================================================================

INSERT INTO chart_of_accounts
    (account_id, company_id, account_code, account_name, name_ar, account_type,
     parent_account_id, is_postable, is_active, is_deleted)
SELECT lower(hex(randomblob(4))) || '-' || lower(hex(randomblob(2))) || '-4' ||
       substr(lower(hex(randomblob(2))), 2) || '-a' ||
       substr(lower(hex(randomblob(2))), 2) || '-' || lower(hex(randomblob(6))),
       c.company_id,
       '1215',
       'Stock Delivered But Not Billed',
       'بضاعة مسلّمة غير مفوترة',
       'ASSET',
       (SELECT g.account_id FROM chart_of_accounts g
         WHERE g.company_id = c.company_id AND g.account_code = '12'
         LIMIT 1),
       1, 1, 0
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
-- @shoutech-migration 139_stock_reservations.sql E33302234C1AD672B18BEF73EFF1BA584F0C53E04D91E7F39C889461E2C3B307 881B8A8A2B118E4A148C21F6242D06E925CC3B63E518B5F2ED5D222283CB1393 881B8A8A2B118E4A148C21F6242D06E925CC3B63E518B5F2ED5D222283CB1393 881B8A8A2B118E4A148C21F6242D06E925CC3B63E518B5F2ED5D222283CB1393
-- 139 - Stock reservation order flow (SQLite).
-- One reservation row per sales-order line / warehouse / item, plus an
-- append-only event ledger. Quantities are base units. The aggregate hold
-- lives in item_stock_balances.reserved_qty and is maintained in the
-- same transactions as this ledger.
CREATE TABLE IF NOT EXISTS stock_reservations (
    reservation_id TEXT NOT NULL PRIMARY KEY,
    company_id TEXT NOT NULL,
    company_code TEXT NOT NULL,
    sales_order_id INTEGER NOT NULL,
    sales_order_no TEXT NOT NULL DEFAULT '',
    source_line_no INTEGER NOT NULL,
    source_line_id INTEGER,
    warehouse_id INTEGER NOT NULL,
    item_id INTEGER NOT NULL,
    item_code TEXT,
    ordered_qty NUMERIC NOT NULL DEFAULT 0 CHECK (ordered_qty >= 0),
    reserved_qty NUMERIC NOT NULL DEFAULT 0 CHECK (reserved_qty >= 0),
    consumed_qty NUMERIC NOT NULL DEFAULT 0 CHECK (consumed_qty >= 0),
    released_qty NUMERIC NOT NULL DEFAULT 0 CHECK (released_qty >= 0),
    status TEXT NOT NULL DEFAULT 'Active'
        CHECK (status IN ('Active', 'PartiallyConsumed', 'Consumed', 'Released')),
    created_by TEXT NOT NULL DEFAULT '',
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    updated_by TEXT NOT NULL DEFAULT '',
    updated_at TEXT NOT NULL DEFAULT (datetime('now')),
    closed_by TEXT,
    closed_at TEXT,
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
    qty NUMERIC NOT NULL DEFAULT 0 CHECK (qty >= 0),
    source_doc_kind TEXT,
    source_doc_id INTEGER,
    source_doc_no TEXT,
    actor TEXT NOT NULL DEFAULT '',
    reason TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now'))
);
CREATE INDEX IF NOT EXISTS ix_stock_reservation_events_reservation
    ON stock_reservation_events (reservation_id, created_at);
CREATE INDEX IF NOT EXISTS ix_stock_reservation_events_source
    ON stock_reservation_events (company_id, source_doc_kind, source_doc_id);
-- @shoutech-migration 166_warehouse_bins.sql 1C27B2AF7A8AE486E30E6C66E1CA7204CE170A085E94A122AABE57D124FE0FCF F676559A3801A54BF5C8FED4A9A536A8333EEF0499A58A8BE60D9ED268B05B38 F676559A3801A54BF5C8FED4A9A536A8333EEF0499A58A8BE60D9ED268B05B38 F676559A3801A54BF5C8FED4A9A536A8333EEF0499A58A8BE60D9ED268B05B38
-- 166 - Warehouse bins, putaway rules, goods in transit (SQLite).
-- Design (compared Dynamics 365 Business Central / ERPNext / Odoo,
-- adapted as ShouTech's own): bins are an optional sub-location layer
-- inside a warehouse (zone/aisle/rack/shelf/bin), switched per
-- warehouse with warehouses.bin_mandatory; a warehouse without bins
-- keeps working exactly as before. Bin balances/movements are the
-- bin-level ledger under the warehouse stock ledger - they never
-- change warehouse totals. Putaway rules route a item (most
-- specific), its class, or its group into a bin by priority with
-- an optional capacity. Goods in transit are a shipped-not-received
-- state between two warehouses: still owned, never sellable from
-- either side until received. PostgreSQL counterpart:
-- postgresql/166_warehouse_bins.sql.

-- @if-column-missing warehouses.bin_mandatory
ALTER TABLE warehouses ADD COLUMN bin_mandatory INTEGER NOT NULL DEFAULT 0;

CREATE TABLE IF NOT EXISTS warehouse_bins (
    bin_id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
    company_id TEXT NOT NULL DEFAULT '',
    warehouse_id INTEGER NOT NULL,
    bin_code TEXT NOT NULL,
    zone TEXT NOT NULL DEFAULT '',
    aisle TEXT NOT NULL DEFAULT '',
    rack TEXT NOT NULL DEFAULT '',
    shelf TEXT NOT NULL DEFAULT '',
    capacity_qty NUMERIC NOT NULL DEFAULT 0,
    is_default INTEGER NOT NULL DEFAULT 0,
    is_active INTEGER NOT NULL DEFAULT 1,
    is_deleted INTEGER NOT NULL DEFAULT 0,
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    updated_by TEXT,
    updated_at TEXT
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_warehouse_bins_code
    ON warehouse_bins(company_id, warehouse_id, bin_code) WHERE is_deleted = 0;
CREATE INDEX IF NOT EXISTS ix_warehouse_bins_wh
    ON warehouse_bins(company_id, warehouse_id, is_active) WHERE is_deleted = 0;

CREATE TABLE IF NOT EXISTS bin_stock_balances (
    bin_balance_id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
    company_id TEXT NOT NULL DEFAULT '',
    warehouse_id INTEGER NOT NULL,
    bin_id INTEGER NOT NULL,
    item_id INTEGER NOT NULL,
    qty NUMERIC NOT NULL DEFAULT 0,
    updated_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    UNIQUE(company_id, bin_id, item_id)
);
CREATE INDEX IF NOT EXISTS ix_bin_stock_balances_mat
    ON bin_stock_balances(company_id, item_id, warehouse_id);

CREATE TABLE IF NOT EXISTS bin_stock_movements (
    bin_movement_id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
    company_id TEXT NOT NULL DEFAULT '',
    warehouse_id INTEGER NOT NULL,
    bin_id INTEGER NOT NULL,
    item_id INTEGER NOT NULL,
    movement_date TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    movement_type TEXT NOT NULL,
    document_no TEXT NOT NULL DEFAULT '',
    qty_in NUMERIC NOT NULL DEFAULT 0,
    qty_out NUMERIC NOT NULL DEFAULT 0,
    note TEXT,
    created_by TEXT
);
CREATE INDEX IF NOT EXISTS ix_bin_stock_movements_bin_mat
    ON bin_stock_movements(company_id, bin_id, item_id, movement_date);

CREATE TABLE IF NOT EXISTS putaway_rules (
    rule_id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
    company_id TEXT NOT NULL DEFAULT '',
    warehouse_id INTEGER NOT NULL,
    bin_id INTEGER NOT NULL,
    item_id INTEGER,
    class_code TEXT,
    group_code TEXT,
    priority INTEGER NOT NULL DEFAULT 100,
    capacity_qty NUMERIC NOT NULL DEFAULT 0,
    is_active INTEGER NOT NULL DEFAULT 1,
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    CHECK (item_id IS NOT NULL OR class_code IS NOT NULL OR group_code IS NOT NULL)
);
CREATE INDEX IF NOT EXISTS ix_putaway_rules_wh
    ON putaway_rules(company_id, warehouse_id, is_active, priority);

CREATE TABLE IF NOT EXISTS stock_in_transit (
    transit_id TEXT NOT NULL PRIMARY KEY,
    company_id TEXT NOT NULL DEFAULT '',
    document_no TEXT NOT NULL DEFAULT '',
    from_warehouse_id INTEGER NOT NULL,
    to_warehouse_id INTEGER NOT NULL,
    from_bin_id INTEGER,
    to_bin_id INTEGER,
    item_id INTEGER NOT NULL,
    qty NUMERIC NOT NULL CHECK (qty > 0),
    received_qty NUMERIC NOT NULL DEFAULT 0 CHECK (received_qty >= 0),
    unit_cost NUMERIC NOT NULL DEFAULT 0,
    status TEXT NOT NULL DEFAULT 'Shipped'
        CHECK (status IN ('Shipped', 'PartiallyReceived', 'Received', 'Cancelled')),
    shipped_by TEXT,
    shipped_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    received_by TEXT,
    received_at TEXT,
    note TEXT,
    CHECK (received_qty <= qty),
    CHECK (from_warehouse_id <> to_warehouse_id)
);
CREATE INDEX IF NOT EXISTS ix_stock_in_transit_open
    ON stock_in_transit(company_id, status, to_warehouse_id);
CREATE INDEX IF NOT EXISTS ix_stock_in_transit_doc
    ON stock_in_transit(company_id, document_no);

INSERT OR IGNORE INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('INV.BIN.VIEW','Warehouse Bins - View','INVENTORY','BIN','VIEW','Warehouse Bins - View','Warehouse Bins - View','View warehouse bins, putaway rules and goods in transit (migration 166)',360,0);
UPDATE permissions SET group_code='INVENTORY',feature_code='BIN',operation_code='VIEW',name_ar='Warehouse Bins - View',name_en='Warehouse Bins - View',display_order=360,is_sensitive=0 WHERE permission_code='INV.BIN.VIEW';
INSERT OR IGNORE INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('INV.BIN.MANAGE','Warehouse Bins - Manage','INVENTORY','BIN','MANAGE','Warehouse Bins - Manage','Warehouse Bins - Manage','Create bins and putaway rules, move bin stock, ship/receive goods in transit (migration 166)',361,0);
UPDATE permissions SET group_code='INVENTORY',feature_code='BIN',operation_code='MANAGE',name_ar='Warehouse Bins - Manage',name_en='Warehouse Bins - Manage',display_order=361,is_sensitive=0 WHERE permission_code='INV.BIN.MANAGE';

INSERT OR IGNORE INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code IN ('ROLE_ADMINISTRATOR', 'ROLE_USER') AND r.is_active = 1 AND p.is_active = 1 AND p.permission_code IN ('INV.BIN.VIEW', 'INV.BIN.MANAGE');
-- @shoutech-migration 167_legacy_item_groups.sql 994978BE8E473B66554A8D6CAC50FFE302D14E6178F880007F2C29D4DFBF5703 32106C7F736708514E5D6820E00138C9CA8C0112CCC85B212C1317AA2BCD03B7 32106C7F736708514E5D6820E00138C9CA8C0112CCC85B212C1317AA2BCD03B7 32106C7F736708514E5D6820E00138C9CA8C0112CCC85B212C1317AA2BCD03B7
-- 167 - Legacy items group codes become real groups (SQLite).
-- Items saved before group membership sync could carry a free-text
-- group_code with no item_groups row; saving such a item now
-- (correctly) requires the group to exist. Backfill one Active group
-- per distinct legacy code and link membership, idempotently.
INSERT INTO item_groups (company_id, group_code, group_name, group_name_en, status, is_deleted, created_by, created_at)
SELECT DISTINCT m.company_id, TRIM(m.group_code), TRIM(m.group_code), TRIM(m.group_code), 'Active', 0, 'migration-167', CURRENT_TIMESTAMP
FROM items m
WHERE COALESCE(TRIM(m.group_code), '') <> ''
  AND COALESCE(m.is_deleted, 0) = 0
  AND NOT EXISTS (
      SELECT 1 FROM item_groups g
      WHERE g.company_id = m.company_id
        AND g.group_code = TRIM(m.group_code)
        AND COALESCE(g.is_deleted, 0) = 0);
INSERT OR IGNORE INTO item_group_items (company_id, group_id, item_id, created_at, created_by)
SELECT m.company_id, g.group_id, m.item_id, CURRENT_TIMESTAMP, 'migration-167'
FROM items m
INNER JOIN item_groups g
    ON g.company_id = m.company_id
   AND g.group_code = TRIM(m.group_code)
WHERE COALESCE(TRIM(m.group_code), '') <> ''
  AND COALESCE(m.is_deleted, 0) = 0
  AND COALESCE(g.is_deleted, 0) = 0;
-- @shoutech-migration 171_bin_fefo_reservation.sql DCFC4E5B48FA38A654AF925B84416367C6317B06AD45085B10CFD9EC19FB6C80 C499A627559412F62CB43AF0AFAF122BFECF0D787A323C1425F46BEACF973607 C499A627559412F62CB43AF0AFAF122BFECF0D787A323C1425F46BEACF973607 C499A627559412F62CB43AF0AFAF122BFECF0D787A323C1425F46BEACF973607
-- 171 - Bin FEFO lots and bin-level reservation (SQLite).
-- Design (compared Dynamics 365 Business Central directed pick with
-- FEFO, ERPNext stock reservation, Odoo removal strategies FEFO/FIFO,
-- adapted as ShouTech's own): bin_stock_balances (166) stays the
-- bin x item aggregate; bin_stock_lots is its batch/expiry
-- sub-ledger so directed picking can take the earliest-expiry lot
-- first inside and across bins. Untracked stock is the empty-batch
-- lot with no expiry and is picked last. bin_reservations is the
-- bin-level hold ledger under the warehouse-level stock_reservations
-- (139): a hold names its owner (kind/id/line), bin, item and
-- lot, and reserved quantity is not pickable by any other owner.
-- Holds are consumed on fulfilment and released on cancel/close;
-- they never move stock or change warehouse totals. Service /
-- non-stock items never enter lots or holds (owner rule).
-- PostgreSQL counterpart: postgresql/171_bin_fefo_reservation.sql.

CREATE TABLE IF NOT EXISTS bin_stock_lots (
    bin_lot_id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
    company_id TEXT NOT NULL DEFAULT '',
    warehouse_id INTEGER NOT NULL,
    bin_id INTEGER NOT NULL,
    item_id INTEGER NOT NULL,
    batch_no TEXT NOT NULL DEFAULT '',
    expiry_date TEXT,
    qty NUMERIC NOT NULL DEFAULT 0 CHECK (qty >= 0),
    updated_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    UNIQUE(company_id, bin_id, item_id, batch_no)
);
CREATE INDEX IF NOT EXISTS ix_bin_stock_lots_fefo
    ON bin_stock_lots(company_id, warehouse_id, item_id, expiry_date, bin_id);

-- Existing bin balances become untracked lots so FEFO picking and
-- lot accounting cover stock received before this migration.
INSERT OR IGNORE INTO bin_stock_lots
    (company_id, warehouse_id, bin_id, item_id, batch_no, expiry_date, qty)
SELECT company_id, warehouse_id, bin_id, item_id, '', NULL, qty
FROM bin_stock_balances WHERE qty > 0;

CREATE TABLE IF NOT EXISTS bin_reservations (
    bin_reservation_id TEXT NOT NULL PRIMARY KEY,
    company_id TEXT NOT NULL DEFAULT '',
    warehouse_id INTEGER NOT NULL,
    bin_id INTEGER NOT NULL,
    item_id INTEGER NOT NULL,
    batch_no TEXT NOT NULL DEFAULT '',
    expiry_date TEXT,
    owner_kind TEXT NOT NULL,
    owner_id TEXT NOT NULL,
    owner_line_no INTEGER NOT NULL DEFAULT 0,
    document_no TEXT NOT NULL DEFAULT '',
    qty NUMERIC NOT NULL DEFAULT 0 CHECK (qty >= 0),
    consumed_qty NUMERIC NOT NULL DEFAULT 0 CHECK (consumed_qty >= 0),
    released_qty NUMERIC NOT NULL DEFAULT 0 CHECK (released_qty >= 0),
    status TEXT NOT NULL DEFAULT 'Active'
        CHECK (status IN ('Active', 'PartiallyConsumed', 'Consumed', 'Released')),
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    updated_by TEXT,
    updated_at TEXT,
    closed_reason TEXT
);
CREATE INDEX IF NOT EXISTS ix_bin_reservations_owner
    ON bin_reservations(company_id, owner_kind, owner_id, owner_line_no, status);
CREATE INDEX IF NOT EXISTS ix_bin_reservations_bin_mat
    ON bin_reservations(company_id, bin_id, item_id, status);
CREATE INDEX IF NOT EXISTS ix_bin_reservations_wh_mat
    ON bin_reservations(company_id, warehouse_id, item_id, status);
-- @shoutech-migration 192_item_group_kind.sql 318E070AF9E5DEE22C5D6528C6C45E6353047646E1D50A5F4560A17B59547E81 CD0ACDB90B2EB9459E71544FF091A9D0CAD2CF73E20444A98FCD25FB6EB6487C CD0ACDB90B2EB9459E71544FF091A9D0CAD2CF73E20444A98FCD25FB6EB6487C CD0ACDB90B2EB9459E71544FF091A9D0CAD2CF73E20444A98FCD25FB6EB6487C
-- 192 - Separate class (صنف, ClsWin/Class Card) from itemsGroup
-- (مجموعات المواد, MatGroupWin): both entities historically shared
-- item_groups with no discriminator, so the MatCard item
-- group field listed classes (owner live defect 2026-12-17).
-- kind defaults to 'class'; backfill marks rows proven itemsGroup
-- by usage: referenced by a promotion rule, or used as a
-- item's group_code without also being used as its class
-- (class). Tree rows (parent/children) stay class.
-- @if-column-missing item_groups.kind
ALTER TABLE item_groups ADD COLUMN kind TEXT NOT NULL DEFAULT 'class';
UPDATE item_groups SET kind = 'itemsGroup'
WHERE kind = 'class'
  AND (
    EXISTS (SELECT 1 FROM group_promotion_rules r
            WHERE r.company_id = item_groups.company_id
              AND r.group_id = item_groups.group_id)
    OR (
      EXISTS (SELECT 1 FROM items m
              WHERE m.company_id = item_groups.company_id
                AND m.group_code = item_groups.group_code)
      AND NOT EXISTS (SELECT 1 FROM items m
              WHERE m.company_id = item_groups.company_id
                AND m.class_code = item_groups.group_code)
      AND NOT EXISTS (SELECT 1 FROM item_groups c
              WHERE c.company_id = item_groups.company_id
                AND c.parent_code = item_groups.group_code)
    )
  );
CREATE INDEX IF NOT EXISTS ix_item_groups_company_kind
    ON item_groups(company_id, kind);
-- @shoutech-migration 192_inventory_settlement.sql EB187F5B74E11D81BCC74BC9DDD44ADAEA030F13ED35A250A3EE4A60AF9E6D5C C08F7730AB9D1780C97D4F7D10B666D323308E79E99D2B9FA0591110ED78EE77 C08F7730AB9D1780C97D4F7D10B666D323308E79E99D2B9FA0591110ED78EE77 C08F7730AB9D1780C97D4F7D10B666D323308E79E99D2B9FA0591110ED78EE77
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
    warehouse_id INTEGER NOT NULL,
    warehouse_name TEXT NOT NULL DEFAULT '',
    settle_date TEXT NOT NULL,
    date_from TEXT,
    date_to TEXT,
    cost_center TEXT NOT NULL DEFAULT '',
    reason TEXT NOT NULL DEFAULT '',
    status TEXT NOT NULL DEFAULT 'Posted',
    entry_doc_id INTEGER,
    entry_doc_no TEXT NOT NULL DEFAULT '',
    exit_doc_id INTEGER,
    exit_doc_no TEXT NOT NULL DEFAULT '',
    reversal_of_id TEXT,
    reversed_by_id TEXT,
    created_by TEXT NOT NULL DEFAULT '',
    created_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    reversed_by TEXT NOT NULL DEFAULT '',
    reversed_at TEXT,
    reversal_reason TEXT NOT NULL DEFAULT '',
    is_deleted INTEGER NOT NULL DEFAULT 0
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_inventory_settlements_no
    ON inventory_settlements(company_id, settlement_no) WHERE is_deleted = 0;
CREATE INDEX IF NOT EXISTS ix_inventory_settlements_company_date
    ON inventory_settlements(company_id, settle_date);
CREATE TABLE IF NOT EXISTS inventory_settlement_lines (
    settlement_id TEXT NOT NULL,
    line_no INTEGER NOT NULL,
    company_id TEXT NOT NULL,
    item_id INTEGER NOT NULL,
    item_code TEXT NOT NULL DEFAULT '',
    item_name TEXT NOT NULL DEFAULT '',
    unit TEXT NOT NULL DEFAULT '',
    unit_factor NUMERIC NOT NULL DEFAULT 1,
    program_qty NUMERIC NOT NULL DEFAULT 0,
    actual_qty NUMERIC NOT NULL DEFAULT 0,
    difference_qty NUMERIC NOT NULL DEFAULT 0,
    doc_kind TEXT NOT NULL DEFAULT '',
    doc_id INTEGER,
    PRIMARY KEY (settlement_id, line_no)
);
CREATE TABLE IF NOT EXISTS inventory_settlement_events (
    event_id TEXT PRIMARY KEY,
    settlement_id TEXT NOT NULL,
    company_id TEXT NOT NULL,
    event_type TEXT NOT NULL,
    actor TEXT NOT NULL DEFAULT '',
    details TEXT NOT NULL DEFAULT '',
    created_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP
);
CREATE INDEX IF NOT EXISTS ix_inventory_settlement_events_settlement
    ON inventory_settlement_events(settlement_id, created_at);
-- @shoutech-migration 197_nonstock_item_guard.sql 75881FE1655A050C403F5EB412695C1B7132BB3DA14779207B18B5161D750AEE 8F2859E4B93DFC3AE14D9BF733F2824ACD6043A07ED0DD0B5A4E02C1F18FE642 8F2859E4B93DFC3AE14D9BF733F2824ACD6043A07ED0DD0B5A4E02C1F18FE642 8F2859E4B93DFC3AE14D9BF733F2824ACD6043A07ED0DD0B5A4E02C1F18FE642
-- 195 - Service / NonStock items are never stock (owner rule).
-- Backfill inconsistent triples, then guard the table so no writer
-- (card, import, direct SQL) can persist a Service or NonStock
-- item as stocked again. Sellable/purchasable flags are untouched.
UPDATE items
SET is_service = 1, is_stocked = 0
WHERE LOWER(COALESCE(item_type, '')) = 'service'
   OR COALESCE(is_service, 0) = 1;
UPDATE items
SET is_stocked = 0
WHERE LOWER(COALESCE(item_type, '')) IN ('nonstock', 'non-stock', 'non_stock');
CREATE TRIGGER IF NOT EXISTS trg_items_nonstock_guard_insert
AFTER INSERT ON items
WHEN COALESCE(NEW.is_stocked, 0) = 1
 AND (COALESCE(NEW.is_service, 0) = 1
      OR LOWER(COALESCE(NEW.item_type, '')) IN ('service', 'nonstock', 'non-stock', 'non_stock'))
BEGIN
    UPDATE items SET is_stocked = 0 WHERE rowid = NEW.rowid;
END;
CREATE TRIGGER IF NOT EXISTS trg_items_nonstock_guard_update
AFTER UPDATE ON items
WHEN COALESCE(NEW.is_stocked, 0) = 1
 AND (COALESCE(NEW.is_service, 0) = 1
      OR LOWER(COALESCE(NEW.item_type, '')) IN ('service', 'nonstock', 'non-stock', 'non_stock'))
BEGIN
    UPDATE items SET is_stocked = 0 WHERE rowid = NEW.rowid;
END;
-- @shoutech-migration 205_item_image_blob.sql 5ECD7B61B87445E2AD4E53825129C0371F6FFCCE24A63A4694D3A86A9DD92C4B 9BB593285A1F40241EEA68F22132719C8AFD776693783839D7252DB274589CFD 9BB593285A1F40241EEA68F22132719C8AFD776693783839D7252DB274589CFD 9BB593285A1F40241EEA68F22132719C8AFD776693783839D7252DB274589CFD
-- 205 - Man 2026-12-25: item/class picture stored IN the database
-- as item data (blob), not only a file path on one device.
-- @if-column-missing items.image_data
ALTER TABLE items ADD COLUMN image_data BLOB;
-- @if-column-missing items.image_mime
ALTER TABLE items ADD COLUMN image_mime TEXT;
-- @if-column-missing item_groups.image_data
ALTER TABLE item_groups ADD COLUMN image_data BLOB;
-- @if-column-missing item_groups.image_mime
ALTER TABLE item_groups ADD COLUMN image_mime TEXT;
-- @shoutech-migration 207_item_spec_fields.sql 4D351C0CA90B395F71FD3C19C00E78817B1BC218A6965E38A7BA325797828F71 33B4EB2AF0F69C39305CAFC9344F8F5F374216B3EC5F07BBEC47FCAEAC4323A9 33B4EB2AF0F69C39305CAFC9344F8F5F374216B3EC5F07BBEC47FCAEAC4323A9 33B4EB2AF0F69C39305CAFC9344F8F5F374216B3EC5F07BBEC47FCAEAC4323A9
-- 207 - Man 2026-12-25: item specification fields carry unit, value
-- type, required flag and allowed values (specs window bulk edit).
-- @if-column-missing item_attributes.attr_unit
ALTER TABLE item_attributes ADD COLUMN attr_unit TEXT NOT NULL DEFAULT '';
-- @if-column-missing item_attributes.attr_type
ALTER TABLE item_attributes ADD COLUMN attr_type TEXT NOT NULL DEFAULT 'Text';
-- @if-column-missing item_attributes.is_required
ALTER TABLE item_attributes ADD COLUMN is_required INTEGER NOT NULL DEFAULT 0;
-- @if-column-missing item_attributes.allowed_values
ALTER TABLE item_attributes ADD COLUMN allowed_values TEXT NOT NULL DEFAULT '';
-- @shoutech-migration 223_serial_normalized_unique.sql 2219043024925BE74300B9A4C1017F35761966EACA95BD2E78C794858CA8FECB 2219043024925BE74300B9A4C1017F35761966EACA95BD2E78C794858CA8FECB 2219043024925BE74300B9A4C1017F35761966EACA95BD2E78C794858CA8FECB 2219043024925BE74300B9A4C1017F35761966EACA95BD2E78C794858CA8FECB
-- 223 - Serial identity is normalized (trim + upper) in lookup; the
-- database must enforce the same identity so concurrent receipts of
-- 'abc' and 'ABC' cannot create two live rows for one physical unit.
-- Existing normalized duplicates fail this migration loudly; nothing
-- is silently deleted.
CREATE UNIQUE INDEX IF NOT EXISTS ux_stock_serials_normalized
    ON stock_serials (company_id, item_id, UPPER(TRIM(serial_no)))
    WHERE is_deleted = 0;
