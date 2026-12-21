-- Backfill depreciation journals posted by the original asset workflow.
INSERT INTO public.journal_entry_classifications
    (journal_entry_id, company_id, source_kind, transaction_nature, report_class,
     affects_profit_loss, included_in_sales_report, included_in_purchases_report, is_settlement)
SELECT journal_entry_id, company_id, 'Depreciation', 'Depreciation', 'Depreciation',
       TRUE, FALSE, FALSE, FALSE
FROM public.journal_entries
WHERE source_doc_type = 'AST-DEP'
  AND status IN (1, 2)
  AND is_deleted = FALSE
ON CONFLICT (journal_entry_id) DO NOTHING;
