-- @shoutech-migration 007_accounting_indexes.sql C179A89E33BBE17874E77037D4F1CF9AA033EDBC30660AE0D014892DBF947AFC C2EC08E7FF40B9EB5DB396DA140FCC19266AEF00CE316A5D823F8F6361DADB8A C2EC08E7FF40B9EB5DB396DA140FCC19266AEF00CE316A5D823F8F6361DADB8A C2EC08E7FF40B9EB5DB396DA140FCC19266AEF00CE316A5D823F8F6361DADB8A
CREATE INDEX IF NOT EXISTS ix_journal_entries_company_date_status
    ON journal_entries(company_id, entry_date, status, journal_entry_id);
CREATE INDEX IF NOT EXISTS ix_journal_entry_lines_entry_account
    ON journal_entry_lines(journal_entry_id, account_id, line_number);
CREATE INDEX IF NOT EXISTS ix_journal_audit_events_entry_time
    ON journal_audit_events(journal_entry_id, event_at, journal_audit_event_id);
-- @shoutech-migration 008_journal_reversals.sql 0C9DF0E0BEBD076CA97C9B5A3CB42C87CD1A2E9B44AF23B86619B0F407F75421 07C6954DD083D31C61B08B70AE085CBAC9180559095ED669CD45A3373F7CA6D2 07C6954DD083D31C61B08B70AE085CBAC9180559095ED669CD45A3373F7CA6D2 07C6954DD083D31C61B08B70AE085CBAC9180559095ED669CD45A3373F7CA6D2
ALTER TABLE journal_entries ADD COLUMN reversal_of_entry_id TEXT NULL;
CREATE UNIQUE INDEX IF NOT EXISTS ux_journal_entries_reversal_of
    ON journal_entries(reversal_of_entry_id)
    WHERE reversal_of_entry_id IS NOT NULL;
-- @shoutech-migration 009_accounting_periods_and_accounts.sql 992F6C0BB8BFD64F28001A38335825AD6E16D590D738EBDBE35810A23A0322E6 1B229DBA8D544C9536BECB4E390AC15D88DC39A880DD63C97B5A1E0ADFB1A375 1B229DBA8D544C9536BECB4E390AC15D88DC39A880DD63C97B5A1E0ADFB1A375 1B229DBA8D544C9536BECB4E390AC15D88DC39A880DD63C97B5A1E0ADFB1A375
-- Accounting controls: chart of accounts, fiscal years and periods.
CREATE TABLE IF NOT EXISTS chart_of_accounts (
    account_id TEXT NOT NULL PRIMARY KEY,
    company_id TEXT NOT NULL,
    account_code TEXT NOT NULL,
    account_name TEXT NOT NULL,
    account_type TEXT NOT NULL CHECK (account_type IN ('ASSET','LIABILITY','EQUITY','REVENUE','EXPENSE')),
    parent_account_id TEXT,
    is_postable INTEGER NOT NULL DEFAULT 1 CHECK (is_postable IN (0,1)),
    is_active INTEGER NOT NULL DEFAULT 1 CHECK (is_active IN (0,1)),
    is_deleted INTEGER NOT NULL DEFAULT 0 CHECK (is_deleted IN (0,1)),
    created_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    UNIQUE(company_id, account_code),
    FOREIGN KEY(company_id) REFERENCES companies(company_id),
    FOREIGN KEY(parent_account_id) REFERENCES chart_of_accounts(account_id)
);
CREATE INDEX IF NOT EXISTS ix_chart_of_accounts_parent ON chart_of_accounts(company_id, parent_account_id);
CREATE INDEX IF NOT EXISTS ix_chart_of_accounts_active ON chart_of_accounts(company_id, is_active, is_postable);

ALTER TABLE fiscal_years ADD COLUMN closed_by TEXT;
ALTER TABLE fiscal_years ADD COLUMN closed_at TEXT;

CREATE TABLE IF NOT EXISTS fiscal_periods (
    fiscal_period_id TEXT NOT NULL PRIMARY KEY,
    company_id TEXT NOT NULL,
    fiscal_year_id INTEGER NOT NULL,
    period_number INTEGER NOT NULL CHECK (period_number BETWEEN 1 AND 13),
    period_name TEXT NOT NULL,
    start_date TEXT NOT NULL,
    end_date TEXT NOT NULL,
    status TEXT NOT NULL DEFAULT 'OPEN' CHECK (status IN ('OPEN','CLOSED','LOCKED')),
    closed_by TEXT,
    closed_at TEXT,
    UNIQUE(company_id, fiscal_year_id, period_number),
    CHECK (start_date <= end_date),
    FOREIGN KEY(company_id) REFERENCES companies(company_id),
    FOREIGN KEY(fiscal_year_id) REFERENCES fiscal_years(fiscal_year_id)
);
CREATE INDEX IF NOT EXISTS ix_fiscal_periods_dates ON fiscal_periods(company_id, start_date, end_date, status);

ALTER TABLE journal_entries ADD COLUMN fiscal_period_id TEXT NULL;
CREATE INDEX IF NOT EXISTS ix_journal_entries_period_status ON journal_entries(company_id, fiscal_period_id, status);

-- Seed missing fiscal years for years already represented in journal history.
INSERT OR IGNORE INTO fiscal_years(company_id, fiscal_year, database_name, start_date, end_date, is_current, is_closed)
SELECT DISTINCT company_id, CAST(substr(entry_date,1,4) AS INTEGER), '', substr(entry_date,1,4)||'-01-01', substr(entry_date,1,4)||'-12-31', 0, 0
FROM journal_entries;

-- Seed monthly periods only where a fiscal year has no periods yet.
INSERT OR IGNORE INTO fiscal_periods(fiscal_period_id, company_id, fiscal_year_id, period_number, period_name, start_date, end_date, status)
SELECT lower(hex(randomblob(4)))||'-'||lower(hex(randomblob(2)))||'-4'||substr(lower(hex(randomblob(2))),2)||'-a'||substr(lower(hex(randomblob(2))),2)||'-'||lower(hex(randomblob(6))),
       fy.company_id, fy.fiscal_year_id, m.month_no, printf('%04d-%02d', fy.fiscal_year, m.month_no),
       printf('%04d-%02d-01', fy.fiscal_year, m.month_no),
       date(printf('%04d-%02d-01', fy.fiscal_year, m.month_no), '+1 month', '-1 day'), 'OPEN'
FROM fiscal_years fy
JOIN (SELECT 1 month_no UNION ALL SELECT 2 UNION ALL SELECT 3 UNION ALL SELECT 4 UNION ALL SELECT 5 UNION ALL SELECT 6 UNION ALL SELECT 7 UNION ALL SELECT 8 UNION ALL SELECT 9 UNION ALL SELECT 10 UNION ALL SELECT 11 UNION ALL SELECT 12) m
WHERE NOT EXISTS (SELECT 1 FROM fiscal_periods fp WHERE fp.company_id=fy.company_id AND fp.fiscal_year_id=fy.fiscal_year_id);

-- Attach legacy journal rows to the matching generated period without deleting business data.
UPDATE journal_entries
SET fiscal_period_id = (
    SELECT fp.fiscal_period_id FROM fiscal_periods fp
    WHERE fp.company_id = journal_entries.company_id
      AND journal_entries.entry_date BETWEEN fp.start_date AND fp.end_date
    ORDER BY fp.start_date LIMIT 1
)
WHERE fiscal_period_id IS NULL;

CREATE TRIGGER IF NOT EXISTS trg_journal_post_requires_open_period
BEFORE UPDATE OF status ON journal_entries
WHEN NEW.status = 1
BEGIN
    SELECT CASE WHEN NEW.fiscal_period_id IS NULL
      THEN RAISE(ABORT, 'Journal entry must belong to a fiscal period before posting') END;
    SELECT CASE WHEN NOT EXISTS (
      SELECT 1 FROM fiscal_periods fp JOIN fiscal_years fy ON fy.fiscal_year_id=fp.fiscal_year_id
      WHERE fp.fiscal_period_id=NEW.fiscal_period_id AND fp.company_id=NEW.company_id
        AND NEW.entry_date BETWEEN fp.start_date AND fp.end_date AND fp.status='OPEN' AND fy.is_closed=0
    ) THEN RAISE(ABORT, 'Fiscal period is closed or does not match journal date') END;
    SELECT CASE WHEN EXISTS (
      SELECT 1 FROM journal_entry_lines l LEFT JOIN chart_of_accounts a ON a.account_id=l.account_id AND a.company_id=NEW.company_id
      WHERE l.journal_entry_id=NEW.journal_entry_id AND (a.account_id IS NULL OR a.is_active<>1 OR a.is_deleted<>0 OR a.is_postable<>1)
    ) THEN RAISE(ABORT, 'Journal contains an inactive, missing, or non-postable account') END;
END;
CREATE TRIGGER IF NOT EXISTS trg_journal_post_insert_requires_open_period
BEFORE INSERT ON journal_entries
WHEN NEW.status = 1
BEGIN
    SELECT RAISE(ABORT, 'Journal entries must be inserted as drafts and posted after lines are added');
    SELECT CASE WHEN NEW.fiscal_period_id IS NULL
      THEN RAISE(ABORT, 'Journal entry must belong to a fiscal period before posting') END;
    SELECT CASE WHEN NOT EXISTS (
      SELECT 1 FROM fiscal_periods fp JOIN fiscal_years fy ON fy.fiscal_year_id=fp.fiscal_year_id
      WHERE fp.fiscal_period_id=NEW.fiscal_period_id AND fp.company_id=NEW.company_id
        AND NEW.entry_date BETWEEN fp.start_date AND fp.end_date AND fp.status='OPEN' AND fy.is_closed=0
    ) THEN RAISE(ABORT, 'Fiscal period is closed or does not match journal date') END;
    SELECT CASE WHEN EXISTS (
      SELECT 1 FROM journal_entry_lines l LEFT JOIN chart_of_accounts a ON a.account_id=l.account_id AND a.company_id=NEW.company_id
      WHERE l.journal_entry_id=NEW.journal_entry_id AND (a.account_id IS NULL OR a.is_active<>1 OR a.is_deleted<>0 OR a.is_postable<>1)
    ) THEN RAISE(ABORT, 'Journal contains an inactive, missing, or non-postable account') END;
END;

CREATE TRIGGER IF NOT EXISTS trg_prevent_period_reopen
BEFORE UPDATE OF status ON fiscal_periods
WHEN (OLD.status='LOCKED' AND NEW.status<>'LOCKED') OR (OLD.status='CLOSED' AND NEW.status='OPEN')
BEGIN
    SELECT RAISE(ABORT, 'Closed or locked fiscal periods cannot be reopened through direct database updates');
END;
CREATE TRIGGER IF NOT EXISTS trg_prevent_year_reopen
BEFORE UPDATE OF is_closed ON fiscal_years
WHEN OLD.is_closed=1 AND NEW.is_closed=0
BEGIN
    SELECT RAISE(ABORT, 'Closed fiscal years cannot be reopened through direct database updates');
END;
-- @shoutech-migration 010_journal_header_metadata.sql 4B3FAA66B4C7F06B818997D1473E5AC9249B9F9986158F02311EB0C49A49B7D2 A99473F0CD9D493EF062E5CB19A1FA3BAE93FBB81F0F5925AACF4F69E709A03B A99473F0CD9D493EF062E5CB19A1FA3BAE93FBB81F0F5925AACF4F69E709A03B A99473F0CD9D493EF062E5CB19A1FA3BAE93FBB81F0F5925AACF4F69E709A03B
-- Persist the complete journal header entered by the journal window.
ALTER TABLE journal_entries ADD COLUMN reference_number TEXT NULL;
ALTER TABLE journal_entries ADD COLUMN currency_code TEXT NOT NULL DEFAULT 'SAR';
ALTER TABLE journal_entries ADD COLUMN exchange_rate NUMERIC NOT NULL DEFAULT 1 CHECK (exchange_rate > 0);
-- @shoutech-migration 011_journal_document_number.sql 9E86C739F1A52414AB448DC6BBED294BE89396BFEEDC821D00E7843229D48A68 BB7AD1CF1A57A2609DC99D4FD76B2C4A5CDA06179BE15D50A5CC99591C78B5E7 BB7AD1CF1A57A2609DC99D4FD76B2C4A5CDA06179BE15D50A5CC99591C78B5E7 BB7AD1CF1A57A2609DC99D4FD76B2C4A5CDA06179BE15D50A5CC99591C78B5E7
-- Preserve the visible journal document number separately from the external reference.
ALTER TABLE journal_entries ADD COLUMN document_number TEXT NULL;
-- @shoutech-migration 012_accounting_accounts.sql 047143C649FB68E1A4E3B5B0D24C7123E014E7643AEE694559CCBA6A0554A234 E301BDB3174730447E5D5CF2551A83447AC238EDE3C21DE8241C05A458C552AC E301BDB3174730447E5D5CF2551A83447AC238EDE3C21DE8241C05A458C552AC E301BDB3174730447E5D5CF2551A83447AC238EDE3C21DE8241C05A458C552AC
-- Chart of accounts schema is owned by DBA migrations.
        CREATE TABLE IF NOT EXISTS accounts (
            account_id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
            company_id TEXT NOT NULL DEFAULT '',
            account_code TEXT NOT NULL,
            parent_code TEXT,
            name_ar TEXT NOT NULL,
            name_en TEXT NOT NULL DEFAULT '',
            posting_mode TEXT NOT NULL DEFAULT 'قابل للترحيل',
            status TEXT NOT NULL DEFAULT 'فعال',
            risk TEXT NOT NULL DEFAULT 'منخفض',
            cost_center TEXT NOT NULL DEFAULT 'غير محدد',
            allow_reconcile INTEGER NOT NULL DEFAULT 0,
            taxable INTEGER NOT NULL DEFAULT 0,
            foreign_currency INTEGER NOT NULL DEFAULT 0,
            cost_required INTEGER NOT NULL DEFAULT 0,
            budget INTEGER NOT NULL DEFAULT 0,
            is_default INTEGER NOT NULL DEFAULT 0,
            tax_rate NUMERIC NOT NULL DEFAULT 0,
            description TEXT NOT NULL DEFAULT '',
            balance NUMERIC NOT NULL DEFAULT 0,
            debit NUMERIC NOT NULL DEFAULT 0,
            credit NUMERIC NOT NULL DEFAULT 0,
            is_deleted INTEGER NOT NULL DEFAULT 0,
            created_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
            updated_at TEXT,
            UNIQUE(company_id, account_code)
        );
        CREATE INDEX IF NOT EXISTS ix_accounts_parent ON accounts(company_id, parent_code, account_code);
        CREATE INDEX IF NOT EXISTS ix_accounts_code ON accounts(company_id, account_code);
-- @if-column-missing accounts.deleted_at
ALTER TABLE accounts ADD COLUMN deleted_at TEXT;
-- @if-column-missing accounts.deleted_by
ALTER TABLE accounts ADD COLUMN deleted_by TEXT;
-- @shoutech-migration 012_journal_header_fields.sql 5DC40CA13E5ED56DF5DCA56C0DFB663B08482AC43C9A51F67F415986DDFE0C53 9EE1E79595A613F213A16A76B975E9CCECA4B86E8A31C6C394C822DE1BC43682 9EE1E79595A613F213A16A76B975E9CCECA4B86E8A31C6C394C822DE1BC43682 9EE1E79595A613F213A16A76B975E9CCECA4B86E8A31C6C394C822DE1BC43682
-- Persist the journal header fields already accepted by the domain and UI.
-- Defaults preserve compatibility with existing journal entries.
-- @if-column-missing journal_entries.reference_number
ALTER TABLE journal_entries ADD COLUMN reference_number TEXT NULL;
-- @if-column-missing journal_entries.currency_code
ALTER TABLE journal_entries ADD COLUMN currency_code TEXT NOT NULL DEFAULT 'SAR' CHECK (length(trim(currency_code)) = 3);
-- @if-column-missing journal_entries.exchange_rate
ALTER TABLE journal_entries ADD COLUMN exchange_rate NUMERIC NOT NULL DEFAULT 1 CHECK (exchange_rate > 0);
-- @shoutech-migration 013_journal_document_number_unique.sql 78149CB9710C500E94B47F4F6BF5B63DB91B464AF19F9D2844D668260217B787 FB0E062A96107C975A4EE6F858DDDE850D99F2497909920A57FEB71CA6A9214B FB0E062A96107C975A4EE6F858DDDE850D99F2497909920A57FEB71CA6A9214B FB0E062A96107C975A4EE6F858DDDE850D99F2497909920A57FEB71CA6A9214B
-- Prevent duplicate visible journal numbers within a company while permitting legacy nulls.
CREATE UNIQUE INDEX IF NOT EXISTS ux_journal_entries_company_document_number
    ON journal_entries(company_id, document_number)
    WHERE document_number IS NOT NULL AND length(trim(document_number)) > 0;
-- @shoutech-migration 026_projects.sql 33D69C5750BDB260B3457063DA44B4A36046CF2D8281C056C3836EB9199CF4E6 B93EC17BC1348893234860789451DA5934B34060825A6682524D0C91E3419FA9 B93EC17BC1348893234860789451DA5934B34060825A6682524D0C91E3419FA9 B93EC17BC1348893234860789451DA5934B34060825A6682524D0C91E3419FA9
-- Owns the Projects module (projects + project tasks). Dates are stored as
-- ISO text (yyyy-MM-dd) on both providers, matching the commercial-document
-- convention used by the provider-neutral repositories.
-- Runtime services must not create tables.

