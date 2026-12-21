-- Store economic nature independently from the source document and ledger accounts.
CREATE TABLE IF NOT EXISTS public.journal_entry_classifications (
    journal_entry_id UUID PRIMARY KEY NOT NULL,
    company_id UUID NOT NULL,
    source_kind VARCHAR(48) NOT NULL,
    transaction_nature VARCHAR(48) NOT NULL,
    report_class VARCHAR(48) NOT NULL,
    affects_profit_loss BOOLEAN NOT NULL,
    included_in_sales_report BOOLEAN NOT NULL,
    included_in_purchases_report BOOLEAN NOT NULL,
    is_settlement BOOLEAN NOT NULL,
    settlement_source_type VARCHAR(48),
    settlement_source_id TEXT,
    settlement_source_number VARCHAR(100),
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CHECK (
        (is_settlement = FALSE AND settlement_source_type IS NULL AND settlement_source_id IS NULL)
        OR
        (is_settlement = TRUE AND ((settlement_source_type IS NULL AND settlement_source_id IS NULL)
            OR (settlement_source_type IS NOT NULL AND settlement_source_id IS NOT NULL)))
    ),
    FOREIGN KEY (journal_entry_id) REFERENCES public.journal_entries(journal_entry_id) ON DELETE CASCADE
);
CREATE INDEX IF NOT EXISTS ix_journal_classification_report
    ON public.journal_entry_classifications(company_id, report_class, journal_entry_id);
CREATE INDEX IF NOT EXISTS ix_journal_classification_source
    ON public.journal_entry_classifications(company_id, source_kind, transaction_nature);
