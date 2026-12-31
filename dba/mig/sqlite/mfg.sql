-- @shoutech-migration 034_manufacturing.sql 62F631CA8F9664A32301C3FEC840A134E4F7073D16E6DCDB859AE95141392FEA FA2FB5C9F173E2B8DF4A0AD66E5DB49E18DA20D6B1F16F3756D9AF64F4BA459F FA2FB5C9F173E2B8DF4A0AD66E5DB49E18DA20D6B1F16F3756D9AF64F4BA459F FA2FB5C9F173E2B8DF4A0AD66E5DB49E18DA20D6B1F16F3756D9AF64F4BA459F
-- Owns Manufacturing orders (RS-8): mfg_orders + mfg_order_lines.
-- Posting consumes raw items and produces the finished item through
-- item_stock_movements in one transaction (see MfgOrderRepository).
-- Dates are stored as ISO text (yyyy-MM-dd) on both providers.
-- Runtime services must not create tables.

CREATE TABLE IF NOT EXISTS mfg_orders (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    doc_no INTEGER NOT NULL,
    doc_date TEXT NOT NULL,
    item_code TEXT NOT NULL,
    item_name TEXT,
    qty REAL NOT NULL CHECK (qty > 0),
    unit_code TEXT NOT NULL DEFAULT 'PCS',
    warehouse_code TEXT,
    overhead_amount REAL NOT NULL DEFAULT 0 CHECK (overhead_amount >= 0),
    standard_unit_cost REAL NOT NULL DEFAULT 0 CHECK (standard_unit_cost >= 0),
    total_cost REAL NOT NULL DEFAULT 0,
    unit_cost REAL NOT NULL DEFAULT 0,
    status TEXT NOT NULL DEFAULT 'Draft'
        CHECK (status IN ('Draft','Posted','Cancelled')),
    notes TEXT,
    is_deleted INTEGER NOT NULL DEFAULT 0,
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    updated_by TEXT,
    updated_at TEXT
);

CREATE UNIQUE INDEX IF NOT EXISTS ux_mfg_orders_company_docno
    ON mfg_orders(company_id, doc_no) WHERE is_deleted = 0;

CREATE TABLE IF NOT EXISTS mfg_order_lines (
    id TEXT PRIMARY KEY,
    order_id TEXT NOT NULL REFERENCES mfg_orders(id),
    line_kind TEXT NOT NULL DEFAULT 'RAW',
    item_code TEXT NOT NULL,
    item_name TEXT,
    qty REAL NOT NULL CHECK (qty > 0),
    unit_code TEXT,
    unit_cost REAL NOT NULL DEFAULT 0 CHECK (unit_cost >= 0),
    standard_unit_cost REAL NOT NULL DEFAULT 0 CHECK (standard_unit_cost >= 0),
    amount REAL NOT NULL DEFAULT 0
);

CREATE INDEX IF NOT EXISTS ix_mfg_order_lines_order
    ON mfg_order_lines(order_id);