CREATE TABLE IF NOT EXISTS projects (
    project_id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    project_code TEXT NOT NULL,
    project_name TEXT NOT NULL,
    customer_id INTEGER,
    customer_name TEXT,
    status TEXT NOT NULL DEFAULT 'Planned'
        CHECK (status IN ('Planned','Active','OnHold','Completed','Cancelled')),
    start_date TEXT,
    end_date TEXT,
    budget NUMERIC NOT NULL DEFAULT 0 CHECK (budget >= 0),
    notes TEXT,
    is_deleted INTEGER NOT NULL DEFAULT 0,
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    updated_by TEXT,
    updated_at TEXT
);

CREATE UNIQUE INDEX IF NOT EXISTS ux_projects_company_code
    ON projects(company_id, project_code) WHERE is_deleted = 0;

CREATE TABLE IF NOT EXISTS project_tasks (
    task_id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    project_id TEXT NOT NULL REFERENCES projects(project_id),
    task_name TEXT NOT NULL,
    status TEXT NOT NULL DEFAULT 'ToDo'
        CHECK (status IN ('ToDo','InProgress','Done')),
    due_date TEXT,
    assigned_to TEXT,
    notes TEXT,
    is_deleted INTEGER NOT NULL DEFAULT 0,
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    updated_by TEXT,
    updated_at TEXT
);

CREATE INDEX IF NOT EXISTS ix_project_tasks_project
    ON project_tasks(company_id, project_id);
-- @shoutech-migration 027_fixed_assets.sql C6F792ABDB6A631165EF7B4E9F44C1CDD758DC1FABC5884A71308066657883E2 AD958DA371F5F11FD532E05EAA33530AFC6C1DED4C6D692F400C3F2E59752B3A AD958DA371F5F11FD532E05EAA33530AFC6C1DED4C6D692F400C3F2E59752B3A AD958DA371F5F11FD532E05EAA33530AFC6C1DED4C6D692F400C3F2E59752B3A
-- Owns the Fixed Assets register. Depreciation schedules are computed by the
-- application service from cost / salvage / useful life; only the register
-- itself is stored. Runtime services must not create tables.

CREATE TABLE IF NOT EXISTS fixed_assets (
    asset_id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    asset_code TEXT NOT NULL,
    asset_name TEXT NOT NULL,
    class_code TEXT,
    purchase_date TEXT NOT NULL,
    cost NUMERIC NOT NULL CHECK (cost >= 0),
    salvage_value NUMERIC NOT NULL DEFAULT 0 CHECK (salvage_value >= 0),
    useful_life_years INTEGER NOT NULL CHECK (useful_life_years > 0),
    depreciation_method TEXT NOT NULL DEFAULT 'StraightLine'
        CHECK (depreciation_method IN ('StraightLine','DecliningBalance')),
    location TEXT,
    status TEXT NOT NULL DEFAULT 'Active'
        CHECK (status IN ('Active','Disposed','FullyDepreciated')),
    notes TEXT,
    is_deleted INTEGER NOT NULL DEFAULT 0,
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    updated_by TEXT,
    updated_at TEXT
);

CREATE UNIQUE INDEX IF NOT EXISTS ux_fixed_assets_company_code
    ON fixed_assets(company_id, asset_code) WHERE is_deleted = 0;
-- @shoutech-migration 030_english_only_seed_cleanup.sql 7C3741CD7770F26BCCDC7C072BE21483FDD0564D72A5E72C17C9447165535479 A9DA39F29621EAFC6610D17109A51BE198A2D45A8991DB51CCBD742487968FBB A9DA39F29621EAFC6610D17109A51BE198A2D45A8991DB51CCBD742487968FBB A9DA39F29621EAFC6610D17109A51BE198A2D45A8991DB51CCBD742487968FBB
-- ============================================================================
-- 030 - English-only seed cleanup (SQLite)
--
-- Applied migrations are immutable (SHA-256 checksums are enforced by the
-- migrator), so the Arabic seed values written by 004/012/028 are normalized
-- here instead of editing those files:
--   * permission_groups.name_ar and permissions.name_ar now carry the
--     canonical English text (the name_ar columns are kept, not dropped).
--   * permissions.description: the seeded Arabic generic text becomes
--     "Operational permission within the <Group> section".
--   * accounts: Arabic enum-like stored values (posting_mode, status, risk,
--     cost_center) become the canonical English tokens the application uses,
--     and the column defaults change to English via a table rebuild.
--   * Legacy Arabic stock movement type values become "Opening Stock" (the
--     export classification no longer matches Arabic text).
-- The legacy Arabic literals are written as Unicode code points (char() /
-- U&'...') so this file itself stays English-only. User-entered data (e.g.
-- accounts.name_ar values typed by users) is not touched.
-- ============================================================================

-- ---- Permission catalog -----------------------------------------------------
UPDATE permission_groups SET name_ar = name_en;

UPDATE permissions SET name_ar = name_en;

UPDATE permissions
SET description = 'Operational permission within the ' ||
    COALESCE((SELECT name_en FROM permission_groups
              WHERE permission_groups.group_code = permissions.group_code), 'System') ||
    ' section'
WHERE description LIKE char(1589,1604,1575,1581,1610,1577,32,1578,1588,1594,1610,1604,1610,1577,32,1590,1605,1606,32,1602,1587,1605,32) || '%';

UPDATE permissions
SET description = 'Manage user permissions'
WHERE permission_code = 'SYS.PERMISSIONS.MANAGE';

-- ---- Accounts: normalize stored enum values ---------------------------------
UPDATE accounts SET posting_mode = 'Postable'    WHERE posting_mode = char(1602,1575,1576,1604,32,1604,1604,1578,1585,1581,1610,1604);
UPDATE accounts SET posting_mode = 'Summary'     WHERE posting_mode = char(1578,1580,1605,1610,1593,1610);
UPDATE accounts SET status       = 'Active'      WHERE status = char(1601,1593,1575,1604);
UPDATE accounts SET status       = 'Disabled'    WHERE status = char(1605,1593,1591,1604);
UPDATE accounts SET risk         = 'Low'         WHERE risk = char(1605,1606,1582,1601,1590);
UPDATE accounts SET risk         = 'Medium'      WHERE risk = char(1605,1578,1608,1587,1591);
UPDATE accounts SET risk         = 'High'        WHERE risk = char(1593,1575,1604,1610);
UPDATE accounts SET cost_center  = 'Unspecified' WHERE cost_center = char(1594,1610,1585,32,1605,1581,1583,1583);
UPDATE accounts SET cost_center  = 'Required'    WHERE cost_center = char(1573,1604,1586,1575,1605,1610);
UPDATE accounts SET cost_center  = 'Optional'    WHERE cost_center = char(1575,1582,1578,1610,1575,1585,1610);

-- ---- Accounts: English column defaults (SQLite table rebuild) ---------------
CREATE TABLE accounts_new (
    account_id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
    company_id TEXT NOT NULL DEFAULT '',
    account_code TEXT NOT NULL,
    parent_code TEXT,
    name_ar TEXT NOT NULL,
    name_en TEXT NOT NULL DEFAULT '',
    posting_mode TEXT NOT NULL DEFAULT 'Postable',
    status TEXT NOT NULL DEFAULT 'Active',
    risk TEXT NOT NULL DEFAULT 'Low',
    cost_center TEXT NOT NULL DEFAULT 'Unspecified',
    allow_reconcile INTEGER NOT NULL DEFAULT 0,
    taxable INTEGER NOT NULL DEFAULT 0,
    foreign_currency INTEGER NOT NULL DEFAULT 0,
    cost_required INTEGER NOT NULL DEFAULT 0,
    budget INTEGER NOT NULL DEFAULT 0,
    is_default INTEGER NOT NULL DEFAULT 0,
    tax_rate NUMERIC NOT NULL DEFAULT 0,
    description TEXT NOT NULL DEFAULT '',
    balance NUMERIC NOT NULL DEFAULT 0,
    debit NUMERIC NOT NULL DEFAULT 0,
    credit NUMERIC NOT NULL DEFAULT 0,
    is_deleted INTEGER NOT NULL DEFAULT 0,
    created_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    updated_at TEXT,
    deleted_at TEXT,
    deleted_by TEXT,
    UNIQUE(company_id, account_code)
);

INSERT INTO accounts_new (
    account_id, company_id, account_code, parent_code, name_ar, name_en,
    posting_mode, status, risk, cost_center, allow_reconcile, taxable,
    foreign_currency, cost_required, budget, is_default, tax_rate, description,
    balance, debit, credit, is_deleted, created_at, updated_at, deleted_at, deleted_by)
SELECT
    account_id, company_id, account_code, parent_code, name_ar, name_en,
    posting_mode, status, risk, cost_center, allow_reconcile, taxable,
    foreign_currency, cost_required, budget, is_default, tax_rate, description,
    balance, debit, credit, is_deleted, created_at, updated_at, deleted_at, deleted_by
FROM accounts;

DROP TABLE accounts;
ALTER TABLE accounts_new RENAME TO accounts;

CREATE INDEX IF NOT EXISTS ix_accounts_parent ON accounts(company_id, parent_code, account_code);
CREATE INDEX IF NOT EXISTS ix_accounts_code ON accounts(company_id, account_code);

-- ---- Legacy stock movement types ---------------------------------------------
UPDATE stock_movements SET movement_type = 'Opening Stock'
WHERE movement_type LIKE '%' || char(1575,1601,1578,1578,1575,1581) || '%' OR movement_type LIKE '%' || char(1571,1608,1604) || '%';

UPDATE item_stock_movements SET movement_type = 'Opening Stock'
WHERE movement_type LIKE '%' || char(1575,1601,1578,1578,1575,1581) || '%' OR movement_type LIKE '%' || char(1571,1608,1604) || '%';
-- @shoutech-migration 052_posting_completeness.sql 7BC27FF068FB62EA20F0B31126B94B36F45EA467649F02A884512EA173CB2E02 A92462145DE93868D11BFE45A6053201E2AB92F3657A6D60575EE9BC5FB19001 A92462145DE93868D11BFE45A6053201E2AB92F3657A6D60575EE9BC5FB19001 A92462145DE93868D11BFE45A6053201E2AB92F3657A6D60575EE9BC5FB19001
-- Posting completeness (Phase A2):
-- 1) journal_line_cost_splits: the applied cost-center distribution of every
--    posted journal line, written by JournalRepository inside the posting
--    transaction. One row per (line, target cost center): when a line's cost
--    center has an active allocation (migration 031), the line amount is
--    split across the allocation targets by percentage; otherwise the line
--    maps 100% to its own leaf cost center. The SQLite table declares no
--    FKs (the party_ledger convention on this provider); the PostgreSQL
--    counterpart declares uuid FKs. The integrity of the rows themselves
--    is enforced by the posting transaction that writes them.
-- 2) journal_audit_events: allow event_type 4 (draft updated) alongside
--    1 (created), 2 (posted), 3 (reversed). SQLite cannot alter a CHECK
--    constraint in place, so the table is rebuilt preserving every row.
-- Runtime services must not create tables.

CREATE TABLE IF NOT EXISTS journal_line_cost_splits (
    id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    journal_entry_id TEXT NOT NULL,
    line_number INTEGER NOT NULL,
    cost_center_id TEXT NOT NULL,
    cost_center_code TEXT NOT NULL,
    percentage REAL NOT NULL,
    debit_amount NUMERIC NOT NULL DEFAULT 0,
    credit_amount NUMERIC NOT NULL DEFAULT 0,
    created_at TEXT NOT NULL DEFAULT (datetime('now'))
);

CREATE INDEX IF NOT EXISTS ix_journal_line_cost_splits_entry
    ON journal_line_cost_splits(journal_entry_id, line_number);

CREATE INDEX IF NOT EXISTS ix_journal_line_cost_splits_center
    ON journal_line_cost_splits(company_id, cost_center_id);

CREATE TABLE journal_audit_events_new (
    journal_audit_event_id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
    journal_entry_id TEXT NOT NULL,
    event_type INTEGER NOT NULL CHECK (event_type IN (1, 2, 3, 4)),
    actor TEXT NOT NULL,
    event_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    details TEXT,
    FOREIGN KEY(journal_entry_id) REFERENCES journal_entries(journal_entry_id)
);

INSERT INTO journal_audit_events_new
    (journal_audit_event_id, journal_entry_id, event_type, actor, event_at, details)
SELECT journal_audit_event_id, journal_entry_id, event_type, actor, event_at, details
FROM journal_audit_events;

DROP TABLE journal_audit_events;

ALTER TABLE journal_audit_events_new RENAME TO journal_audit_events;

CREATE INDEX IF NOT EXISTS ix_journal_audit_events_entry_time
    ON journal_audit_events(journal_entry_id, event_at, journal_audit_event_id);
