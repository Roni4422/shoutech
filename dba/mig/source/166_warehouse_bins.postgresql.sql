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
    material_id BIGINT NOT NULL,
    qty NUMERIC(18,4) NOT NULL DEFAULT 0,
    updated_at TIMESTAMPTZ NOT NULL DEFAULT CURRENT_TIMESTAMP,
    UNIQUE(company_id, bin_id, material_id)
);
CREATE INDEX IF NOT EXISTS ix_bin_stock_balances_mat
    ON bin_stock_balances(company_id, material_id, warehouse_id);

CREATE TABLE IF NOT EXISTS bin_stock_movements (
    bin_movement_id BIGSERIAL PRIMARY KEY,
    company_id TEXT NOT NULL DEFAULT '',
    warehouse_id BIGINT NOT NULL,
    bin_id BIGINT NOT NULL,
    material_id BIGINT NOT NULL,
    movement_date TIMESTAMPTZ NOT NULL DEFAULT CURRENT_TIMESTAMP,
    movement_type TEXT NOT NULL,
    document_no TEXT NOT NULL DEFAULT '',
    qty_in NUMERIC(18,4) NOT NULL DEFAULT 0,
    qty_out NUMERIC(18,4) NOT NULL DEFAULT 0,
    note TEXT,
    created_by TEXT
);
CREATE INDEX IF NOT EXISTS ix_bin_stock_movements_bin_mat
    ON bin_stock_movements(company_id, bin_id, material_id, movement_date);

CREATE TABLE IF NOT EXISTS putaway_rules (
    rule_id BIGSERIAL PRIMARY KEY,
    company_id TEXT NOT NULL DEFAULT '',
    warehouse_id BIGINT NOT NULL,
    bin_id BIGINT NOT NULL,
    material_id BIGINT,
    class_code TEXT,
    group_code TEXT,
    priority INTEGER NOT NULL DEFAULT 100,
    capacity_qty NUMERIC(18,4) NOT NULL DEFAULT 0,
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT CURRENT_TIMESTAMP,
    CHECK (material_id IS NOT NULL OR class_code IS NOT NULL OR group_code IS NOT NULL)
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
    material_id BIGINT NOT NULL,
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