-- @shoutech-migration 056_quality.sql 2C18E37B05C0578232200EB0A46259206E70AF87C37A28CC5F925ECAF66E84DA 40C5106BC8D098B000C7706E36F3E803ADB498E7ADC0BD049B2D7D021D286A5B 40C5106BC8D098B000C7706E36F3E803ADB498E7ADC0BD049B2D7D021D286A5B 40C5106BC8D098B000C7706E36F3E803ADB498E7ADC0BD049B2D7D021D286A5B
-- ============================================================================
-- 056 - Quality management (SQLite)
--
-- Phase B design section 5 (migration 056): quality parameters,
-- templates, inspections and alerts; the quarantine-warehouse concept
-- (owner decision Q2: rejected / awaiting-inspection stock lives in a
-- dedicated quarantine warehouse, valued and visible, never sellable);
-- and the per-company QC_GATE_MODE setting (owner decision Q1: the
-- setting is per company; the seeded default is Warn, the go-live
-- mode both competitors recommend - a company switches to Stop when
-- it is ready for the hard gate).
--
-- GATE MODEL (the task mandate's quarantine flow, reconciling the
-- design's Stop/Warn vocabulary with its disposition section):
--   * A receipt (purchase / stock-in / opening / manufacturing
--     completion) of a item with quality_check_required = 1 lands
--     in the company's QUARANTINE warehouse - not in sellable stock -
--     and a Draft inspection is created against the receipt in the
--     same transaction (QualityGate, src/ShouTech.Infrastructure).
--   * Completing the inspection releases the accepted quantity to the
--     document warehouse through the valuation engine (a value-exact
--     transfer pair, so batches/serials from 054 keep their identity)
--     and dispositions the rejected quantity (ReturnToSupplier /
--     Scrap / Rework / UseAsIs / Quarantine - design section 5.2).
--   * QC_GATE_MODE decides what happens when someone tries to SELL
--     stock that only exists in quarantine: Stop refuses the sale
--     (INV-6012, insufficient sellable stock); Warn lets the sale draw
--     the shortfall from quarantine and records a GateWarning alert
--     (the design's Warn semantics: post + surface). Outgoing
--     inspections (decision Q4, included) gate delivery postings the
--     same way: Stop blocks without an accepted outgoing inspection,
--     Warn posts and raises the pending inspection.
--
-- GROUND-TRUTH ADAPTATIONS vs the design sketch (documented in
-- docs/BUILD_PHASEB_056.md):
--   * Quality lives in the STOCK world, so company_id is the company
--     CODE (TEXT), exactly like items / stock_batches (054) - not
--     the journal world's Guid keying that budgets (055) use.
--   * quality_inspections gains: template_id (which template the
--     lines were snapshotted from), total_qty (the full received
--     quantity under inspection; sample_qty stays the inspected
--     sample, defaulting to total_qty), quarantine_warehouse_id +
--     warehouse_id as the release pair (where the stock sits / where
--     accepted stock goes), party_id (the receipt's supplier - the
--     supplier reject-rate report needs it on the inspection, the
--     design carries it only on alerts), and due_date (the pending
--     worklist and the overdue-inspection alert need a deadline; the
--     design gives due dates only to alerts).
--   * quality_template_lines / quality_inspection_lines /
--     quality_inspection_readings gain surrogate TEXT primary keys
--     (the sketch keys them only by parent); readings and the
--     completion transaction address rows by id.
--   * quality_alerts gains alert_type (FailedInspection /
--     OverdueInspection / GateWarning) and message, so the three
--     alert sources the gate produces are distinguishable in one list.
--   * QC_GATE_MODE is stored in a dedicated quality_settings table:
--     no generic per-company settings table exists in the schema, and
--     inventing one for a single setting would be the larger change.
--   * Formula-based criteria are NOT built (decision Q3: deferred);
--     param_type is Numeric / Value / PassFail only.
--
-- NUMBERING NOTE: like 053-055, this file sorts before the
-- already-shipped 059-064 files; the migrator applies pending
-- migrations in filename order and skips by checksum. 056 depends on
-- 013/016-era objects (items, warehouses) plus roles/permissions
-- (002-004), never on 059-064 objects.
--
-- Idempotent: table/index creation is IF NOT EXISTS, column adds are
-- guarded by the migrator directive, permission seeds are INSERT OR
-- IGNORE + UPDATE, and the checksum ledger skips a re-run.
-- ============================================================================

-- ---- Per-company gate mode (decision Q1) ------------------------------------
CREATE TABLE IF NOT EXISTS quality_settings (
    company_id TEXT NOT NULL PRIMARY KEY,
    gate_mode TEXT NOT NULL DEFAULT 'Warn'
        CHECK (gate_mode IN ('Stop','Warn')),
    updated_at TEXT,
    updated_by TEXT
);

-- ---- Parameters (measurable characteristics) ---------------------------------
CREATE TABLE IF NOT EXISTS quality_parameters (
    param_id TEXT NOT NULL PRIMARY KEY,
    company_id TEXT NOT NULL,
    code TEXT NOT NULL,
    name_en TEXT NOT NULL DEFAULT '',
    name_ar TEXT NOT NULL DEFAULT '',
    param_type TEXT NOT NULL DEFAULT 'Numeric'
        CHECK (param_type IN ('Numeric','Value','PassFail')),
    unit TEXT,
    group_name TEXT,
    is_active INTEGER NOT NULL DEFAULT 1,
    is_deleted INTEGER NOT NULL DEFAULT 0,
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    updated_at TEXT,
    created_by TEXT,
    updated_by TEXT
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_quality_parameters_company_code
    ON quality_parameters(company_id, code) WHERE is_deleted = 0;
CREATE INDEX IF NOT EXISTS ix_quality_parameters_company
    ON quality_parameters(company_id, is_active) WHERE is_deleted = 0;

-- ---- Templates -----------------------------------------------------------------
CREATE TABLE IF NOT EXISTS quality_templates (
    template_id TEXT NOT NULL PRIMARY KEY,
    company_id TEXT NOT NULL,
    code TEXT NOT NULL,
    name_en TEXT NOT NULL DEFAULT '',
    name_ar TEXT NOT NULL DEFAULT '',
    inspection_type TEXT NOT NULL DEFAULT 'Incoming'
        CHECK (inspection_type IN ('Incoming','InProcess','Outgoing')),
    is_active INTEGER NOT NULL DEFAULT 1,
    is_deleted INTEGER NOT NULL DEFAULT 0,
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    updated_at TEXT,
    created_by TEXT,
    updated_by TEXT
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_quality_templates_company_code
    ON quality_templates(company_id, code) WHERE is_deleted = 0;
CREATE INDEX IF NOT EXISTS ix_quality_templates_company
    ON quality_templates(company_id, inspection_type, is_active) WHERE is_deleted = 0;

CREATE TABLE IF NOT EXISTS quality_template_lines (
    template_line_id TEXT NOT NULL PRIMARY KEY,
    template_id TEXT NOT NULL,
    param_id TEXT NOT NULL,
    min_value NUMERIC,
    max_value NUMERIC,
    accepted_value TEXT,
    is_mandatory INTEGER NOT NULL DEFAULT 1,
    sort INTEGER NOT NULL DEFAULT 0
);
CREATE INDEX IF NOT EXISTS ix_quality_template_lines_template
    ON quality_template_lines(template_id, sort);
CREATE UNIQUE INDEX IF NOT EXISTS ux_quality_template_lines_param
    ON quality_template_lines(template_id, param_id);

-- ---- Inspections ------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS quality_inspections (
    inspection_id TEXT NOT NULL PRIMARY KEY,
    company_id TEXT NOT NULL,
    inspection_type TEXT NOT NULL DEFAULT 'Incoming'
        CHECK (inspection_type IN ('Incoming','InProcess','Outgoing')),
    template_id TEXT,
    ref_doc_kind TEXT NOT NULL DEFAULT '',
    ref_doc_id TEXT NOT NULL DEFAULT '',
    ref_doc_no TEXT NOT NULL DEFAULT '',
    item_id INTEGER NOT NULL,
    batch_id INTEGER,
    warehouse_id INTEGER NOT NULL DEFAULT 0,
    quarantine_warehouse_id INTEGER,
    party_id INTEGER,
    total_qty NUMERIC NOT NULL DEFAULT 0,
    sample_qty NUMERIC NOT NULL DEFAULT 0,
    accepted_qty NUMERIC NOT NULL DEFAULT 0,
    rejected_qty NUMERIC NOT NULL DEFAULT 0,
    status TEXT NOT NULL DEFAULT 'Draft'
        CHECK (status IN ('Draft','Accepted','PartiallyAccepted','Rejected')),
    disposition TEXT
        CHECK (disposition IS NULL OR disposition IN
            ('ReturnToSupplier','Scrap','Rework','UseAsIs','Quarantine')),
    inspector TEXT,
    inspected_at TEXT,
    due_date TEXT,
    notes TEXT,
    is_deleted INTEGER NOT NULL DEFAULT 0,
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    updated_at TEXT,
    created_by TEXT,
    updated_by TEXT
);
CREATE INDEX IF NOT EXISTS ix_quality_inspections_pending
    ON quality_inspections(company_id, status, due_date) WHERE is_deleted = 0;
CREATE INDEX IF NOT EXISTS ix_quality_inspections_doc
    ON quality_inspections(company_id, ref_doc_kind, ref_doc_no, item_id)
    WHERE is_deleted = 0;
CREATE INDEX IF NOT EXISTS ix_quality_inspections_item
    ON quality_inspections(company_id, item_id, status) WHERE is_deleted = 0;

CREATE TABLE IF NOT EXISTS quality_inspection_lines (
    line_id TEXT NOT NULL PRIMARY KEY,
    inspection_id TEXT NOT NULL,
    param_id TEXT NOT NULL,
    min_value NUMERIC,
    max_value NUMERIC,
    accepted_value TEXT,
    is_mandatory INTEGER NOT NULL DEFAULT 1,
    result TEXT
        CHECK (result IS NULL OR result IN ('Pass','Fail')),
    is_overridden INTEGER NOT NULL DEFAULT 0,
    notes TEXT,
    sort INTEGER NOT NULL DEFAULT 0
);
CREATE INDEX IF NOT EXISTS ix_quality_inspection_lines_inspection
    ON quality_inspection_lines(inspection_id, sort);

CREATE TABLE IF NOT EXISTS quality_inspection_readings (
    reading_id TEXT NOT NULL PRIMARY KEY,
    line_id TEXT NOT NULL,
    reading_no INTEGER NOT NULL CHECK (reading_no BETWEEN 1 AND 3),
    reading_num NUMERIC,
    reading_text TEXT,
    UNIQUE(line_id, reading_no)
);
CREATE INDEX IF NOT EXISTS ix_quality_inspection_readings_line
    ON quality_inspection_readings(line_id, reading_no);

-- ---- Alerts (Odoo pattern: every failure raises a tracked alert) ------------------
CREATE TABLE IF NOT EXISTS quality_alerts (
    alert_id TEXT NOT NULL PRIMARY KEY,
    company_id TEXT NOT NULL,
    alert_type TEXT NOT NULL DEFAULT 'FailedInspection'
        CHECK (alert_type IN ('FailedInspection','OverdueInspection','GateWarning')),
    inspection_id TEXT,
    item_id INTEGER,
    batch_id INTEGER,
    party_id INTEGER,
    message TEXT,
    root_cause TEXT,
    corrective_action TEXT,
    preventive_action TEXT,
    status TEXT NOT NULL DEFAULT 'Open'
        CHECK (status IN ('Open','InProgress','Closed')),
    owner TEXT,
    due_date TEXT,
    is_deleted INTEGER NOT NULL DEFAULT 0,
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    updated_at TEXT,
    created_by TEXT,
    updated_by TEXT
);
CREATE INDEX IF NOT EXISTS ix_quality_alerts_company_status
    ON quality_alerts(company_id, status, due_date) WHERE is_deleted = 0;
CREATE INDEX IF NOT EXISTS ix_quality_alerts_inspection
    ON quality_alerts(inspection_id) WHERE is_deleted = 0;

-- ---- Item / warehouse QC columns ----------------------------------------------
-- @if-column-missing items.qc_template_in_id
ALTER TABLE items ADD COLUMN qc_template_in_id TEXT;
-- @if-column-missing items.qc_template_out_id
ALTER TABLE items ADD COLUMN qc_template_out_id TEXT;
-- @if-column-missing items.qc_outgoing_required
ALTER TABLE items ADD COLUMN qc_outgoing_required INTEGER NOT NULL DEFAULT 0;
-- @if-column-missing warehouses.is_quarantine
ALTER TABLE warehouses ADD COLUMN is_quarantine INTEGER NOT NULL DEFAULT 0;

-- ---- Permissions (028/038/053/054/055 pattern) --------------------------------------
INSERT OR IGNORE INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('QUALITY.PARAM.VIEW','Quality Parameter - View','QUALITY','PARAM','VIEW','Quality Parameter - View','Quality Parameter - View','View quality inspection parameters (Phase B 056)',349,0);
UPDATE permissions SET group_code='QUALITY',feature_code='PARAM',operation_code='VIEW',name_ar='Quality Parameter - View',name_en='Quality Parameter - View',display_order=349,is_sensitive=0 WHERE permission_code='QUALITY.PARAM.VIEW';
INSERT OR IGNORE INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('QUALITY.PARAM.EDIT','Quality Parameter - Edit','QUALITY','PARAM','EDIT','Quality Parameter - Edit','Quality Parameter - Edit','Create and edit quality inspection parameters (Phase B 056)',350,0);
UPDATE permissions SET group_code='QUALITY',feature_code='PARAM',operation_code='EDIT',name_ar='Quality Parameter - Edit',name_en='Quality Parameter - Edit',display_order=350,is_sensitive=0 WHERE permission_code='QUALITY.PARAM.EDIT';
INSERT OR IGNORE INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('QUALITY.TEMPLATE.VIEW','Quality Template - View','QUALITY','TEMPLATE','VIEW','Quality Template - View','Quality Template - View','View quality inspection templates (Phase B 056)',351,0);
UPDATE permissions SET group_code='QUALITY',feature_code='TEMPLATE',operation_code='VIEW',name_ar='Quality Template - View',name_en='Quality Template - View',display_order=351,is_sensitive=0 WHERE permission_code='QUALITY.TEMPLATE.VIEW';
INSERT OR IGNORE INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('QUALITY.TEMPLATE.EDIT','Quality Template - Edit','QUALITY','TEMPLATE','EDIT','Quality Template - Edit','Quality Template - Edit','Create and edit quality inspection templates and item assignments (Phase B 056)',352,0);
UPDATE permissions SET group_code='QUALITY',feature_code='TEMPLATE',operation_code='EDIT',name_ar='Quality Template - Edit',name_en='Quality Template - Edit',display_order=352,is_sensitive=0 WHERE permission_code='QUALITY.TEMPLATE.EDIT';
INSERT OR IGNORE INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('QUALITY.INSPECT.VIEW','Quality Inspection - View','QUALITY','INSPECT','VIEW','Quality Inspection - View','Quality Inspection - View','View quality inspections and the pending-inspection worklist (Phase B 056)',353,0);
UPDATE permissions SET group_code='QUALITY',feature_code='INSPECT',operation_code='VIEW',name_ar='Quality Inspection - View',name_en='Quality Inspection - View',display_order=353,is_sensitive=0 WHERE permission_code='QUALITY.INSPECT.VIEW';
INSERT OR IGNORE INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('QUALITY.INSPECT.EDIT','Quality Inspection - Record Results','QUALITY','INSPECT','EDIT','Quality Inspection - Record Results','Quality Inspection - Record Results','Record inspection readings and results (Phase B 056)',354,0);
UPDATE permissions SET group_code='QUALITY',feature_code='INSPECT',operation_code='EDIT',name_ar='Quality Inspection - Record Results',name_en='Quality Inspection - Record Results',display_order=354,is_sensitive=0 WHERE permission_code='QUALITY.INSPECT.EDIT';
INSERT OR IGNORE INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('QUALITY.INSPECT.COMPLETE','Quality Inspection - Complete and Release','QUALITY','INSPECT','COMPLETE','Quality Inspection - Complete and Release','Quality Inspection - Complete and Release','Complete an inspection: release accepted stock from quarantine and disposition rejected stock (Phase B 056)',355,1);
UPDATE permissions SET group_code='QUALITY',feature_code='INSPECT',operation_code='COMPLETE',name_ar='Quality Inspection - Complete and Release',name_en='Quality Inspection - Complete and Release',display_order=355,is_sensitive=1 WHERE permission_code='QUALITY.INSPECT.COMPLETE';
INSERT OR IGNORE INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('QUALITY.ALERT.VIEW','Quality Alert - View','QUALITY','ALERT','VIEW','Quality Alert - View','Quality Alert - View','View quality alerts (failed, overdue and gate-warning) (Phase B 056)',356,0);
UPDATE permissions SET group_code='QUALITY',feature_code='ALERT',operation_code='VIEW',name_ar='Quality Alert - View',name_en='Quality Alert - View',display_order=356,is_sensitive=0 WHERE permission_code='QUALITY.ALERT.VIEW';
INSERT OR IGNORE INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('QUALITY.ALERT.EDIT','Quality Alert - Manage','QUALITY','ALERT','EDIT','Quality Alert - Manage','Quality Alert - Manage','Work and close quality alerts with root cause and corrective action (Phase B 056)',357,0);
UPDATE permissions SET group_code='QUALITY',feature_code='ALERT',operation_code='EDIT',name_ar='Quality Alert - Manage',name_en='Quality Alert - Manage',display_order=357,is_sensitive=0 WHERE permission_code='QUALITY.ALERT.EDIT';

INSERT OR IGNORE INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code = 'ROLE_ADMINISTRATOR' AND r.is_active = 1 AND p.is_active = 1 AND p.permission_code IN ('QUALITY.PARAM.VIEW','QUALITY.PARAM.EDIT','QUALITY.TEMPLATE.VIEW','QUALITY.TEMPLATE.EDIT','QUALITY.INSPECT.VIEW','QUALITY.INSPECT.EDIT','QUALITY.INSPECT.COMPLETE','QUALITY.ALERT.VIEW','QUALITY.ALERT.EDIT');
INSERT OR IGNORE INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code = 'ROLE_USER' AND r.is_active = 1 AND p.is_active = 1 AND p.permission_code IN ('QUALITY.PARAM.VIEW','QUALITY.TEMPLATE.VIEW','QUALITY.INSPECT.VIEW','QUALITY.INSPECT.EDIT','QUALITY.INSPECT.COMPLETE','QUALITY.ALERT.VIEW','QUALITY.ALERT.EDIT');
INSERT OR IGNORE INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code = 'ROLE_VIEWER' AND r.is_active = 1 AND p.is_active = 1 AND p.permission_code IN ('QUALITY.PARAM.VIEW','QUALITY.TEMPLATE.VIEW','QUALITY.INSPECT.VIEW','QUALITY.ALERT.VIEW');
-- @shoutech-migration 058_manufacturing_bom_planning.sql 96D1A08F8929D5670C652D7618314DA4C6D78881F19F1207B85243E44C83FA91 3A5D0547485FC5C14AD469AE8ABB83A92AD7B5AD9CF0ED69CC27E10858904AF5 3A5D0547485FC5C14AD469AE8ABB83A92AD7B5AD9CF0ED69CC27E10858904AF5 3A5D0547485FC5C14AD469AE8ABB83A92AD7B5AD9CF0ED69CC27E10858904AF5
-- ============================================================================
-- 058 - Manufacturing build-out: BOM master, staged workflow, WIP/variance
--       GL support and MRP-lite planning (SQLite)
--
-- Build/manufacturing (see docs/BUILD_MANUFACTURING.md). Ground truth this
-- migration builds on: migration 034 owns mfg_orders / mfg_order_lines
-- (company keyed by company CODE, TEXT); the valuation engine (053) owns
-- stock valuation; batch/serial (054) owns allocations; GlPosting (Step 3)
-- owns document GL. This migration adds:
--   * mfg_boms / mfg_bom_lines: the versioned BOM master. A component may
--     itself have a BOM (multi-level); explosion is cycle-safe in
--     BomRepository (catalog code MFG-1001).
--   * mfg_orders / mfg_order_lines staged-workflow columns: BOM link,
--     planned dates, sales-order link, cost center, split warehouses
--     (source / WIP / target / scrap), produced quantity, accumulated
--     cost, WIP balance, variance; per-line required vs consumed,
--     per-line source warehouse, cost share for by-product lines, and a
--     stable line_no (fixes sweep MFG-9 line-order loss).
--   * mfg_production_events: one row per staged action (Confirm / Issue /
--     Finish / Close / Cancel) with the quantities, amounts and the real
--     GL document numbers GlPosting created — the audit trail the staged
--     workflow and the WIP report read.
--   * mfg_planning_runs / mfg_planned_orders / mfg_purchase_suggestions:
--     MRP-lite planning output; conversions stamp the real document ids.
--   * The mfg_orders status CHECK is widened to the staged lifecycle
--     (Draft / Confirmed / InProcess / Completed / Closed / Posted /
--     Cancelled) by a full table rebuild of both manufacturing tables
--     (052 precedent). The rebuild renames the old tables away first so
--     foreign keys re-point step by step and no DROP ever targets a
--     still-referenced table.
--
-- GL ACCOUNT CODES (canonical templates, cod/app/src/Resources/COA):
--   WIP 1211 "Work in Progress Inventory" (industrial / job-orders /
--   continuous-inventory templates), Finished Goods 1212, Variance 406
--   "Inventory Variances and Adjustments", Applied Overhead 409. The
--   posting code resolves each with the Step-3 optional-leg pattern and
--   falls back to Inventory 1203 / COGS 401 when a company's chart has
--   no postable account under the manufacturing code.
--
-- NUMBERING NOTE: 058 was reserved while the foundations chain shipped
-- 059-064 first. The migrator applies pending migrations in filename
-- order and skips by checksum; 058 depends only on 034-era objects plus
-- roles/permissions (002-004), never on 059-064 objects.
--
-- Idempotent: the checksum ledger skips a re-run; inside the file every
-- CREATE is IF NOT EXISTS, column adds are guarded by the migrator
-- directive, permission seeds are INSERT OR IGNORE + UPDATE, and the
-- table rebuild is written so the data copy is a pure INSERT..SELECT
-- over columns that exist in both shapes.
-- ============================================================================

-- ---- BOM master ---------------------------------------------------------------
CREATE TABLE IF NOT EXISTS mfg_boms (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    item_code TEXT NOT NULL,
    item_name TEXT,
    version INTEGER NOT NULL DEFAULT 1 CHECK (version >= 1),
    is_active INTEGER NOT NULL DEFAULT 1,
    is_default INTEGER NOT NULL DEFAULT 0,
    output_qty REAL NOT NULL DEFAULT 1 CHECK (output_qty > 0),
    output_unit TEXT NOT NULL DEFAULT 'PCS',
    notes TEXT,
    is_deleted INTEGER NOT NULL DEFAULT 0,
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    updated_by TEXT,
    updated_at TEXT
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_mfg_boms_company_item_version
    ON mfg_boms(company_id, item_code, version) WHERE is_deleted = 0;
CREATE INDEX IF NOT EXISTS ix_mfg_boms_company_item
    ON mfg_boms(company_id, item_code, is_active, is_default) WHERE is_deleted = 0;

CREATE TABLE IF NOT EXISTS mfg_bom_lines (
    id TEXT PRIMARY KEY,
    bom_id TEXT NOT NULL REFERENCES mfg_boms(id),
    line_no INTEGER NOT NULL DEFAULT 0,
    component_code TEXT NOT NULL,
    component_name TEXT,
    qty REAL NOT NULL CHECK (qty > 0),
    unit_code TEXT,
    scrap_pct REAL NOT NULL DEFAULT 0 CHECK (scrap_pct >= 0 AND scrap_pct < 100),
    warehouse_code TEXT,
    standard_unit_cost REAL NOT NULL DEFAULT 0 CHECK (standard_unit_cost >= 0)
);
CREATE INDEX IF NOT EXISTS ix_mfg_bom_lines_bom
    ON mfg_bom_lines(bom_id, line_no);

-- ---- Staged workflow: rebuild mfg_orders + mfg_order_lines --------------------
DROP TABLE IF EXISTS mfg_order_lines_pre058;
DROP TABLE IF EXISTS mfg_orders_pre058;
-- Step 1: move the old tables aside (SQLite rewrites the lines table's
-- foreign key to the renamed orders table, so nothing references the
-- final names while the new tables are built).
ALTER TABLE mfg_orders RENAME TO mfg_orders_pre058;
ALTER TABLE mfg_order_lines RENAME TO mfg_order_lines_pre058;

CREATE TABLE mfg_orders (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    doc_no INTEGER NOT NULL,
    doc_date TEXT NOT NULL,
    item_code TEXT NOT NULL,
    item_name TEXT,
    qty REAL NOT NULL CHECK (qty > 0),
    unit_code TEXT NOT NULL DEFAULT 'PCS',
    warehouse_code TEXT,
    overhead_amount REAL NOT NULL DEFAULT 0 CHECK (overhead_amount >= 0),
    standard_unit_cost REAL NOT NULL DEFAULT 0 CHECK (standard_unit_cost >= 0),
    total_cost REAL NOT NULL DEFAULT 0,
    unit_cost REAL NOT NULL DEFAULT 0,
    status TEXT NOT NULL DEFAULT 'Draft'
        CHECK (status IN ('Draft','Confirmed','InProcess','Completed','Closed','Posted','Cancelled')),
    notes TEXT,
    bom_id TEXT,
    bom_version INTEGER,
    planned_start_date TEXT,
    planned_end_date TEXT,
    sales_order_doc_id INTEGER,
    sales_order_no TEXT,
    cost_center TEXT,
    source_warehouse_code TEXT,
    wip_warehouse_code TEXT,
    target_warehouse_code TEXT,
    scrap_warehouse_code TEXT,
    produced_qty REAL NOT NULL DEFAULT 0,
    accumulated_cost REAL NOT NULL DEFAULT 0,
    wip_balance REAL NOT NULL DEFAULT 0,
    variance_amount REAL NOT NULL DEFAULT 0,
    standard_variance REAL NOT NULL DEFAULT 0,
    is_deleted INTEGER NOT NULL DEFAULT 0,
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    updated_by TEXT,
    updated_at TEXT
);

INSERT INTO mfg_orders (id, company_id, doc_no, doc_date, item_code, item_name,
    qty, unit_code, warehouse_code, overhead_amount, standard_unit_cost,
    total_cost, unit_cost, status, notes, is_deleted, created_by, created_at,
    updated_by, updated_at)
SELECT id, company_id, doc_no, doc_date, item_code, item_name,
    qty, unit_code, warehouse_code, overhead_amount, standard_unit_cost,
    total_cost, unit_cost, status, notes, is_deleted, created_by, created_at,
    updated_by, updated_at
FROM mfg_orders_pre058;

CREATE TABLE mfg_order_lines (
    id TEXT PRIMARY KEY,
    order_id TEXT NOT NULL REFERENCES mfg_orders(id),
    line_no INTEGER NOT NULL DEFAULT 0,
    line_kind TEXT NOT NULL DEFAULT 'RAW',
    item_code TEXT NOT NULL,
    item_name TEXT,
    qty REAL NOT NULL CHECK (qty > 0),
    unit_code TEXT,
    unit_cost REAL NOT NULL DEFAULT 0 CHECK (unit_cost >= 0),
    standard_unit_cost REAL NOT NULL DEFAULT 0 CHECK (standard_unit_cost >= 0),
    amount REAL NOT NULL DEFAULT 0,
    consumed_qty REAL NOT NULL DEFAULT 0,
    produced_qty REAL NOT NULL DEFAULT 0,
    warehouse_code TEXT,
    cost_share_pct REAL NOT NULL DEFAULT 0 CHECK (cost_share_pct >= 0 AND cost_share_pct <= 100)
);

INSERT INTO mfg_order_lines (id, order_id, line_no, line_kind, item_code,
    item_name, qty, unit_code, unit_cost, standard_unit_cost, amount,
    consumed_qty, produced_qty, warehouse_code, cost_share_pct)
SELECT id, order_id, ROW_NUMBER() OVER (PARTITION BY order_id ORDER BY item_code),
    line_kind, item_code, item_name, qty, unit_code, unit_cost,
    standard_unit_cost, amount, 0, 0, NULL, 0
FROM mfg_order_lines_pre058;

DROP TABLE mfg_order_lines_pre058;
DROP TABLE mfg_orders_pre058;

CREATE UNIQUE INDEX IF NOT EXISTS ux_mfg_orders_company_docno
    ON mfg_orders(company_id, doc_no) WHERE is_deleted = 0;
CREATE INDEX IF NOT EXISTS ix_mfg_order_lines_order
    ON mfg_order_lines(order_id);
CREATE INDEX IF NOT EXISTS ix_mfg_orders_company_status
    ON mfg_orders(company_id, status, doc_date) WHERE is_deleted = 0;
CREATE INDEX IF NOT EXISTS ix_mfg_orders_company_bom
    ON mfg_orders(company_id, bom_id) WHERE bom_id IS NOT NULL AND is_deleted = 0;

-- ---- Production events (staged action audit trail) -----------------------------
CREATE TABLE IF NOT EXISTS mfg_production_events (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    order_id TEXT NOT NULL REFERENCES mfg_orders(id),
    event_type TEXT NOT NULL CHECK (event_type IN ('Confirm','Issue','Finish','Close','Cancel')),
    event_date TEXT NOT NULL,
    seq INTEGER NOT NULL DEFAULT 0,
    qty REAL NOT NULL DEFAULT 0,
    amount REAL NOT NULL DEFAULT 0,
    journal_doc_no TEXT,
    notes TEXT,
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now'))
);
CREATE INDEX IF NOT EXISTS ix_mfg_production_events_order
    ON mfg_production_events(company_id, order_id, seq);

-- ---- Planning (MRP-lite) ---------------------------------------------------------
CREATE TABLE IF NOT EXISTS mfg_planning_runs (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    run_date TEXT NOT NULL,
    status TEXT NOT NULL DEFAULT 'Completed',
    notes TEXT,
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now'))
);
CREATE INDEX IF NOT EXISTS ix_mfg_planning_runs_company
    ON mfg_planning_runs(company_id, created_at);

CREATE TABLE IF NOT EXISTS mfg_planned_orders (
    id TEXT PRIMARY KEY,
    run_id TEXT NOT NULL REFERENCES mfg_planning_runs(id),
    company_id TEXT NOT NULL,
    item_code TEXT NOT NULL,
    item_name TEXT,
    qty REAL NOT NULL CHECK (qty > 0),
    unit_code TEXT NOT NULL DEFAULT 'PCS',
    bom_id TEXT,
    due_date TEXT,
    source TEXT,
    status TEXT NOT NULL DEFAULT 'Planned'
        CHECK (status IN ('Planned','Converted','Cancelled')),
    converted_order_id TEXT,
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now'))
);
CREATE INDEX IF NOT EXISTS ix_mfg_planned_orders_run
    ON mfg_planned_orders(company_id, run_id, status);

CREATE TABLE IF NOT EXISTS mfg_purchase_suggestions (
    id TEXT PRIMARY KEY,
    run_id TEXT NOT NULL REFERENCES mfg_planning_runs(id),
    company_id TEXT NOT NULL,
    item_code TEXT NOT NULL,
    item_name TEXT,
    qty REAL NOT NULL CHECK (qty > 0),
    unit_code TEXT,
    source TEXT,
    status TEXT NOT NULL DEFAULT 'Suggested'
        CHECK (status IN ('Suggested','Converted','Cancelled')),
    converted_doc_id INTEGER,
    converted_doc_no TEXT,
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now'))
);
CREATE INDEX IF NOT EXISTS ix_mfg_purchase_suggestions_run
    ON mfg_purchase_suggestions(company_id, run_id, status);

-- ---- Permissions (028/038/053-057 pattern; display_order continues at 366) -----
INSERT OR IGNORE INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('MFG.PLANNING.VIEW','Manufacturing Planning - View','MANUFACTURING','PLANNING','VIEW','Manufacturing Planning - View','Manufacturing Planning - View','View manufacturing planning runs and suggestions (Build 058)',366,0);
UPDATE permissions SET group_code='MANUFACTURING',feature_code='PLANNING',operation_code='VIEW',name_ar='Manufacturing Planning - View',name_en='Manufacturing Planning - View',display_order=366,is_sensitive=0 WHERE permission_code='MFG.PLANNING.VIEW';
INSERT OR IGNORE INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('MFG.PLANNING.RUN','Manufacturing Planning - Run','MANUFACTURING','PLANNING','RUN','Manufacturing Planning - Run','Manufacturing Planning - Run','Run MRP-lite planning (Build 058)',367,0);
UPDATE permissions SET group_code='MANUFACTURING',feature_code='PLANNING',operation_code='RUN',name_ar='Manufacturing Planning - Run',name_en='Manufacturing Planning - Run',display_order=367,is_sensitive=0 WHERE permission_code='MFG.PLANNING.RUN';
INSERT OR IGNORE INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('MFG.PLANNING.CONVERT','Manufacturing Planning - Convert','MANUFACTURING','PLANNING','CONVERT','Manufacturing Planning - Convert','Manufacturing Planning - Convert','Convert planned orders and purchase suggestions into real documents (Build 058)',368,1);
UPDATE permissions SET group_code='MANUFACTURING',feature_code='PLANNING',operation_code='CONVERT',name_ar='Manufacturing Planning - Convert',name_en='Manufacturing Planning - Convert',display_order=368,is_sensitive=1 WHERE permission_code='MFG.PLANNING.CONVERT';

INSERT OR IGNORE INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code = 'ROLE_ADMINISTRATOR' AND r.is_active = 1 AND p.is_active = 1 AND p.permission_code IN ('MFG.PLANNING.VIEW','MFG.PLANNING.RUN','MFG.PLANNING.CONVERT');
INSERT OR IGNORE INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code = 'ROLE_USER' AND r.is_active = 1 AND p.is_active = 1 AND p.permission_code IN ('MFG.PLANNING.VIEW','MFG.PLANNING.RUN','MFG.PLANNING.CONVERT');
INSERT OR IGNORE INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code = 'ROLE_VIEWER' AND r.is_active = 1 AND p.is_active = 1 AND p.permission_code IN ('MFG.PLANNING.VIEW');
-- @shoutech-migration 147_mfg_operations.sql A8EE46C68995978AE7E2ACC1F8BC8014594F572B9861F432AF96DF4404DDE972 676B4D080C5414CFDAECBE332A98F5A4B4B358F3F6F539191D947F6731288DB1 676B4D080C5414CFDAECBE332A98F5A4B4B358F3F6F539191D947F6731288DB1 676B4D080C5414CFDAECBE332A98F5A4B4B358F3F6F539191D947F6731288DB1
-- 147 - Manufacturing operations: work centers, BOM routing steps,
-- job cards and time tracking (docs/MFG_OPS_STUDY.md).
-- Work centers carry the hourly rate; BOM operations are the routing;
-- confirming an order generates one job card per routing step; recorded
-- time posts Dr WIP / Cr Applied Manufacturing Overhead into the order
-- (see MfgOpsRepository). Dates/timestamps are ISO text on both
-- providers. Runtime services must not create tables.

CREATE TABLE IF NOT EXISTS mfg_work_centers (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    code TEXT NOT NULL,
    name TEXT NOT NULL,
    hourly_rate REAL NOT NULL DEFAULT 0 CHECK (hourly_rate >= 0),
    notes TEXT,
    is_deleted INTEGER NOT NULL DEFAULT 0,
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    updated_by TEXT,
    updated_at TEXT
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_mfg_work_centers_company_code
    ON mfg_work_centers(company_id, code) WHERE is_deleted = 0;

CREATE TABLE IF NOT EXISTS mfg_bom_operations (
    id TEXT PRIMARY KEY,
    bom_id TEXT NOT NULL REFERENCES mfg_boms(id),
    step_no INTEGER NOT NULL CHECK (step_no >= 1),
    work_center_id TEXT NOT NULL REFERENCES mfg_work_centers(id),
    operation_name TEXT NOT NULL,
    setup_minutes REAL NOT NULL DEFAULT 0 CHECK (setup_minutes >= 0),
    run_minutes_per_unit REAL NOT NULL DEFAULT 0 CHECK (run_minutes_per_unit >= 0),
    notes TEXT
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_mfg_bom_operations_bom_step
    ON mfg_bom_operations(bom_id, step_no);
CREATE INDEX IF NOT EXISTS ix_mfg_bom_operations_bom
    ON mfg_bom_operations(bom_id, step_no);

CREATE TABLE IF NOT EXISTS mfg_job_cards (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    order_id TEXT NOT NULL REFERENCES mfg_orders(id),
    bom_operation_id TEXT REFERENCES mfg_bom_operations(id),
    step_no INTEGER NOT NULL CHECK (step_no >= 1),
    work_center_id TEXT NOT NULL REFERENCES mfg_work_centers(id),
    operation_name TEXT NOT NULL,
    planned_qty REAL NOT NULL DEFAULT 0 CHECK (planned_qty >= 0),
    completed_qty REAL NOT NULL DEFAULT 0 CHECK (completed_qty >= 0),
    scrap_qty REAL NOT NULL DEFAULT 0 CHECK (scrap_qty >= 0),
    planned_minutes REAL NOT NULL DEFAULT 0 CHECK (planned_minutes >= 0),
    actual_minutes REAL NOT NULL DEFAULT 0 CHECK (actual_minutes >= 0),
    operation_cost REAL NOT NULL DEFAULT 0 CHECK (operation_cost >= 0),
    status TEXT NOT NULL DEFAULT 'Pending'
        CHECK (status IN ('Pending','InProgress','Completed','Cancelled')),
    started_at TEXT,
    completed_at TEXT,
    notes TEXT,
    is_deleted INTEGER NOT NULL DEFAULT 0,
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    updated_by TEXT,
    updated_at TEXT
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_mfg_job_cards_order_step
    ON mfg_job_cards(order_id, step_no) WHERE is_deleted = 0;
CREATE INDEX IF NOT EXISTS ix_mfg_job_cards_company_order
    ON mfg_job_cards(company_id, order_id, step_no) WHERE is_deleted = 0;
CREATE INDEX IF NOT EXISTS ix_mfg_job_cards_work_center
    ON mfg_job_cards(company_id, work_center_id, status) WHERE is_deleted = 0;

CREATE TABLE IF NOT EXISTS mfg_job_time (
    id TEXT PRIMARY KEY,
    job_card_id TEXT NOT NULL REFERENCES mfg_job_cards(id),
    employee_name TEXT,
    minutes REAL NOT NULL CHECK (minutes > 0),
    cost_amount REAL NOT NULL DEFAULT 0 CHECK (cost_amount >= 0),
    journal_doc_no TEXT,
    notes TEXT,
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now'))
);
CREATE INDEX IF NOT EXISTS ix_mfg_job_time_card
    ON mfg_job_time(job_card_id, created_at);

-- Permissions for the new windows (seeded like the MFG.BOM rows).
INSERT OR IGNORE INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('MFG.WORKCENTER.VIEW','Work Centers - View','MANUFACTURING','WORKCENTER','VIEW','مراكز العمل - عرض','Work Centers - View','صلاحية تشغيلية ضمن قسم التصنيع',164,0);
INSERT OR IGNORE INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('MFG.WORKCENTER.MANAGE','Work Centers - Manage','MANUFACTURING','WORKCENTER','MANAGE','مراكز العمل - إدارة','Work Centers - Manage','صلاحية تشغيلية ضمن قسم التصنيع',165,1);
INSERT OR IGNORE INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('MFG.JOBCARD.VIEW','Job Cards - View','MANUFACTURING','JOBCARD','VIEW','بطاقات العمل - عرض','Job Cards - View','صلاحية تشغيلية ضمن قسم التصنيع',166,0);
INSERT OR IGNORE INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('MFG.JOBCARD.EXECUTE','Job Cards - Execute','MANUFACTURING','JOBCARD','EXECUTE','بطاقات العمل - تنفيذ','Job Cards - Execute','صلاحية تشغيلية ضمن قسم التصنيع',167,1);

-- Widen the production-event type CHECK for operation time events.
-- SQLite cannot alter a CHECK in place, so the table is rebuilt
-- (no triggers or views reference it; the migrator also drops
-- generated audit triggers before applying pending migrations).
CREATE TABLE mfg_production_events_new (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    order_id TEXT NOT NULL REFERENCES mfg_orders(id),
    event_type TEXT NOT NULL CHECK (event_type IN ('Confirm','Issue','Finish','Close','Cancel','Operation')),
    event_date TEXT NOT NULL,
    seq INTEGER NOT NULL DEFAULT 0,
    qty REAL NOT NULL DEFAULT 0,
    amount REAL NOT NULL DEFAULT 0,
    journal_doc_no TEXT,
    notes TEXT,
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now'))
);
INSERT INTO mfg_production_events_new (id, company_id, order_id, event_type, event_date, seq, qty, amount, journal_doc_no, notes, created_by, created_at)
    SELECT id, company_id, order_id, event_type, event_date, seq, qty, amount, journal_doc_no, notes, created_by, created_at FROM mfg_production_events;
DROP TABLE mfg_production_events;
ALTER TABLE mfg_production_events_new RENAME TO mfg_production_events;
CREATE INDEX IF NOT EXISTS ix_mfg_production_events_order
    ON mfg_production_events(company_id, order_id, seq);
-- @shoutech-migration 151_mfg_item_return.sql C24FD21913F89DC5CE98C0A422A15CD038FD31A7875E7E29D1D05CD51B408B71 FD9F27FF2EEADD8339133A8BF26AE0EBCEAD52BB493687D7AB72E8273E5C55EC FD9F27FF2EEADD8339133A8BF26AE0EBCEAD52BB493687D7AB72E8273E5C55EC FD9F27FF2EEADD8339133A8BF26AE0EBCEAD52BB493687D7AB72E8273E5C55EC
-- 151 - Manufacturing item return (stage 6, SQLite): widen the
-- production-event type CHECK for 'Return' events (de-issue of
-- issued-but-unused raw item back to stock). SQLite cannot alter
-- a CHECK in place, so the table is rebuilt exactly as migration 147
-- did for 'Operation'; existing rows are copied unchanged.
CREATE TABLE mfg_production_events_new (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    order_id TEXT NOT NULL REFERENCES mfg_orders(id),
    event_type TEXT NOT NULL CHECK (event_type IN ('Confirm','Issue','Return','Finish','Close','Cancel','Operation')),
    event_date TEXT NOT NULL,
    seq INTEGER NOT NULL DEFAULT 0,
    qty REAL NOT NULL DEFAULT 0,
    amount REAL NOT NULL DEFAULT 0,
    journal_doc_no TEXT,
    notes TEXT,
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now'))
);
INSERT INTO mfg_production_events_new (id, company_id, order_id, event_type, event_date, seq, qty, amount, journal_doc_no, notes, created_by, created_at)
    SELECT id, company_id, order_id, event_type, event_date, seq, qty, amount, journal_doc_no, notes, created_by, created_at FROM mfg_production_events;
DROP TABLE mfg_production_events;
ALTER TABLE mfg_production_events_new RENAME TO mfg_production_events;
CREATE INDEX IF NOT EXISTS ix_mfg_production_events_order
    ON mfg_production_events(company_id, order_id, seq);
-- @shoutech-migration 161_mfg_scrap_policy.sql 0169DB48F9077BE8E5ED4BB9EF8C16C1AB85A59C04D3F200BDEEE2923888D365 411D0ECA31EC87EAB31761638E4D519E27952B3E3E8043FD4DCF3822F9497504 411D0ECA31EC87EAB31761638E4D519E27952B3E3E8043FD4DCF3822F9497504 411D0ECA31EC87EAB31761638E4D519E27952B3E3E8043FD4DCF3822F9497504
-- 161 - Configurable manufacturing scrap policy per company (SQLite).
-- Each country/company chooses its own lawful method in Options;
-- Absorb remains the default for every existing company.
ALTER TABLE company_options ADD COLUMN scrap_policy_mode TEXT NOT NULL DEFAULT 'Absorb'
    CHECK (scrap_policy_mode IN ('Absorb','Expense','Warehouse','AllowanceExpense','AllowanceWarehouse'));
ALTER TABLE company_options ADD COLUMN scrap_normal_allowance_pct REAL NOT NULL DEFAULT 0
    CHECK (scrap_normal_allowance_pct >= 0 AND scrap_normal_allowance_pct <= 100);
ALTER TABLE company_options ADD COLUMN scrap_expense_account_code TEXT;
ALTER TABLE company_options ADD COLUMN scrap_warehouse_code TEXT;
ALTER TABLE mfg_orders ADD COLUMN scrap_accounted_qty REAL NOT NULL DEFAULT 0;
ALTER TABLE mfg_orders ADD COLUMN scrap_accounted_value REAL NOT NULL DEFAULT 0;
-- @shoutech-migration 223_project_dimension.sql 391742DE97657C5BA310AFFAB8008DE78A7F551ACA4E1B12A9DE7A29937E8B30 718AAB97DEAE5994D34D379FF64281770531E7F0C56E72563F5ED7E97B2C1807 718AAB97DEAE5994D34D379FF64281770531E7F0C56E72563F5ED7E97B2C1807 718AAB97DEAE5994D34D379FF64281770531E7F0C56E72563F5ED7E97B2C1807
-- 223 - Project dimension (2026-12-31, plan 4.11/2.4, design
-- docs/PROJECTS_DIMENSION_GAP.md): journal lines and manufacturing
-- orders carry the project code so project cost / WIP / margin tie
-- to the GL by construction instead of the cost_center convention.
ALTER TABLE journal_entry_lines ADD COLUMN project_code TEXT;
ALTER TABLE mfg_orders ADD COLUMN project_code TEXT;
CREATE INDEX IF NOT EXISTS ix_journal_entry_lines_project
    ON journal_entry_lines (project_code);
CREATE INDEX IF NOT EXISTS ix_mfg_orders_company_project
    ON mfg_orders (company_id, project_code);
