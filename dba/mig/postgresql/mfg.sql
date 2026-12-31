-- @shoutech-migration 034_manufacturing.sql 3CA0F4303AC1B4023DF63AC28870A1884645F3FA3022C099B3D3FE1127552162 56747F351C2D8FE272951D5C05461EB6A5C8C37E4619D2C5B6A3C77C447A65C9 56747F351C2D8FE272951D5C05461EB6A5C8C37E4619D2C5B6A3C77C447A65C9 56747F351C2D8FE272951D5C05461EB6A5C8C37E4619D2C5B6A3C77C447A65C9
-- PostgreSQL counterpart of sqlite/034_manufacturing.sql (Manufacturing, RS-8).
-- Money/quantities use NUMERIC on PostgreSQL; ids are uuid per 026 style.

CREATE TABLE IF NOT EXISTS mfg_orders (
    id uuid PRIMARY KEY,
    company_id TEXT NOT NULL,
    doc_no INTEGER NOT NULL,
    doc_date TEXT NOT NULL,
    item_code TEXT NOT NULL,
    item_name TEXT,
    qty NUMERIC NOT NULL CHECK (qty > 0),
    unit_code TEXT NOT NULL DEFAULT 'PCS',
    warehouse_code TEXT,
    overhead_amount NUMERIC NOT NULL DEFAULT 0 CHECK (overhead_amount >= 0),
    standard_unit_cost NUMERIC NOT NULL DEFAULT 0 CHECK (standard_unit_cost >= 0),
    total_cost NUMERIC NOT NULL DEFAULT 0,
    unit_cost NUMERIC NOT NULL DEFAULT 0,
    status TEXT NOT NULL DEFAULT 'Draft'
        CHECK (status IN ('Draft','Posted','Cancelled')),
    notes TEXT,
    is_deleted BOOLEAN NOT NULL DEFAULT FALSE,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_by TEXT,
    updated_at TIMESTAMPTZ
);

CREATE UNIQUE INDEX IF NOT EXISTS ux_mfg_orders_company_docno
    ON mfg_orders(company_id, doc_no) WHERE is_deleted = FALSE;

CREATE TABLE IF NOT EXISTS mfg_order_lines (
    id uuid PRIMARY KEY,
    order_id uuid NOT NULL REFERENCES mfg_orders(id),
    line_kind TEXT NOT NULL DEFAULT 'RAW',
    item_code TEXT NOT NULL,
    item_name TEXT,
    qty NUMERIC NOT NULL CHECK (qty > 0),
    unit_code TEXT,
    unit_cost NUMERIC NOT NULL DEFAULT 0 CHECK (unit_cost >= 0),
    standard_unit_cost NUMERIC NOT NULL DEFAULT 0 CHECK (standard_unit_cost >= 0),
    amount NUMERIC NOT NULL DEFAULT 0
);

CREATE INDEX IF NOT EXISTS ix_mfg_order_lines_order
    ON mfg_order_lines(order_id);
-- @shoutech-migration 056_quality.sql A4ACF56B5CDC21DC8C7EF26A92098D846A93F30E76D897FE0E52C8089CDDEA23 96CF84785599B37DABFB17320F26CAF3D0CF0F37A51C4C082ED0360A58CEDF60 96CF84785599B37DABFB17320F26CAF3D0CF0F37A51C4C082ED0360A58CEDF60 96CF84785599B37DABFB17320F26CAF3D0CF0F37A51C4C082ED0360A58CEDF60
-- ============================================================================
-- 056 - Quality management (PostgreSQL)
-- PostgreSQL counterpart of sqlite/056_quality.sql (Phase B design
-- section 5). See the SQLite file for the gate model, the Q1/Q2/Q3/Q4
-- decisions, the ground-truth adaptations (stock-world company CODE
-- keying, template_id / total_qty / release-pair warehouses / party_id
-- / due_date on inspections, surrogate line keys, alert_type/message,
-- the dedicated quality_settings table) and the numbering note (056
-- applies cleanly after 059-064). Ids are uuid on this provider (the
-- budgets 055 pattern); stock-world references (item / warehouse /
-- batch) are BIGINT, matching the BIGSERIAL masters.
-- ============================================================================

-- ---- Per-company gate mode (decision Q1) ------------------------------------
CREATE TABLE IF NOT EXISTS quality_settings (
    company_id TEXT NOT NULL PRIMARY KEY,
    gate_mode TEXT NOT NULL DEFAULT 'Warn'
        CHECK (gate_mode IN ('Stop','Warn')),
    updated_at TIMESTAMPTZ,
    updated_by TEXT
);