-- @shoutech-migration 055_budgets.sql AB56937BECAD32F458E3477D77CEFD3869148AA5D6FFAB6E6B6B28E4161F0069 6D074CB14620989F6F0DF345BFE845E6C04A458D2B85931C82900A30EC12C74F 6D074CB14620989F6F0DF345BFE845E6C04A458D2B85931C82900A30EC12C74F 6D074CB14620989F6F0DF345BFE845E6C04A458D2B85931C82900A30EC12C74F
-- ============================================================================
-- 055 - Budgets (SQLite)
--
-- Phase B design section 3 (migration 055): budgets live in the JOURNAL
-- world (Guid company id, journal_entry_lines, journal_line_cost_splits),
-- because that is where actuals and the posting guard belong.
--
--   * budgets: one budget per (company, fiscal year): what it is against
--     (CostCenter / Account / Project, owner decision BG3 includes
--     Project), its lifecycle status (Draft / Active / Closed - only
--     Active budgets are enforced, the ERPNext rule), and the control
--     action per horizon (action_annual / action_monthly, each
--     Stop / Warn / Ignore - the ERPNext control matrix). These
--     per-budget actions ARE the enforcement mode; the design specifies
--     no separate company-level mode switch.
--   * budget_lines: one row per (account x cost center x project) with
--     the annual amount. account_code is a snapshot for reporting.
--     cost_center_id references cost_centers.id (031); project_id
--     references projects.project_id (026); account_id references the
--     canonical chart_of_accounts.account_id (009/059).
--   * budget_period_amounts: the monthly distribution of a line
--     (period_no 1-12 within the budget's fiscal year). NO rows for a
--     line means the annual amount is split equally across the year;
--     when rows exist they are authoritative (the service layer keeps
--     their sum equal to the line's annual amount).
--   * budget_control_events: every Warn and Block the BudgetGuard
--     produces (design: every warn, block and override is auditable;
--     owner decision BG1 = no override in v1, so no Overridden rows
--     exist yet - the action_taken vocabulary reserves the value).
--
-- GROUND-TRUTH ADAPTATIONS vs the design text (documented in
-- docs/BUILD_PHASEB_055.md):
--   * fiscal_year_id is INTEGER here (BIGINT on PostgreSQL): that is
--     the real primary-key type of fiscal_years on both providers
--     (001/002), not TEXT as the design sketch wrote.
--   * The accounts.budget opt-in flag lives on the CANONICAL chart
--     (chart_of_accounts.budget, migration 059) since step 2 dropped
--     the legacy accounts table. BudgetGuard enforces only lines whose
--     account carries the flag; BudgetService sets the flag
--     transactionally when an account gains a budget line, so the flag
--     is the designed opt-in marker and never a silent trap.
--
-- NUMBERING NOTE: like 053/054, this file sorts before the
-- already-shipped 059-064 files; the migrator applies pending
-- migrations in filename order and skips by checksum. 055 depends on
-- 001/009 (fiscal years, chart), 026 (projects), 031 (cost centers),
-- 052 (cost splits) and 002-004 (roles/permissions) objects, never on
-- 059-064-only objects (chart_of_accounts.budget arrives with 059; the
-- guard reads it defensively so a pre-059 database simply enforces
-- nothing until unified).
--
-- Idempotent: table/index creation is IF NOT EXISTS, permission seeds
-- are INSERT OR IGNORE + UPDATE, and the checksum ledger skips a
-- re-run.
-- ============================================================================

-- ---- Budget headers ---------------------------------------------------------
CREATE TABLE IF NOT EXISTS budgets (
    budget_id TEXT NOT NULL PRIMARY KEY,
    company_id TEXT NOT NULL,
    fiscal_year_id INTEGER NOT NULL,
    name TEXT NOT NULL,
    budget_against TEXT NOT NULL DEFAULT 'CostCenter'
        CHECK (budget_against IN ('CostCenter','Account','Project')),
    status TEXT NOT NULL DEFAULT 'Draft'
        CHECK (status IN ('Draft','Active','Closed')),
    action_annual TEXT NOT NULL DEFAULT 'Stop'
        CHECK (action_annual IN ('Stop','Warn','Ignore')),
    action_monthly TEXT NOT NULL DEFAULT 'Warn'
        CHECK (action_monthly IN ('Stop','Warn','Ignore')),
    notes TEXT,
    is_deleted INTEGER NOT NULL DEFAULT 0,
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    updated_at TEXT,
    created_by TEXT,
    updated_by TEXT
);
CREATE INDEX IF NOT EXISTS ix_budgets_company_year_status
    ON budgets(company_id, fiscal_year_id, status)
    WHERE is_deleted = 0;

-- ---- Budget lines -------------------------------------------------------------
CREATE TABLE IF NOT EXISTS budget_lines (
    budget_line_id TEXT NOT NULL PRIMARY KEY,
    budget_id TEXT NOT NULL,
    account_id TEXT NOT NULL,
    account_code TEXT NOT NULL,
    cost_center_id TEXT,
    project_id TEXT,
    annual_amount NUMERIC NOT NULL DEFAULT 0 CHECK (annual_amount >= 0),
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    updated_at TEXT
);
CREATE INDEX IF NOT EXISTS ix_budget_lines_budget
    ON budget_lines(budget_id);
CREATE INDEX IF NOT EXISTS ix_budget_lines_account
    ON budget_lines(account_id);
-- One line per (budget, account, dimension): NULL dimensions are folded
-- to '' so the unique index actually binds (plain UNIQUE treats NULLs
-- as distinct on both providers).
CREATE UNIQUE INDEX IF NOT EXISTS ux_budget_lines_dimension
    ON budget_lines(budget_id, account_id,
                    COALESCE(cost_center_id, ''), COALESCE(project_id, ''));

-- ---- Monthly distribution -------------------------------------------------------
CREATE TABLE IF NOT EXISTS budget_period_amounts (
    budget_line_id TEXT NOT NULL,
    period_no INTEGER NOT NULL CHECK (period_no BETWEEN 1 AND 12),
    amount NUMERIC NOT NULL DEFAULT 0 CHECK (amount >= 0),
    PRIMARY KEY (budget_line_id, period_no)
);

-- ---- Control events (audit of every Warn / Block) --------------------------------
CREATE TABLE IF NOT EXISTS budget_control_events (
    event_id TEXT NOT NULL PRIMARY KEY,
    company_id TEXT NOT NULL,
    budget_id TEXT NOT NULL,
    budget_line_id TEXT NOT NULL,
    journal_entry_id TEXT,
    action_taken TEXT NOT NULL CHECK (action_taken IN ('Warned','Blocked','Overridden')),
    horizon TEXT NOT NULL CHECK (horizon IN ('Annual','Monthly')),
    budget_amount NUMERIC NOT NULL DEFAULT 0,
    actual_amount NUMERIC NOT NULL DEFAULT 0,
    overage_amount NUMERIC NOT NULL DEFAULT 0,
    actor TEXT,
    reason TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now'))
);
CREATE INDEX IF NOT EXISTS ix_budget_control_events_budget
    ON budget_control_events(company_id, budget_id, created_at);
CREATE INDEX IF NOT EXISTS ix_budget_control_events_entry
    ON budget_control_events(journal_entry_id);

-- ---- Permissions (028/038/053/054 pattern) ----------------------------------------
INSERT OR IGNORE INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('ACC.BUDGET.VIEW','Accounting Budget - View','ACCOUNTING','BUDGET','VIEW','Accounting Budget - View','Accounting Budget - View','View budgets and budget-vs-actual variance (Phase B 055)',346,0);
UPDATE permissions SET group_code='ACCOUNTING',feature_code='BUDGET',operation_code='VIEW',name_ar='Accounting Budget - View',name_en='Accounting Budget - View',display_order=346,is_sensitive=0 WHERE permission_code='ACC.BUDGET.VIEW';
INSERT OR IGNORE INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('ACC.BUDGET.EDIT','Accounting Budget - Edit','ACCOUNTING','BUDGET','EDIT','Accounting Budget - Edit','Accounting Budget - Edit','Create and edit budget definitions, lines and monthly distributions (Phase B 055)',347,0);
UPDATE permissions SET group_code='ACCOUNTING',feature_code='BUDGET',operation_code='EDIT',name_ar='Accounting Budget - Edit',name_en='Accounting Budget - Edit',display_order=347,is_sensitive=0 WHERE permission_code='ACC.BUDGET.EDIT';
INSERT OR IGNORE INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('ACC.BUDGET.ACTIVATE','Accounting Budget - Activate','ACCOUNTING','BUDGET','ACTIVATE','Accounting Budget - Activate','Accounting Budget - Activate','Activate or close a budget so the posting guard enforces it (Phase B 055)',348,1);
UPDATE permissions SET group_code='ACCOUNTING',feature_code='BUDGET',operation_code='ACTIVATE',name_ar='Accounting Budget - Activate',name_en='Accounting Budget - Activate',display_order=348,is_sensitive=1 WHERE permission_code='ACC.BUDGET.ACTIVATE';

INSERT OR IGNORE INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code = 'ROLE_ADMINISTRATOR' AND r.is_active = 1 AND p.is_active = 1 AND p.permission_code IN ('ACC.BUDGET.VIEW','ACC.BUDGET.EDIT','ACC.BUDGET.ACTIVATE');
INSERT OR IGNORE INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code = 'ROLE_USER' AND r.is_active = 1 AND p.is_active = 1 AND p.permission_code IN ('ACC.BUDGET.VIEW','ACC.BUDGET.EDIT');
INSERT OR IGNORE INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code = 'ROLE_VIEWER' AND r.is_active = 1 AND p.is_active = 1 AND p.permission_code IN ('ACC.BUDGET.VIEW');
-- @shoutech-migration 059_coa_unification.sql 4223A80DE4AE14315AE91591451BCC8156F2DB4AD08EB7A444373F515D303E32 BFACDA4FABFDE227A112A7D4E22EC149FB5E04EE03AA5BE2A64418132D09C03D BFACDA4FABFDE227A112A7D4E22EC149FB5E04EE03AA5BE2A64418132D09C03D BFACDA4FABFDE227A112A7D4E22EC149FB5E04EE03AA5BE2A64418132D09C03D
-- ============================================================================
-- 059 - Chart-of-accounts unification (SQLite)
--
-- Fix Phase Step 2 (sweep defects J-1/C-1, C-2, C-3, R-1, R-2): the product
-- had TWO charts of accounts with no sync:
--   * accounts          (migration 012): INTEGER id, company_id = company
--     CODE, written by company creation / CoaWin / AccCard, with cached
--     balance/debit/credit columns nothing maintained.
--   * chart_of_accounts (migration 009): Guid id, company_id = company Guid,
--     read by JournalRepository, the posting triggers, ChequeRepository and
--     MasterCardRepository; journal_entry_lines.account_id points HERE.
--
-- chart_of_accounts is the canonical store from this migration on:
--   * posted history (journal_entry_lines) already references its Guids, so
--     unifying here rewrites NO journal history;
--   * it carries the disciplined schema (account_type, boolean flags,
--     foreign keys to companies and to its own parent);
--   * the UI-only attributes of accounts are carried over as extension
--     columns below, so no card field is lost.
--
-- Data mapping (explicit):
--   * company: accounts.company_id holds the company CODE; the canonical
--     company key is companies.company_id (Guid), resolved through the
--     companies row (company_code match, or an already-Guid company_id).
--     Accounts rows whose company cannot be resolved belong to no company
--     and are NOT migrated (the journal could never reference them).
--   * identity: rows already in chart_of_accounts KEEP their account_id, so
--     every existing journal_entry_lines reference keeps pointing at the
--     same account. Rows that exist only in accounts receive a fresh Guid.
--   * conflicts (same company + code in both stores): the chart row keeps
--     its identity and account_type; descriptive fields, flags, posting
--     mode and status are taken from accounts (the store the user actually
--     maintained through the UI); is_deleted is set if either store had it.
--   * account_type for accounts-only rows is derived from the code root,
--     matching the seed chart's numbering (1 Assets, 2 Liabilities,
--     3 Equity, 5 Revenue; 4 Purchases and 6 Expenses are EXPENSE-nature).
--   * parent: parent_account_id is resolved from accounts.parent_code
--     AFTER all rows exist, so insert order cannot break the link.
--   * the cached accounts.balance/debit/credit values are NOT carried over:
--     they were never maintained (C-2). Balances are computed from posted
--     journal_entry_lines from now on.
--
-- The legacy accounts table is dropped at the end: exactly one writer path
-- and one reader path remain. Fiscal periods are backfilled for fiscal
-- years that have none (009 only seeded years existing at ITS run time),
-- so a company created by the app can actually post a journal.
-- ============================================================================

-- ---- Canonical store: UI extension columns --------------------------------
-- @if-column-missing chart_of_accounts.name_ar
ALTER TABLE chart_of_accounts ADD COLUMN name_ar TEXT;
-- @if-column-missing chart_of_accounts.risk
ALTER TABLE chart_of_accounts ADD COLUMN risk TEXT NOT NULL DEFAULT 'Low';
-- @if-column-missing chart_of_accounts.cost_center_mode
ALTER TABLE chart_of_accounts ADD COLUMN cost_center_mode TEXT NOT NULL DEFAULT 'Unspecified';
-- @if-column-missing chart_of_accounts.allow_reconcile
ALTER TABLE chart_of_accounts ADD COLUMN allow_reconcile INTEGER NOT NULL DEFAULT 0;
-- @if-column-missing chart_of_accounts.taxable
ALTER TABLE chart_of_accounts ADD COLUMN taxable INTEGER NOT NULL DEFAULT 0;
-- @if-column-missing chart_of_accounts.foreign_currency
ALTER TABLE chart_of_accounts ADD COLUMN foreign_currency INTEGER NOT NULL DEFAULT 0;
-- @if-column-missing chart_of_accounts.cost_required
ALTER TABLE chart_of_accounts ADD COLUMN cost_required INTEGER NOT NULL DEFAULT 0;
-- @if-column-missing chart_of_accounts.budget
ALTER TABLE chart_of_accounts ADD COLUMN budget INTEGER NOT NULL DEFAULT 0;
-- @if-column-missing chart_of_accounts.is_default
ALTER TABLE chart_of_accounts ADD COLUMN is_default INTEGER NOT NULL DEFAULT 0;
-- @if-column-missing chart_of_accounts.tax_rate
ALTER TABLE chart_of_accounts ADD COLUMN tax_rate NUMERIC NOT NULL DEFAULT 0;
-- @if-column-missing chart_of_accounts.description
ALTER TABLE chart_of_accounts ADD COLUMN description TEXT NOT NULL DEFAULT '';
-- @if-column-missing chart_of_accounts.updated_at
ALTER TABLE chart_of_accounts ADD COLUMN updated_at TEXT;
-- @if-column-missing chart_of_accounts.deleted_at
ALTER TABLE chart_of_accounts ADD COLUMN deleted_at TEXT;
-- @if-column-missing chart_of_accounts.deleted_by
ALTER TABLE chart_of_accounts ADD COLUMN deleted_by TEXT;

-- Existing canonical rows: the single account_name is the best Arabic-name
-- source available until a user edits the card.
UPDATE chart_of_accounts SET name_ar = account_name WHERE name_ar IS NULL OR name_ar = '';

-- ---- Merge: enrich canonical rows that also exist in accounts -------------
UPDATE chart_of_accounts
SET name_ar = (SELECT a.name_ar FROM accounts a
               WHERE a.account_code = chart_of_accounts.account_code
                 AND (SELECT c.company_id FROM companies c
                      WHERE c.company_code = a.company_id OR c.company_id = a.company_id
                      LIMIT 1) = chart_of_accounts.company_id),
    account_name = COALESCE((SELECT NULLIF(a.name_en, '') FROM accounts a
               WHERE a.account_code = chart_of_accounts.account_code
                 AND (SELECT c.company_id FROM companies c
                      WHERE c.company_code = a.company_id OR c.company_id = a.company_id
                      LIMIT 1) = chart_of_accounts.company_id), account_name),
    is_postable = (SELECT CASE WHEN a.posting_mode = 'Summary' THEN 0 ELSE 1 END FROM accounts a
               WHERE a.account_code = chart_of_accounts.account_code
                 AND (SELECT c.company_id FROM companies c
                      WHERE c.company_code = a.company_id OR c.company_id = a.company_id
                      LIMIT 1) = chart_of_accounts.company_id),
    is_active = (SELECT CASE WHEN a.status = 'Disabled' THEN 0 ELSE 1 END FROM accounts a
               WHERE a.account_code = chart_of_accounts.account_code
                 AND (SELECT c.company_id FROM companies c
                      WHERE c.company_code = a.company_id OR c.company_id = a.company_id
                      LIMIT 1) = chart_of_accounts.company_id),
    is_deleted = CASE WHEN EXISTS (SELECT 1 FROM accounts a
               WHERE a.account_code = chart_of_accounts.account_code AND a.is_deleted = 1
                 AND (SELECT c.company_id FROM companies c
                      WHERE c.company_code = a.company_id OR c.company_id = a.company_id
                      LIMIT 1) = chart_of_accounts.company_id) THEN 1 ELSE is_deleted END,
    risk = (SELECT a.risk FROM accounts a
               WHERE a.account_code = chart_of_accounts.account_code
                 AND (SELECT c.company_id FROM companies c
                      WHERE c.company_code = a.company_id OR c.company_id = a.company_id
                      LIMIT 1) = chart_of_accounts.company_id),
    cost_center_mode = (SELECT a.cost_center FROM accounts a
               WHERE a.account_code = chart_of_accounts.account_code
                 AND (SELECT c.company_id FROM companies c
                      WHERE c.company_code = a.company_id OR c.company_id = a.company_id
                      LIMIT 1) = chart_of_accounts.company_id),
    allow_reconcile = (SELECT a.allow_reconcile FROM accounts a
               WHERE a.account_code = chart_of_accounts.account_code
                 AND (SELECT c.company_id FROM companies c
                      WHERE c.company_code = a.company_id OR c.company_id = a.company_id
                      LIMIT 1) = chart_of_accounts.company_id),
    taxable = (SELECT a.taxable FROM accounts a
               WHERE a.account_code = chart_of_accounts.account_code
                 AND (SELECT c.company_id FROM companies c
                      WHERE c.company_code = a.company_id OR c.company_id = a.company_id
                      LIMIT 1) = chart_of_accounts.company_id),
    foreign_currency = (SELECT a.foreign_currency FROM accounts a
               WHERE a.account_code = chart_of_accounts.account_code
                 AND (SELECT c.company_id FROM companies c
                      WHERE c.company_code = a.company_id OR c.company_id = a.company_id
                      LIMIT 1) = chart_of_accounts.company_id),
    cost_required = (SELECT a.cost_required FROM accounts a
               WHERE a.account_code = chart_of_accounts.account_code
                 AND (SELECT c.company_id FROM companies c
                      WHERE c.company_code = a.company_id OR c.company_id = a.company_id
                      LIMIT 1) = chart_of_accounts.company_id),
    budget = (SELECT a.budget FROM accounts a
               WHERE a.account_code = chart_of_accounts.account_code
                 AND (SELECT c.company_id FROM companies c
                      WHERE c.company_code = a.company_id OR c.company_id = a.company_id
                      LIMIT 1) = chart_of_accounts.company_id),
    is_default = (SELECT a.is_default FROM accounts a
               WHERE a.account_code = chart_of_accounts.account_code
                 AND (SELECT c.company_id FROM companies c
                      WHERE c.company_code = a.company_id OR c.company_id = a.company_id
                      LIMIT 1) = chart_of_accounts.company_id),
    tax_rate = (SELECT a.tax_rate FROM accounts a
               WHERE a.account_code = chart_of_accounts.account_code
                 AND (SELECT c.company_id FROM companies c
                      WHERE c.company_code = a.company_id OR c.company_id = a.company_id
                      LIMIT 1) = chart_of_accounts.company_id),
    description = (SELECT CASE WHEN COALESCE(a.description, '') <> '' THEN a.description ELSE chart_of_accounts.description END FROM accounts a
               WHERE a.account_code = chart_of_accounts.account_code
                 AND (SELECT c.company_id FROM companies c
                      WHERE c.company_code = a.company_id OR c.company_id = a.company_id
                      LIMIT 1) = chart_of_accounts.company_id),
    updated_at = (SELECT a.updated_at FROM accounts a
               WHERE a.account_code = chart_of_accounts.account_code
                 AND (SELECT c.company_id FROM companies c
                      WHERE c.company_code = a.company_id OR c.company_id = a.company_id
                      LIMIT 1) = chart_of_accounts.company_id),
    deleted_at = (SELECT a.deleted_at FROM accounts a
               WHERE a.account_code = chart_of_accounts.account_code
                 AND (SELECT c.company_id FROM companies c
                      WHERE c.company_code = a.company_id OR c.company_id = a.company_id
                      LIMIT 1) = chart_of_accounts.company_id),
    deleted_by = (SELECT a.deleted_by FROM accounts a
               WHERE a.account_code = chart_of_accounts.account_code
                 AND (SELECT c.company_id FROM companies c
                      WHERE c.company_code = a.company_id OR c.company_id = a.company_id
                      LIMIT 1) = chart_of_accounts.company_id)
WHERE EXISTS (SELECT 1 FROM accounts a
               WHERE a.account_code = chart_of_accounts.account_code
                 AND (SELECT c.company_id FROM companies c
                      WHERE c.company_code = a.company_id OR c.company_id = a.company_id
                      LIMIT 1) = chart_of_accounts.company_id);

-- ---- Merge: insert accounts-only rows into the canonical store ------------
INSERT INTO chart_of_accounts
    (account_id, company_id, account_code, account_name, name_ar, account_type,
     parent_account_id, is_postable, is_active, is_deleted,
     risk, cost_center_mode, allow_reconcile, taxable, foreign_currency,
     cost_required, budget, is_default, tax_rate, description,
     created_at, updated_at, deleted_at, deleted_by)
SELECT lower(hex(randomblob(4))) || '-' || lower(hex(randomblob(2))) || '-4' ||
       substr(lower(hex(randomblob(2))), 2) || '-a' ||
       substr(lower(hex(randomblob(2))), 2) || '-' || lower(hex(randomblob(6))),
       (SELECT c.company_id FROM companies c
        WHERE c.company_code = a.company_id OR c.company_id = a.company_id LIMIT 1),
       a.account_code,
       COALESCE(NULLIF(a.name_en, ''), a.name_ar),
       a.name_ar,
       CASE substr(a.account_code, 1, 1)
           WHEN '1' THEN 'ASSET'
           WHEN '2' THEN 'LIABILITY'
           WHEN '3' THEN 'EQUITY'
           WHEN '5' THEN 'REVENUE'
           ELSE 'EXPENSE'
       END,
       NULL,
       CASE WHEN a.posting_mode = 'Summary' THEN 0 ELSE 1 END,
       CASE WHEN a.status = 'Disabled' THEN 0 ELSE 1 END,
       a.is_deleted,
       a.risk, a.cost_center, a.allow_reconcile, a.taxable, a.foreign_currency,
       a.cost_required, a.budget, a.is_default, a.tax_rate, a.description,
       a.created_at, a.updated_at, a.deleted_at, a.deleted_by
FROM accounts a
WHERE (SELECT c.company_id FROM companies c
       WHERE c.company_code = a.company_id OR c.company_id = a.company_id LIMIT 1) IS NOT NULL
  AND NOT EXISTS (SELECT 1 FROM chart_of_accounts ch
                  WHERE ch.company_id = (SELECT c.company_id FROM companies c
                        WHERE c.company_code = a.company_id OR c.company_id = a.company_id LIMIT 1)
                    AND ch.account_code = a.account_code);

-- ---- Merge: resolve parents from accounts.parent_code ----------------------
UPDATE chart_of_accounts
SET parent_account_id = (
    SELECT p.account_id
    FROM accounts a
    JOIN chart_of_accounts p
      ON p.company_id = chart_of_accounts.company_id AND p.account_code = a.parent_code
    WHERE a.account_code = chart_of_accounts.account_code
      AND (SELECT c.company_id FROM companies c
           WHERE c.company_code = a.company_id OR c.company_id = a.company_id
           LIMIT 1) = chart_of_accounts.company_id
    LIMIT 1)
WHERE parent_account_id IS NULL
  AND EXISTS (SELECT 1 FROM accounts a
              WHERE a.account_code = chart_of_accounts.account_code
                AND a.parent_code IS NOT NULL AND a.parent_code <> ''
                AND (SELECT c.company_id FROM companies c
                     WHERE c.company_code = a.company_id OR c.company_id = a.company_id
                     LIMIT 1) = chart_of_accounts.company_id);

-- ---- Fiscal periods backfill (years with no periods cannot post) -----------
INSERT OR IGNORE INTO fiscal_periods
    (fiscal_period_id, company_id, fiscal_year_id, period_number, period_name, start_date, end_date, status)
SELECT lower(hex(randomblob(4))) || '-' || lower(hex(randomblob(2))) || '-4' ||
       substr(lower(hex(randomblob(2))), 2) || '-a' ||
       substr(lower(hex(randomblob(2))), 2) || '-' || lower(hex(randomblob(6))),
       fy.company_id, fy.fiscal_year_id, m.n + 1,
       strftime('%Y-%m', date(fy.start_date, printf('+%d months', m.n))),
       date(fy.start_date, printf('+%d months', m.n)),
       MIN(date(fy.start_date, printf('+%d months', m.n), '+1 month', '-1 day'), fy.end_date),
       'OPEN'
FROM fiscal_years fy
JOIN (SELECT 0 n UNION ALL SELECT 1 UNION ALL SELECT 2 UNION ALL SELECT 3
      UNION ALL SELECT 4 UNION ALL SELECT 5 UNION ALL SELECT 6 UNION ALL SELECT 7
      UNION ALL SELECT 8 UNION ALL SELECT 9 UNION ALL SELECT 10 UNION ALL SELECT 11
      UNION ALL SELECT 12) m
WHERE fy.is_closed = 0
  AND date(fy.start_date, printf('+%d months', m.n)) <= fy.end_date
  AND NOT EXISTS (SELECT 1 FROM fiscal_periods fp
                  WHERE fp.company_id = fy.company_id AND fp.fiscal_year_id = fy.fiscal_year_id);

-- ---- One canonical store: the legacy table goes away -----------------------
DROP TABLE IF EXISTS accounts;
-- @shoutech-migration 060_document_gl_posting.sql A10F434B93226730F1C99CADAEA6009B63367F0C690F9C79E34F1BFBDBA4104F 49E91BC0465E25C84C5ADD9A48FD3CC210BF987FFB8D63AFC29B225EDFE112FE 49E91BC0465E25C84C5ADD9A48FD3CC210BF987FFB8D63AFC29B225EDFE112FE 49E91BC0465E25C84C5ADD9A48FD3CC210BF987FFB8D63AFC29B225EDFE112FE
-- ============================================================================
-- 060 - Document GL posting link (SQLite)
--
-- Fix Phase Step 3 (sweep defect J-2): operational documents (invoices,
-- POS sales, order conversions, manufacturing completions, asset
-- depreciation) now create REAL journal entries. The entry carries its
-- source document on the header so reports, reversal and audit can trace
-- GL -> document and document -> GL without parsing document_number:
--   source_doc_type  e.g. SAL / PUR / SRT / PRT / POS / ORD-INV / MFG / AST-DEP
--   source_doc_id    document id in its own store (text: the stores mix
--                    integer doc_id and Guid ids)
--   source_doc_no    human document number at posting time
-- document_number on the entry remains the journal's own number
-- (JV-<source doc no> for document postings); journal_doc_no on the
-- document header is stamped with that same real number.
-- Idempotent: column adds are guarded by the migrator directives and the
-- index is IF NOT EXISTS; the checksum ledger also skips a re-run.
-- ============================================================================

-- @if-column-missing journal_entries.source_doc_type
ALTER TABLE journal_entries ADD COLUMN source_doc_type TEXT NULL;
-- @if-column-missing journal_entries.source_doc_id
ALTER TABLE journal_entries ADD COLUMN source_doc_id TEXT NULL;
-- @if-column-missing journal_entries.source_doc_no
ALTER TABLE journal_entries ADD COLUMN source_doc_no TEXT NULL;

CREATE INDEX IF NOT EXISTS ix_journal_entries_source_doc
    ON journal_entries(company_id, source_doc_type, source_doc_id);
-- @shoutech-migration 061_party_unification.sql AF9B8BD8A86A67D9352B487317234FD03A56799479E1679C46106C755C9A8D47 6058E79089B5D0E49CB3C108770F78E0F3B61179D9061399B2F36CC7F517B90C 6058E79089B5D0E49CB3C108770F78E0F3B61179D9061399B2F36CC7F517B90C 6058E79089B5D0E49CB3C108770F78E0F3B61179D9061399B2F36CC7F517B90C
-- ============================================================================
-- 061 - Party master unification + settlement link (SQLite)
--
-- Fix Phase Step 4 (sweep defects C-1, C-2, B-03, B-06, G-1, RP-1, L-10):
-- the product had TWO party masters with no sync:
--   * parties            (migration 031): Guid id, kind C/S, company_id =
--     company CODE, written by CstCard / PartyManagerWin / PartySearchWin.
--   * customers/suppliers (migration 050): INTEGER id, company_id = company
--     CODE, read by invoicing (TaxSvc.ResolveParty), POS, the credit guard's
--     legacy fallback, and every party report. Nothing ever wrote them from
--     the cards, so a card-created party could not be invoiced, and the card
--     balance panel resolved the ledger through the party CODE parsed as a
--     number — code "1" inherited an unrelated party's balance (C-2).
--
-- DECISION: parties (031) is the ONE canonical party master.
--   * UI gravity: every party card/directory/picker already edits it, with
--     the richer field set (groups, tax no, commercial reg, credit terms).
--   * Operational gravity is preserved WITHOUT a second store: every
--     operational reference (party_ledger.party_id, sales/purchase
--     documents.party_id, payment_allocations.party_id) is an INTEGER, so
--     the canonical row carries a stable integer identity, ledger_id,
--     assigned by this migration (legacy ids are KEPT where a legacy row
--     matches, so no ledger/document history is re-pointed at all) and by
--     MasterCardRepository on every later insert. party_ledger.party_id
--     from this migration on means parties.ledger_id, always resolved
--     through (company, kind, code) — never by parsing the code.
--   * The legacy customers/suppliers tables are DROPPED at the end: one
--     writer path, one reader path, no dual-write, no compat view that
--     could silently diverge again.
--
-- Data mapping (explicit):
--   * match: legacy row joins parties on (company_id, kind, code) among
--     live rows; the parties row keeps its Guid and gains ledger_id =
--     the legacy integer id.
--   * legacy-only rows are INSERTED into parties with a fresh Guid and
--     ledger_id = their legacy id; fields map 1:1 (customer_name_en ->
--     name_en, customer_name_ar -> name_ar, tax_number -> tax_no,
--     commercial_reg -> commercial_reg_no, ...). The legacy free-text
--     party_group has no Guid target in party_groups and is not carried
--     (it was a label, never a foreign key).
--   * parties rows with no legacy match receive a fresh ledger_id ABOVE
--     every existing identity (max of assigned ledger_ids, legacy ids and
--     party_ledger.party_id values), so a fresh id can never inherit an
--     orphan ledger balance.
--   * party_ledger.company_id namespace (B-06): rows written under the
--     company GUID (order-conversion path) are normalized to the company
--     CODE every other writer/reader uses, via the companies registry.
--   * party_ledger gains journal_entry_id: the cash-voucher settlement
--     link. JournalRepository writes it when a posted voucher carries a
--     voucher_party_links row, and the shared reversal core mirrors those
--     rows when the voucher's journal entry is reversed.
--   * voucher_party_links (new): the party a cash voucher settles, stored
--     at draft-save time (resolved ledger id snapshot + amount), consumed
--     inside the journal posting transaction.
--
-- Idempotent: column adds are guarded by the migrator directives, every
-- data statement is self-guarding (ledger_id IS NULL / NOT EXISTS), the
-- drops are IF EXISTS, and the checksum ledger skips a re-run.
-- ============================================================================

-- ---- Canonical identity + settlement link columns -------------------------
-- @if-column-missing parties.ledger_id
ALTER TABLE parties ADD COLUMN ledger_id INTEGER;
-- @if-column-missing party_ledger.journal_entry_id
ALTER TABLE party_ledger ADD COLUMN journal_entry_id TEXT;

CREATE TABLE IF NOT EXISTS voucher_party_links (
    journal_entry_id TEXT PRIMARY KEY,
    company_id TEXT NOT NULL,
    party_kind TEXT NOT NULL CHECK (party_kind IN ('C','S')),
    party_id INTEGER NOT NULL,
    party_code TEXT NOT NULL,
    doc_kind TEXT NOT NULL CHECK (doc_kind IN ('RCV','PAY')),
    doc_no TEXT NOT NULL,
    amount NUMERIC NOT NULL CHECK (amount > 0),
    currency_code TEXT NOT NULL DEFAULT 'SAR',
    created_by TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now'))
);

CREATE INDEX IF NOT EXISTS ix_voucher_party_links_company
    ON voucher_party_links(company_id, party_kind, party_id);

-- ---- 1) Matched parties keep the legacy integer identity ------------------
UPDATE parties
SET ledger_id = (
        SELECT c.customer_id FROM customers c
        WHERE c.company_id = parties.company_id
          AND c.customer_code = parties.code
          AND c.is_deleted = 0)
