-- 171 - Bin FEFO lots and bin-level reservation (PostgreSQL).
-- See the SQLite companion for the design note. Dialect differences
-- only: BIGSERIAL/BIGINT ids, NUMERIC(18,4) quantities, TIMESTAMPTZ
-- stamps, ON CONFLICT seed/backfill handling.

CREATE TABLE IF NOT EXISTS bin_stock_lots (
    bin_lot_id BIGSERIAL PRIMARY KEY,
    company_id TEXT NOT NULL DEFAULT '',
    warehouse_id BIGINT NOT NULL,
    bin_id BIGINT NOT NULL,
    material_id BIGINT NOT NULL,
    batch_no TEXT NOT NULL DEFAULT '',
    expiry_date TEXT,
    qty NUMERIC(18,4) NOT NULL DEFAULT 0 CHECK (qty >= 0),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT CURRENT_TIMESTAMP,
    UNIQUE(company_id, bin_id, material_id, batch_no)
);
CREATE INDEX IF NOT EXISTS ix_bin_stock_lots_fefo
    ON bin_stock_lots(company_id, warehouse_id, material_id, expiry_date, bin_id);

INSERT INTO bin_stock_lots
    (company_id, warehouse_id, bin_id, material_id, batch_no, expiry_date, qty)
SELECT company_id, warehouse_id, bin_id, material_id, '', NULL, qty
FROM bin_stock_balances WHERE qty > 0
ON CONFLICT (company_id, bin_id, material_id, batch_no) DO NOTHING;

CREATE TABLE IF NOT EXISTS bin_reservations (
    bin_reservation_id TEXT NOT NULL PRIMARY KEY,
    company_id TEXT NOT NULL DEFAULT '',
    warehouse_id BIGINT NOT NULL,
    bin_id BIGINT NOT NULL,
    material_id BIGINT NOT NULL,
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
    ON bin_reservations(company_id, bin_id, material_id, status);
CREATE INDEX IF NOT EXISTS ix_bin_reservations_wh_mat
    ON bin_reservations(company_id, warehouse_id, material_id, status);
