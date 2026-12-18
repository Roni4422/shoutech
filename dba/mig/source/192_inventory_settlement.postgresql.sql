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
    material_id BIGINT NOT NULL,
    material_code TEXT NOT NULL DEFAULT '',
    material_name TEXT NOT NULL DEFAULT '',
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