WHERE parties.kind = 'C' AND parties.ledger_id IS NULL
  AND EXISTS (
        SELECT 1 FROM customers c
        WHERE c.company_id = parties.company_id
          AND c.customer_code = parties.code
          AND c.is_deleted = 0);

UPDATE parties
SET ledger_id = (
        SELECT s.supplier_id FROM suppliers s
        WHERE s.company_id = parties.company_id
          AND s.supplier_code = parties.code
          AND s.is_deleted = 0)
WHERE parties.kind = 'S' AND parties.ledger_id IS NULL
  AND EXISTS (
        SELECT 1 FROM suppliers s
        WHERE s.company_id = parties.company_id
          AND s.supplier_code = parties.code
          AND s.is_deleted = 0);

-- ---- 2) Legacy-only parties are created in the canonical store ------------
INSERT INTO parties
    (id, company_id, kind, code, name_en, name_ar, tax_no, commercial_reg_no,
     credit_limit, credit_days, price_tier, gl_account_code, phone, mobile,
     email, address, is_active, notes, is_deleted, created_by, created_at,
     updated_by, updated_at, ledger_id)
SELECT
    lower(hex(randomblob(4))) || '-' || lower(hex(randomblob(2))) || '-4' ||
        substr(lower(hex(randomblob(2))), 2) || '-a' ||
        substr(lower(hex(randomblob(2))), 2) || '-' || lower(hex(randomblob(6))),
    c.company_id, 'C', c.customer_code,
    CASE WHEN c.customer_name_en <> '' THEN c.customer_name_en ELSE c.customer_name_ar END,
    c.customer_name_ar, c.tax_number, c.commercial_reg,
    c.credit_limit, c.credit_days, NULLIF(c.price_tier, ''), NULLIF(c.gl_account_code, ''),
    NULLIF(c.phone, ''), NULLIF(c.mobile, ''), NULLIF(c.email, ''), NULLIF(c.address, ''),
    c.is_active, NULL, c.is_deleted, c.created_by, c.created_at, c.updated_by, c.updated_at,
    c.customer_id
FROM customers c
WHERE NOT EXISTS (
    SELECT 1 FROM parties p
    WHERE p.company_id = c.company_id AND p.kind = 'C' AND p.code = c.customer_code AND p.is_deleted = 0);

INSERT INTO parties
    (id, company_id, kind, code, name_en, name_ar, tax_no, commercial_reg_no,
     credit_limit, credit_days, price_tier, gl_account_code, phone, mobile,
     email, address, is_active, notes, is_deleted, created_by, created_at,
     updated_by, updated_at, ledger_id)
SELECT
    lower(hex(randomblob(4))) || '-' || lower(hex(randomblob(2))) || '-4' ||
        substr(lower(hex(randomblob(2))), 2) || '-a' ||
        substr(lower(hex(randomblob(2))), 2) || '-' || lower(hex(randomblob(6))),
    s.company_id, 'S', s.supplier_code,
    CASE WHEN s.supplier_name_en <> '' THEN s.supplier_name_en ELSE s.supplier_name_ar END,
    s.supplier_name_ar, s.tax_number, s.commercial_reg,
    s.credit_limit, s.credit_days, NULLIF(s.price_tier, ''), NULLIF(s.gl_account_code, ''),
    NULLIF(s.phone, ''), NULLIF(s.mobile, ''), NULLIF(s.email, ''), NULLIF(s.address, ''),
    s.is_active, NULL, s.is_deleted, s.created_by, s.created_at, s.updated_by, s.updated_at,
    s.supplier_id
FROM suppliers s
WHERE NOT EXISTS (
    SELECT 1 FROM parties p
    WHERE p.company_id = s.company_id AND p.kind = 'S' AND p.code = s.supplier_code AND p.is_deleted = 0);

-- ---- 3) Fresh ledger ids for card-only parties ----------------------------
-- Temporary negative markers keep the assignment unique while the final
-- values are computed above every pre-existing identity space.
UPDATE parties SET ledger_id = -rowid WHERE ledger_id IS NULL;

-- Materialize the ranks first: a correlated COUNT inside the assigning
-- UPDATE re-evaluates as earlier rows flip positive and hands two
-- parties the same fresh id.
DROP TABLE IF EXISTS tmp_party_fresh;
CREATE TEMP TABLE tmp_party_fresh AS
SELECT rowid AS prow,
       ROW_NUMBER() OVER (ORDER BY rowid) AS rn
FROM parties
WHERE ledger_id < 0;

UPDATE parties
SET ledger_id = (
        SELECT MAX(
                   (SELECT COALESCE(MAX(ledger_id), 0) FROM parties),
                   (SELECT COALESCE(MAX(customer_id), 0) FROM customers),
                   (SELECT COALESCE(MAX(supplier_id), 0) FROM suppliers),
                   (SELECT COALESCE(MAX(party_id), 0) FROM party_ledger))
               + f.rn
        FROM tmp_party_fresh f
        WHERE f.prow = parties.rowid)
WHERE rowid IN (SELECT prow FROM tmp_party_fresh);

DROP TABLE tmp_party_fresh;

CREATE UNIQUE INDEX IF NOT EXISTS ux_parties_ledger_id
    ON parties(ledger_id) WHERE ledger_id IS NOT NULL;

CREATE INDEX IF NOT EXISTS ix_party_ledger_journal
    ON party_ledger(journal_entry_id) WHERE journal_entry_id IS NOT NULL;

-- ---- 4) party_ledger company namespace: GUID -> company CODE (B-06) -------
UPDATE party_ledger
SET company_id = (
        SELECT co.company_code FROM companies co
        WHERE CAST(co.company_id AS TEXT) = party_ledger.company_id)
WHERE EXISTS (
        SELECT 1 FROM companies co
        WHERE CAST(co.company_id AS TEXT) = party_ledger.company_id
          AND co.company_code <> party_ledger.company_id);

