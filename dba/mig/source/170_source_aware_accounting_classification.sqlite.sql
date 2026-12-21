-- Store economic nature independently from the source document and ledger accounts.
CREATE TABLE IF NOT EXISTS journal_entry_classifications (
    journal_entry_id TEXT PRIMARY KEY NOT NULL,
    company_id TEXT NOT NULL,
    source_kind TEXT NOT NULL,
    transaction_nature TEXT NOT NULL,
    report_class TEXT NOT NULL,
    affects_profit_loss INTEGER NOT NULL CHECK (affects_profit_loss IN (0, 1)),
    included_in_sales_report INTEGER NOT NULL CHECK (included_in_sales_report IN (0, 1)),
    included_in_purchases_report INTEGER NOT NULL CHECK (included_in_purchases_report IN (0, 1)),
    is_settlement INTEGER NOT NULL CHECK (is_settlement IN (0, 1)),
    settlement_source_type TEXT,
    settlement_source_id TEXT,
    settlement_source_number TEXT,
    created_at TEXT NOT NULL DEFAULT (datetime('now')),
    CHECK (
        (is_settlement = 0 AND settlement_source_type IS NULL AND settlement_source_id IS NULL)
        OR
        (is_settlement = 1 AND ((settlement_source_type IS NULL AND settlement_source_id IS NULL)
            OR (settlement_source_type IS NOT NULL AND settlement_source_id IS NOT NULL)))
    ),
    FOREIGN KEY (journal_entry_id) REFERENCES journal_entries(journal_entry_id) ON DELETE CASCADE
);
CREATE INDEX IF NOT EXISTS ix_journal_classification_report
    ON journal_entry_classifications(company_id, report_class, journal_entry_id);
CREATE INDEX IF NOT EXISTS ix_journal_classification_source
    ON journal_entry_classifications(company_id, source_kind, transaction_nature);
