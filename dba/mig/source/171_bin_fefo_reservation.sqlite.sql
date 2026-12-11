-- 171 - Bin FEFO lots and bin-level reservation (SQLite).
-- Design (compared Dynamics 365 Business Central directed pick with
-- FEFO, ERPNext stock reservation, Odoo removal strategies FEFO/FIFO,
-- adapted as ShouTech's own): bin_stock_balances (166) stays the
-- bin x material aggregate; bin_stock_lots is its batch/expiry
-- sub-ledger so directed picking can take the earliest-expiry lot
-- first inside and across bins. Untracked stock is the empty-batch
-- lot with no expiry and is picked last. bin_reservations is the
-- bin-level hold ledger under the warehouse-level stock_reservations
-- (139): a hold names its owner (kind/id/line), bin, material and
-- lot, and reserved quantity is not pickable by any other owner.
-- Holds are consumed on fulfilment and released on cancel/close;
-- they never move stock or change warehouse totals. Service /
-- non-stock materials never enter lots or holds (owner rule).
-- PostgreSQL counterpart: postgresql/171_bin_fefo_reservation.sql.

CREATE TABLE IF NOT EXISTS bin_stock_lots (
    bin_lot_id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
    company_id TEXT NOT NULL DEFAULT '',
    warehouse_id INTEGER NOT NULL,
    bin_id INTEGER NOT NULL,
    material_id INTEGER NOT NULL,
    batch_no TEXT NOT NULL DEFAULT '',
    expiry_date TEXT,
    qty NUMERIC NOT NULL DEFAULT 0 CHECK (qty >= 0),
    updated_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    UNIQUE(company_id, bin_id, material_id, batch_no)
);
CREATE INDEX IF NOT EXISTS ix_bin_stock_lots_fefo
    ON bin_stock_lots(company_id, warehouse_id, material_id, expiry_date, bin_id);

-- Existing bin balances become untracked lots so FEFO picking and
-- lot accounting cover stock received before this migration.
INSERT OR IGNORE INTO bin_stock_lots
    (company_id, warehouse_id, bin_id, material_id, batch_no, expiry_date, qty)
SELECT company_id, warehouse_id, bin_id, material_id, '', NULL, qty
FROM bin_stock_balances WHERE qty > 0;

CREATE TABLE IF NOT EXISTS bin_reservations (
    bin_reservation_id TEXT NOT NULL PRIMARY KEY,
    company_id TEXT NOT NULL DEFAULT '',
    warehouse_id INTEGER NOT NULL,
    bin_id INTEGER NOT NULL,
    material_id INTEGER NOT NULL,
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
    ON bin_reservations(company_id, bin_id, material_id, status);
CREATE INDEX IF NOT EXISTS ix_bin_reservations_wh_mat
    ON bin_reservations(company_id, warehouse_id, material_id, status);