-- ---- 5) One master: the legacy stores are gone ----------------------------
DROP TABLE IF EXISTS customers;
DROP TABLE IF EXISTS suppliers;
-- @shoutech-migration 062_base_currency_amounts.sql 7265EA75E4709D81C44BE91145D50831B487D6C63560015EE8EBCB712753CCEB 3C11F8D897F224433EEE16C4371A0998317C3239BBD34238E65FD9BD338C6922 3C11F8D897F224433EEE16C4371A0998317C3239BBD34238E65FD9BD338C6922 3C11F8D897F224433EEE16C4371A0998317C3239BBD34238E65FD9BD338C6922
-- ============================================================================
-- 062 - Base-currency amounts on every money line (SQLite)
--
-- Fix Phase Step 7 (sweep J-5 + invoicing/cash currency defects):
-- multi-currency was decorative. Journal headers stored currency_code +
-- exchange_rate, but journal_entry_lines carried no base-currency
-- amounts and no report converted by rate, so a USD entry at 3.75
-- reported as if 1 unit = 1 base unit. party_ledger had the same
-- disease: foreign-currency documents fed credit decisions at face
-- value.
--
-- This migration gives every money line that feeds the GL or a party
-- balance BOTH amounts:
--   * journal_entry_lines: base_debit / base_credit (transaction amount
--     x the effective exchange rate, rounded to 4dp) + exchange_rate
--     (the effective rate actually applied to the line, so the rate
--     source is auditable per line).
--   * journal_entries: base_currency_code (the company's base currency
--     the base amounts are expressed in; from companies.currency_code).
--   * party_ledger: base_debit / base_credit + exchange_rate, same
--     semantics, so a party's base exposure is never the raw foreign sum.
--
-- Rate-source precedence (enforced by the posting code, FxRates):
--   1. the document/entry rate stored on the header (explicit rate);
--   2. currency_rates master (latest rate on or before the entry date)
--      where the document carries no rate (stored rate <= 0);
--   3. base-currency rows are always rate 1.
-- Posting a foreign-currency document/entry with NO rate anywhere
-- fails with ACC-5015 instead of silently posting at 1.0.
--
-- Backfill: existing journal lines convert at their header rate (1.0
-- when the header currency IS the company base currency), so historical
-- reports stay consistent with the entries as posted. party_ledger
-- rows convert at (in order) the rate of the journal entry they settle
-- (journal_entry_id, migration 061), the rate of their source sales /
-- purchase document, the currency_rates master rate on or before the
-- entry date, else 1.0.
--
-- Idempotent: column adds are guarded by the migrator directives and
-- every backfill only touches rows whose base amounts are still NULL;
-- the checksum ledger skips a re-run.
-- ============================================================================

-- ---- Journal lines: dual amounts -------------------------------------------
-- @if-column-missing journal_entry_lines.base_debit
ALTER TABLE journal_entry_lines ADD COLUMN base_debit NUMERIC;
-- @if-column-missing journal_entry_lines.base_credit
ALTER TABLE journal_entry_lines ADD COLUMN base_credit NUMERIC;
-- @if-column-missing journal_entry_lines.exchange_rate
ALTER TABLE journal_entry_lines ADD COLUMN exchange_rate NUMERIC;

-- ---- Journal header: the base currency the line amounts use ----------------
-- @if-column-missing journal_entries.base_currency_code
ALTER TABLE journal_entries ADD COLUMN base_currency_code TEXT;

-- ---- Party ledger: dual amounts ---------------------------------------------
-- @if-column-missing party_ledger.base_debit
ALTER TABLE party_ledger ADD COLUMN base_debit NUMERIC;
-- @if-column-missing party_ledger.base_credit
ALTER TABLE party_ledger ADD COLUMN base_credit NUMERIC;
-- @if-column-missing party_ledger.exchange_rate
ALTER TABLE party_ledger ADD COLUMN exchange_rate NUMERIC;

-- ---- Backfill: journal header base currency ---------------------------------
UPDATE journal_entries
SET base_currency_code = (
        SELECT co.currency_code FROM companies co
        WHERE CAST(co.company_id AS TEXT) = CAST(journal_entries.company_id AS TEXT))
WHERE base_currency_code IS NULL
  AND EXISTS (
        SELECT 1 FROM companies co
        WHERE CAST(co.company_id AS TEXT) = CAST(journal_entries.company_id AS TEXT)
          AND co.currency_code IS NOT NULL AND co.currency_code <> '');

-- ---- Backfill: journal lines at the header rate ------------------------------
-- Effective rate: 1 when the entry currency is the company's base
-- currency, otherwise the stored header exchange_rate (falling back to
-- 1 when a legacy header carries no usable rate).
UPDATE journal_entry_lines
SET exchange_rate = (
        SELECT CASE
                 WHEN j.currency_code IS NOT NULL
                      AND j.base_currency_code IS NOT NULL
                      AND UPPER(j.currency_code) = UPPER(j.base_currency_code)
                   THEN 1
                 WHEN COALESCE(j.exchange_rate, 0) > 0 THEN j.exchange_rate
                 ELSE 1
               END
        FROM journal_entries j
        WHERE j.journal_entry_id = journal_entry_lines.journal_entry_id),
    base_debit = ROUND(debit * (
        SELECT CASE
                 WHEN j.currency_code IS NOT NULL
                      AND j.base_currency_code IS NOT NULL
                      AND UPPER(j.currency_code) = UPPER(j.base_currency_code)
                   THEN 1
                 WHEN COALESCE(j.exchange_rate, 0) > 0 THEN j.exchange_rate
                 ELSE 1
               END
        FROM journal_entries j
        WHERE j.journal_entry_id = journal_entry_lines.journal_entry_id), 4),
    base_credit = ROUND(credit * (
        SELECT CASE
                 WHEN j.currency_code IS NOT NULL
                      AND j.base_currency_code IS NOT NULL
                      AND UPPER(j.currency_code) = UPPER(j.base_currency_code)
                   THEN 1
                 WHEN COALESCE(j.exchange_rate, 0) > 0 THEN j.exchange_rate
                 ELSE 1
               END
        FROM journal_entries j
        WHERE j.journal_entry_id = journal_entry_lines.journal_entry_id), 4)
WHERE base_debit IS NULL;

-- ---- Backfill: party_ledger at the journal / document / master rate ---------
-- Pass 1: rows that settle a journal entry take that entry's rate.
UPDATE party_ledger
SET exchange_rate = (
        SELECT CASE
                 WHEN UPPER(COALESCE(j.currency_code, '')) =
                      UPPER(COALESCE((SELECT co.currency_code FROM companies co
                                      WHERE co.company_code = party_ledger.company_id), ''))
                   THEN 1
                 WHEN COALESCE(j.exchange_rate, 0) > 0 THEN j.exchange_rate
                 ELSE 1
               END
        FROM journal_entries j
        WHERE CAST(j.journal_entry_id AS TEXT) = party_ledger.journal_entry_id)
WHERE base_debit IS NULL AND journal_entry_id IS NOT NULL
  AND EXISTS (SELECT 1 FROM journal_entries j
              WHERE CAST(j.journal_entry_id AS TEXT) = party_ledger.journal_entry_id);

-- Pass 2: rows written by a sales document take the document's rate.
UPDATE party_ledger
SET exchange_rate = (
        SELECT CASE WHEN COALESCE(d.exchange_rate, 0) > 0 THEN d.exchange_rate ELSE 1 END
        FROM sales_documents d
        WHERE d.doc_id = party_ledger.doc_id AND d.company_id = party_ledger.company_id)
WHERE base_debit IS NULL AND exchange_rate IS NULL AND doc_id IS NOT NULL
  AND EXISTS (SELECT 1 FROM sales_documents d
              WHERE d.doc_id = party_ledger.doc_id AND d.company_id = party_ledger.company_id);

-- Pass 3: rows written by a purchase document take the document's rate.
UPDATE party_ledger
SET exchange_rate = (
        SELECT CASE WHEN COALESCE(d.exchange_rate, 0) > 0 THEN d.exchange_rate ELSE 1 END
        FROM purchase_documents d
        WHERE d.doc_id = party_ledger.doc_id AND d.company_id = party_ledger.company_id)
WHERE base_debit IS NULL AND exchange_rate IS NULL AND doc_id IS NOT NULL
  AND EXISTS (SELECT 1 FROM purchase_documents d
              WHERE d.doc_id = party_ledger.doc_id AND d.company_id = party_ledger.company_id);

-- Pass 4: the rest take the currency_rates master rate on or before
-- the entry date for their currency (company keyed by code, the
-- namespace currency_rates is maintained in), else 1.0.
UPDATE party_ledger
SET exchange_rate = COALESCE((
        SELECT r.rate FROM currency_rates r
        WHERE r.company_id = party_ledger.company_id
          AND UPPER(r.currency_code) = UPPER(party_ledger.currency_code)
          AND r.rate_date <= party_ledger.entry_date
          AND COALESCE(r.rate, 0) > 0
        ORDER BY r.rate_date DESC LIMIT 1), 1)
WHERE base_debit IS NULL AND exchange_rate IS NULL;

UPDATE party_ledger
SET base_debit = ROUND(debit * exchange_rate, 4),
    base_credit = ROUND(credit * exchange_rate, 4)
WHERE base_debit IS NULL;
-- @shoutech-migration 118_account_card_fields.sql C3C84C1E584CC9B384FA72CC379FD5F956B71D3747F3D6C2F00457E85FADEC29 5E59076475989AA6D443AA5C872D4AE17F5896F09DEE09943F4CF0FA5F16AA9E 5E59076475989AA6D443AA5C872D4AE17F5896F09DEE09943F4CF0FA5F16AA9E 5E59076475989AA6D443AA5C872D4AE17F5896F09DEE09943F4CF0FA5F16AA9E
-- 118 - Account card completion (grid program R2e, owner spec
-- 2026-11-24 15:07/15:10). The account card is modelled on the
-- Al-Ameen 2004 chart/card reference (structure/content only;
-- visuals stay on the modern central system). chart_of_accounts
-- already carried code, names (Arabic + Latin), type, parent,
-- risk/confidentiality level, budget-control flag, reconcile
-- flag, tax rate, notes and computed balances. The fields the
-- reference card shows that the schema lacked are added here:
-- the closing account (posted to at year-end closing), the
-- balance warning side, the account's nature/side, the estimated
-- budget amount, the account currency + exchange parity, and
-- the last reconciliation date.

-- @if-column-missing chart_of_accounts.closing_account_id
ALTER TABLE chart_of_accounts ADD COLUMN closing_account_id TEXT;
-- @if-column-missing chart_of_accounts.warning_side
ALTER TABLE chart_of_accounts ADD COLUMN warning_side TEXT NOT NULL DEFAULT 'NONE';
-- @if-column-missing chart_of_accounts.account_side
ALTER TABLE chart_of_accounts ADD COLUMN account_side TEXT NOT NULL DEFAULT 'BOTH';
-- @if-column-missing chart_of_accounts.estimated_budget
ALTER TABLE chart_of_accounts ADD COLUMN estimated_budget NUMERIC NOT NULL DEFAULT 0;
-- @if-column-missing chart_of_accounts.currency_code
ALTER TABLE chart_of_accounts ADD COLUMN currency_code TEXT;
-- @if-column-missing chart_of_accounts.exchange_parity
ALTER TABLE chart_of_accounts ADD COLUMN exchange_parity NUMERIC NOT NULL DEFAULT 1;
-- @if-column-missing chart_of_accounts.reconciliation_date
ALTER TABLE chart_of_accounts ADD COLUMN reconciliation_date TEXT;
-- @shoutech-migration 128_fiscal_period_jrn_sequences.sql 57DFE54F25B41BA23313E7798853BF87CA32D47E3741E2F9ACC08F78FB22AC9A 2A13732FA59119BEB0E7D0BD14647836C4FCED4D390C3612E3853CE98107C00E 2A13732FA59119BEB0E7D0BD14647836C4FCED4D390C3612E3853CE98107C00E 2A13732FA59119BEB0E7D0BD14647836C4FCED4D390C3612E3853CE98107C00E
-- Central journal numbers restart at 1 for each actual fiscal period.
-- Keep the legacy document_number_sequences table for non-JRN families.
CREATE TABLE IF NOT EXISTS fiscal_period_number_sequences (
    company_id TEXT NOT NULL,
    series_key TEXT NOT NULL,
    fiscal_period_id TEXT NOT NULL,
    last_value INTEGER NOT NULL CHECK (last_value >= 0),
    PRIMARY KEY (company_id, series_key, fiscal_period_id)
);

-- Allow the same immutable JRN number in different fiscal periods.
DROP INDEX IF EXISTS ux_journal_entries_company_document_number;
CREATE UNIQUE INDEX IF NOT EXISTS ux_journal_entries_company_period_document_number
    ON journal_entries(company_id, fiscal_period_id, document_number)
    WHERE document_number IS NOT NULL AND length(trim(document_number)) > 0;
-- @shoutech-migration 132_period_close_events.sql E1D9F9B881DC4BC2A89964920CCCBA6D846186F36F3E1752C00C6A501D09FC1B 91B878597B624E0F1472D0E9A2E88417CD08A019D423BC5B81A7897B1C3754E8 91B878597B624E0F1472D0E9A2E88417CD08A019D423BC5B81A7897B1C3754E8 91B878597B624E0F1472D0E9A2E88417CD08A019D423BC5B81A7897B1C3754E8
-- 132 - Period close support (docs/PERIOD_CLOSE_STUDY.md).
-- (1) fiscal_period_events: the period state-change ledger. CLOSE rows are
-- written by the close engine inside the close transaction; REOPEN rows are
-- written by the audited reopen path and are what re-arms the reopen
-- trigger below. LOCK is reserved for a future lock action.
-- (2) fiscal_years.period_end_activation: the fiscal-period activation
-- control (owner evidence, study SS7). Default ON: every existing year and
-- every newly created year starts activated; deactivating it is the
-- audited roll-forward into the next financial year.
-- (3) trg_prevent_period_reopen is re-armed: CLOSED -> OPEN is allowed only
-- when a REOPEN event for the period exists recorded at or after the
-- period's closed_at. LOCKED stays terminal in both directions.
CREATE TABLE IF NOT EXISTS fiscal_period_events (
    event_id         INTEGER PRIMARY KEY AUTOINCREMENT,
    fiscal_period_id TEXT    NOT NULL,
    company_id       TEXT    NOT NULL,
    event_type       TEXT    NOT NULL CHECK (event_type IN ('CLOSE','REOPEN','LOCK')),
    actor            TEXT    NOT NULL,
    reason           TEXT    NULL,
    recorded_at      TEXT    NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);
CREATE INDEX IF NOT EXISTS ix_fiscal_period_events_period
    ON fiscal_period_events (fiscal_period_id, event_type, recorded_at);

ALTER TABLE fiscal_years ADD COLUMN period_end_activation INTEGER NOT NULL DEFAULT 1;

DROP TRIGGER IF EXISTS trg_prevent_period_reopen;
CREATE TRIGGER trg_prevent_period_reopen
BEFORE UPDATE OF status ON fiscal_periods
WHEN (OLD.status='LOCKED' AND NEW.status<>'LOCKED')
  OR (OLD.status='CLOSED' AND NEW.status='OPEN' AND NOT EXISTS (
        SELECT 1 FROM fiscal_period_events e
        WHERE e.fiscal_period_id = OLD.fiscal_period_id
          AND e.event_type = 'REOPEN'
          AND e.recorded_at >= COALESCE(OLD.closed_at, '')))
BEGIN
    SELECT RAISE(ABORT, 'Closed or locked fiscal periods cannot be reopened through direct database updates');
