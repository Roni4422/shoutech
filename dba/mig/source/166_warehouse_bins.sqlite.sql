-- 166 - Warehouse bins, putaway rules, goods in transit (SQLite).
-- Design (compared Dynamics 365 Business Central / ERPNext / Odoo,
-- adapted as ShouTech's own): bins are an optional sub-location layer
-- inside a warehouse (zone/aisle/rack/shelf/bin), switched per
-- warehouse with warehouses.bin_mandatory; a warehouse without bins
-- keeps working exactly as before. Bin balances/movements are the
-- bin-level ledger under the warehouse stock ledger - they never
-- change warehouse totals. Putaway rules route a material (most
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
    material_id INTEGER NOT NULL,
    qty NUMERIC NOT NULL DEFAULT 0,
    updated_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    UNIQUE(company_id, bin_id, material_id)
);
CREATE INDEX IF NOT EXISTS ix_bin_stock_balances_mat
    ON bin_stock_balances(company_id, material_id, warehouse_id);

CREATE TABLE IF NOT EXISTS bin_stock_movements (
    bin_movement_id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
    company_id TEXT NOT NULL DEFAULT '',
    warehouse_id INTEGER NOT NULL,
    bin_id INTEGER NOT NULL,
    material_id INTEGER NOT NULL,
    movement_date TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    movement_type TEXT NOT NULL,
    document_no TEXT NOT NULL DEFAULT '',
    qty_in NUMERIC NOT NULL DEFAULT 0,
    qty_out NUMERIC NOT NULL DEFAULT 0,
    note TEXT,
    created_by TEXT
);
CREATE INDEX IF NOT EXISTS ix_bin_stock_movements_bin_mat
    ON bin_stock_movements(company_id, bin_id, material_id, movement_date);

CREATE TABLE IF NOT EXISTS putaway_rules (
    rule_id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
    company_id TEXT NOT NULL DEFAULT '',
    warehouse_id INTEGER NOT NULL,
    bin_id INTEGER NOT NULL,
    material_id INTEGER,
    class_code TEXT,
    group_code TEXT,
    priority INTEGER NOT NULL DEFAULT 100,
    capacity_qty NUMERIC NOT NULL DEFAULT 0,
    is_active INTEGER NOT NULL DEFAULT 1,
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    CHECK (material_id IS NOT NULL OR class_code IS NOT NULL OR group_code IS NOT NULL)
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
    material_id INTEGER NOT NULL,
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
