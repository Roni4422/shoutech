-- Backfill only source types that prove their economic nature.
-- Cash receipts, payments and manual journals are intentionally excluded:
-- historical vouchers do not contain a reliable declared transaction nature.
INSERT INTO public.journal_entry_classifications
    (journal_entry_id, company_id, source_kind, transaction_nature, report_class,
     affects_profit_loss, included_in_sales_report, included_in_purchases_report, is_settlement)
SELECT journal_entry_id, company_id,
       CASE source_doc_type
           WHEN 'SAL' THEN 'SalesInvoice'
           WHEN 'POS' THEN 'SalesInvoice'
           WHEN 'SRT' THEN 'SalesReturn'
           WHEN 'PUR' THEN 'PurchaseInvoice'
           WHEN 'PRT' THEN 'PurchaseReturn'
           WHEN 'AST-DEP-RUN' THEN 'Depreciation'
       END,
       CASE WHEN source_doc_type IN ('SAL','POS','SRT') THEN 'Sale'
            WHEN source_doc_type IN ('PUR','PRT') THEN 'Purchase'
            ELSE 'Depreciation' END,
       CASE WHEN source_doc_type IN ('SAL','POS','SRT') THEN 'Sales'
            WHEN source_doc_type IN ('PUR','PRT') THEN 'Purchases'
            ELSE 'Depreciation' END,
       TRUE,
       source_doc_type IN ('SAL','POS','SRT'),
       source_doc_type IN ('PUR','PRT'),
       FALSE
FROM public.journal_entries
WHERE source_doc_type IN ('SAL','POS','SRT','PUR','PRT','AST-DEP-RUN')
  AND status IN (1, 2)
  AND is_deleted = FALSE
ON CONFLICT (journal_entry_id) DO NOTHING;
