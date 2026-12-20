-- Accelerate company-scoped POS invoice lookup and keyset paging.
-- Keep the ordered cursor in the index and restrict it to active POS session documents.
CREATE INDEX IF NOT EXISTS ix_sales_documents_pos_lookup
    ON sales_documents(company_id, created_at DESC, doc_id DESC)
    WHERE pos_session_id IS NOT NULL AND is_deleted = 0 AND doc_kind = 'POS';
