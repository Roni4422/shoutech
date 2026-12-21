-- Backfill depreciation journals posted by the original asset workflow.
INSERT OR IGNORE INTO journal_entry_classifications
    (journal_entry_id, company_id, source_kind, transaction_nature, report_class,
     affects_profit_loss, included_in_sales_report, included_in_purchases_report, is_settlement)
SELECT journal_entry_id, company_id, 'Depreciation', 'Depreciation', 'Depreciation',
       1, 0, 0, 0
FROM journal_entries
WHERE source_doc_type = 'AST-DEP'
  AND status IN (1, 2)
  AND is_deleted = 0;