END;
-- @shoutech-migration 149_coa_arabic_names.sql 2C8E89AFF1988D4C4186A9D0F29C0D8465E313E4ADB2C37CB86FB8674E520043 20CCC751AFCEA1D5DBF2AD257662A37AB6C945556FC8D283CFAAFEF0D4BEDB07 20CCC751AFCEA1D5DBF2AD257662A37AB6C945556FC8D283CFAAFEF0D4BEDB07 20CCC751AFCEA1D5DBF2AD257662A37AB6C945556FC8D283CFAAFEF0D4BEDB07
-- 149 - Arabic names for the seeded chart of accounts.
-- The .shc templates stored the English name in the Arabic name
-- slot, so seeded companies showed English account names in the
-- Arabic UI. Backfill name_ar only where it is empty or still
-- holds the seeded English name for the same code; user-entered
-- Arabic names are never touched.
UPDATE chart_of_accounts SET name_ar = 'الأصول' WHERE account_code = '1' AND account_name = 'Assets' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'الأصول الثابتة' WHERE account_code = '11' AND account_name = 'Fixed Assets' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'الأصول غير المتداولة' WHERE account_code = '11' AND account_name = 'Non-current Assets' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'الأراضي' WHERE account_code = '1101' AND account_name = 'Land' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'المباني والمنشآت' WHERE account_code = '1102' AND account_name = 'Buildings and Structures' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'الآلات والمعدات' WHERE account_code = '1103' AND account_name = 'Machinery and Equipment' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'المركبات' WHERE account_code = '1104' AND account_name = 'Vehicles' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'الأثاث والتجهيزات' WHERE account_code = '1105' AND account_name = 'Furniture and Fixtures' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'معدات الحاسب والبرمجيات' WHERE account_code = '1106' AND account_name = 'Computer Equipment and Software' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'تحسينات العقارات المستأجرة' WHERE account_code = '1107' AND account_name = 'Leasehold Improvements' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'أصول حق الاستخدام' WHERE account_code = '1108' AND account_name = 'Right-of-use Assets' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'مجمع الإهلاك والاستهلاك' WHERE account_code = '1190' AND account_name = 'Accumulated Depreciation and Amortization' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'الأصول المتداولة' WHERE account_code = '12' AND account_name = 'Current Assets' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'الذمم المدينة التجارية' WHERE account_code = '1201' AND account_name = 'Trade Accounts Receivable' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'أوراق القبض' WHERE account_code = '1202' AND account_name = 'Notes Receivable' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'مخزون البضاعة' WHERE account_code = '1203' AND account_name = 'Merchandise Inventory' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'المصروفات المدفوعة مقدماً' WHERE account_code = '1204' AND account_name = 'Prepaid Expenses' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'ضريبة القيمة المضافة القابلة للخصم على المدخلات' WHERE account_code = '1205' AND account_name = 'Deductible Input VAT' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'ضريبة مبيعات المدخلات القابلة للاسترداد' WHERE account_code = '1205' AND account_name = 'Recoverable Input Sales Tax' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'ضرائب المدخلات القابلة للاسترداد' WHERE account_code = '1205' AND account_name = 'Recoverable Input Taxes' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'ضرائب المدخلات القابلة للاسترداد حسب الجهة' WHERE account_code = '1205' AND account_name = 'Recoverable Input Taxes by Jurisdiction' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'ضريبة القيمة المضافة على المدخلات القابلة للاسترداد' WHERE account_code = '1205' AND account_name = 'Recoverable Input VAT' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'ضريبة المدخلات المحلية القابلة للاسترداد' WHERE account_code = '12051' AND account_name = 'Domestic Recoverable Input Tax' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'ضريبة المدخلات على الواردات القابلة للاسترداد' WHERE account_code = '12052' AND account_name = 'Import Recoverable Input Tax' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'السلف والعهد' WHERE account_code = '1206' AND account_name = 'Advances and Imprests' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'ذمم مدينة أخرى' WHERE account_code = '1207' AND account_name = 'Other Receivables' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'الاستثمارات قصيرة الأجل' WHERE account_code = '1208' AND account_name = 'Short-term Investments' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'مخصص الخسائر الائتمانية المتوقعة' WHERE account_code = '1209' AND account_name = 'Allowance for Expected Credit Losses' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'مخزون البضاعة بالطريق' WHERE account_code = '1210' AND account_name = 'Goods in Transit Inventory' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'مخزون المواد الخام' WHERE account_code = '1210' AND account_name = 'Raw Items Inventory' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'المخزون لدى الغير' WHERE account_code = '1211' AND account_name = 'Inventory Held by Third Parties' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'مخزون الإنتاج تحت التشغيل' WHERE account_code = '1211' AND account_name = 'Work in Progress Inventory' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'مخزون المنتجات التامة' WHERE account_code = '1212' AND account_name = 'Finished Goods Inventory' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'مخزون قطع الغيار والمستلزمات' WHERE account_code = '1213' AND account_name = 'Spare Parts and Supplies Inventory' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'الإنتاج تحت التشغيل لأوامر الشغل' WHERE account_code = '1214' AND account_name = 'Work in Progress by Job Order' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'دفعات مقدمة للموردين' WHERE account_code = '1215' AND account_name = 'Advances to Suppliers' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'بضاعة مسلمة لم تفوتر' WHERE account_code = '1215' AND account_name = 'Stock Delivered But Not Billed' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'النقدية وما في حكمها' WHERE account_code = '13' AND account_name = 'Cash and Cash Equivalents' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'النقدية بالصندوق' WHERE account_code = '131' AND account_name = 'Cash on Hand' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'الحسابات البنكية' WHERE account_code = '132' AND account_name = 'Bank Accounts' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'النقدية بالطريق' WHERE account_code = '133' AND account_name = 'Cash in Transit' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'أرصدة مزودي خدمات الدفع' WHERE account_code = '134' AND account_name = 'Payment Service Provider Balances' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'الالتزامات وحقوق الملكية' WHERE account_code = '2' AND account_name = 'Liabilities and Equity' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'حقوق الملكية' WHERE account_code = '21' AND account_name = 'Equity' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'رأس المال' WHERE account_code = '2101' AND account_name = 'Share Capital' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'الحساب الجاري للمالك أو الشركاء' WHERE account_code = '2102' AND account_name = 'Owner or Partners Current Account' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'الاحتياطيات' WHERE account_code = '2103' AND account_name = 'Reserves' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'الأرباح المحتجزة' WHERE account_code = '2104' AND account_name = 'Retained Earnings' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'ربح أو خسارة السنة الحالية' WHERE account_code = '2105' AND account_name = 'Current Year Profit or Loss' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'توزيعات الأرباح المستحقة' WHERE account_code = '2106' AND account_name = 'Dividends Payable' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'الالتزامات المتداولة' WHERE account_code = '22' AND account_name = 'Current Liabilities' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'الذمم الدائنة التجارية' WHERE account_code = '2201' AND account_name = 'Trade Accounts Payable' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'أوراق الدفع' WHERE account_code = '2202' AND account_name = 'Notes Payable' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'المصروفات المستحقة' WHERE account_code = '2203' AND account_name = 'Accrued Expenses' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'الرواتب والأجور المستحقة' WHERE account_code = '2204' AND account_name = 'Salaries and Wages Payable' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'الضرائب غير المباشرة المستحقة' WHERE account_code = '2205' AND account_name = 'Indirect Taxes Payable' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'الضرائب غير المباشرة المستحقة حسب الجهة' WHERE account_code = '2205' AND account_name = 'Indirect Taxes Payable by Jurisdiction' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'ضريبة المبيعات المستحقة' WHERE account_code = '2205' AND account_name = 'Sales Tax Payable' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'ضرائب المبيعات المستحقة' WHERE account_code = '2205' AND account_name = 'Sales Taxes Payable' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'الضرائب والرسوم المستحقة' WHERE account_code = '2205' AND account_name = 'Taxes and Duties Payable' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'ضريبة القيمة المضافة المستحقة' WHERE account_code = '2205' AND account_name = 'VAT Payable' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'الضريبة المستحقة على المبيعات المحلية' WHERE account_code = '22051' AND account_name = 'Tax Payable on Domestic Sales' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'الضريبة المستحقة على الواردات أو التسويات' WHERE account_code = '22052' AND account_name = 'Tax Payable on Imports or Adjustments' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'دفعات العملاء المقدمة' WHERE account_code = '2206' AND account_name = 'Customer Advances' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'القروض قصيرة الأجل' WHERE account_code = '2207' AND account_name = 'Short-term Loans' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'ضرائب الاستقطاع المستحقة' WHERE account_code = '2208' AND account_name = 'Withholding Taxes Payable' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'مخصصات والتزامات متداولة أخرى' WHERE account_code = '2209' AND account_name = 'Other Current Provisions and Liabilities' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'الرسوم الجمركية المستحقة' WHERE account_code = '2211' AND account_name = 'Customs Duties Payable' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'ضريبة الدخل المستحقة' WHERE account_code = '2211' AND account_name = 'Income Tax Payable' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'ضرائب ورسوم أخرى مستحقة' WHERE account_code = '2211' AND account_name = 'Other Taxes and Duties Payable' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'ضرائب الرواتب المستحقة' WHERE account_code = '2211' AND account_name = 'Payroll Taxes Payable' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'ضرائب واستقطاعات الرواتب المستحقة' WHERE account_code = '2211' AND account_name = 'Payroll Taxes and Withholdings Payable' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'اشتراكات الضمان الاجتماعي المستحقة' WHERE account_code = '2211' AND account_name = 'Social Security Contributions Payable' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'ضرائب الاستقطاع المستحقة' WHERE account_code = '2211' AND account_name = 'Withholding Taxes Payable' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'الزكاة المستحقة' WHERE account_code = '2211' AND account_name = 'Zakat Payable' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'الزكاة أو ضريبة الدخل المستحقة حسب الجهة' WHERE account_code = '2211' AND account_name = 'Zakat or Income Tax Payable by Jurisdiction' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'الالتزامات غير المتداولة' WHERE account_code = '23' AND account_name = 'Non-current Liabilities' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'القروض طويلة الأجل' WHERE account_code = '2301' AND account_name = 'Long-term Loans' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'التزامات الإيجار' WHERE account_code = '2302' AND account_name = 'Lease Liabilities' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'المخصصات طويلة الأجل' WHERE account_code = '2303' AND account_name = 'Long-term Provisions' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'صافي المشتريات' WHERE account_code = '3' AND account_name = 'Net Purchases' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'الإيرادات' WHERE account_code = '3' AND account_name = 'Revenue' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'مبيعات البضاعة' WHERE account_code = '301' AND account_name = 'Goods Sales' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'مردودات ومسموحات المبيعات' WHERE account_code = '302' AND account_name = 'Sales Returns and Allowances' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'إيرادات الخدمات' WHERE account_code = '303' AND account_name = 'Service Revenue' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'إيرادات العقود والمشاريع' WHERE account_code = '304' AND account_name = 'Contract and Project Revenue' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'خصومات المبيعات' WHERE account_code = '305' AND account_name = 'Sales Discounts' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'إيرادات أخرى' WHERE account_code = '306' AND account_name = 'Other Income' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'أرباح بيع الأصول' WHERE account_code = '307' AND account_name = 'Gain on Disposal of Assets' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'إيرادات بين المراكز' WHERE account_code = '308' AND account_name = 'Inter-centre Revenue' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'صافي المبيعات' WHERE account_code = '4' AND account_name = 'Net Sales' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'المشتريات وتكلفة المبيعات' WHERE account_code = '4' AND account_name = 'Purchases and Cost of Sales' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'تكلفة البضاعة المباعة' WHERE account_code = '401' AND account_name = 'Cost of Goods Sold' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'مشتريات البضاعة' WHERE account_code = '402' AND account_name = 'Merchandise Purchases' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'مردودات المشتريات' WHERE account_code = '403' AND account_name = 'Purchase Returns' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'مصروفات الشحن الداخلي' WHERE account_code = '404' AND account_name = 'Freight-in' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'خصومات المشتريات' WHERE account_code = '405' AND account_name = 'Purchase Discounts' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'فروق وتسويات المخزون' WHERE account_code = '406' AND account_name = 'Inventory Variances and Adjustments' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'المواد المباشرة المستهلكة' WHERE account_code = '407' AND account_name = 'Direct Items Consumed' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'تسويات تكلفة المخزون' WHERE account_code = '407' AND account_name = 'Inventory Cost Adjustments' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'العمالة الصناعية المباشرة' WHERE account_code = '408' AND account_name = 'Direct Manufacturing Labor' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'التكاليف الصناعية غير المباشرة المحملة' WHERE account_code = '409' AND account_name = 'Applied Manufacturing Overhead' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'تكلفة الإنتاج التام المحول إلى المخزون' WHERE account_code = '410' AND account_name = 'Cost of Completed Production Transferred to Inventory' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'المواد المباشرة لأوامر الشغل' WHERE account_code = '411' AND account_name = 'Direct Items by Job Order' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'العمالة المباشرة لأوامر الشغل' WHERE account_code = '412' AND account_name = 'Direct Labor by Job Order' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'التكاليف غير المباشرة المحملة لأوامر الشغل' WHERE account_code = '413' AND account_name = 'Applied Overhead by Job Order' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'فروق التكاليف الصناعية غير المباشرة' WHERE account_code = '414' AND account_name = 'Manufacturing Overhead Variances' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'المصروفات' WHERE account_code = '5' AND account_name = 'Expenses' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'المصروفات التشغيلية والإدارية' WHERE account_code = '5' AND account_name = 'Operating and Administrative Expenses' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'الرواتب والأجور' WHERE account_code = '501' AND account_name = 'Salaries and Wages' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'مصروف الإيجار' WHERE account_code = '502' AND account_name = 'Rent Expense' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'المرافق والطاقة' WHERE account_code = '503' AND account_name = 'Utilities and Energy' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'الاتصالات والإنترنت' WHERE account_code = '504' AND account_name = 'Telecommunications and Internet' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'الإهلاك والاستهلاك' WHERE account_code = '505' AND account_name = 'Depreciation and Amortization' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'المصروفات العامة والإدارية' WHERE account_code = '506' AND account_name = 'General and Administrative Expenses' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'التسويق والإعلان' WHERE account_code = '507' AND account_name = 'Marketing and Advertising' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'المصروفات البنكية' WHERE account_code = '508' AND account_name = 'Bank Charges' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'خسائر فروق العملات الأجنبية' WHERE account_code = '509' AND account_name = 'Foreign Exchange Losses' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'الإصلاح والصيانة' WHERE account_code = '510' AND account_name = 'Repairs and Maintenance' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'الأتعاب المهنية والاستشارية' WHERE account_code = '511' AND account_name = 'Professional and Consulting Fees' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'السفر والنقل' WHERE account_code = '512' AND account_name = 'Travel and Transportation' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'مصروف التأمين' WHERE account_code = '513' AND account_name = 'Insurance Expense' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'خسائر الائتمان والديون المعدومة' WHERE account_code = '514' AND account_name = 'Credit Losses and Bad Debts' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'تكاليف التمويل والفوائد' WHERE account_code = '515' AND account_name = 'Finance Costs and Interest' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'مصروف ضريبة الدخل' WHERE account_code = '516' AND account_name = 'Income Tax Expense' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'مصروف ضريبة الدخل' WHERE account_code = '517' AND account_name = 'Income Tax Expense' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'مصروف الضرائب والرسوم' WHERE account_code = '517' AND account_name = 'Taxes and Duties Expense' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'مصروف الزكاة' WHERE account_code = '517' AND account_name = 'Zakat Expense' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'مصروف الزكاة أو ضريبة الدخل' WHERE account_code = '517' AND account_name = 'Zakat or Income Tax Expense' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'مصروفات متنوعة' WHERE account_code = '518' AND account_name = 'Miscellaneous Expenses' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'التكاليف المحملة على مراكز الربحية' WHERE account_code = '519' AND account_name = 'Costs Allocated to Profit Centres' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'صيانة آلات المصنع' WHERE account_code = '520' AND account_name = 'Factory Machinery Maintenance' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'عمالة الإشراف بالمصنع' WHERE account_code = '521' AND account_name = 'Factory Supervisory Labor' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'مرافق وطاقة المصنع' WHERE account_code = '522' AND account_name = 'Factory Utilities and Energy' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'إهلاك معدات التصنيع' WHERE account_code = '523' AND account_name = 'Manufacturing Equipment Depreciation' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
UPDATE chart_of_accounts SET name_ar = 'الحسابات الختامية' WHERE account_code = '6' AND account_name = 'Closing Accounts' AND (name_ar IS NULL OR name_ar = '' OR name_ar = account_name);
-- @shoutech-migration 169_split_1215_supplier_advances.sql F213B4400FDC1A9AFD886B3931A31F24DA5894EBF369E8B61D7356B4911A2806 053C7967FD13314BB9C82569B68BDDC495099B339842208021B7FBD2F3045D45 053C7967FD13314BB9C82569B68BDDC495099B339842208021B7FBD2F3045D45 053C7967FD13314BB9C82569B68BDDC495099B339842208021B7FBD2F3045D45
-- 169 - Split account 1215 (SQLite): 1215 is Stock Delivered But Not
-- Billed only; supplier advances move to 1216. Historical journal lines
-- identifiable as supplier advances (advance voucher journals and advance
-- clearing journals) are reclassified from 1215 to 1216 so each control
-- account reconciles separately. Delivery/invoice 1215 lines are untouched.
INSERT INTO chart_of_accounts
    (account_id, company_id, account_code, account_name, name_ar, account_type,
     parent_account_id, is_postable, is_active, is_deleted)
SELECT lower(hex(randomblob(4))) || '-' || lower(hex(randomblob(2))) || '-4' ||
       substr(lower(hex(randomblob(2))), 2) || '-a' ||
       substr(lower(hex(randomblob(2))), 2) || '-' || lower(hex(randomblob(6))),
       c.company_id, '1216', 'Advances to Suppliers', 'سلف الموردين', 'ASSET',
       (SELECT p.parent_account_id FROM chart_of_accounts p
         WHERE p.company_id = c.company_id AND p.account_code = '1203'),
       1, 1, 0
FROM companies c
WHERE EXISTS (SELECT 1 FROM chart_of_accounts a
              WHERE a.company_id = c.company_id AND a.account_code IN ('402','1215'))
  AND NOT EXISTS (SELECT 1 FROM chart_of_accounts a
                  WHERE a.company_id = c.company_id AND a.account_code = '1216');

UPDATE journal_entry_lines
SET account_id = (SELECT n.account_id FROM chart_of_accounts n
                  JOIN journal_entries je ON je.journal_entry_id = journal_entry_lines.journal_entry_id
                  WHERE n.company_id = je.company_id AND n.account_code = '1216')
WHERE account_id IN (SELECT account_id FROM chart_of_accounts WHERE account_code = '1215')
  AND journal_entry_id IN (
      SELECT journal_entry_id FROM voucher_party_links WHERE is_advance = 1 AND party_kind = 'S'
      UNION
      SELECT clearing_journal_id FROM payment_allocations
       WHERE source_kind = 'ADVANCE' AND party_kind = 'S' AND clearing_journal_id IS NOT NULL)
  AND EXISTS (SELECT 1 FROM chart_of_accounts n
              JOIN journal_entries je ON je.journal_entry_id = journal_entry_lines.journal_entry_id
              WHERE n.company_id = je.company_id AND n.account_code = '1216');

UPDATE chart_of_accounts
SET account_name = 'Stock Delivered But Not Billed', name_ar = 'بضاعة مسلّمة غير مفوترة'
WHERE account_code = '1215' AND account_name = 'Advances to Suppliers';
-- @shoutech-migration 177_coa_account_type_repair.sql 5B18AECCB2881CD355488537F4ED267BFEBA590D49AF7961EADB57E8ABBAF668 06697D22FF823579F735DB91049E2CC6676EDF6AFC907FDDCA4FCB9C97951FC5 06697D22FF823579F735DB91049E2CC6676EDF6AFC907FDDCA4FCB9C97951FC5 06697D22FF823579F735DB91049E2CC6676EDF6AFC907FDDCA4FCB9C97951FC5
-- 175 - Repair COA account types seeded from the code's first digit (SQLite).
-- Company seeding used to derive account_type from the first digit of the
-- account code (1 ASSET, 2 LIABILITY, 3 EQUITY, 5 REVENUE, else EXPENSE),
-- ignoring the COA template's own type. That mistyped every template
-- account whose family does not follow the digit: equity 21/2101-2106 as
-- LIABILITY, revenue 301-308 as EQUITY, expense 5/501-523 as REVENUE, and
-- the closing-accounts group 6 as EXPENSE (contra-asset 1190 already
-- lands on ASSET, so it needs no repair). Summary code 3 is Revenue in
-- the full templates but Net Purchases in the empty template, and code
-- 4 is Net Sales there; the name guard below distinguishes them, so
-- both shapes are repaired without guessing.
-- The repair is deliberately narrow: a row is corrected only when its
-- stored type is exactly the wrong derived type AND its name still
-- matches the template name (English or Arabic) for that code, so a
-- user-created or user-retyped account is never flipped. Seeding and
-- account save/renumber now carry the template/stored type instead of
-- deriving it, so this runs once and stays repaired.
-- It also seeds Retained Earnings (2104, EQUITY, postable) into
-- companies that carry the equity group (21) but not 2104 — the empty
-- template has no 2104 — because party opening balances post against
-- 2104 (the former hard-coded "32" exists in no template).
-- PostgreSQL counterpart: postgresql/177_coa_account_type_repair.sql.

