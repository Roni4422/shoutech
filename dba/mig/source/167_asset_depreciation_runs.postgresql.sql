-- Preserve editable depreciation runs, company/user profiles, and immutable year-end references.
-- Archived snapshots are informational only; they never seed next-year calculations.

CREATE TABLE IF NOT EXISTS asset_depreciation_profiles (
    profile_id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    profile_name TEXT NOT NULL,
    basis TEXT NOT NULL CHECK (basis IN ('Accounting','Tax','Management')),
    owner_user_id TEXT,
    settings_json TEXT NOT NULL,
    is_default BOOLEAN NOT NULL DEFAULT FALSE,
    is_deleted BOOLEAN NOT NULL DEFAULT FALSE,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_by TEXT,
    updated_at TIMESTAMPTZ
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_asset_dep_profiles_company_name
    ON asset_depreciation_profiles(company_id, basis, COALESCE(owner_user_id, ''), profile_name) WHERE is_deleted = FALSE;
CREATE INDEX IF NOT EXISTS ix_asset_dep_profiles_owner
    ON asset_depreciation_profiles(company_id, owner_user_id, basis) WHERE is_deleted = FALSE;

CREATE TABLE IF NOT EXISTS asset_depreciation_runs (
    run_id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    fiscal_year_id TEXT,
    basis TEXT NOT NULL CHECK (basis IN ('Accounting','Tax','Management')),
    period_start DATE NOT NULL,
    period_end DATE NOT NULL,
    run_status TEXT NOT NULL DEFAULT 'Draft'
        CHECK (run_status IN ('Draft','Reviewed','Approved','Posted','Reversed')),
    profile_id TEXT,
    source_run_id TEXT,
    settings_json TEXT NOT NULL,
    snapshot_json TEXT NOT NULL,
    journal_entry_id TEXT,
    journal_document_no TEXT,
    is_archived BOOLEAN NOT NULL DEFAULT FALSE,
    archived_at TIMESTAMPTZ,
    reversal_entry_id TEXT,
    reversal_reason TEXT,
    reversed_at TIMESTAMPTZ,
    reversed_by TEXT,
    created_by TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_by TEXT,
    updated_at TIMESTAMPTZ,
    CHECK (period_end >= period_start),
    CHECK (source_run_id IS NULL OR source_run_id <> run_id)
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_asset_dep_runs_period
    ON asset_depreciation_runs(company_id, basis, period_start, period_end) WHERE is_archived = FALSE;
CREATE INDEX IF NOT EXISTS ix_asset_dep_runs_reference
    ON asset_depreciation_runs(company_id, basis, is_archived, period_end DESC);
CREATE INDEX IF NOT EXISTS ix_asset_dep_runs_journal
    ON asset_depreciation_runs(company_id, journal_entry_id);

CREATE TABLE IF NOT EXISTS asset_depreciation_run_lines (
    run_line_id TEXT PRIMARY KEY,
    run_id TEXT NOT NULL REFERENCES asset_depreciation_runs(run_id) ON DELETE CASCADE,
    asset_id TEXT NOT NULL,
    parent_asset_id TEXT,
    asset_code TEXT NOT NULL,
    asset_name TEXT NOT NULL,
    method TEXT NOT NULL,
    cost NUMERIC NOT NULL,
    residual_value NUMERIC NOT NULL,
    opening_accumulated NUMERIC NOT NULL,
    calculated_amount NUMERIC NOT NULL,
    revised_amount NUMERIC NOT NULL,
    closing_accumulated NUMERIC NOT NULL,
    closing_book_value NUMERIC NOT NULL,
    adjustment_reason TEXT,
    source_reference TEXT,
    UNIQUE(run_id, asset_id)
);
CREATE INDEX IF NOT EXISTS ix_asset_dep_run_lines_asset
    ON asset_depreciation_run_lines(asset_id, run_id);