-- ---- Parameters (measurable characteristics) ---------------------------------
CREATE TABLE IF NOT EXISTS quality_parameters (
    param_id uuid NOT NULL PRIMARY KEY,
    company_id TEXT NOT NULL,
    code TEXT NOT NULL,
    name_en TEXT NOT NULL DEFAULT '',
    name_ar TEXT NOT NULL DEFAULT '',
    param_type TEXT NOT NULL DEFAULT 'Numeric'
        CHECK (param_type IN ('Numeric','Value','PassFail')),
    unit TEXT,
    group_name TEXT,
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    is_deleted BOOLEAN NOT NULL DEFAULT FALSE,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_at TIMESTAMPTZ,
    created_by TEXT,
    updated_by TEXT
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_quality_parameters_company_code
    ON quality_parameters(company_id, code) WHERE is_deleted = FALSE;
CREATE INDEX IF NOT EXISTS ix_quality_parameters_company
    ON quality_parameters(company_id, is_active) WHERE is_deleted = FALSE;

-- ---- Templates -----------------------------------------------------------------
CREATE TABLE IF NOT EXISTS quality_templates (
    template_id uuid NOT NULL PRIMARY KEY,
    company_id TEXT NOT NULL,
    code TEXT NOT NULL,
    name_en TEXT NOT NULL DEFAULT '',
    name_ar TEXT NOT NULL DEFAULT '',
    inspection_type TEXT NOT NULL DEFAULT 'Incoming'
        CHECK (inspection_type IN ('Incoming','InProcess','Outgoing')),
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    is_deleted BOOLEAN NOT NULL DEFAULT FALSE,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_at TIMESTAMPTZ,
    created_by TEXT,
    updated_by TEXT
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_quality_templates_company_code
    ON quality_templates(company_id, code) WHERE is_deleted = FALSE;
CREATE INDEX IF NOT EXISTS ix_quality_templates_company
    ON quality_templates(company_id, inspection_type, is_active) WHERE is_deleted = FALSE;

CREATE TABLE IF NOT EXISTS quality_template_lines (
    template_line_id uuid NOT NULL PRIMARY KEY,
    template_id uuid NOT NULL,
    param_id uuid NOT NULL,
    min_value NUMERIC,
    max_value NUMERIC,
    accepted_value TEXT,
    is_mandatory BOOLEAN NOT NULL DEFAULT TRUE,
    sort INTEGER NOT NULL DEFAULT 0
);
CREATE INDEX IF NOT EXISTS ix_quality_template_lines_template
    ON quality_template_lines(template_id, sort);
CREATE UNIQUE INDEX IF NOT EXISTS ux_quality_template_lines_param
    ON quality_template_lines(template_id, param_id);

-- ---- Inspections ------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS quality_inspections (
    inspection_id uuid NOT NULL PRIMARY KEY,
    company_id TEXT NOT NULL,
    inspection_type TEXT NOT NULL DEFAULT 'Incoming'
        CHECK (inspection_type IN ('Incoming','InProcess','Outgoing')),
    template_id uuid,
    ref_doc_kind TEXT NOT NULL DEFAULT '',
    ref_doc_id TEXT NOT NULL DEFAULT '',
    ref_doc_no TEXT NOT NULL DEFAULT '',
    item_id BIGINT NOT NULL,
    batch_id BIGINT,
    warehouse_id BIGINT NOT NULL DEFAULT 0,
    quarantine_warehouse_id BIGINT,
    party_id BIGINT,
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
    is_deleted BOOLEAN NOT NULL DEFAULT FALSE,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_at TIMESTAMPTZ,
    created_by TEXT,
    updated_by TEXT
);
CREATE INDEX IF NOT EXISTS ix_quality_inspections_pending
    ON quality_inspections(company_id, status, due_date) WHERE is_deleted = FALSE;
CREATE INDEX IF NOT EXISTS ix_quality_inspections_doc
    ON quality_inspections(company_id, ref_doc_kind, ref_doc_no, item_id)
    WHERE is_deleted = FALSE;
CREATE INDEX IF NOT EXISTS ix_quality_inspections_item
    ON quality_inspections(company_id, item_id, status) WHERE is_deleted = FALSE;

CREATE TABLE IF NOT EXISTS quality_inspection_lines (
    line_id uuid NOT NULL PRIMARY KEY,
    inspection_id uuid NOT NULL,
    param_id uuid NOT NULL,
    min_value NUMERIC,
    max_value NUMERIC,
    accepted_value TEXT,
    is_mandatory BOOLEAN NOT NULL DEFAULT TRUE,
    result TEXT
        CHECK (result IS NULL OR result IN ('Pass','Fail')),
    is_overridden BOOLEAN NOT NULL DEFAULT FALSE,
    notes TEXT,
    sort INTEGER NOT NULL DEFAULT 0
);
CREATE INDEX IF NOT EXISTS ix_quality_inspection_lines_inspection
    ON quality_inspection_lines(inspection_id, sort);

CREATE TABLE IF NOT EXISTS quality_inspection_readings (
    reading_id uuid NOT NULL PRIMARY KEY,
    line_id uuid NOT NULL,
    reading_no INTEGER NOT NULL CHECK (reading_no BETWEEN 1 AND 3),
    reading_num NUMERIC,
    reading_text TEXT,
    UNIQUE(line_id, reading_no)
);
CREATE INDEX IF NOT EXISTS ix_quality_inspection_readings_line
    ON quality_inspection_readings(line_id, reading_no);

-- ---- Alerts ------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS quality_alerts (
    alert_id uuid NOT NULL PRIMARY KEY,
    company_id TEXT NOT NULL,
    alert_type TEXT NOT NULL DEFAULT 'FailedInspection'
        CHECK (alert_type IN ('FailedInspection','OverdueInspection','GateWarning')),
    inspection_id uuid,
    item_id BIGINT,
    batch_id BIGINT,
    party_id BIGINT,
    message TEXT,
    root_cause TEXT,
    corrective_action TEXT,
    preventive_action TEXT,
    status TEXT NOT NULL DEFAULT 'Open'
        CHECK (status IN ('Open','InProgress','Closed')),
    owner TEXT,
    due_date TEXT,
    is_deleted BOOLEAN NOT NULL DEFAULT FALSE,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_at TIMESTAMPTZ,
    created_by TEXT,
    updated_by TEXT
);
CREATE INDEX IF NOT EXISTS ix_quality_alerts_company_status
    ON quality_alerts(company_id, status, due_date) WHERE is_deleted = FALSE;
CREATE INDEX IF NOT EXISTS ix_quality_alerts_inspection
    ON quality_alerts(inspection_id) WHERE is_deleted = FALSE;

-- ---- Item / warehouse QC columns ----------------------------------------------
ALTER TABLE items ADD COLUMN IF NOT EXISTS qc_template_in_id TEXT;
ALTER TABLE items ADD COLUMN IF NOT EXISTS qc_template_out_id TEXT;
ALTER TABLE items ADD COLUMN IF NOT EXISTS qc_outgoing_required INTEGER NOT NULL DEFAULT 0;
ALTER TABLE warehouses ADD COLUMN IF NOT EXISTS is_quarantine INTEGER NOT NULL DEFAULT 0;

-- ---- Permissions (028/038/053/054/055 pattern) --------------------------------------
INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('QUALITY.PARAM.VIEW','Quality Parameter - View','QUALITY','PARAM','VIEW','Quality Parameter - View','Quality Parameter - View','View quality inspection parameters (Phase B 056)',349,false) ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;
INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('QUALITY.PARAM.EDIT','Quality Parameter - Edit','QUALITY','PARAM','EDIT','Quality Parameter - Edit','Quality Parameter - Edit','Create and edit quality inspection parameters (Phase B 056)',350,false) ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;
INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('QUALITY.TEMPLATE.VIEW','Quality Template - View','QUALITY','TEMPLATE','VIEW','Quality Template - View','Quality Template - View','View quality inspection templates (Phase B 056)',351,false) ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;
INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('QUALITY.TEMPLATE.EDIT','Quality Template - Edit','QUALITY','TEMPLATE','EDIT','Quality Template - Edit','Quality Template - Edit','Create and edit quality inspection templates and item assignments (Phase B 056)',352,false) ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;
INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('QUALITY.INSPECT.VIEW','Quality Inspection - View','QUALITY','INSPECT','VIEW','Quality Inspection - View','Quality Inspection - View','View quality inspections and the pending-inspection worklist (Phase B 056)',353,false) ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;
INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('QUALITY.INSPECT.EDIT','Quality Inspection - Record Results','QUALITY','INSPECT','EDIT','Quality Inspection - Record Results','Quality Inspection - Record Results','Record inspection readings and results (Phase B 056)',354,false) ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;
INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('QUALITY.INSPECT.COMPLETE','Quality Inspection - Complete and Release','QUALITY','INSPECT','COMPLETE','Quality Inspection - Complete and Release','Quality Inspection - Complete and Release','Complete an inspection: release accepted stock from quarantine and disposition rejected stock (Phase B 056)',355,true) ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;
INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('QUALITY.ALERT.VIEW','Quality Alert - View','QUALITY','ALERT','VIEW','Quality Alert - View','Quality Alert - View','View quality alerts (failed, overdue and gate-warning) (Phase B 056)',356,false) ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;
INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('QUALITY.ALERT.EDIT','Quality Alert - Manage','QUALITY','ALERT','EDIT','Quality Alert - Manage','Quality Alert - Manage','Work and close quality alerts with root cause and corrective action (Phase B 056)',357,false) ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;

INSERT INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code = 'ROLE_ADMINISTRATOR' AND r.is_active = true AND p.is_active = true AND p.permission_code IN ('QUALITY.PARAM.VIEW','QUALITY.PARAM.EDIT','QUALITY.TEMPLATE.VIEW','QUALITY.TEMPLATE.EDIT','QUALITY.INSPECT.VIEW','QUALITY.INSPECT.EDIT','QUALITY.INSPECT.COMPLETE','QUALITY.ALERT.VIEW','QUALITY.ALERT.EDIT') ON CONFLICT DO NOTHING;
INSERT INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code = 'ROLE_USER' AND r.is_active = true AND p.is_active = true AND p.permission_code IN ('QUALITY.PARAM.VIEW','QUALITY.TEMPLATE.VIEW','QUALITY.INSPECT.VIEW','QUALITY.INSPECT.EDIT','QUALITY.INSPECT.COMPLETE','QUALITY.ALERT.VIEW','QUALITY.ALERT.EDIT') ON CONFLICT DO NOTHING;
INSERT INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code = 'ROLE_VIEWER' AND r.is_active = true AND p.is_active = true AND p.permission_code IN ('QUALITY.PARAM.VIEW','QUALITY.TEMPLATE.VIEW','QUALITY.INSPECT.VIEW','QUALITY.ALERT.VIEW') ON CONFLICT DO NOTHING;
-- @shoutech-migration 058_manufacturing_bom_planning.sql 50B269604D16ED6C8D2FDC555EB0AB45BFC25B1E94F46A8D7E3A5D4BDA5E011A B28C49E984093BB9FAAE973D75DA49ACB62D76C08E49527C62D5A4BC67B1D825 B28C49E984093BB9FAAE973D75DA49ACB62D76C08E49527C62D5A4BC67B1D825 B28C49E984093BB9FAAE973D75DA49ACB62D76C08E49527C62D5A4BC67B1D825
-- ============================================================================
-- 058 - Manufacturing build-out: BOM master, staged workflow, WIP/variance
--       GL support and MRP-lite planning (PostgreSQL)
-- PostgreSQL counterpart of sqlite/058_manufacturing_bom_planning.sql
-- (Build/manufacturing, docs/BUILD_MANUFACTURING.md). See the SQLite file
-- for the design notes, the GL account codes (WIP 1211, Finished Goods
-- 1212, Variance 406, Applied Overhead 409) and the numbering note.
-- Differences: uuid ids, NUMERIC money/quantities, BOOLEAN flags,
-- TIMESTAMPTZ audit stamps, ADD COLUMN IF NOT EXISTS, and the status
-- CHECK is widened in place through a DO block (no table rebuild).
-- ============================================================================

-- ---- BOM master ---------------------------------------------------------------
CREATE TABLE IF NOT EXISTS mfg_boms (
    id uuid PRIMARY KEY,
    company_id TEXT NOT NULL,
    item_code TEXT NOT NULL,
    item_name TEXT,
    version INTEGER NOT NULL DEFAULT 1 CHECK (version >= 1),
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    is_default BOOLEAN NOT NULL DEFAULT FALSE,
    output_qty NUMERIC NOT NULL DEFAULT 1 CHECK (output_qty > 0),
    output_unit TEXT NOT NULL DEFAULT 'PCS',
    notes TEXT,
    is_deleted BOOLEAN NOT NULL DEFAULT FALSE,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_by TEXT,
    updated_at TIMESTAMPTZ
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_mfg_boms_company_item_version
    ON mfg_boms(company_id, item_code, version) WHERE is_deleted = FALSE;
CREATE INDEX IF NOT EXISTS ix_mfg_boms_company_item
    ON mfg_boms(company_id, item_code, is_active, is_default) WHERE is_deleted = FALSE;

CREATE TABLE IF NOT EXISTS mfg_bom_lines (
    id uuid PRIMARY KEY,
    bom_id uuid NOT NULL REFERENCES mfg_boms(id),
    line_no INTEGER NOT NULL DEFAULT 0,
    component_code TEXT NOT NULL,
    component_name TEXT,
    qty NUMERIC NOT NULL CHECK (qty > 0),
    unit_code TEXT,
    scrap_pct NUMERIC NOT NULL DEFAULT 0 CHECK (scrap_pct >= 0 AND scrap_pct < 100),
    warehouse_code TEXT,
    standard_unit_cost NUMERIC NOT NULL DEFAULT 0 CHECK (standard_unit_cost >= 0)
);
CREATE INDEX IF NOT EXISTS ix_mfg_bom_lines_bom
    ON mfg_bom_lines(bom_id, line_no);

-- ---- Staged workflow columns on mfg_orders -------------------------------------
ALTER TABLE mfg_orders ADD COLUMN IF NOT EXISTS bom_id uuid;
ALTER TABLE mfg_orders ADD COLUMN IF NOT EXISTS bom_version INTEGER;
ALTER TABLE mfg_orders ADD COLUMN IF NOT EXISTS planned_start_date TEXT;
ALTER TABLE mfg_orders ADD COLUMN IF NOT EXISTS planned_end_date TEXT;
ALTER TABLE mfg_orders ADD COLUMN IF NOT EXISTS sales_order_doc_id INTEGER;
ALTER TABLE mfg_orders ADD COLUMN IF NOT EXISTS sales_order_no TEXT;
ALTER TABLE mfg_orders ADD COLUMN IF NOT EXISTS cost_center TEXT;
ALTER TABLE mfg_orders ADD COLUMN IF NOT EXISTS source_warehouse_code TEXT;
ALTER TABLE mfg_orders ADD COLUMN IF NOT EXISTS wip_warehouse_code TEXT;
ALTER TABLE mfg_orders ADD COLUMN IF NOT EXISTS target_warehouse_code TEXT;
ALTER TABLE mfg_orders ADD COLUMN IF NOT EXISTS scrap_warehouse_code TEXT;
ALTER TABLE mfg_orders ADD COLUMN IF NOT EXISTS produced_qty NUMERIC NOT NULL DEFAULT 0;
ALTER TABLE mfg_orders ADD COLUMN IF NOT EXISTS accumulated_cost NUMERIC NOT NULL DEFAULT 0;
ALTER TABLE mfg_orders ADD COLUMN IF NOT EXISTS wip_balance NUMERIC NOT NULL DEFAULT 0;
ALTER TABLE mfg_orders ADD COLUMN IF NOT EXISTS variance_amount NUMERIC NOT NULL DEFAULT 0;
ALTER TABLE mfg_orders ADD COLUMN IF NOT EXISTS standard_variance NUMERIC NOT NULL DEFAULT 0;

DO $$
DECLARE cname TEXT;
BEGIN
    SELECT conname INTO cname FROM pg_constraint
    WHERE conrelid = 'mfg_orders'::regclass AND contype = 'c'
      AND pg_get_constraintdef(oid) LIKE '%status%';
    IF cname IS NOT NULL THEN
        EXECUTE format('ALTER TABLE mfg_orders DROP CONSTRAINT %I', cname);
    END IF;
    ALTER TABLE mfg_orders ADD CONSTRAINT mfg_orders_status_check
        CHECK (status IN ('Draft','Confirmed','InProcess','Completed','Closed','Posted','Cancelled'));
END $$;

CREATE INDEX IF NOT EXISTS ix_mfg_orders_company_status
    ON mfg_orders(company_id, status, doc_date) WHERE is_deleted = FALSE;
CREATE INDEX IF NOT EXISTS ix_mfg_orders_company_bom
    ON mfg_orders(company_id, bom_id) WHERE bom_id IS NOT NULL AND is_deleted = FALSE;

-- ---- Staged workflow columns on mfg_order_lines ----------------------------------
ALTER TABLE mfg_order_lines ADD COLUMN IF NOT EXISTS line_no INTEGER NOT NULL DEFAULT 0;
ALTER TABLE mfg_order_lines ADD COLUMN IF NOT EXISTS consumed_qty NUMERIC NOT NULL DEFAULT 0;
ALTER TABLE mfg_order_lines ADD COLUMN IF NOT EXISTS produced_qty NUMERIC NOT NULL DEFAULT 0;
ALTER TABLE mfg_order_lines ADD COLUMN IF NOT EXISTS warehouse_code TEXT;
ALTER TABLE mfg_order_lines ADD COLUMN IF NOT EXISTS cost_share_pct NUMERIC NOT NULL DEFAULT 0 CHECK (cost_share_pct >= 0 AND cost_share_pct <= 100);
UPDATE mfg_order_lines SET line_no = sub.rn FROM (
    SELECT id, ROW_NUMBER() OVER (PARTITION BY order_id ORDER BY item_code) AS rn
    FROM mfg_order_lines) sub WHERE mfg_order_lines.id = sub.id AND mfg_order_lines.line_no = 0;

-- ---- Production events -------------------------------------------------------------
CREATE TABLE IF NOT EXISTS mfg_production_events (
    id uuid PRIMARY KEY,
    company_id TEXT NOT NULL,
    order_id uuid NOT NULL REFERENCES mfg_orders(id),
    event_type TEXT NOT NULL CHECK (event_type IN ('Confirm','Issue','Finish','Close','Cancel')),
    event_date TEXT NOT NULL,
    seq INTEGER NOT NULL DEFAULT 0,
    qty NUMERIC NOT NULL DEFAULT 0,
    amount NUMERIC NOT NULL DEFAULT 0,
    journal_doc_no TEXT,
    notes TEXT,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now()
);
CREATE INDEX IF NOT EXISTS ix_mfg_production_events_order
    ON mfg_production_events(company_id, order_id, seq);

-- ---- Planning (MRP-lite) --------------------------------------------------------------
CREATE TABLE IF NOT EXISTS mfg_planning_runs (
    id uuid PRIMARY KEY,
    company_id TEXT NOT NULL,
    run_date TEXT NOT NULL,
    status TEXT NOT NULL DEFAULT 'Completed',
    notes TEXT,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now()
);
CREATE INDEX IF NOT EXISTS ix_mfg_planning_runs_company
    ON mfg_planning_runs(company_id, created_at);

CREATE TABLE IF NOT EXISTS mfg_planned_orders (
    id uuid PRIMARY KEY,
    run_id uuid NOT NULL REFERENCES mfg_planning_runs(id),
    company_id TEXT NOT NULL,
    item_code TEXT NOT NULL,
    item_name TEXT,
    qty NUMERIC NOT NULL CHECK (qty > 0),
    unit_code TEXT NOT NULL DEFAULT 'PCS',
    bom_id uuid,
    due_date TEXT,
    source TEXT,
    status TEXT NOT NULL DEFAULT 'Planned'
        CHECK (status IN ('Planned','Converted','Cancelled')),
    converted_order_id uuid,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now()
);
CREATE INDEX IF NOT EXISTS ix_mfg_planned_orders_run
    ON mfg_planned_orders(company_id, run_id, status);

CREATE TABLE IF NOT EXISTS mfg_purchase_suggestions (
    id uuid PRIMARY KEY,
    run_id uuid NOT NULL REFERENCES mfg_planning_runs(id),
    company_id TEXT NOT NULL,
    item_code TEXT NOT NULL,
    item_name TEXT,
    qty NUMERIC NOT NULL CHECK (qty > 0),
    unit_code TEXT,
    source TEXT,
    status TEXT NOT NULL DEFAULT 'Suggested'
        CHECK (status IN ('Suggested','Converted','Cancelled')),
    converted_doc_id INTEGER,
    converted_doc_no TEXT,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now()
);
CREATE INDEX IF NOT EXISTS ix_mfg_purchase_suggestions_run
    ON mfg_purchase_suggestions(company_id, run_id, status);

-- ---- Permissions (display_order continues at 366) --------------------------------------
INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('MFG.PLANNING.VIEW','Manufacturing Planning - View','MANUFACTURING','PLANNING','VIEW','Manufacturing Planning - View','Manufacturing Planning - View','View manufacturing planning runs and suggestions (Build 058)',366,false) ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;
INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('MFG.PLANNING.RUN','Manufacturing Planning - Run','MANUFACTURING','PLANNING','RUN','Manufacturing Planning - Run','Manufacturing Planning - Run','Run MRP-lite planning (Build 058)',367,false) ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;
INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('MFG.PLANNING.CONVERT','Manufacturing Planning - Convert','MANUFACTURING','PLANNING','CONVERT','Manufacturing Planning - Convert','Manufacturing Planning - Convert','Convert planned orders and purchase suggestions into real documents (Build 058)',368,true) ON CONFLICT(permission_code) DO UPDATE SET group_code=EXCLUDED.group_code,feature_code=EXCLUDED.feature_code,operation_code=EXCLUDED.operation_code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,display_order=EXCLUDED.display_order,is_sensitive=EXCLUDED.is_sensitive;

INSERT INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code = 'ROLE_ADMINISTRATOR' AND r.is_active = true AND p.is_active = true AND p.permission_code IN ('MFG.PLANNING.VIEW','MFG.PLANNING.RUN','MFG.PLANNING.CONVERT') ON CONFLICT DO NOTHING;
INSERT INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code = 'ROLE_USER' AND r.is_active = true AND p.is_active = true AND p.permission_code IN ('MFG.PLANNING.VIEW','MFG.PLANNING.RUN','MFG.PLANNING.CONVERT') ON CONFLICT DO NOTHING;
INSERT INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code = 'ROLE_VIEWER' AND r.is_active = true AND p.is_active = true AND p.permission_code IN ('MFG.PLANNING.VIEW') ON CONFLICT DO NOTHING;
-- @shoutech-migration 147_mfg_operations.sql A7D9FE7B05A6F69C78206BE4E6F9F7D2266110E08D41B44E302605320E49DFB8 7E43EA39A7B86C452AA1A2CFDEC706E04B800657C82321401C67CE4CBE9E0D30 7E43EA39A7B86C452AA1A2CFDEC706E04B800657C82321401C67CE4CBE9E0D30 7E43EA39A7B86C452AA1A2CFDEC706E04B800657C82321401C67CE4CBE9E0D30
-- 147 - Manufacturing operations: work centers, BOM routing steps,
-- job cards and time tracking (docs/MFG_OPS_STUDY.md).
-- PostgreSQL counterpart of sqlite/147_mfg_operations.sql. Differences:
-- uuid ids, NUMERIC money/quantities, BOOLEAN flags, TIMESTAMPTZ audit
-- stamps. Dates on job cards are ISO text like the staged workflow.

CREATE TABLE IF NOT EXISTS mfg_work_centers (
    id uuid PRIMARY KEY,
    company_id TEXT NOT NULL,
    code TEXT NOT NULL,
    name TEXT NOT NULL,
    hourly_rate NUMERIC NOT NULL DEFAULT 0 CHECK (hourly_rate >= 0),
    notes TEXT,
    is_deleted BOOLEAN NOT NULL DEFAULT FALSE,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_by TEXT,
    updated_at TIMESTAMPTZ
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_mfg_work_centers_company_code
    ON mfg_work_centers(company_id, code) WHERE is_deleted = FALSE;

CREATE TABLE IF NOT EXISTS mfg_bom_operations (
    id uuid PRIMARY KEY,
    bom_id uuid NOT NULL REFERENCES mfg_boms(id),
    step_no INTEGER NOT NULL CHECK (step_no >= 1),
    work_center_id uuid NOT NULL REFERENCES mfg_work_centers(id),
    operation_name TEXT NOT NULL,
    setup_minutes NUMERIC NOT NULL DEFAULT 0 CHECK (setup_minutes >= 0),
    run_minutes_per_unit NUMERIC NOT NULL DEFAULT 0 CHECK (run_minutes_per_unit >= 0),
    notes TEXT
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_mfg_bom_operations_bom_step
    ON mfg_bom_operations(bom_id, step_no);
CREATE INDEX IF NOT EXISTS ix_mfg_bom_operations_bom
    ON mfg_bom_operations(bom_id, step_no);

CREATE TABLE IF NOT EXISTS mfg_job_cards (
    id uuid PRIMARY KEY,
    company_id TEXT NOT NULL,
    order_id uuid NOT NULL REFERENCES mfg_orders(id),
    bom_operation_id uuid REFERENCES mfg_bom_operations(id),
    step_no INTEGER NOT NULL CHECK (step_no >= 1),
    work_center_id uuid NOT NULL REFERENCES mfg_work_centers(id),
    operation_name TEXT NOT NULL,
    planned_qty NUMERIC NOT NULL DEFAULT 0 CHECK (planned_qty >= 0),
    completed_qty NUMERIC NOT NULL DEFAULT 0 CHECK (completed_qty >= 0),
    scrap_qty NUMERIC NOT NULL DEFAULT 0 CHECK (scrap_qty >= 0),
    planned_minutes NUMERIC NOT NULL DEFAULT 0 CHECK (planned_minutes >= 0),
    actual_minutes NUMERIC NOT NULL DEFAULT 0 CHECK (actual_minutes >= 0),
    operation_cost NUMERIC NOT NULL DEFAULT 0 CHECK (operation_cost >= 0),
    status TEXT NOT NULL DEFAULT 'Pending'
        CHECK (status IN ('Pending','InProgress','Completed','Cancelled')),
    started_at TEXT,
    completed_at TEXT,
    notes TEXT,
    is_deleted BOOLEAN NOT NULL DEFAULT FALSE,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_by TEXT,
    updated_at TIMESTAMPTZ
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_mfg_job_cards_order_step
    ON mfg_job_cards(order_id, step_no) WHERE is_deleted = FALSE;
CREATE INDEX IF NOT EXISTS ix_mfg_job_cards_company_order
    ON mfg_job_cards(company_id, order_id, step_no) WHERE is_deleted = FALSE;
CREATE INDEX IF NOT EXISTS ix_mfg_job_cards_work_center
    ON mfg_job_cards(company_id, work_center_id, status) WHERE is_deleted = FALSE;

CREATE TABLE IF NOT EXISTS mfg_job_time (
    id uuid PRIMARY KEY,
    job_card_id uuid NOT NULL REFERENCES mfg_job_cards(id),
    employee_name TEXT,
    minutes NUMERIC NOT NULL CHECK (minutes > 0),
    cost_amount NUMERIC NOT NULL DEFAULT 0 CHECK (cost_amount >= 0),
    journal_doc_no TEXT,
    notes TEXT,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now()
);
CREATE INDEX IF NOT EXISTS ix_mfg_job_time_card
    ON mfg_job_time(job_card_id, created_at);

-- Permissions for the new windows (seeded like the MFG.BOM rows).
INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('MFG.WORKCENTER.VIEW','Work Centers - View','MANUFACTURING','WORKCENTER','VIEW','مراكز العمل - عرض','Work Centers - View','صلاحية تشغيلية ضمن قسم التصنيع',164,false) ON CONFLICT(permission_code) DO NOTHING;
INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('MFG.WORKCENTER.MANAGE','Work Centers - Manage','MANUFACTURING','WORKCENTER','MANAGE','مراكز العمل - إدارة','Work Centers - Manage','صلاحية تشغيلية ضمن قسم التصنيع',165,true) ON CONFLICT(permission_code) DO NOTHING;
INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('MFG.JOBCARD.VIEW','Job Cards - View','MANUFACTURING','JOBCARD','VIEW','بطاقات العمل - عرض','Job Cards - View','صلاحية تشغيلية ضمن قسم التصنيع',166,false) ON CONFLICT(permission_code) DO NOTHING;
INSERT INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('MFG.JOBCARD.EXECUTE','Job Cards - Execute','MANUFACTURING','JOBCARD','EXECUTE','بطاقات العمل - تنفيذ','Job Cards - Execute','صلاحية تشغيلية ضمن قسم التصنيع',167,true) ON CONFLICT(permission_code) DO NOTHING;

-- Widen the production-event type CHECK for operation time events.
DO $$
DECLARE cname TEXT;
BEGIN
    SELECT conname INTO cname FROM pg_constraint
    WHERE conrelid = 'mfg_production_events'::regclass AND contype = 'c'
      AND pg_get_constraintdef(oid) LIKE '%event_type%';
    IF cname IS NOT NULL THEN
        EXECUTE format('ALTER TABLE mfg_production_events DROP CONSTRAINT %I', cname);
    END IF;
    ALTER TABLE mfg_production_events ADD CONSTRAINT ck_mfg_production_events_event_type
        CHECK (event_type IN ('Confirm','Issue','Finish','Close','Cancel','Operation'));
END $$;
-- @shoutech-migration 151_mfg_item_return.sql 4D8ECF2764F1349C613AF10A9B5AFE7D2FEE547E33414B0B13F7BEF739287944 AEE47EE5297E4446BD0DE83AD137D7C9B70A9B5BF341D9A90901128EB7F1EB6A AEE47EE5297E4446BD0DE83AD137D7C9B70A9B5BF341D9A90901128EB7F1EB6A AEE47EE5297E4446BD0DE83AD137D7C9B70A9B5BF341D9A90901128EB7F1EB6A
-- 151 - Manufacturing item return (stage 6, PostgreSQL): widen
-- the production-event type CHECK for 'Return' events (de-issue of
-- issued-but-unused raw item back to stock), mirroring the
-- SQLite rebuild and migration 147's constraint swap.
DO $$
DECLARE cname TEXT;
BEGIN
    SELECT conname INTO cname FROM pg_constraint
    WHERE conrelid = 'mfg_production_events'::regclass AND contype = 'c'
      AND pg_get_constraintdef(oid) LIKE '%event_type%';
    IF cname IS NOT NULL THEN
        EXECUTE format('ALTER TABLE mfg_production_events DROP CONSTRAINT %I', cname);
    END IF;
    ALTER TABLE mfg_production_events ADD CONSTRAINT ck_mfg_production_events_event_type
        CHECK (event_type IN ('Confirm','Issue','Return','Finish','Close','Cancel','Operation'));
END $$;
-- @shoutech-migration 161_mfg_scrap_policy.sql 1923BB51010DF32FEFD2DA2030B60C3E4C4DD3E924F005664AC8D3F67E442537 14F11884DCE471B773B53EE777ED9C9BBE38059AFC5B5C47A56E2BA115E3C735 14F11884DCE471B773B53EE777ED9C9BBE38059AFC5B5C47A56E2BA115E3C735 14F11884DCE471B773B53EE777ED9C9BBE38059AFC5B5C47A56E2BA115E3C735
-- 161 - Configurable manufacturing scrap policy per company (PostgreSQL).
-- Each country/company chooses its own lawful method in Options;
-- Absorb remains the default for every existing company.
ALTER TABLE company_options ADD COLUMN IF NOT EXISTS scrap_policy_mode TEXT NOT NULL DEFAULT 'Absorb'
    CHECK (scrap_policy_mode IN ('Absorb','Expense','Warehouse','AllowanceExpense','AllowanceWarehouse'));
ALTER TABLE company_options ADD COLUMN IF NOT EXISTS scrap_normal_allowance_pct NUMERIC NOT NULL DEFAULT 0
    CHECK (scrap_normal_allowance_pct >= 0 AND scrap_normal_allowance_pct <= 100);
ALTER TABLE company_options ADD COLUMN IF NOT EXISTS scrap_expense_account_code TEXT;
ALTER TABLE company_options ADD COLUMN IF NOT EXISTS scrap_warehouse_code TEXT;
ALTER TABLE mfg_orders ADD COLUMN IF NOT EXISTS scrap_accounted_qty NUMERIC NOT NULL DEFAULT 0;
ALTER TABLE mfg_orders ADD COLUMN IF NOT EXISTS scrap_accounted_value NUMERIC NOT NULL DEFAULT 0;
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