UPDATE chart_of_accounts
SET account_type = 'REVENUE'
WHERE account_type = 'EQUITY'
  AND (
    (account_code = '301' AND (account_name IN ('Goods Sales') OR name_ar IN ('مبيعات البضاعة')))
    OR     (account_code = '302' AND (account_name IN ('Sales Returns and Allowances') OR name_ar IN ('مردودات ومسموحات المبيعات')))
    OR     (account_code = '303' AND (account_name IN ('Service Revenue') OR name_ar IN ('إيرادات الخدمات')))
    OR     (account_code = '304' AND (account_name IN ('Contract and Project Revenue') OR name_ar IN ('إيرادات العقود والمشاريع')))
    OR     (account_code = '305' AND (account_name IN ('Sales Discounts') OR name_ar IN ('خصومات المبيعات')))
    OR     (account_code = '306' AND (account_name IN ('Other Income') OR name_ar IN ('إيرادات أخرى')))
    OR     (account_code = '307' AND (account_name IN ('Gain on Disposal of Assets') OR name_ar IN ('أرباح بيع الأصول')))
    OR     (account_code = '308' AND (account_name IN ('Inter-centre Revenue') OR name_ar IN ('إيرادات بين المراكز')))
  );

UPDATE chart_of_accounts
SET account_type = 'EQUITY'
WHERE account_type = 'EXPENSE'
  AND (
    (account_code = '6' AND (account_name IN ('Closing Accounts') OR name_ar IN ('الحسابات الختامية')))
  );

UPDATE chart_of_accounts
SET account_type = 'EQUITY'
WHERE account_type = 'LIABILITY'
  AND (
    (account_code = '21' AND (account_name IN ('Equity') OR name_ar IN ('حقوق الملكية')))
    OR     (account_code = '2101' AND (account_name IN ('Share Capital') OR name_ar IN ('رأس المال')))
    OR     (account_code = '2102' AND (account_name IN ('Owner or Partners Current Account') OR name_ar IN ('الحساب الجاري للمالك أو الشركاء')))
    OR     (account_code = '2103' AND (account_name IN ('Reserves') OR name_ar IN ('الاحتياطيات')))
    OR     (account_code = '2104' AND (account_name IN ('Retained Earnings') OR name_ar IN ('الأرباح المحتجزة')))
    OR     (account_code = '2105' AND (account_name IN ('Current Year Profit or Loss') OR name_ar IN ('ربح أو خسارة السنة الحالية')))
    OR     (account_code = '2106' AND (account_name IN ('Dividends Payable') OR name_ar IN ('توزيعات الأرباح المستحقة')))
  );

UPDATE chart_of_accounts
SET account_type = 'EXPENSE'
WHERE account_type = 'REVENUE'
  AND (
    (account_code = '5' AND (account_name IN ('Expenses', 'Operating and Administrative Expenses') OR name_ar IN ('المصروفات', 'المصروفات التشغيلية والإدارية')))
    OR     (account_code = '501' AND (account_name IN ('Salaries and Wages') OR name_ar IN ('الرواتب والأجور')))
    OR     (account_code = '502' AND (account_name IN ('Rent Expense') OR name_ar IN ('مصروف الإيجار')))
    OR     (account_code = '503' AND (account_name IN ('Utilities and Energy') OR name_ar IN ('المرافق والطاقة')))
    OR     (account_code = '504' AND (account_name IN ('Telecommunications and Internet') OR name_ar IN ('الاتصالات والإنترنت')))
    OR     (account_code = '505' AND (account_name IN ('Depreciation and Amortization') OR name_ar IN ('الإهلاك والاستهلاك')))
    OR     (account_code = '506' AND (account_name IN ('General and Administrative Expenses') OR name_ar IN ('المصروفات العامة والإدارية')))
    OR     (account_code = '507' AND (account_name IN ('Marketing and Advertising') OR name_ar IN ('التسويق والإعلان')))
    OR     (account_code = '508' AND (account_name IN ('Bank Charges') OR name_ar IN ('المصروفات البنكية')))
    OR     (account_code = '509' AND (account_name IN ('Foreign Exchange Losses') OR name_ar IN ('خسائر فروق العملات الأجنبية')))
    OR     (account_code = '510' AND (account_name IN ('Repairs and Maintenance') OR name_ar IN ('الإصلاح والصيانة')))
    OR     (account_code = '511' AND (account_name IN ('Professional and Consulting Fees') OR name_ar IN ('الأتعاب المهنية والاستشارية')))
    OR     (account_code = '512' AND (account_name IN ('Travel and Transportation') OR name_ar IN ('السفر والنقل')))
    OR     (account_code = '513' AND (account_name IN ('Insurance Expense') OR name_ar IN ('مصروف التأمين')))
    OR     (account_code = '514' AND (account_name IN ('Credit Losses and Bad Debts') OR name_ar IN ('خسائر الائتمان والديون المعدومة')))
    OR     (account_code = '515' AND (account_name IN ('Finance Costs and Interest') OR name_ar IN ('تكاليف التمويل والفوائد')))
    OR     (account_code = '516' AND (account_name IN ('Income Tax Expense') OR name_ar IN ('مصروف ضريبة الدخل')))
    OR     (account_code = '517' AND (account_name IN ('Income Tax Expense', 'Taxes and Duties Expense', 'Zakat Expense', 'Zakat or Income Tax Expense') OR name_ar IN ('مصروف الزكاة', 'مصروف الزكاة أو ضريبة الدخل', 'مصروف الضرائب والرسوم', 'مصروف ضريبة الدخل')))
    OR     (account_code = '518' AND (account_name IN ('Miscellaneous Expenses') OR name_ar IN ('مصروفات متنوعة')))
    OR     (account_code = '519' AND (account_name IN ('Costs Allocated to Profit Centres') OR name_ar IN ('التكاليف المحملة على مراكز الربحية')))
    OR     (account_code = '520' AND (account_name IN ('Factory Machinery Maintenance') OR name_ar IN ('صيانة آلات المصنع')))
    OR     (account_code = '521' AND (account_name IN ('Factory Supervisory Labor') OR name_ar IN ('عمالة الإشراف بالمصنع')))
    OR     (account_code = '522' AND (account_name IN ('Factory Utilities and Energy') OR name_ar IN ('مرافق وطاقة المصنع')))
    OR     (account_code = '523' AND (account_name IN ('Manufacturing Equipment Depreciation') OR name_ar IN ('إهلاك معدات التصنيع')))
  );

UPDATE chart_of_accounts
SET account_type = 'REVENUE'
WHERE account_type = 'EQUITY'
  AND account_code = '3'
  AND (account_name IN ('Revenue') OR name_ar IN ('الإيرادات'));

UPDATE chart_of_accounts
SET account_type = 'EXPENSE'
WHERE account_type = 'EQUITY'
  AND account_code = '3'
  AND (account_name IN ('Net Purchases') OR name_ar IN ('صافي المشتريات'));

UPDATE chart_of_accounts
SET account_type = 'REVENUE'
WHERE account_type = 'EXPENSE'
  AND account_code = '4'
  AND (account_name IN ('Net Sales') OR name_ar IN ('صافي المبيعات'));

INSERT INTO chart_of_accounts
    (account_id, company_id, account_code, account_name, name_ar, account_type,
     parent_account_id, is_postable, is_active, is_deleted)
SELECT lower(hex(randomblob(4))) || '-' || lower(hex(randomblob(2))) || '-4' ||
       substr(lower(hex(randomblob(2))), 2) || '-a' ||
       substr(lower(hex(randomblob(2))), 2) || '-' || lower(hex(randomblob(6))),
       c.company_id,
       '2104',
       'Retained Earnings',
       'الأرباح المحتجزة',
       'EQUITY',
       (SELECT p.account_id FROM chart_of_accounts p
         WHERE p.company_id = c.company_id AND p.account_code = '21'),
       1, 1, 0
FROM companies c
WHERE EXISTS (SELECT 1 FROM chart_of_accounts a
              WHERE a.company_id = c.company_id AND a.account_code = '21')
  AND NOT EXISTS (SELECT 1 FROM chart_of_accounts a
                  WHERE a.company_id = c.company_id AND a.account_code = '2104');
-- @shoutech-migration 178_bank_cheque_integrity.sql 4B4D09EA9A4680CE564936B4D8EF2BACA02A09A78D96753401F39FF7C35DD2FD ECA9FC0963AB7245A75EBBA0A6F62BB6D64510E32E6A08B13B93AA71F1A945B9 ECA9FC0963AB7245A75EBBA0A6F62BB6D64510E32E6A08B13B93AA71F1A945B9 ECA9FC0963AB7245A75EBBA0A6F62BB6D64510E32E6A08B13B93AA71F1A945B9
-- 178 - Bank/cheque integrity (SQLite).
-- P1: (1) a book line can be matched to at most ONE live statement
-- line per company — partial unique index, the database second line
-- behind the repository match-stealing guard; (2) reopening a closed
-- bank statement is its own sensitive permission
-- BANK.RECONCILIATION.REOPEN, seeded to administrators only (closing
-- must be a control, not a reversible toggle for every executor).
-- Existing duplicate matches (the defect this fixes) make index
-- creation fail loudly instead of silently unlinking a statement:
-- unmatch the duplicates, then re-run the migrator.

CREATE UNIQUE INDEX IF NOT EXISTS ux_bank_statement_lines_matched_key
    ON bank_statement_lines(company_id, matched_journal_line_key)
    WHERE matched_journal_line_key IS NOT NULL AND is_deleted = 0;

INSERT OR IGNORE INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('BANK.RECONCILIATION.REOPEN','Bank Reconciliation - Reopen Statement','BANKING','RECONCILIATION','REOPEN','Bank Reconciliation - Reopen Statement','Bank Reconciliation - Reopen Statement','Reopen a closed bank statement with a recorded reason (migration 178)',558,1);
UPDATE permissions SET group_code='BANKING',feature_code='RECONCILIATION',operation_code='REOPEN',name_ar='Bank Reconciliation - Reopen Statement',name_en='Bank Reconciliation - Reopen Statement',display_order=558,is_sensitive=1 WHERE permission_code='BANK.RECONCILIATION.REOPEN';

INSERT OR IGNORE INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code = 'ROLE_ADMINISTRATOR' AND r.is_active = 1 AND p.is_active = 1
  AND p.permission_code = 'BANK.RECONCILIATION.REOPEN';
-- @shoutech-migration 179_fixed_assets_gl_einvoice_guard.sql 6338B152FE32D911C1D9F887A74B1995449989A51CCA73FBB64B0B782B4696C9 D5041691E93BB2DA07F796DDD9CDAB188C73A3B9CCEE2EA36E0DFABC8E831AD3 D5041691E93BB2DA07F796DDD9CDAB188C73A3B9CCEE2EA36E0DFABC8E831AD3 D5041691E93BB2DA07F796DDD9CDAB188C73A3B9CCEE2EA36E0DFABC8E831AD3
-- 178 - Fixed-asset acquisition/disposal GL state + ZATCA claim guard (SQLite).
-- Acquisition and disposal now post real journals (AST-ACQ / AST-DISP);
-- the register row names the live journal so a second posting, a cost
-- edit under a posted acquisition, or a delete under posted history is
-- refused, and reversal can clear exactly the state it created.
-- einvoice_submissions gains the claiming user; the partial unique
-- index makes 'submitted' (the in-flight claim status, previously
-- unused) unique per company/document, so two concurrent submissions
-- of the same invoice cannot both reach the authority. Existing
-- cleared/reported duplicates are NOT indexed: a database that already
-- carries them must still upgrade (the atomic claim in EinvSvc blocks
-- any further submission for such a document).
-- PostgreSQL counterpart: postgresql/179_fixed_assets_gl_einvoice_guard.sql.

-- @if-column-missing fixed_assets.acquisition_account_code
ALTER TABLE fixed_assets ADD COLUMN acquisition_account_code TEXT;
-- @if-column-missing fixed_assets.acquisition_journal_id
ALTER TABLE fixed_assets ADD COLUMN acquisition_journal_id TEXT;
-- @if-column-missing fixed_assets.disposal_date
ALTER TABLE fixed_assets ADD COLUMN disposal_date TEXT;
-- @if-column-missing fixed_assets.disposal_proceeds
ALTER TABLE fixed_assets ADD COLUMN disposal_proceeds NUMERIC;
-- @if-column-missing fixed_assets.disposal_account_code
ALTER TABLE fixed_assets ADD COLUMN disposal_account_code TEXT;
-- @if-column-missing fixed_assets.disposal_journal_id
ALTER TABLE fixed_assets ADD COLUMN disposal_journal_id TEXT;

-- @if-column-missing einvoice_submissions.submitted_by
ALTER TABLE einvoice_submissions ADD COLUMN submitted_by TEXT NOT NULL DEFAULT '';

CREATE UNIQUE INDEX IF NOT EXISTS ux_einvoice_one_submitted
    ON einvoice_submissions (company_id, doc_kind, doc_id)
    WHERE status = 'submitted';

-- Permissions: posting an asset acquisition/disposal (and reversing
-- either) moves the GL, and submitting an e-invoice to the authority
-- is irreversible outside the program; both are sensitive.
INSERT OR IGNORE INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('AST.ASSET.POST','Fixed Assets - Post Acquisition/Disposal','ASSETS','ASSET','POST','الأصول الثابتة - ترحيل الاقتناء/الاستبعاد','Fixed Assets - Post Acquisition/Disposal','Post and reverse fixed-asset acquisition and disposal journals (migration 178)',664,1);
UPDATE permissions SET group_code='ASSETS',feature_code='ASSET',operation_code='POST',name_ar='الأصول الثابتة - ترحيل الاقتناء/الاستبعاد',name_en='Fixed Assets - Post Acquisition/Disposal',display_order=664,is_sensitive=1 WHERE permission_code='AST.ASSET.POST';

INSERT OR IGNORE INTO permissions(permission_code,permission_name,group_code,feature_code,operation_code,name_ar,name_en,description,display_order,is_sensitive) VALUES ('ACC.EINVOICE.SUBMIT','E-Invoice - Submit','ACCOUNTING','EINVOICE','SUBMIT','الفاتورة الإلكترونية - إرسال','E-Invoice - Submit','Generate and submit e-invoices to the tax authority (migration 178)',665,1);
UPDATE permissions SET group_code='ACCOUNTING',feature_code='EINVOICE',operation_code='SUBMIT',name_ar='الفاتورة الإلكترونية - إرسال',name_en='E-Invoice - Submit',display_order=665,is_sensitive=1 WHERE permission_code='ACC.EINVOICE.SUBMIT';

INSERT OR IGNORE INTO role_permissions (role_id, permission_id)
SELECT r.role_id, p.permission_id FROM roles r CROSS JOIN permissions p
WHERE r.role_code IN ('ROLE_ADMINISTRATOR', 'ROLE_USER') AND r.is_active = 1 AND p.is_active = 1
  AND p.permission_code IN ('AST.ASSET.POST', 'ACC.EINVOICE.SUBMIT');
-- @shoutech-migration 183_coa_account_roles.sql 4CC52CCEFB8510EAA157DC142A6E53A6043636A46285B019B04C4117C5B7CCDD 868B78A162BB019A2A0249D146984E0FE69FF607963B668AAE014A68B2F1627D 868B78A162BB019A2A0249D146984E0FE69FF607963B668AAE014A68B2F1627D 868B78A162BB019A2A0249D146984E0FE69FF607963B668AAE014A68B2F1627D
-- 183 - COA semantic roles foundation (SQLite).
-- system_role: structural class (SYSTEM_ROOT_*, SYSTEM_CLASS_*).
-- account_role: operational meaning used by posting/reporting
-- (RECEIVABLE, INVENTORY, GRNI, ...). Backfill by code+type only so
-- 1215 delivered-not-billed is never mistaken for supplier advances.
-- PostgreSQL counterpart: postgresql/183_coa_account_roles.sql.

-- @if-column-missing chart_of_accounts.system_role
ALTER TABLE chart_of_accounts ADD COLUMN system_role TEXT;
-- @if-column-missing chart_of_accounts.account_role
ALTER TABLE chart_of_accounts ADD COLUMN account_role TEXT;

CREATE INDEX IF NOT EXISTS ix_coa_account_role
    ON chart_of_accounts(company_id, account_role)
    WHERE account_role IS NOT NULL;

