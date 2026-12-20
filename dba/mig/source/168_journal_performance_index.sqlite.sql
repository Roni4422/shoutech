-- Accelerate company-scoped journal browsing and date-range ledger reads.
-- The key order follows equality filtering by company, then range and stable ordering.
CREATE INDEX IF NOT EXISTS ix_journal_entries_company_date
    ON journal_entries(company_id, entry_date DESC, journal_entry_id DESC);