UPDATE chart_of_accounts SET account_role = CASE account_code
    WHEN '131' THEN 'CASH' WHEN '132' THEN 'BANK'
    WHEN '1201' THEN 'RECEIVABLE' WHEN '1203' THEN 'INVENTORY'
    WHEN '1215' THEN 'DELIVERED_NOT_BILLED' WHEN '1216' THEN 'SUPPLIER_ADVANCES'
    WHEN '1211' THEN 'WORK_IN_PROGRESS' WHEN '1212' THEN 'FINISHED_GOODS'
    WHEN '1217' THEN 'POS_DRAWER_CLEARING' WHEN '1205' THEN 'INPUT_VAT'
    WHEN '2201' THEN 'PAYABLE' WHEN '2203' THEN 'GRNI'
    WHEN '2205' THEN 'OUTPUT_VAT' WHEN '2206' THEN 'CUSTOMER_ADVANCES'
    WHEN '2215' THEN 'WITHHOLDING_PAYABLE' WHEN '2104' THEN 'RETAINED_EARNINGS'
    WHEN '1102' THEN 'FIXED_ASSETS' WHEN '1190' THEN 'ACCUMULATED_DEPRECIATION'
    WHEN '301' THEN 'SALES_REVENUE' WHEN '302' THEN 'SALES_RETURNS'
    WHEN '305' THEN 'SALES_DISCOUNTS' WHEN '306' THEN 'OTHER_INCOME'
    WHEN '307' THEN 'GAIN_ON_DISPOSAL' WHEN '401' THEN 'COGS'
    WHEN '402' THEN 'PURCHASES' WHEN '403' THEN 'PURCHASE_RETURNS'
    WHEN '405' THEN 'PURCHASE_DISCOUNTS' WHEN '406' THEN 'MANUFACTURING_VARIANCE'
    WHEN '409' THEN 'APPLIED_OVERHEAD' WHEN '415' THEN 'PURCHASE_PRICE_VARIANCE'
    WHEN '505' THEN 'DEPRECIATION_EXPENSE' WHEN '509' THEN 'FX_LOSSES'
    WHEN '518' THEN 'MISC_EXPENSES'
    ELSE account_role END
WHERE account_role IS NULL
  AND ((account_code IN ('131','132','1201','1203','1215','1216','1211','1212','1217','1205','1102','1190') AND account_type = 'ASSET')
    OR (account_code IN ('2201','2203','2205','2206','2215') AND account_type = 'LIABILITY')
    OR (account_code = '2104' AND account_type = 'EQUITY')
    OR (account_code IN ('301','302','305','306','307','405') AND account_type = 'REVENUE')
    OR (account_code IN ('401','402','403','406','409','415','505','509','518') AND account_type = 'EXPENSE'));
-- @shoutech-migration 188_fiscal_year_reopen_perf.sql 90AADEEF14BA8753A35DD496204EFBC97AC5BCBCF4C330BE32AE3D24A03D4C66 E5AEB56C5499607972C116D3669277F995233818EDB2C901D17BF422F37F1FFF E5AEB56C5499607972C116D3669277F995233818EDB2C901D17BF422F37F1FFF E5AEB56C5499607972C116D3669277F995233818EDB2C901D17BF422F37F1FFF
-- 188 - Fiscal-year reopen (compensating reversal of year close) +
-- large-database hot-path indexes (SQLite).
-- Year close was terminal: trg_prevent_year_reopen refused every
-- is_closed 1 -> 0 flip, so a mistaken close (or a closing entry
-- that must be reversed) had no audited way back. Mirror the
-- period-reopen design (migration 148): fiscal_year_events is the
-- state-change ledger; the audited reopen path writes a REOPEN row
-- with a mandatory reason in the same transaction as the flip, and
-- the trigger allows the flip only when the year's LATEST event is
-- that REOPEN row recorded at/after closed_at. Direct updates stay
-- refused. Periods are NOT reopened by a year reopen; each period
-- still needs its own audited reopen before anything can post.
-- Indexes: party-ledger as-of tie-outs (AR/AP reconciliation scan
-- company+kind+date) and cheque sharing counts by journal entry.
CREATE TABLE IF NOT EXISTS fiscal_year_events (
    event_id       INTEGER PRIMARY KEY AUTOINCREMENT,
    fiscal_year_id INTEGER NOT NULL,
    company_id     TEXT    NOT NULL,
    event_type     TEXT    NOT NULL CHECK (event_type IN ('CLOSE','REOPEN')),
    actor          TEXT    NOT NULL,
    reason         TEXT    NULL,
    recorded_at    TEXT    NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ','now'))
);
CREATE INDEX IF NOT EXISTS ix_fiscal_year_events_year
    ON fiscal_year_events (fiscal_year_id, event_type, recorded_at);

DROP TRIGGER IF EXISTS trg_prevent_year_reopen;
CREATE TRIGGER trg_prevent_year_reopen
BEFORE UPDATE OF is_closed ON fiscal_years
WHEN OLD.is_closed = 1 AND NEW.is_closed = 0 AND NOT EXISTS (
        SELECT 1 FROM fiscal_year_events e
        WHERE e.fiscal_year_id = OLD.fiscal_year_id
          AND e.event_type = 'REOPEN'
          AND e.recorded_at >= COALESCE(OLD.closed_at, '')
          AND e.event_id = (SELECT MAX(e2.event_id) FROM fiscal_year_events e2
                            WHERE e2.fiscal_year_id = OLD.fiscal_year_id))
BEGIN
    SELECT RAISE(ABORT, 'Closed fiscal years cannot be reopened through direct database updates');
END;

CREATE INDEX IF NOT EXISTS ix_party_ledger_company_kind_date
    ON party_ledger (company_id, party_kind, entry_date);
CREATE INDEX IF NOT EXISTS ix_cheques_company_journal
    ON cheques (company_id, journal_entry_id);
-- @shoutech-migration 201_line_audit_mark.sql FE61115D20FC96402F14A42CBEC0D92E9A1ECED7379D74A1767CF5EF4AFEECDD 95364A7D7246C26C45C1B1665D43510220BBF25DEEEED06D5A462BE77DA8D396 95364A7D7246C26C45C1B1665D43510220BBF25DEEEED06D5A462BE77DA8D396 95364A7D7246C26C45C1B1665D43510220BBF25DEEEED06D5A462BE77DA8D396
-- 201 - Man 2026-12-24: audit line mark colour.
-- The service row-number column (first column of every entry
-- table) carries the auditor's line mark: right-click the row
-- number, pick a colour, the line is tinted and the number cell
-- painted. The stored value is one fixed English key
-- (yellow/green/red/blue/orange/purple) or NULL = unmarked.
-- Marking is audit annotation, not a document edit: it persists
-- on the stored document line itself, posted documents included,
-- and never touches amounts, stock or GL.
-- Wired lines: commercial documents (sales/purchase incl.
-- returns, stock documents, quotations, POS) and journal
-- vouchers. Other tables mark for the session only until their
-- line model carries the column.

-- @if-column-missing sales_document_lines.mark_color
ALTER TABLE sales_document_lines ADD COLUMN mark_color TEXT;

-- @if-column-missing purchase_document_lines.mark_color
ALTER TABLE purchase_document_lines ADD COLUMN mark_color TEXT;

-- @if-column-missing journal_entry_lines.mark_color
ALTER TABLE journal_entry_lines ADD COLUMN mark_color TEXT;
-- @shoutech-migration 208_fixed_assets_accounts_schedule.sql B90313F24390E1068A420A55B07B0F252F0935E461A8A3A23E68D0E3DAA6D03D 35D989E2714C8B812E789E0C0683282AF0DCFE8564D1B22696CBBF520A574731 35D989E2714C8B812E789E0C0683282AF0DCFE8564D1B22696CBBF520A574731 35D989E2714C8B812E789E0C0683282AF0DCFE8564D1B22696CBBF520A574731
-- 207 - Man 2026-12-25: fixed assets carry their own accounts and
-- depreciation rate, and the calendar depreciation schedule is
-- persisted for future years. Side fields in the window insert the
-- asset account, the accumulated-depreciation account, the
-- depreciation-expense account and the annual depreciation percent
-- per asset; the lower table then shows every asset with its cost,
-- the last four calendar years (2023, 2024, 2025, 2026) and the
-- accumulated total. Existing assets take the canonical accounts
-- (1102 / 1190 / 505) explicitly. Schedule rows are generated by
-- the repository on save and backfilled on first read for assets
-- registered before this migration.
-- PostgreSQL counterpart: postgresql/208_fixed_assets_accounts_schedule.sql.

-- @if-column-missing fixed_assets.asset_account_code
ALTER TABLE fixed_assets ADD COLUMN asset_account_code TEXT;
-- @if-column-missing fixed_assets.accumulated_account_code
ALTER TABLE fixed_assets ADD COLUMN accumulated_account_code TEXT;
-- @if-column-missing fixed_assets.expense_account_code
ALTER TABLE fixed_assets ADD COLUMN expense_account_code TEXT;
-- @if-column-missing fixed_assets.depreciation_rate_percent
ALTER TABLE fixed_assets ADD COLUMN depreciation_rate_percent NUMERIC;

-- @if-column-missing fixed_assets.asset_kind
ALTER TABLE fixed_assets ADD COLUMN asset_kind TEXT NOT NULL DEFAULT 'Fixed';

UPDATE fixed_assets SET asset_account_code = '1102'
 WHERE asset_account_code IS NULL OR TRIM(asset_account_code) = '';
UPDATE fixed_assets SET accumulated_account_code = '1190'
 WHERE accumulated_account_code IS NULL OR TRIM(accumulated_account_code) = '';
UPDATE fixed_assets SET expense_account_code = '505'
 WHERE expense_account_code IS NULL OR TRIM(expense_account_code) = '';

CREATE TABLE IF NOT EXISTS fixed_asset_depreciation_schedule (
    company_id TEXT NOT NULL,
    asset_id TEXT NOT NULL,
    calendar_year INTEGER NOT NULL,
    depreciation NUMERIC NOT NULL DEFAULT 0,
    accumulated NUMERIC NOT NULL DEFAULT 0,
    book_value NUMERIC NOT NULL DEFAULT 0,
    posted_depreciation NUMERIC NOT NULL DEFAULT 0,
    journal_entry_id TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    updated_at TEXT NOT NULL DEFAULT (datetime('now')),
    PRIMARY KEY (company_id, asset_id, calendar_year)
);

CREATE INDEX IF NOT EXISTS ix_fa_dep_schedule_company_year
    ON fixed_asset_depreciation_schedule (company_id, calendar_year);
-- @shoutech-migration 216_financial_classification_backfill.sql E2F01E490A37014E9799A03656C937A1A59C6ACBFE213CA3139DD7AD1BADA0FB 339873CA115AA8D4132D7937181D9434B01EA73EE6022EABD094A7EBE3DC5892 339873CA115AA8D4132D7937181D9434B01EA73EE6022EABD094A7EBE3DC5892 339873CA115AA8D4132D7937181D9434B01EA73EE6022EABD094A7EBE3DC5892
-- 216 - Issue 39: complete the stable account classification for
-- EXISTING companies (new companies are seeded with it). Financial
-- statements and Financial Analysis classify by account_type +
-- account_role + system_role only; migration 183 backfilled the
-- first account_role set but left system_role empty and missed the
-- final-statement families (direct labor, industrial, finance/tax,
-- fixed assets, long-term liabilities, raw inventory). This fills
-- ONLY empty roles, keyed by shipped template code + type, so a
-- user-assigned role is never overwritten and reports never guess
-- from codes or names at run time.
UPDATE chart_of_accounts SET account_role = CASE account_code
    WHEN '1210' THEN 'RAW_INVENTORY'
    WHEN '1101' THEN 'FIXED_ASSETS' WHEN '1103' THEN 'FIXED_ASSETS'
    WHEN '1104' THEN 'FIXED_ASSETS' WHEN '1105' THEN 'FIXED_ASSETS'
    WHEN '1106' THEN 'FIXED_ASSETS' WHEN '1107' THEN 'FIXED_ASSETS'
    WHEN '1108' THEN 'FIXED_ASSETS'
    WHEN '408' THEN 'DIRECT_LABOR'
    WHEN '508' THEN 'BANK_CHARGES' WHEN '515' THEN 'FINANCE_COST'
    WHEN '516' THEN 'INCOME_TAX' WHEN '517' THEN 'ZAKAT_EXPENSE'
    WHEN '520' THEN 'INDUSTRIAL_EXPENSE'
    WHEN '521' THEN 'INDUSTRIAL_EXPENSE'
    WHEN '522' THEN 'INDUSTRIAL_EXPENSE'
    WHEN '523' THEN 'INDUSTRIAL_EXPENSE'
    ELSE account_role END
WHERE (account_role IS NULL OR account_role = '')
  AND ((account_code IN ('1210','1101','1103','1104','1105','1106','1107','1108') AND account_type = 'ASSET')
    OR (account_code IN ('408','508','515','516','517','520','521','522','523') AND account_type = 'EXPENSE'));
UPDATE chart_of_accounts SET account_role = 'LONG_TERM_LIABILITY'
WHERE (account_role IS NULL OR account_role = '')
  AND account_code IN ('2301','2302','2303')
  AND account_type = 'LIABILITY';
-- Current / non-current structural class from the shipped template
-- ancestry (11 non-current assets, 12/13 current assets, 22 current
-- liabilities, 23 non-current liabilities), persisted on the class
-- account and propagated down the real parent chain, empty only.
UPDATE chart_of_accounts SET system_role = CASE account_code
    WHEN '11' THEN 'SYSTEM_CLASS_NON_CURRENT_ASSET'
    WHEN '12' THEN 'SYSTEM_CLASS_CURRENT_ASSET'
    WHEN '13' THEN 'SYSTEM_CLASS_CURRENT_ASSET'
    WHEN '22' THEN 'SYSTEM_CLASS_CURRENT_LIABILITY'
    WHEN '23' THEN 'SYSTEM_CLASS_NON_CURRENT_LIABILITY'
    ELSE system_role END
WHERE (system_role IS NULL OR system_role = '')
  AND ((account_code IN ('11','12','13') AND account_type = 'ASSET')
    OR (account_code IN ('22','23') AND account_type = 'LIABILITY'));
UPDATE chart_of_accounts SET system_role = (
    SELECT p.system_role FROM chart_of_accounts p
    WHERE p.account_id = chart_of_accounts.parent_account_id)
WHERE (system_role IS NULL OR system_role = '')
  AND EXISTS (SELECT 1 FROM chart_of_accounts p
              WHERE p.account_id = chart_of_accounts.parent_account_id
                AND p.system_role IS NOT NULL AND p.system_role <> '');
UPDATE chart_of_accounts SET system_role = (
    SELECT p.system_role FROM chart_of_accounts p
    WHERE p.account_id = chart_of_accounts.parent_account_id)
WHERE (system_role IS NULL OR system_role = '')
  AND EXISTS (SELECT 1 FROM chart_of_accounts p
              WHERE p.account_id = chart_of_accounts.parent_account_id
                AND p.system_role IS NOT NULL AND p.system_role <> '');
UPDATE chart_of_accounts SET system_role = (
    SELECT p.system_role FROM chart_of_accounts p
    WHERE p.account_id = chart_of_accounts.parent_account_id)
WHERE (system_role IS NULL OR system_role = '')
  AND EXISTS (SELECT 1 FROM chart_of_accounts p
              WHERE p.account_id = chart_of_accounts.parent_account_id
                AND p.system_role IS NOT NULL AND p.system_role <> '');
UPDATE chart_of_accounts SET system_role = (
    SELECT p.system_role FROM chart_of_accounts p
    WHERE p.account_id = chart_of_accounts.parent_account_id)
WHERE (system_role IS NULL OR system_role = '')
  AND EXISTS (SELECT 1 FROM chart_of_accounts p
              WHERE p.account_id = chart_of_accounts.parent_account_id
                AND p.system_role IS NOT NULL AND p.system_role <> '');
UPDATE chart_of_accounts SET system_role = (
    SELECT p.system_role FROM chart_of_accounts p
    WHERE p.account_id = chart_of_accounts.parent_account_id)
WHERE (system_role IS NULL OR system_role = '')
  AND EXISTS (SELECT 1 FROM chart_of_accounts p
              WHERE p.account_id = chart_of_accounts.parent_account_id
                AND p.system_role IS NOT NULL AND p.system_role <> '');
UPDATE chart_of_accounts SET system_role = (
    SELECT p.system_role FROM chart_of_accounts p
    WHERE p.account_id = chart_of_accounts.parent_account_id)
WHERE (system_role IS NULL OR system_role = '')
  AND EXISTS (SELECT 1 FROM chart_of_accounts p
              WHERE p.account_id = chart_of_accounts.parent_account_id
                AND p.system_role IS NOT NULL AND p.system_role <> '');
UPDATE chart_of_accounts SET system_role = (
    SELECT p.system_role FROM chart_of_accounts p
    WHERE p.account_id = chart_of_accounts.parent_account_id)
WHERE (system_role IS NULL OR system_role = '')
  AND EXISTS (SELECT 1 FROM chart_of_accounts p
              WHERE p.account_id = chart_of_accounts.parent_account_id
                AND p.system_role IS NOT NULL AND p.system_role <> '');
UPDATE chart_of_accounts SET system_role = (
    SELECT p.system_role FROM chart_of_accounts p
    WHERE p.account_id = chart_of_accounts.parent_account_id)
WHERE (system_role IS NULL OR system_role = '')
  AND EXISTS (SELECT 1 FROM chart_of_accounts p
              WHERE p.account_id = chart_of_accounts.parent_account_id
                AND p.system_role IS NOT NULL AND p.system_role <> '');
-- @shoutech-migration 226_journal_line_project.sql DD4A3441D981A5DFE3FF8AEB89AC7F4B62DF3C4124F4DF636BA290337CB78E2B 30FC9F3F8CEA37312867F13892C25894D646878C224E4858E61D2FD57B0411AE 30FC9F3F8CEA37312867F13892C25894D646878C224E4858E61D2FD57B0411AE 30FC9F3F8CEA37312867F13892C25894D646878C224E4858E61D2FD57B0411AE
-- 226 - Project dimension on journal lines (2026-12-31, issue 42 /
-- Phenix P1 projects): a posted line can carry its project so project
-- budgets enforce and project profitability reads the GL. Nullable:
-- lines without a project post exactly as before.
ALTER TABLE journal_entry_lines ADD COLUMN project_id TEXT;
CREATE INDEX IF NOT EXISTS ix_journal_entry_lines_project
    ON journal_entry_lines(project_id);
